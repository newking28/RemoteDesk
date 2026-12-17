package main

import (
	"bufio"
	"bytes"
	"crypto/sha1"
	"encoding/base64"
	"encoding/binary"
	"errors"
	"io"
	"net"
	"net/http"
	"strings"
	"sync"
	"time"
	"unicode/utf8"
)

const (
	wsAcceptSuffix    = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"
	wsHeaderRoom      = 4
	wsMaxPayload      = pipeBufferBytes - wsHeaderRoom
	wsReadBufferBytes = 4096
	wsUploadBytes     = 16 * 1024

	opContinuation = 0x0
	opText         = 0x1
	opBinary       = 0x2
	opClose        = 0x8
	opPing         = 0x9
	opPong         = 0xA
	finalBit       = 0x80
	reservedBits   = 0x70
	maskBit        = 0x80
	controlBit     = 0x08

	closeNormal      = 1000
	closeGoingAway   = 1001
	closeProtocol    = 1002
	closeUnsupported = 1003
	closeInvalidData = 1007
	closePolicy      = 1008
	closeTooBig      = 1009
	closeTryLater    = 1013
)

type socketLimits struct {
	message  int64
	ping     time.Duration
	silence  time.Duration
	stall    time.Duration
	grace    time.Duration
	patience time.Duration
}

var defaultSocketLimits = socketLimits{
	message:  64<<20 + 64<<10,
	ping:     25 * time.Second,
	silence:  80 * time.Second,
	stall:    60 * time.Second,
	grace:    2 * time.Second,
	patience: 10 * time.Second,
}

type wsFault struct {
	code int
	text string
}

func (f *wsFault) Error() string {
	return f.text
}

var (
	errSocketProtocol = &wsFault{closeProtocol, "khung WebSocket sai chuẩn"}
	errSocketText     = &wsFault{closeUnsupported, "chỉ nhận dữ liệu WebSocket dạng nhị phân"}
	errSocketReason   = &wsFault{closeInvalidData, "lý do đóng WebSocket không phải UTF-8"}
	errSocketTooBig   = &wsFault{closeTooBig, "gói WebSocket quá lớn"}
)

type wsConn struct {
	conn    net.Conn
	reader  *bufio.Reader
	remote  net.Addr
	limits  socketLimits
	workers *sync.WaitGroup

	readMu     sync.Mutex
	readErr    error
	remaining  int64
	message    int64
	partial    bool
	mask       [4]byte
	maskOffset int

	writeMu   sync.Mutex
	writeErr  error
	closeSent bool

	stateMu sync.Mutex
	active  bool
	ending  bool
	closing bool
	pongDue bool
	pong    []byte
	timer   *time.Timer
}

func newSocket(conn net.Conn, early []byte, remote net.Addr, limits socketLimits, workers *sync.WaitGroup) *wsConn {
	var source io.Reader = conn
	if len(early) > 0 {
		source = io.MultiReader(bytes.NewReader(early), conn)
	}
	return &wsConn{
		conn:    conn,
		reader:  bufio.NewReaderSize(source, wsReadBufferBytes),
		remote:  remote,
		limits:  limits,
		workers: workers,
	}
}

func (c *wsConn) LocalAddr() net.Addr  { return c.conn.LocalAddr() }
func (c *wsConn) RemoteAddr() net.Addr { return c.remote }

func (c *wsConn) SetDeadline(t time.Time) error {
	if err := c.SetReadDeadline(t); err != nil {
		return err
	}
	return c.SetWriteDeadline(t)
}

func (c *wsConn) SetReadDeadline(t time.Time) error {
	c.stateMu.Lock()
	defer c.stateMu.Unlock()
	if c.closing {
		return nil
	}
	return c.conn.SetReadDeadline(t)
}

func (c *wsConn) SetWriteDeadline(t time.Time) error {
	c.stateMu.Lock()
	defer c.stateMu.Unlock()
	if c.closing || c.ending {
		return nil
	}
	return c.conn.SetWriteDeadline(t)
}

func (c *wsConn) isClosing() bool {
	c.stateMu.Lock()
	defer c.stateMu.Unlock()
	return c.closing
}

func (c *wsConn) Read(p []byte) (int, error) {
	if len(p) == 0 {
		return 0, nil
	}
	c.readMu.Lock()
	defer c.readMu.Unlock()
	for c.readErr == nil {
		if c.isClosing() {
			return 0, net.ErrClosed
		}
		if c.remaining == 0 {
			c.nextFrame()
			continue
		}
		c.armRead(1)
		n, err := c.reader.Read(p[:min(int64(len(p)), c.remaining)])
		c.unmask(p[:n])
		c.remaining -= int64(n)
		if err != nil {
			c.readErr = c.interrupted(err)
		}
		if n > 0 {
			return n, nil
		}
	}
	return 0, c.readErr
}

