package main

import (
	"bytes"
	"context"
	"crypto/rand"
	"crypto/subtle"
	"encoding/base64"
	"encoding/hex"
	"errors"
	"flag"
	"fmt"
	"io"
	"net"
	"os"
	"os/signal"
	"path/filepath"
	"runtime"
	"runtime/debug"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"syscall"
	"time"
	"unicode"
	"unicode/utf8"
)

const (
	version              = "1.1.0"
	defaultPort          = 21800
	maxHosts             = 5000
	maxConnections       = 20000
	maxLineBytes         = 512
	controlBufferBytes   = 2048
	firstLineTimeout     = 10 * time.Second
	hostSilence          = 60 * time.Second
	callTimeout          = 15 * time.Second
	writeTimeout         = 10 * time.Second
	halfCloseGrace       = 5 * time.Second
	shutdownGrace        = 3 * time.Second
	keepAlivePeriod      = 30 * time.Second
	maxStatIDs           = 200
	connPerIPPerMinute   = 30
	connPerWebPerMinute  = 120
	connPerIDPerMinute   = 20
	maxPendingPerHost    = 10
	pipeBufferBytes      = 64 * 1024
	sweepInterval        = 5 * time.Second
	maxTrackedRateKeys   = 100000
	maxNameRunes         = 64
	rateWindow           = time.Minute
	maxHostsPerAddress   = 200
	maxPendingPerAddress = 32
	pendingWarnInterval  = 10 * time.Second
)

var (
	errLineTooLong = errors.New("dòng lệnh quá dài")
	epoch          = time.Now()
	pingCommand    = []byte("PING")
)

func monotonic() int64 {
	return int64(time.Since(epoch))
}

type peerConn interface {
	net.Conn
	CloseWrite() error
}

type hostEntry struct {
	id       string
	secret   string
	name     string
	addr     string
	addrKey  string
	conn     peerConn
	writeMu  sync.Mutex
	lastSeen atomic.Int64
	pending  int
}

type pendingCall struct {
	token    string
	host     *hostEntry
	accepted chan peerConn
}

type rateLimiter struct {
	hits     []int64
	reported bool
}

func (l *rateLimiter) trim(now int64) bool {
	cut := 0
	for cut < len(l.hits) && now-l.hits[cut] >= int64(rateWindow) {
		cut++
	}
	if cut > 0 {
		l.hits = append(l.hits[:0], l.hits[cut:]...)
	}
	return len(l.hits) == 0
}

func (l *rateLimiter) allow(now int64, limit int) (bool, bool) {
	l.trim(now)
	if len(l.hits) >= limit {
		first := !l.reported
		l.reported = true
		return false, first
	}
	l.hits = append(l.hits, now)
	l.reported = false
	return true, false
}

type relay struct {
	mu              sync.Mutex
	hosts           map[string]*hostEntry
	calls           map[string]*pendingCall
	ipRate          map[string]*rateLimiter
	idRate          map[string]*rateLimiter
	pendingByAddr   map[string]int
	hostsByAddr     map[string]int
	lastPendingWarn int64
	live            map[peerConn]struct{}
	sockets         *webGate
	web             *webServer
	listeners       []net.Listener
	closing         atomic.Bool
	done            chan struct{}
	pairs           atomic.Int64
	workers         sync.WaitGroup
	logMu           sync.Mutex
	output          io.Writer
	buffers         sync.Pool
}

func newRelay() *relay {
	r := &relay{
		hosts:           make(map[string]*hostEntry),
		calls:           make(map[string]*pendingCall),
		ipRate:          make(map[string]*rateLimiter),
		idRate:          make(map[string]*rateLimiter),
		pendingByAddr:   make(map[string]int),
		hostsByAddr:     make(map[string]int),
		lastPendingWarn: -int64(pendingWarnInterval),
		live:            make(map[peerConn]struct{}),
		sockets:         newWebGate(maxWebSockets, socketShare),
		done:            make(chan struct{}),
		output:          os.Stdout,
	}
	r.buffers.New = func() any {
		buffer := make([]byte, pipeBufferBytes)
		return &buffer
	}
	return r
}

