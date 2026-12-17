package main

import (
	"bufio"
	"bytes"
	"crypto/rand"
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"
)

const (
	testSecret  = "00112233445566778899aabbccddeeff"
	sampleKey   = "dGhlIHNhbXBsZSBub25jZQ=="
	sampleReply = "s3pPLMBiTxaQ9kYGzzhZRbK+xOo="
	testWait    = 15 * time.Second
)

type logBook struct {
	mu   sync.Mutex
	text bytes.Buffer
}

func (l *logBook) Write(p []byte) (int, error) {
	l.mu.Lock()
	defer l.mu.Unlock()
	return l.text.Write(p)
}

func (l *logBook) String() string {
	l.mu.Lock()
	defer l.mu.Unlock()
	return l.text.String()
}

func (l *logBook) waitFor(t *testing.T, part string) {
	t.Helper()
	waitUntil(t, "nhật ký có "+part, func() bool { return strings.Contains(l.String(), part) })
}

func waitUntil(t *testing.T, what string, ready func() bool) {
	t.Helper()
	limit := time.Now().Add(testWait)
	for !ready() {
		if time.Now().After(limit) {
			t.Fatalf("quá thời gian chờ: %s", what)
		}
		time.Sleep(5 * time.Millisecond)
	}
}

func startRelay(t *testing.T) (*relay, string, *logBook) {
	t.Helper()
	r := newRelay()
	book := &logBook{}
	r.output = book
	if err := r.listen("127.0.0.1", 0); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(r.shutdown)
	return r, r.listeners[0].Addr().String(), book
}

func startWebRelay(t *testing.T, change func(*webOptions)) (*relay, string, string, *logBook) {
	t.Helper()
	r, tcp, book := startRelay(t)
	options := webOptions{listen: "127.0.0.1:0", dir: t.TempDir(), limits: defaultSocketLimits}
	if change != nil {
		change(&options)
	}
	if err := options.check(defaultPort); err != nil {
		t.Fatal(err)
	}
	web := r.startWeb(options)
	return r, tcp, web.listeners[0].Addr().String(), book
}

func writeFile(t *testing.T, dir, name, content string) {
	t.Helper()
	target := filepath.Join(dir, filepath.FromSlash(name))
	if err := os.MkdirAll(filepath.Dir(target), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(target, []byte(content), 0o644); err != nil {
		t.Fatal(err)
	}
}

func dialTCP(t *testing.T, address string) net.Conn {
	t.Helper()
	conn, err := net.DialTimeout("tcp", address, testWait)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = conn.Close() })
	_ = conn.SetDeadline(time.Now().Add(2 * time.Minute))
	return conn
}

func dialFrom(t *testing.T, source, address string) net.Conn {
	t.Helper()
	dialer := net.Dialer{LocalAddr: &net.TCPAddr{IP: net.ParseIP(source)}, Timeout: testWait}
	conn, err := dialer.Dial("tcp", address)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = conn.Close() })
	_ = conn.SetDeadline(time.Now().Add(2 * time.Minute))
	return conn
}

func heldBy(gate *webGate, address string) (int, int) {
	gate.mu.Lock()
	defer gate.mu.Unlock()
	return gate.total, gate.held[address]
}

func lineOf(t *testing.T, conn net.Conn) string {
	t.Helper()
	line, err := readLine(conn)
	if err != nil {
		t.Fatalf("đọc dòng: %v", err)
	}
	return line
}

func ask(t *testing.T, address, line string) string {
	t.Helper()
	conn := dialTCP(t, address)
	defer conn.Close()
	mustWrite(t, conn, line+"\n")
	return lineOf(t, conn)
}

func mustWrite(t *testing.T, conn net.Conn, text string) {
	t.Helper()
	if _, err := io.WriteString(conn, text); err != nil {
		t.Fatal(err)
	}
}

type testHost struct {
	t       *testing.T
	address string
	control net.Conn
}

func registerHost(t *testing.T, address, id string) *testHost {
	t.Helper()
	control := dialTCP(t, address)
	mustWrite(t, control, "REG "+id+" "+testSecret+"\n")
	if reply := lineOf(t, control); reply != "OK" {
		t.Fatalf("REG trả về %q", reply)
	}
	return &testHost{t: t, address: address, control: control}
}

func (h *testHost) nextCall() (string, string) {
	h.t.Helper()
	parts := strings.Split(lineOf(h.t, h.control), " ")
	if len(parts) != 3 || parts[0] != "CALL" || !isHex(parts[1], 32, 32) {
		h.t.Fatalf("dòng CALL lạ: %q", parts)
	}
	return parts[1], parts[2]
}

func (h *testHost) accept(token string) net.Conn {
	h.t.Helper()
	conn := dialTCP(h.t, h.address)
	mustWrite(h.t, conn, "ACCEPT "+token+"\n")
	if reply := lineOf(h.t, conn); reply != "OK" {
		h.t.Fatalf("ACCEPT trả về %q", reply)
	}
	return conn
}

type testSocket struct {
	t      *testing.T
	conn   net.Conn
	reader *bufio.Reader
	rest   []byte
	status string
	header http.Header
}

func socketRequest(host string, header http.Header) string {
	var text strings.Builder
	fmt.Fprintf(&text, "GET /ws HTTP/1.1\r\nHost: %s\r\n", host)
	base := http.Header{
		"Upgrade":               {"websocket"},
		"Connection":            {"Upgrade"},
		"Sec-Websocket-Key":     {sampleKey},
		"Sec-Websocket-Version": {"13"},
		"Origin":                {"http://" + host},
	}
	for name, values := range header {
		base[http.CanonicalHeaderKey(name)] = values
	}
	for name, values := range base {
		for _, value := range values {
			fmt.Fprintf(&text, "%s: %s\r\n", name, value)
		}
	}
	text.WriteString("\r\n")
	return text.String()
}