func (c *wsConn) interrupted(err error) error {
	if errors.Is(err, io.EOF) && (c.remaining > 0 || c.partial) {
		return io.ErrUnexpectedEOF
	}
	return err
}

func (c *wsConn) armRead(need int) {
	if c.reader.Buffered() >= need {
		return
	}
	c.stateMu.Lock()
	if c.active && !c.closing {
		_ = c.conn.SetReadDeadline(time.Now().Add(c.limits.silence))
	}
	c.stateMu.Unlock()
}

func (c *wsConn) fill(p []byte) error {
	c.armRead(len(p))
	_, err := io.ReadFull(c.reader, p)
	return err
}

func (c *wsConn) unmask(p []byte) {
	offset := c.maskOffset
	c.maskOffset = (offset + len(p)) & 3
	if len(p) >= 8 {
		var pattern [8]byte
		for i := range pattern {
			pattern[i] = c.mask[(offset+i)&3]
		}
		key := binary.NativeEndian.Uint64(pattern[:])
		for len(p) >= 8 {
			binary.NativeEndian.PutUint64(p, binary.NativeEndian.Uint64(p)^key)
			p = p[8:]
		}
	}
	for i := range p {
		p[i] ^= c.mask[(offset+i)&3]
	}
}

func (c *wsConn) nextFrame() {
	err := c.parseFrame()
	if err == nil {
		return
	}
	var fault *wsFault
	if errors.As(err, &fault) {
		c.endWrites(c.limits.grace)
		_ = c.sendClose(fault.code)
	}
	c.readErr = err
}

func (c *wsConn) parseFrame() error {
	var head [14]byte
	if err := c.fill(head[:2]); err != nil {
		return c.interrupted(err)
	}
	final := head[0]&finalBit != 0
	opcode := head[0] & 0x0F
	control := opcode&controlBit != 0
	size := uint64(head[1] &^ maskBit)
	switch {
	case head[0]&reservedBits != 0 || head[1]&maskBit == 0:
		return errSocketProtocol
	case control && (!final || size > 125 || opcode > opPong):
		return errSocketProtocol
	case !control && opcode > opBinary:
		return errSocketProtocol
	case !control && c.partial != (opcode == opContinuation):
		return errSocketProtocol
	case opcode == opText:
		return errSocketText
	}
	extra := 0
	switch size {
	case 126:
		extra = 2
	case 127:
		extra = 8
	}
	rest := head[2 : 6+extra]
	if err := c.fill(rest); err != nil {
		return truncated(err)
	}
	switch extra {
	case 2:
		if size = uint64(binary.BigEndian.Uint16(rest)); size < 126 {
			return errSocketProtocol
		}
	case 8:
		if size = binary.BigEndian.Uint64(rest); size <= 0xFFFF || size>>63 != 0 {
			return errSocketProtocol
		}
	}
	copy(c.mask[:], rest[extra:])
	c.maskOffset = 0
	if control {
		return c.readControl(opcode, int(size))
	}
	if opcode == opBinary {
		c.message = 0
	}
	if size > uint64(c.limits.message-c.message) {
		return errSocketTooBig
	}
	c.message += int64(size)
	c.remaining = int64(size)
	c.partial = !final
	return nil
}

func truncated(err error) error {
	if errors.Is(err, io.EOF) {
		return io.ErrUnexpectedEOF
	}
	return err
}

func (c *wsConn) readControl(opcode byte, size int) error {
	var store [125]byte
	payload := store[:size]
	if err := c.fill(payload); err != nil {
		return truncated(err)
	}
	c.unmask(payload)
	switch opcode {
	case opPing:
		c.stateMu.Lock()
		c.pong = append(c.pong[:0], payload...)
		c.pongDue = true
		c.stateMu.Unlock()
		c.flushPong()
	case opClose:
		code := closeNormal
		if size == 1 {
			return errSocketProtocol
		}
		if size >= 2 {
			code = int(binary.BigEndian.Uint16(payload))
			if !validCloseCode(code) {
				return errSocketProtocol
			}
			if !utf8.Valid(payload[2:]) {
				return errSocketReason
			}
		}
		c.endWrites(c.limits.grace)
		_ = c.sendClose(code)
		_ = c.conn.Close()
		return io.EOF
	}
	return nil
}

func validCloseCode(code int) bool {
	switch {
	case code >= 3000 && code <= 4999:
		return true
	case code >= 1000 && code <= 1014:
		return code != 1004 && code != 1005 && code != 1006
	}
	return false
}

func (c *wsConn) Write(p []byte) (int, error) {
	sent := 0
	for sent < len(p) {
		size := min(len(p)-sent, wsMaxPayload)
		buffer := make([]byte, wsHeaderRoom+size)
		copy(buffer[wsHeaderRoom:], p[sent:sent+size])
		if err := c.writeFramed(buffer, size); err != nil {
			return sent, err
		}
		sent += size
	}
	return sent, nil
}