func (r *relay) logf(format string, args ...any) {
	line := time.Now().Format("2006-01-02 15:04:05") + "  " + fmt.Sprintf(format, args...) + "\n"
	r.logMu.Lock()
	defer r.logMu.Unlock()
	_, _ = io.WriteString(r.output, line)
}

func plainTCP() *net.ListenConfig {
	config := &net.ListenConfig{KeepAlive: keepAlivePeriod}
	config.SetMultipathTCP(false)
	return config
}

func (r *relay) listen(bind string, port int) error {
	portText := strconv.Itoa(port)
	var addresses []string
	if strings.TrimSpace(bind) == "" {
		addresses = append(addresses, net.JoinHostPort("", portText))
	} else {
		for _, part := range strings.Split(bind, ",") {
			host := strings.TrimSuffix(strings.TrimPrefix(strings.TrimSpace(part), "["), "]")
			if host == "" {
				continue
			}
			if net.ParseIP(host) == nil {
				return fmt.Errorf("địa chỉ lắng nghe không hợp lệ: %s", host)
			}
			addresses = append(addresses, net.JoinHostPort(host, portText))
		}
		if len(addresses) == 0 {
			return errors.New("chưa nhập địa chỉ lắng nghe")
		}
	}
	var opened []net.Listener
	for _, address := range addresses {
		listener, err := plainTCP().Listen(context.Background(), "tcp", address)
		if err != nil {
			for _, l := range opened {
				_ = l.Close()
			}
			return errors.New(describeListenError(err))
		}
		opened = append(opened, listener)
	}
	r.mu.Lock()
	r.listeners = opened
	r.mu.Unlock()
	for _, listener := range opened {
		r.workers.Add(1)
		go r.acceptLoop(listener)
	}
	go r.sweepLoop()
	return nil
}

func describeListenError(err error) string {
	var errno syscall.Errno
	if errors.As(err, &errno) {
		switch {
		case errno == syscall.EADDRINUSE || uintptr(errno) == 10048:
			return "cổng đang được ứng dụng khác sử dụng"
		case errno == syscall.EACCES || uintptr(errno) == 10013:
			return "không có quyền mở cổng này (cổng dưới 1024 cần quyền quản trị, hoặc cổng bị hệ thống giữ)"
		case errno == syscall.EADDRNOTAVAIL || uintptr(errno) == 10049:
			return "địa chỉ IP không thuộc máy này"
		}
	}
	return err.Error()
}

func (r *relay) acceptLoop(listener net.Listener) {
	defer r.workers.Done()
	var backoff time.Duration
	for {
		conn, err := listener.Accept()
		if err != nil {
			if r.closing.Load() || errors.Is(err, net.ErrClosed) {
				return
			}
			if backoff == 0 {
				backoff = 5 * time.Millisecond
				r.logf("Lỗi nhận kết nối: %v", err)
			} else if backoff < time.Second {
				backoff *= 2
			}
			select {
			case <-r.done:
				return
			case <-time.After(backoff):
			}
			continue
		}
		backoff = 0
		tcp, ok := conn.(*net.TCPConn)
		if !ok {
			_ = conn.Close()
			continue
		}
		if !r.track(tcp) {
			_ = tcp.Close()
			continue
		}
		r.workers.Add(1)
		go func() {
			defer r.workers.Done()
			r.handle(tcp)
		}()
	}
}

func (r *relay) track(conn peerConn) bool {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.closing.Load() || len(r.live) >= maxConnections {
		return false
	}
	r.live[conn] = struct{}{}
	return true
}