func openSocket(t *testing.T, conn net.Conn, host string, header http.Header) *testSocket {
	t.Helper()
	mustWrite(t, conn, socketRequest(host, header))
	reader := bufio.NewReader(conn)
	response, err := http.ReadResponse(reader, nil)
	if err != nil {
		t.Fatalf("bắt tay WebSocket: %v", err)
	}
	return &testSocket{t: t, conn: conn, reader: reader, status: response.Status, header: response.Header}
}

func dialSocket(t *testing.T, address string, header http.Header) *testSocket {
	t.Helper()
	socket := openSocket(t, dialTCP(t, address), address, header)
	if !strings.HasPrefix(socket.status, "101") {
		t.Fatalf("bắt tay WebSocket trả về %s", socket.status)
	}
	return socket
}

func frameOf(first byte, masked bool, payload []byte) []byte {
	frame := []byte{first}
	bit := byte(0)
	if masked {
		bit = maskBit
	}
	switch size := len(payload); {
	case size < 126:
		frame = append(frame, bit|byte(size))
	case size <= 0xFFFF:
		frame = append(frame, bit|126)
		frame = binary.BigEndian.AppendUint16(frame, uint16(size))
	default:
		frame = append(frame, bit|127)
		frame = binary.BigEndian.AppendUint64(frame, uint64(size))
	}
	if !masked {
		return append(frame, payload...)
	}
	var mask [4]byte
	_, _ = rand.Read(mask[:])
	frame = append(frame, mask[:]...)
	for i, b := range payload {
		frame = append(frame, b^mask[i&3])
	}
	return frame
}

func (s *testSocket) raw(data []byte) {
	s.t.Helper()
	if _, err := s.conn.Write(data); err != nil {
		s.t.Fatalf("ghi WebSocket: %v", err)
	}
}

func (s *testSocket) send(payload []byte) {
	s.t.Helper()
	s.raw(frameOf(finalBit|opBinary, true, payload))
}

func (s *testSocket) line(text string) {
	s.t.Helper()
	s.send([]byte(text + "\n"))
}

func (s *testSocket) frame() (byte, []byte, error) {
	var head [2]byte
	if _, err := io.ReadFull(s.reader, head[:]); err != nil {
		return 0, nil, err
	}
	if head[0]&finalBit == 0 || head[0]&reservedBits != 0 {
		return 0, nil, fmt.Errorf("byte đầu khung lạ: %#x", head[0])
	}
	if head[1]&maskBit != 0 {
		return 0, nil, errors.New("máy chủ không được che dữ liệu")
	}
	size := int(head[1])
	switch size {
	case 126:
		var extended [2]byte
		if _, err := io.ReadFull(s.reader, extended[:]); err != nil {
			return 0, nil, err
		}
		if size = int(binary.BigEndian.Uint16(extended[:])); size < 126 {
			return 0, nil, errors.New("độ dài khung chưa tối giản")
		}
	case 127:
		return 0, nil, errors.New("khung lớn hơn 64 KB")
	}
	payload := make([]byte, size)
	if _, err := io.ReadFull(s.reader, payload); err != nil {
		return 0, nil, err
	}
	return head[0] & 0x0F, payload, nil
}

func (s *testSocket) Read(p []byte) (int, error) {
	for len(s.rest) == 0 {
		opcode, payload, err := s.frame()
		if err != nil {
			return 0, err
		}
		switch opcode {
		case opBinary:
			s.rest = payload
		case opPing:
			s.raw(frameOf(finalBit|opPong, true, payload))
		case opPong:
		case opClose:
			return 0, io.EOF
		default:
			return 0, fmt.Errorf("opcode lạ: %d", opcode)
		}
	}
	n := copy(p, s.rest)
	s.rest = s.rest[n:]
	return n, nil
}

func (s *testSocket) readLine() string {
	s.t.Helper()
	var text []byte
	var one [1]byte
	for {
		if _, err := io.ReadFull(s, one[:]); err != nil {
			s.t.Fatalf("đọc dòng qua WebSocket: %v (đã có %q)", err, text)
		}
		if one[0] == '\n' {
			return string(text)
		}
		text = append(text, one[0])
	}
}

func (s *testSocket) expectClose(code int) {
	s.t.Helper()
	for {
		opcode, payload, err := s.frame()
		if err != nil {
			s.t.Fatalf("chờ khung đóng %d: %v", code, err)
		}
		if opcode != opClose {
			continue
		}
		if len(payload) != 2 || int(binary.BigEndian.Uint16(payload)) != code {
			s.t.Fatalf("khung đóng %v, cần mã %d", payload, code)
		}
		return
	}
}

func (s *testSocket) expectEnd() {
	s.t.Helper()
	if _, _, err := s.frame(); !errors.Is(err, io.EOF) {
		s.t.Fatalf("kết nối phải kết thúc gọn gàng, nhận được %v", err)
	}
}

func closePayload(code int, reason string) []byte {
	return append(binary.BigEndian.AppendUint16(nil, uint16(code)), reason...)
}

func randomBytes(t *testing.T, size int) []byte {
	t.Helper()
	data := make([]byte, size)
	if _, err := rand.Read(data); err != nil {
		t.Fatal(err)
	}
	return data
}

func pairSocket(t *testing.T, tcp, web, id string) (*testSocket, net.Conn) {
	t.Helper()
	host := registerHost(t, tcp, id)
	viewer := dialSocket(t, web, nil)
	viewer.line("CONN " + id)
	token, _ := host.nextCall()
	stream := host.accept(token)
	if reply := viewer.readLine(); reply != "OK" {
		t.Fatalf("CONN trả về %q", reply)
	}
	return viewer, stream
}