func (c *wsConn) writeFramed(buffer []byte, size int) error {
	start := 0
	if size < 126 {
		start = wsHeaderRoom - 2
		buffer[start+1] = byte(size)
	} else {
		buffer[1] = 126
		binary.BigEndian.PutUint16(buffer[2:], uint16(size))
	}
	buffer[start] = finalBit | opBinary
	c.writeMu.Lock()
	err := c.send(buffer[start:wsHeaderRoom+size], true)
	c.writeMu.Unlock()
	c.flushPong()
	return err
}

func (c *wsConn) send(frame []byte, data bool) error {
	if c.writeErr != nil {
		return c.writeErr
	}
	if c.closeSent || !c.armWrite(data) {
		return net.ErrClosed
	}
	if _, err := c.conn.Write(frame); err != nil {
		c.writeErr = err
		return err
	}
	return nil
}

func (c *wsConn) armWrite(data bool) bool {
	c.stateMu.Lock()
	defer c.stateMu.Unlock()
	if c.closing || c.ending {
		return !data
	}
	limit := writeTimeout
	if c.active {
		limit = c.limits.stall
	}
	_ = c.conn.SetWriteDeadline(time.Now().Add(limit))
	return true
}

func (c *wsConn) flushPong() {
	for {
		c.stateMu.Lock()
		due := c.pongDue
		c.stateMu.Unlock()
		if !due || !c.writeMu.TryLock() {
			return
		}
		c.stateMu.Lock()
		frame := append([]byte{finalBit | opPong, byte(len(c.pong))}, c.pong...)
		due = c.pongDue
		c.pongDue = false
		c.stateMu.Unlock()
		if due {
			_ = c.send(frame, false)
		}
		c.writeMu.Unlock()
	}
}

func (c *wsConn) sendClose(code int) error {
	c.writeMu.Lock()
	defer c.writeMu.Unlock()
	err := c.send([]byte{finalBit | opClose, 2, byte(code >> 8), byte(code)}, false)
	c.closeSent = true
	return err
}

func (c *wsConn) endWrites(limit time.Duration) {
	c.stateMu.Lock()
	c.ending = true
	if !c.closing {
		_ = c.conn.SetWriteDeadline(time.Now().Add(limit))
	}
	c.stateMu.Unlock()
}

func (c *wsConn) CloseWrite() error {
	c.endWrites(c.limits.stall)
	return c.sendClose(closeNormal)
}

func (c *wsConn) keepAlive() {
	c.stateMu.Lock()
	defer c.stateMu.Unlock()
	if c.active || c.closing {
		return
	}
	c.active = true
	c.timer = time.AfterFunc(c.limits.ping, c.ping)
}

func (c *wsConn) ping() {
	if c.writeMu.TryLock() {
		_ = c.send([]byte{finalBit | opPing, 0}, false)
		c.writeMu.Unlock()
		c.flushPong()
	}
	c.stateMu.Lock()
	if !c.closing {
		c.timer.Reset(c.limits.ping)
	}
	c.stateMu.Unlock()
}

func (c *wsConn) Close() error {
	c.shut(closeNormal)
	return nil
}

func (c *wsConn) shut(code int) {
	c.stateMu.Lock()
	defer c.stateMu.Unlock()
	if c.closing {
		return
	}
	c.closing = true
	if c.timer != nil {
		c.timer.Stop()
	}
	_ = c.conn.SetDeadline(time.Now().Add(c.limits.grace))
	c.workers.Add(1)
	go c.finish(code)
}

func (c *wsConn) finish(code int) {
	defer c.workers.Done()
	_ = c.sendClose(code)
	c.readMu.Lock()
	for c.readErr == nil {
		if c.remaining == 0 {
			c.nextFrame()
			continue
		}
		n, err := c.reader.Discard(int(min(c.remaining, pipeBufferBytes)))
		c.remaining -= int64(n)
		c.readErr = err
	}
	var fault *wsFault
	if errors.As(c.readErr, &fault) {
		_, _ = io.Copy(io.Discard, c.reader)
	}
	c.readMu.Unlock()
	_ = c.conn.Close()
}

func acceptKey(key string) string {
	sum := sha1.Sum([]byte(key + wsAcceptSuffix))
	return base64.StdEncoding.EncodeToString(sum[:])
}

func validSocketKey(values []string) bool {
	if len(values) != 1 {
		return false
	}
	raw, err := base64.StdEncoding.DecodeString(values[0])
	return err == nil && len(raw) == 16
}

func hasToken(header http.Header, name, token string) bool {
	for _, value := range header.Values(name) {
		for _, part := range strings.Split(value, ",") {
			if strings.EqualFold(strings.TrimSpace(part), token) {
				return true
			}
		}
	}
	return false
}