func (r *relay) adopt(socket *wsConn) bool {
	from := originOf(socket.RemoteAddr())
	if entered, _ := r.sockets.enter(from); !entered {
		return false
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.closing.Load() || len(r.live) >= maxConnections {
		r.sockets.leave(from)
		return false
	}
	r.live[socket] = struct{}{}
	r.workers.Add(1)
	return true
}

func (r *relay) release(conn peerConn) {
	if conn == nil {
		return
	}
	r.mu.Lock()
	_, known := r.live[conn]
	delete(r.live, conn)
	r.mu.Unlock()
	if _, web := conn.(*wsConn); web && known {
		r.sockets.leave(originOf(conn.RemoteAddr()))
	}
	_ = conn.Close()
}

func rateKey(conn peerConn) (string, int) {
	key := addressKey(conn.RemoteAddr())
	if _, web := conn.(*wsConn); web {
		return "web " + key, connPerWebPerMinute
	}
	return key, connPerIPPerMinute
}

func (r *relay) handle(conn peerConn) {
	handedOff := false
	remote := endpointOf(conn.RemoteAddr())
	key, _ := rateKey(conn)
	defer func() {
		if !handedOff {
			r.release(conn)
		}
	}()
	defer func() {
		if p := recover(); p != nil {
			r.logf("Lỗi nội bộ khi xử lý kết nối %s: %v", remote, p)
		}
	}()
	socket, _ := conn.(*wsConn)
	if !r.enterPending(key) {
		if socket != nil {
			socket.shut(closeTryLater)
		}
		return
	}
	if tcp, ok := conn.(*net.TCPConn); ok {
		_ = tcp.SetNoDelay(true)
	}
	_ = conn.SetReadDeadline(time.Now().Add(firstLineTimeout))
	line, err := readLine(conn)
	r.leavePending(key)
	if err != nil {
		if socket != nil {
			socket.shut(closePolicy)
		}
		return
	}
	_ = conn.SetReadDeadline(time.Time{})
	command, argument, args := parseCommand(line)
	switch command {
	case "REG":
		r.handleRegister(conn, args, remote)
	case "CONN":
		handedOff = r.handleConnect(conn, args, remote)
	case "ACCEPT":
		handedOff = r.handleAccept(conn, args)
	case "STAT":
		r.handleStatus(conn, argument)
	default:
		_ = writeLine(conn, "ERR BADREQ")
	}
}

func (r *relay) enterPending(key string) bool {
	r.mu.Lock()
	count := r.pendingByAddr[key]
	if count < maxPendingPerAddress {
		r.pendingByAddr[key] = count + 1
		r.mu.Unlock()
		return true
	}
	now := monotonic()
	warn := now-r.lastPendingWarn >= int64(pendingWarnInterval)
	if warn {
		r.lastPendingWarn = now
	}
	r.mu.Unlock()
	if warn {
		r.logf("Từ chối kết nối từ %s: quá %d kết nối chưa gửi lệnh (các lần từ chối tiếp theo trong 10 giây sẽ không ghi nhật ký)", key, maxPendingPerAddress)
	}
	return false
}

func (r *relay) leavePending(key string) {
	r.mu.Lock()
	adjustCount(r.pendingByAddr, key, -1)
	r.mu.Unlock()
}

func adjustCount(table map[string]int, key string, delta int) {
	count := table[key] + delta
	if count <= 0 {
		delete(table, key)
	} else {
		table[key] = count
	}
}

func readLine(conn net.Conn) (string, error) {
	var buffer [maxLineBytes]byte
	var one [1]byte
	count := 0
	for {
		n, err := conn.Read(one[:])
		if n == 1 {
			b := one[0]
			if b == '\n' {
				if count > 0 && buffer[count-1] == '\r' {
					count--
				}
				return string(buffer[:count]), nil
			}
			if count >= maxLineBytes {
				return "", errLineTooLong
			}
			buffer[count] = b
			count++
			continue
		}
		if err != nil {
			return "", err
		}
	}
}

func writeLine(conn peerConn, line string) error {
	_ = conn.SetWriteDeadline(time.Now().Add(writeTimeout))
	_, err := conn.Write([]byte(line + "\n"))
	_ = conn.SetWriteDeadline(time.Time{})
	if err != nil {
		_ = conn.Close()
	}
	return err
}

func parseCommand(line string) (string, string, []string) {
	trimmed := strings.TrimSpace(line)
	command := trimmed
	argument := ""
	if i := strings.IndexByte(trimmed, ' '); i >= 0 {
		command = trimmed[:i]
		argument = strings.TrimSpace(trimmed[i+1:])
	}
	var args []string
	for _, part := range strings.Split(argument, " ") {
		if part != "" {
			args = append(args, part)
		}
	}
	return strings.ToUpper(command), argument, args
}

func (r *relay) handleRegister(conn peerConn, args []string, remote string) {
	if len(args) < 2 || len(args) > 3 || !isID(args[0]) || !isHex(args[1], 16, 64) {
		_ = writeLine(conn, "ERR BADREQ")
		return
	}
	id := args[0]
	secret := strings.ToLower(args[1])
	name := ""
	if len(args) == 3 {
		raw, err := base64.StdEncoding.DecodeString(args[2])
		if err != nil {
			_ = writeLine(conn, "ERR BADREQ")
			return
		}
		name = printable(string(raw), maxNameRunes)
	}
	entry := &hostEntry{id: id, secret: secret, name: name, addr: remote, addrKey: addressKey(conn.RemoteAddr()), conn: conn}
	entry.lastSeen.Store(monotonic())
	entry.writeMu.Lock()
	refusal, reason := "", ""
	r.mu.Lock()
	old := r.hosts[id]
	fromAddress := r.hostsByAddr[entry.addrKey]
	switch {
	case old != nil && subtle.ConstantTimeCompare([]byte(old.secret), []byte(secret)) != 1:
		refusal, reason = "ERR TAKEN", "ID đang được dùng bởi máy khác"
	case old == nil && len(r.hosts) >= maxHosts:
		refusal, reason = "ERR FULL", fmt.Sprintf("đã đạt giới hạn %d máy", maxHosts)
	case (old == nil || old.addrKey != entry.addrKey) && fromAddress >= maxHostsPerAddress:
		refusal, reason = "ERR FULL", fmt.Sprintf("địa chỉ %s đã đăng ký %d máy", entry.addrKey, maxHostsPerAddress)
	default:
		if old != nil {
			adjustCount(r.hostsByAddr, old.addrKey, -1)
		}
		adjustCount(r.hostsByAddr, entry.addrKey, 1)
		r.hosts[id] = entry
	}
	r.mu.Unlock()
	if refusal != "" {
		entry.writeMu.Unlock()
		_ = writeLine(conn, refusal)
		r.logf("Từ chối đăng ký ID %s từ %s: %s", id, remote, reason)
		return
	}
	if old != nil {
		_ = old.conn.Close()
		r.logf("Máy %s đăng ký lại từ %s, thay thế kết nối cũ", id, remote)
	}
	err := writeLine(conn, "OK")
	entry.writeMu.Unlock()
	if err != nil {
		r.removeHost(entry)
		return
	}
	if name != "" {
		r.logf("Máy %s (%s) trực tuyến từ %s", id, name, remote)
	} else {
		r.logf("Máy %s trực tuyến từ %s", id, remote)
	}
	r.controlLoop(entry)
	if r.removeHost(entry) && !r.closing.Load() {
		r.logf("Máy %s ngoại tuyến", id)
	}
}

func (r *relay) controlLoop(entry *hostEntry) {
	buffer := make([]byte, controlBufferBytes)
	length := 0
	for !r.closing.Load() {
		n, err := entry.conn.Read(buffer[length:])
		if n > 0 {
			entry.lastSeen.Store(monotonic())
			length += n
			start := 0
			for i := 0; i < length; i++ {
				if buffer[i] != '\n' {
					continue
				}
				end := i
				if end > start && buffer[end-1] == '\r' {
					end--
				}
				line := bytes.TrimSpace(buffer[start:end])
				start = i + 1
				if bytes.EqualFold(line, pingCommand) && !r.sendToHost(entry, "PONG") {
					return
				}
			}
			if start > 0 {
				copy(buffer, buffer[start:length])
				length -= start
			}
			if length > maxLineBytes {
				return
			}
		}
		if err != nil {
			return
		}
	}
}

func (r *relay) sendToHost(entry *hostEntry, line string) bool {
	entry.writeMu.Lock()
	defer entry.writeMu.Unlock()
	return writeLine(entry.conn, line) == nil
}

func (r *relay) removeHost(entry *hostEntry) bool {
	removed := false
	r.mu.Lock()
	if current, ok := r.hosts[entry.id]; ok && current == entry {
		delete(r.hosts, entry.id)
		adjustCount(r.hostsByAddr, entry.addrKey, -1)
		removed = true
	}
	r.mu.Unlock()
	_ = entry.conn.Close()
	return removed
}

func (r *relay) handleConnect(conn peerConn, args []string, remote string) bool {
	if len(args) != 1 || !isID(args[0]) {
		_ = writeLine(conn, "ERR BADREQ")
		return false
	}
	id := args[0]
	ip, limit := rateKey(conn)
	refusal, reason := "", ""
	report := true
	var host *hostEntry
	var call *pendingCall
	now := monotonic()
	r.mu.Lock()
	ipAllowed, ipFirst := allow(r.ipRate, ip, limit, now)
	if !ipAllowed {
		refusal, reason, report = "ERR BUSY", fmt.Sprintf("quá %d yêu cầu/phút từ %s", limit, ip), ipFirst
	} else if idAllowed, idFirst := allow(r.idRate, id, connPerIDPerMinute, now); !idAllowed {
		refusal, reason, report = "ERR BUSY", fmt.Sprintf("quá %d yêu cầu/phút tới máy %s", connPerIDPerMinute, id), idFirst
	} else {
		host = r.hosts[id]
		switch {
		case host == nil:
			refusal = "ERR OFFLINE"
		case host.pending >= maxPendingPerHost:
			refusal, reason = "ERR BUSY", fmt.Sprintf("máy %s có quá nhiều yêu cầu đang chờ", id)
		default:
			host.pending++
			call = &pendingCall{token: randomToken(), host: host, accepted: make(chan peerConn, 1)}
			r.calls[call.token] = call
		}
	}
	r.mu.Unlock()
	if refusal != "" {
		if reason == "" {
			r.logf("%s yêu cầu kết nối tới máy %s nhưng máy này không trực tuyến", remote, id)
		} else if report {
			r.logf("Từ chối %s → %s: %s (các yêu cầu bị từ chối tiếp theo sẽ không ghi nhật ký)", remote, id, reason)
		}
		_ = writeLine(conn, refusal)
		return false
	}
	if !r.sendToHost(host, "CALL "+call.token+" "+remote) && r.takeCall(call) {
		_ = writeLine(conn, "ERR OFFLINE")
		return false
	}
	r.logf("%s yêu cầu kết nối tới máy %s", remote, id)
	timer := time.NewTimer(callTimeout)
	defer timer.Stop()
	var accepted peerConn
	select {
	case accepted = <-call.accepted:
	case <-timer.C:
		if r.takeCall(call) {
			r.logf("Máy %s không trả lời yêu cầu từ %s", id, remote)
			_ = writeLine(conn, "ERR TIMEOUT")
			return false
		}
		accepted = <-call.accepted
	case <-r.done:
		if !r.takeCall(call) {
			r.release(<-call.accepted)
		}
		return false
	}
	r.pair(conn, accepted, remote, id)
	return true
}

func (r *relay) takeCall(call *pendingCall) bool {
	r.mu.Lock()
	defer r.mu.Unlock()
	if current, ok := r.calls[call.token]; !ok || current != call {
		return false
	}
	delete(r.calls, call.token)
	call.host.pending--
	return true
}

func (r *relay) handleAccept(conn peerConn, args []string) bool {
	if len(args) != 1 {
		_ = writeLine(conn, "ERR BADREQ")
		return false
	}
	token := strings.ToLower(args[0])
	r.mu.Lock()
	call := r.calls[token]
	if call != nil {
		delete(r.calls, token)
		call.host.pending--
	}
	r.mu.Unlock()
	if call == nil {
		_ = writeLine(conn, "ERR NOTFOUND")
		return false
	}
	call.accepted <- conn
	return true
}

func (r *relay) handleStatus(conn peerConn, argument string) {
	var ids []string
	if argument != "" {
		ids = strings.Split(argument, ",")
	}
	if len(ids) > maxStatIDs {
		_ = writeLine(conn, "ERR BADREQ")
		return
	}
	if len(ids) == 0 {
		_ = writeLine(conn, "STAT")
		return
	}
	values := make([]string, len(ids))
	r.mu.Lock()
	for i, raw := range ids {
		id := strings.TrimSpace(raw)
		values[i] = "0"
		if isID(id) {
			if _, ok := r.hosts[id]; ok {
				values[i] = "1"
			}
		}
	}
	r.mu.Unlock()
	_ = writeLine(conn, "STAT "+strings.Join(values, ","))
}

func (r *relay) pair(viewer, host peerConn, viewerAddr, id string) {
	defer r.release(viewer)
	defer r.release(host)
	if writeLine(host, "OK") != nil || writeLine(viewer, "OK") != nil {
		return
	}
	for _, conn := range []peerConn{viewer, host} {
		if socket, ok := conn.(*wsConn); ok {
			socket.keepAlive()
		}
	}
	active := r.pairs.Add(1)
	defer r.pairs.Add(-1)
	r.logf("Đã ghép nối %s với máy %s (đang có %d phiên)", viewerAddr, id, active)
	started := time.Now()
	var sent, received atomic.Int64
	results := make(chan bool, 2)
	go func() { results <- r.pump(host, viewer, &sent) }()
	go func() { results <- r.pump(viewer, host, &received) }()
	if !<-results {
		_ = viewer.Close()
		_ = host.Close()
		<-results
	} else {
		grace := time.NewTimer(halfCloseGrace)
		select {
		case <-results:
		case <-grace.C:
			_ = viewer.Close()
			_ = host.Close()
			<-results
		}
		grace.Stop()
	}
	if !r.closing.Load() {
		r.logf("Kết thúc phiên %s ↔ máy %s sau %s (gửi %s, nhận %s)", viewerAddr, id, formatDuration(time.Since(started)), formatBytes(sent.Load()), formatBytes(received.Load()))
	}
}

func (r *relay) pump(dst, src peerConn, counter *atomic.Int64) bool {
	var failure error
	target, toSocket := dst.(*wsConn)
	_, fromSocket := src.(*wsConn)
	if runtime.GOOS == "linux" && !toSocket && !fromSocket {
		n, err := io.Copy(dst, src)
		counter.Add(n)
		failure = err
	} else {
		var buffer []byte
		if fromSocket {
			buffer = make([]byte, wsUploadBytes)
		} else {
			pointer := r.buffers.Get().(*[]byte)
			defer r.buffers.Put(pointer)
			buffer = *pointer
		}
		room := buffer
		if toSocket {
			room = buffer[wsHeaderRoom:]
		}
		for {
			n, readErr := src.Read(room)
			if n > 0 {
				var writeErr error
				if toSocket {
					writeErr = target.writeFramed(buffer, n)
				} else {
					_, writeErr = dst.Write(room[:n])
				}
				if writeErr != nil {
					failure = writeErr
					break
				}
				counter.Add(int64(n))
			}
			if readErr != nil {
				if !errors.Is(readErr, io.EOF) {
					failure = readErr
				}
				break
			}
		}
	}
	if failure != nil {
		return false
	}
	_ = dst.CloseWrite()
	return true
}

func allow(table map[string]*rateLimiter, key string, limit int, now int64) (bool, bool) {
	limiter, ok := table[key]
	if !ok {
		if len(table) >= maxTrackedRateKeys {
			for k := range table {
				delete(table, k)
			}
		}
		limiter = &rateLimiter{}
		table[key] = limiter
	}
	return limiter.allow(now, limit)
}

func trimRates(table map[string]*rateLimiter, now int64) {
	for key, limiter := range table {
		if limiter.trim(now) {
			delete(table, key)
		}
	}
}

func (r *relay) sweepLoop() {
	ticker := time.NewTicker(sweepInterval)
	defer ticker.Stop()
	for {
		select {
		case <-r.done:
			return
		case <-ticker.C:
			r.sweep()
		}
	}
}

func (r *relay) sweep() {
	now := monotonic()
	var stale []*hostEntry
	r.mu.Lock()
	for _, entry := range r.hosts {
		if now-entry.lastSeen.Load() > int64(hostSilence) {
			stale = append(stale, entry)
		}
	}
	trimRates(r.ipRate, now)
	trimRates(r.idRate, now)
	r.mu.Unlock()
	for _, entry := range stale {
		r.logf("Máy %s im lặng quá %d giây, đóng kết nối", entry.id, int(hostSilence/time.Second))
		_ = entry.conn.Close()
	}
}

func (r *relay) shutdown() {
	r.mu.Lock()
	if r.closing.Load() {
		r.mu.Unlock()
		return
	}
	r.closing.Store(true)
	close(r.done)
	listeners := r.listeners
	r.listeners = nil
	conns := make([]peerConn, 0, len(r.live))
	for conn := range r.live {
		conns = append(conns, conn)
	}
	r.live = make(map[peerConn]struct{})
	web := r.web
	r.hosts = make(map[string]*hostEntry)
	r.hostsByAddr = make(map[string]int)
	r.pendingByAddr = make(map[string]int)
	r.mu.Unlock()
	for _, listener := range listeners {
		_ = listener.Close()
	}
	if web != nil {
		web.stop()
	}
	for _, conn := range conns {
		if socket, ok := conn.(*wsConn); ok {
			socket.shut(closeGoingAway)
		}
	}
	for _, conn := range conns {
		_ = conn.Close()
	}
	finished := make(chan struct{})
	go func() {
		r.workers.Wait()
		close(finished)
	}()
	select {
	case <-finished:
	case <-time.After(shutdownGrace):
	}
}

func isID(text string) bool {
	if len(text) != 9 {
		return false
	}
	for i := 0; i < len(text); i++ {
		if text[i] < '0' || text[i] > '9' {
			return false
		}
	}
	return true
}

func isHex(text string, minLength, maxLength int) bool {
	if len(text) < minLength || len(text) > maxLength {
		return false
	}
	for i := 0; i < len(text); i++ {
		c := text[i]
		if !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')) {
			return false
		}
	}
	return true
}

func printable(text string, maxRunes int) string {
	var sb strings.Builder
	count := 0
	for _, r := range text {
		if count >= maxRunes {
			break
		}
		if r == utf8.RuneError || unicode.IsControl(r) {
			r = '?'
		}
		sb.WriteRune(r)
		count++
	}
	return sb.String()
}

func randomToken() string {
	var raw [16]byte
	if _, err := rand.Read(raw[:]); err != nil {
		panic(err)
	}
	return hex.EncodeToString(raw[:])
}

func addressParts(addr net.Addr) (string, int) {
	if tcp, ok := addr.(*net.TCPAddr); ok {
		ip := tcp.IP
		if v4 := ip.To4(); v4 != nil {
			return v4.String(), tcp.Port
		}
		text := ip.String()
		if tcp.Zone != "" {
			text += "%" + tcp.Zone
		}
		return text, tcp.Port
	}
	host, port, err := net.SplitHostPort(addr.String())
	if err != nil {
		return addr.String(), 0
	}
	number, _ := strconv.Atoi(port)
	return host, number
}

func endpointOf(addr net.Addr) string {
	host, port := addressParts(addr)
	return net.JoinHostPort(host, strconv.Itoa(port))
}

func addressKey(addr net.Addr) string {
	if tcp, ok := addr.(*net.TCPAddr); ok {
		if v4 := tcp.IP.To4(); v4 != nil {
			return v4.String()
		}
		if ip := tcp.IP.To16(); ip != nil {
			return fmt.Sprintf("%x:%x:%x:%x::/64",
				uint16(ip[0])<<8|uint16(ip[1]), uint16(ip[2])<<8|uint16(ip[3]),
				uint16(ip[4])<<8|uint16(ip[5]), uint16(ip[6])<<8|uint16(ip[7]))
		}
	}
	host, _ := addressParts(addr)
	return host
}

func formatBytes(n int64) string {
	if n < 1024 {
		return strconv.FormatInt(n, 10) + " B"
	}
	value := float64(n) / 1024
	if value < 1024 {
		return formatDecimal(value, 1) + " KB"
	}
	value /= 1024
	if value < 1024 {
		return formatDecimal(value, 1) + " MB"
	}
	value /= 1024
	return formatDecimal(value, 2) + " GB"
}

func formatDecimal(value float64, digits int) string {
	text := strconv.FormatFloat(value, 'f', digits, 64)
	if strings.Contains(text, ".") {
		text = strings.TrimSuffix(strings.TrimRight(text, "0"), ".")
	}
	return strings.Replace(text, ".", ",", 1)
}

func formatDuration(d time.Duration) string {
	total := int64(d / time.Second)
	hours := total / 3600
	minutes := (total / 60) % 60
	seconds := total % 60
	if hours > 0 {
		return fmt.Sprintf("%02d:%02d:%02d", hours, minutes, seconds)
	}
	return fmt.Sprintf("%02d:%02d", minutes, seconds)
}

func main() {
	name := filepath.Base(os.Args[0])
	flag.Usage = func() {
		out := flag.CommandLine.Output()
		fmt.Fprintf(out, "RemoteDesk Relay %s — máy chủ trung gian giúp các máy RemoteDesk kết nối qua Internet\n\n", version)
		fmt.Fprintf(out, "Cách dùng:\n  %s [-port cổng] [-bind địa_chỉ_IP] [-web-domain tên_miền] [-web-listen địa_chỉ:cổng]\n\n", name)
		flag.PrintDefaults()
		fmt.Fprintf(out, "\nVí dụ:\n  %s -port 21800\n  %s -bind 127.0.0.1 -port 21890\n  %s -port 21800 -web-domain relay.example.com\n  %s -port 21800 -web-listen 127.0.0.1:8080 -trust-proxy\n", name, name, name, name)
	}
	port := flag.Int("port", defaultPort, "cổng TCP để lắng nghe")
	bind := flag.String("bind", "", "địa chỉ IP để lắng nghe, nhiều địa chỉ cách nhau bằng dấu phẩy (mặc định: mọi địa chỉ IPv4 và IPv6)")
	options := webOptions{securePort: 443, plainPort: 80, limits: defaultSocketLimits}
	flag.StringVar(&options.domain, "web-domain", "", "tên miền của giao diện web: phục vụ HTTPS ở cổng 443, tự xin chứng chỉ Let's Encrypt, chuyển cổng 80 sang https")
	flag.StringVar(&options.email, "web-email", "", "email gửi cho Let's Encrypt khi xin chứng chỉ (không bắt buộc)")
	flag.StringVar(&options.cache, "web-cache", defaultCertificateDir(), "thư mục lưu chứng chỉ HTTPS")
	flag.StringVar(&options.listen, "web-listen", "", "địa chỉ:cổng phục vụ giao diện web bằng HTTP thường, để thử hoặc để chạy sau nginx/Caddy (ví dụ 127.0.0.1:8080)")
	flag.StringVar(&options.dir, "web-dir", defaultWebDir(), "thư mục chứa giao diện web")
	flag.BoolVar(&options.trustProxy, "trust-proxy", false, "lấy IP người dùng từ X-Forwarded-For khi web server đứng trước ở cùng máy hoặc mạng nội bộ")
	lookup := flag.String("lookup", "", "in các địa chỉ IP mà tên miền này đang trỏ về rồi thoát")
	flag.Parse()
	if *lookup != "" {
		os.Exit(printAddresses(*lookup))
	}
	if flag.NArg() > 1 {
		flag.Usage()
		os.Exit(2)
	}
	if flag.NArg() == 1 {
		value, err := strconv.Atoi(flag.Arg(0))
		if err != nil {
			fmt.Fprintf(os.Stderr, "Cổng không hợp lệ: %s\n", flag.Arg(0))
			os.Exit(2)
		}
		*port = value
	}
	if *port < 1 || *port > 65535 {
		fmt.Fprintf(os.Stderr, "Cổng không hợp lệ: %d (phải từ 1 đến 65535)\n", *port)
		os.Exit(2)
	}
	options.bind = *bind
	if options.enabled() {
		if err := options.check(*port); err != nil {
			fmt.Fprintln(os.Stderr, err)
			os.Exit(2)
		}
	}
	server := newRelay()
	if err := server.listen(*bind, *port); err != nil {
		server.logf("Lỗi: không mở được cổng %d: %v", *port, err)
		os.Exit(1)
	}
	server.logf("RemoteDesk Relay đang chạy trên cổng %d", *port)
	if strings.TrimSpace(*bind) != "" {
		server.logf("Chỉ lắng nghe trên địa chỉ %s", strings.TrimSpace(*bind))
	}
	if options.enabled() {
		if os.Getenv("GOMEMLIMIT") == "" {
			debug.SetMemoryLimit(webMemoryBytes)
		}
		server.startWeb(options)
	}
	server.logf("Nhấn Ctrl+C để dừng.")
	signals := make(chan os.Signal, 1)
	signal.Notify(signals, os.Interrupt, syscall.SIGTERM)
	<-signals
	signal.Stop(signals)
	server.logf("Đang dừng máy chủ trung gian...")
	server.shutdown()
	server.logf("Máy chủ trung gian đã dừng")
}
