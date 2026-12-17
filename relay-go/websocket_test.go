package main

import (
	"bytes"
	"crypto/sha256"
	"encoding/binary"
	"errors"
	"io"
	mathrand "math/rand"
	"net"
	"net/http"
	"runtime"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"
	"unicode/utf8"
)

func TestHandshake(t *testing.T) {
	t.Parallel()
	_, _, web, _ := startWebRelay(t, nil)
	same := "http://" + web
	cases := []struct {
		name   string
		header http.Header
		status string
	}{
		{"chuẩn", nil, "101"},
		{"nhiều giá trị Connection", http.Header{"Connection": {"keep-alive, Upgrade"}}, "101"},
		{"không phân biệt hoa thường", http.Header{"Connection": {"UPGRADE"}, "Upgrade": {"WebSocket"}}, "101"},
		{"có đề nghị nén", http.Header{"Sec-Websocket-Extensions": {"permessage-deflate; client_max_window_bits"}}, "101"},
		{"thiếu Upgrade", http.Header{"Upgrade": nil}, "426"},
		{"thiếu Connection", http.Header{"Connection": nil}, "426"},
		{"Upgrade khác", http.Header{"Upgrade": {"h2c"}}, "426"},
		{"phiên bản cũ", http.Header{"Sec-Websocket-Version": {"8"}}, "426"},
		{"thiếu khóa", http.Header{"Sec-Websocket-Key": nil}, "400"},
		{"khóa ngắn", http.Header{"Sec-Websocket-Key": {"AAAA"}}, "400"},
		{"khóa sai base64", http.Header{"Sec-Websocket-Key": {"không phải base64"}}, "400"},
		{"hai khóa", http.Header{"Sec-Websocket-Key": {sampleKey, sampleKey}}, "400"},
		{"không có Origin", http.Header{"Origin": nil}, "101"},
		{"Origin viết hoa", http.Header{"Origin": {strings.ToUpper(same)}}, "101"},
		{"Origin https cùng máy chủ", http.Header{"Origin": {"https://" + web}}, "101"},
		{"Origin khác", http.Header{"Origin": {"https://evil.example"}}, "403"},
		{"Origin khác cổng", http.Header{"Origin": {"http://127.0.0.1:1"}}, "403"},
		{"Origin null", http.Header{"Origin": {"null"}}, "403"},
		{"Origin rỗng", http.Header{"Origin": {""}}, "403"},
		{"Origin kèm đường dẫn", http.Header{"Origin": {same + "/x"}}, "403"},
		{"Origin kèm tài khoản", http.Header{"Origin": {"http://a@" + web}}, "403"},
		{"hai Origin", http.Header{"Origin": {same, same}}, "403"},
		{"giao thức lạ", http.Header{"Origin": {"file://" + web}}, "403"},
	}
	for _, item := range cases {
		t.Run(item.name, func(t *testing.T) {
			socket := openSocket(t, dialTCP(t, web), web, item.header)
			if !strings.HasPrefix(socket.status, item.status) {
				t.Fatalf("trả về %s, cần %s", socket.status, item.status)
			}
			switch item.status {
			case "101":
				if got := socket.header.Get("Sec-WebSocket-Accept"); got != sampleReply {
					t.Fatalf("Sec-WebSocket-Accept = %q", got)
				}
				if socket.header.Get("Sec-WebSocket-Extensions") != "" || socket.header.Get("Sec-WebSocket-Protocol") != "" {
					t.Fatalf("không được nhận phần mở rộng: %v", socket.header)
				}
			case "426":
				if socket.header.Get("Sec-WebSocket-Version") != "13" || !hasToken(socket.header, "Upgrade", "websocket") {
					t.Fatalf("thiếu gợi ý nâng cấp: %v", socket.header)
				}
			}
		})
	}
}

func TestHandshakeMethods(t *testing.T) {
	t.Parallel()
	_, _, web, _ := startWebRelay(t, nil)
	for method, want := range map[string]int{"GET": 426, "HEAD": 405, "POST": 405, "PUT": 405} {
		request, _ := http.NewRequest(method, "http://"+web+"/ws", nil)
		response, err := http.DefaultTransport.RoundTrip(request)
		if err != nil {
			t.Fatal(err)
		}
		_ = response.Body.Close()
		if response.StatusCode != want {
			t.Fatalf("%s trả về %d, cần %d", method, response.StatusCode, want)
		}
	}
	old := dialTCP(t, web)
	mustWrite(t, old, strings.Replace(socketRequest(web, nil), "HTTP/1.1", "HTTP/1.0", 1))
	reply := make([]byte, 12)
	if _, err := io.ReadFull(old, reply); err != nil || !strings.HasSuffix(string(reply), "426") {
		t.Fatalf("HTTP/1.0 trả về %q %v", reply, err)
	}
}

func TestDataBehindHandshake(t *testing.T) {
	t.Parallel()
	_, _, web, _ := startWebRelay(t, nil)
	conn := dialTCP(t, web)
	request := []byte(socketRequest(web, nil))
	mustWrite(t, conn, string(append(request, frameOf(finalBit|opBinary, true, []byte("STAT 123456789\n"))...)))
	reply, err := io.ReadAll(conn)
	if err != nil || !bytes.Contains(reply, []byte("\x82\x07STAT 0\n\x88\x02\x03\xe8")) {
		t.Fatalf("dữ liệu gửi sớm bị mất: %q %v", reply, err)
	}
}

func TestFrameFaults(t *testing.T) {
	t.Parallel()
	_, _, web, _ := startWebRelay(t, nil)
	binaryFrame := byte(finalBit | opBinary)
	long := bytes.Repeat([]byte{1}, 126)
	header := func(first byte, rest ...byte) []byte { return append([]byte{first}, rest...) }
	join := func(parts ...[]byte) []byte { return bytes.Join(parts, nil) }
	cases := []struct {
		name string
		data []byte
		code int
	}{
		{"không che dữ liệu", frameOf(binaryFrame, false, []byte("STAT\n")), closeProtocol},
		{"bit RSV1", frameOf(binaryFrame|0x40, true, []byte("x")), closeProtocol},
		{"bit RSV2", frameOf(binaryFrame|0x20, true, []byte("x")), closeProtocol},
		{"bit RSV3", frameOf(binaryFrame|0x10, true, []byte("x")), closeProtocol},
		{"opcode 3", frameOf(finalBit|3, true, []byte("x")), closeProtocol},
		{"opcode 7", frameOf(finalBit|7, true, []byte("x")), closeProtocol},
		{"opcode 11", frameOf(finalBit|11, true, []byte("x")), closeProtocol},
		{"opcode 15", frameOf(finalBit|15, true, nil), closeProtocol},
		{"khung chữ", frameOf(finalBit|opText, true, []byte("STAT\n")), closeUnsupported},
		{"khung chữ chia mảnh", frameOf(opText, true, []byte("STAT")), closeUnsupported},
		{"tiếp nối khi chưa bắt đầu", frameOf(finalBit|opContinuation, true, []byte("x")), closeProtocol},
		{"gói mới khi gói cũ chưa xong", join(frameOf(opBinary, true, []byte("ST")), frameOf(binaryFrame, true, []byte("AT\n"))), closeProtocol},
		{"khung chữ chen giữa", join(frameOf(opBinary, true, []byte("ST")), frameOf(finalBit|opText, true, []byte("AT\n"))), closeProtocol},
		{"ping chia mảnh", frameOf(opPing, true, []byte("x")), closeProtocol},
		{"ping quá 125 byte", frameOf(finalBit|opPing, true, long), closeProtocol},
		{"đóng quá 125 byte", frameOf(finalBit|opClose, true, long), closeProtocol},
		{"độ dài 16 bit chưa tối giản", header(binaryFrame, maskBit|126, 0, 125, 0, 0, 0, 0), closeProtocol},
		{"độ dài 64 bit chưa tối giản", header(binaryFrame, maskBit|127, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0, 0, 0, 0), closeProtocol},
		{"độ dài âm", header(binaryFrame, maskBit|127, 0x80, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), closeProtocol},
		{"gói khổng lồ", header(binaryFrame, maskBit|127, 0x7F, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0), closeTooBig},
		{"gói vừa quá giới hạn", header(binaryFrame, maskBit|127, 0, 0, 0, 0, 0x04, 0x01, 0, 1, 0, 0, 0, 0), closeTooBig},
		{"khung đóng 1 byte", frameOf(finalBit|opClose, true, []byte{3}), closeProtocol},
		{"mã đóng 999", frameOf(finalBit|opClose, true, closePayload(999, "")), closeProtocol},
		{"mã đóng 1004", frameOf(finalBit|opClose, true, closePayload(1004, "")), closeProtocol},
		{"mã đóng 1005", frameOf(finalBit|opClose, true, closePayload(1005, "")), closeProtocol},
		{"mã đóng 1006", frameOf(finalBit|opClose, true, closePayload(1006, "")), closeProtocol},
		{"mã đóng 1015", frameOf(finalBit|opClose, true, closePayload(1015, "")), closeProtocol},
		{"mã đóng 2999", frameOf(finalBit|opClose, true, closePayload(2999, "")), closeProtocol},
		{"mã đóng 5000", frameOf(finalBit|opClose, true, closePayload(5000, "")), closeProtocol},
		{"lý do đóng sai UTF-8", frameOf(finalBit|opClose, true, closePayload(1000, "\xff\xfe")), closeInvalidData},
		{"đóng bình thường", frameOf(finalBit|opClose, true, closePayload(1000, "xong")), closeNormal},
		{"đóng không kèm mã", frameOf(finalBit|opClose, true, nil), closeNormal},
		{"đóng mã ứng dụng", frameOf(finalBit|opClose, true, closePayload(4321, "tạm biệt")), 4321},
		{"dòng lệnh quá dài", frameOf(binaryFrame, true, bytes.Repeat([]byte("A"), 600)), closePolicy},
	}
	for _, item := range cases {
		t.Run(item.name, func(t *testing.T) {
			socket := dialSocket(t, web, nil)
			socket.raw(item.data)
			socket.expectClose(item.code)
			if item.code == closeNormal || item.code == 4321 {
				socket.expectEnd()
			}
		})
	}
}

func TestLineInPieces(t *testing.T) {
	t.Parallel()
	_, tcp, web, _ := startWebRelay(t, nil)
	registerHost(t, tcp, "111222333")
	cases := map[string][][]byte{
		"một gói": {frameOf(finalBit|opBinary, true, []byte("STAT 111222333,999999999\n"))},
		"ba mảnh có ping chen giữa": {
			frameOf(opBinary, true, []byte("STAT 111")),
			frameOf(finalBit|opPing, true, []byte("giữa")),
			frameOf(opContinuation, true, nil),
			frameOf(opContinuation, true, []byte("222333,9999")),
			frameOf(finalBit|opPong, true, []byte("thừa")),
			frameOf(finalBit|opContinuation, true, []byte("99999\r\n")),
		},
		"nhiều gói và gói rỗng": {
			frameOf(finalBit|opBinary, true, nil),
			frameOf(finalBit|opBinary, true, []byte("stat ")),
			frameOf(finalBit|opBinary, true, nil),
			frameOf(finalBit|opBinary, true, []byte("111222333,999999999")),
			frameOf(finalBit|opBinary, true, []byte("\n")),
		},
	}
	for name, frames := range cases {
		t.Run(name, func(t *testing.T) {
			whole := dialSocket(t, web, nil)
			whole.raw(bytes.Join(frames, nil))
			if reply := whole.readLine(); reply != "STAT 1,0" {
				t.Fatalf("trả về %q", reply)
			}
			whole.expectClose(closeNormal)
			slow := dialSocket(t, web, nil)
			for _, b := range bytes.Join(frames, nil) {
				slow.raw([]byte{b})
			}
			if reply := slow.readLine(); reply != "STAT 1,0" {
				t.Fatalf("từng byte trả về %q", reply)
			}
		})
	}
}

func TestPingPong(t *testing.T) {
	t.Parallel()
	_, tcp, web, _ := startWebRelay(t, nil)
	viewer, host := pairSocket(t, tcp, web, "100200300")
	payload := randomBytes(t, 125)
	viewer.raw(frameOf(finalBit|opPing, true, payload))
	if opcode, got, err := viewer.frame(); err != nil || opcode != opPong || !bytes.Equal(got, payload) {
		t.Fatalf("pong sai: %d %d byte %v", opcode, len(got), err)
	}
	viewer.raw(frameOf(finalBit|opPing, true, nil))
	if opcode, got, err := viewer.frame(); err != nil || opcode != opPong || len(got) != 0 {
		t.Fatalf("pong rỗng sai: %d %v %v", opcode, got, err)
	}
	viewer.raw(frameOf(finalBit|opPong, true, []byte("không ai hỏi")))
	viewer.send([]byte("a"))
	one := make([]byte, 1)
	if _, err := io.ReadFull(host, one); err != nil || one[0] != 'a' {
		t.Fatalf("dữ liệu sau pong: %q %v", one, err)
	}
}

func TestRelayReplies(t *testing.T) {
	t.Parallel()
	_, _, web, _ := startWebRelay(t, nil)
	for line, want := range map[string]string{
		"CONN 987654321":   "ERR OFFLINE",
		"CONN 12":          "ERR BADREQ",
		"HELLO":            "ERR BADREQ",
		"REG 1 2":          "ERR BADREQ",
		"ACCEPT abc":       "ERR NOTFOUND",
		"STAT":             "STAT",
		"STAT 1,987654321": "STAT 0,0",
	} {
		socket := dialSocket(t, web, nil)
		socket.line(line)
		if reply := socket.readLine(); reply != want {
			t.Fatalf("%s trả về %q, cần %q", line, reply, want)
		}
		socket.expectClose(closeNormal)
		socket.raw(frameOf(finalBit|opClose, true, closePayload(1000, "")))
		socket.expectEnd()
	}
}

func TestPairAddress(t *testing.T) {
	t.Parallel()
	_, tcp, web, book := startWebRelay(t, nil)
	host := registerHost(t, tcp, "222333444")
	viewer := dialSocket(t, web, http.Header{"X-Forwarded-For": {"203.0.113.9"}})
	viewer.send([]byte("CONN 222333444\nđi kèm"))
	token, remote := host.nextCall()
	if local := viewer.conn.LocalAddr().String(); remote != local {
		t.Fatalf("máy chủ báo địa chỉ %s, thực tế %s", remote, local)
	}
	stream := host.accept(token)
	if reply := viewer.readLine(); reply != "OK" {
		t.Fatalf("trả về %q", reply)
	}
	got := make([]byte, len("đi kèm"))
	if _, err := io.ReadFull(stream, got); err != nil || string(got) != "đi kèm" {
		t.Fatalf("dữ liệu gửi kèm dòng CONN: %q %v", got, err)
	}
	book.waitFor(t, "Đã ghép nối "+remote+" với máy 222333444")
}

func TestByteExactBothWays(t *testing.T) {
	t.Parallel()
	_, tcp, web, _ := startWebRelay(t, nil)
	viewer, host := pairSocket(t, tcp, web, "333444555")
	up := randomBytes(t, 12<<20)
	down := randomBytes(t, 24<<20)
	var group sync.WaitGroup
	group.Add(3)
	go func() {
		defer group.Done()
		random := mathrand.New(mathrand.NewSource(1))
		sizes := []int{0, 1, 125, 126, 127, 1000, 65535, 65536, 65537, 200000}
		partial := false
		for rest := up; len(rest) > 0; {
			size := min(sizes[random.Intn(len(sizes))], len(rest))
			first := byte(opBinary)
			if partial {
				first = opContinuation
			}
			partial = random.Intn(3) == 0 && size < len(rest)
			if !partial {
				first |= finalBit
			}
			if _, err := viewer.conn.Write(frameOf(first, true, rest[:size])); err != nil {
				t.Errorf("gửi từ trình duyệt: %v", err)
				return
			}
			rest = rest[size:]
		}
	}()
	go func() {
		defer group.Done()
		random := mathrand.New(mathrand.NewSource(2))
		for rest := down; len(rest) > 0; {
			size := min(1+random.Intn(150000), len(rest))
			if _, err := host.Write(rest[:size]); err != nil {
				t.Errorf("gửi từ máy kia: %v", err)
				return
			}
			rest = rest[size:]
		}
	}()
	go func() {
		defer group.Done()
		got := make([]byte, len(up))
		if _, err := io.ReadFull(host, got); err != nil || !bytes.Equal(got, up) {
			t.Errorf("chiều lên sai: %v", err)
		}
	}()
	total := sha256.New()
	frames := 0
	for received := 0; received < len(down); {
		opcode, payload, err := viewer.frame()
		if err != nil || opcode != opBinary {
			t.Fatalf("chiều xuống: opcode %d %v", opcode, err)
		}
		if len(payload) == 0 || len(payload) > 64*1024 {
			t.Fatalf("gói %d byte", len(payload))
		}
		_, _ = total.Write(payload)
		received += len(payload)
		frames++
	}
	group.Wait()
	if want := sha256.Sum256(down); !bytes.Equal(total.Sum(nil), want[:]) {
		t.Fatal("chiều xuống sai nội dung")
	}
	t.Logf("%d MB trong %d gói", len(down)>>20, frames)
}

func TestHostEndsSession(t *testing.T) {
	t.Parallel()
	_, tcp, web, _ := startWebRelay(t, nil)
	viewer, host := pairSocket(t, tcp, web, "444555666")
	last := randomBytes(t, 3<<20)
	go func() {
		_, _ = host.Write(last)
		_ = host.(*net.TCPConn).CloseWrite()
	}()
	got := make([]byte, len(last))
	if _, err := io.ReadFull(viewer, got); err != nil || !bytes.Equal(got, last) {
		t.Fatalf("mất dữ liệu cuối phiên: %v", err)
	}
	viewer.expectClose(closeNormal)
	viewer.send([]byte("vẫn tới"))
	viewer.raw(frameOf(finalBit|opClose, true, closePayload(1000, "")))
	viewer.expectEnd()
	rest, err := io.ReadAll(host)
	if err != nil || string(rest) != "vẫn tới" {
		t.Fatalf("máy kia nhận %q %v", rest, err)
	}
}

func TestViewerEndsSession(t *testing.T) {
	t.Parallel()
	_, tcp, web, book := startWebRelay(t, nil)
	viewer, host := pairSocket(t, tcp, web, "555666777")
	viewer.send([]byte("chào"))
	viewer.raw(frameOf(finalBit|opClose, true, closePayload(1001, "đóng trang")))
	viewer.expectClose(closeGoingAway)
	viewer.expectEnd()
	rest, err := io.ReadAll(host)
	if err != nil || string(rest) != "chào" {
		t.Fatalf("máy kia nhận %q %v", rest, err)
	}
	_ = host.Close()
	book.waitFor(t, "Kết thúc phiên")

	viewer, host = pairSocket(t, tcp, web, "555666778")
	_ = viewer.conn.Close()
	if rest, err = io.ReadAll(host); err != nil || len(rest) != 0 {
		t.Fatalf("trình duyệt mất kết nối: %q %v", rest, err)
	}
}

func TestHostDropsSession(t *testing.T) {
	t.Parallel()
	_, tcp, web, _ := startWebRelay(t, nil)
	viewer, host := pairSocket(t, tcp, web, "666777888")
	viewer.send([]byte("chưa đọc"))
	time.Sleep(100 * time.Millisecond)
	_ = host.(*net.TCPConn).SetLinger(0)
	_ = host.Close()
	viewer.expectClose(closeNormal)
	viewer.raw(frameOf(finalBit|opClose, true, closePayload(1000, "")))
	viewer.expectEnd()
}

func TestSocketAsHost(t *testing.T) {
	t.Parallel()
	_, _, web, _ := startWebRelay(t, nil)
	control := dialSocket(t, web, nil)
	control.line("REG 777888999 " + testSecret)
	if reply := control.readLine(); reply != "OK" {
		t.Fatalf("REG trả về %q", reply)
	}
	control.line("PING")
	if reply := control.readLine(); reply != "PONG" {
		t.Fatalf("PING trả về %q", reply)
	}
	viewer := dialSocket(t, web, nil)
	viewer.line("CONN 777888999")
	parts := strings.Split(control.readLine(), " ")
	host := dialSocket(t, web, nil)
	host.line("ACCEPT " + parts[1])
	if a, b := host.readLine(), viewer.readLine(); a != "OK" || b != "OK" {
		t.Fatalf("ghép nối trả về %q %q", a, b)
	}
	data := randomBytes(t, 300000)
	go viewer.send(data)
	got := make([]byte, len(data))
	if _, err := io.ReadFull(host, got); err != nil || !bytes.Equal(got, data) {
		t.Fatalf("hai đầu WebSocket: %v", err)
	}
	host.raw(frameOf(finalBit|opClose, true, nil))
	viewer.expectClose(closeNormal)
}

func TestPlainPairUnchanged(t *testing.T) {
	t.Parallel()
	_, tcp, _, _ := startWebRelay(t, nil)
	host := registerHost(t, tcp, "888999000")
	viewer := dialTCP(t, tcp)
	mustWrite(t, viewer, "CONN 888999000\n")
	token, remote := host.nextCall()
	if remote != viewer.LocalAddr().String() {
		t.Fatalf("địa chỉ %s", remote)
	}
	stream := host.accept(token)
	if reply := lineOf(t, viewer); reply != "OK" {
		t.Fatalf("CONN trả về %q", reply)
	}
	data := randomBytes(t, 8<<20)
	for _, pair := range [][2]net.Conn{{viewer, stream}, {stream, viewer}} {
		go func() { _, _ = pair[0].Write(data) }()
		got := make([]byte, len(data))
		if _, err := io.ReadFull(pair[1], got); err != nil || !bytes.Equal(got, data) {
			t.Fatalf("TCP với TCP: %v", err)
		}
	}
	_ = viewer.(*net.TCPConn).CloseWrite()
	if rest, err := io.ReadAll(stream); err != nil || len(rest) != 0 {
		t.Fatalf("nửa đóng: %q %v", rest, err)
	}
	mustWrite(t, stream, "lời cuối")
	_ = stream.Close()
	if rest, err := io.ReadAll(viewer); err != nil || string(rest) != "lời cuối" {
		t.Fatalf("dữ liệu sau nửa đóng: %q %v", rest, err)
	}
}

func TestSlowReaderBackpressure(t *testing.T) {
	_, tcp, web, _ := startWebRelay(t, nil)
	viewer, host := pairSocket(t, tcp, web, "121212121")
	const total = 160 << 20
	block := randomBytes(t, 1<<20)
	want := sha256.New()
	for i := 0; i < total/len(block); i++ {
		_, _ = want.Write(block)
	}
	var before, after runtime.MemStats
	runtime.GC()
	runtime.ReadMemStats(&before)
	var sent atomic.Int64
	done := make(chan error, 1)
	go func() {
		for sent.Load() < total {
			n, err := host.Write(block)
			sent.Add(int64(n))
			if err != nil {
				done <- err
				return
			}
		}
		done <- nil
	}()
	previous := int64(-1)
	waitUntil(t, "máy gửi bị chặn lại", func() bool {
		current := sent.Load()
		stuck := current == previous
		previous = current
		time.Sleep(400 * time.Millisecond)
		return stuck
	})
	if sent.Load() >= total/2 {
		t.Fatalf("máy chủ nhận tới %d MB khi điện thoại không đọc", sent.Load()>>20)
	}
	viewer.raw(frameOf(finalBit|opPing, true, []byte("1")))
	viewer.raw(frameOf(finalBit|opPing, true, []byte("2")))
	viewer.send([]byte("vẫn gửi được"))
	got := make([]byte, len("vẫn gửi được"))
	if _, err := io.ReadFull(host, got); err != nil || string(got) != "vẫn gửi được" {
		t.Fatalf("chiều lên bị kẹt theo chiều xuống: %q %v", got, err)
	}
	runtime.GC()
	runtime.ReadMemStats(&after)
	growth := int64(after.HeapAlloc) - int64(before.HeapAlloc)
	if growth > 4<<20 {
		t.Fatalf("bộ nhớ tăng %d KB khi điện thoại không đọc", growth>>10)
	}
	t.Logf("bị chặn sau %d MB trong bộ đệm hệ điều hành, heap tăng %d KB", sent.Load()>>20, growth>>10)
	total256 := sha256.New()
	pongs := 0
	for received := 0; received < total; {
		opcode, payload, err := viewer.frame()
		if err != nil {
			t.Fatal(err)
		}
		switch opcode {
		case opBinary:
			_, _ = total256.Write(payload)
			received += len(payload)
		case opPong:
			pongs++
			if string(payload) != "2" {
				t.Fatalf("pong phải trả lời ping mới nhất: %q", payload)
			}
		}
	}
	if err := <-done; err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(total256.Sum(nil), want.Sum(nil)) {
		t.Fatal("dữ liệu sai sau khi đọc chậm")
	}
	if pongs != 1 {
		t.Fatalf("nhận %d pong", pongs)
	}
}

func TestDeadPhone(t *testing.T) {
	t.Parallel()
	limits := defaultSocketLimits
	limits.ping = 60 * time.Millisecond
	limits.silence = 400 * time.Millisecond
	limits.grace = 100 * time.Millisecond
	_, tcp, web, _ := startWebRelay(t, func(o *webOptions) { o.limits = limits })
	quiet, quietHost := pairSocket(t, tcp, web, "131313131")
	started := time.Now()
	if _, err := io.ReadAll(quietHost); err != nil && !errors.Is(err, net.ErrClosed) && !strings.Contains(err.Error(), "reset") && !strings.Contains(err.Error(), "forcibly") {
		t.Fatal(err)
	}
	if spent := time.Since(started); spent < 300*time.Millisecond || spent > 5*time.Second {
		t.Fatalf("ngắt điện thoại im lặng sau %v", spent)
	}
	pings := 0
	for {
		opcode, _, err := quiet.frame()
		if err != nil {
			break
		}
		if opcode == opPing {
			pings++
		}
	}
	if pings < 2 {
		t.Fatalf("chỉ có %d ping", pings)
	}
	live, liveHost := pairSocket(t, tcp, web, "141414141")
	go func() { _, _ = io.Copy(io.Discard, live) }()
	time.Sleep(1200 * time.Millisecond)
	mustWrite(t, liveHost, "x")
	live.send([]byte("còn sống"))
	got := make([]byte, len("còn sống"))
	if _, err := io.ReadFull(liveHost, got); err != nil || string(got) != "còn sống" {
		t.Fatalf("điện thoại có trả lời ping vẫn bị ngắt: %q %v", got, err)
	}
}

func TestStalledPhone(t *testing.T) {
	t.Parallel()
	limits := defaultSocketLimits
	limits.stall = 300 * time.Millisecond
	limits.grace = 100 * time.Millisecond
	r, tcp, web, _ := startWebRelay(t, func(o *webOptions) { o.limits = limits })
	_, host := pairSocket(t, tcp, web, "151515151")
	block := make([]byte, 1<<20)
	started := time.Now()
	for {
		if _, err := host.Write(block); err != nil {
			break
		}
		if time.Since(started) > testWait {
			t.Fatal("điện thoại bị treo nhưng phiên không kết thúc")
		}
	}
	waitUntil(t, "nhả kết nối", func() bool {
		total, _ := heldBy(r.sockets, "")
		return total == 0 && r.pairs.Load() == 0
	})
}

func TestShutdownTellsBrowsers(t *testing.T) {
	r, tcp, web, _ := startWebRelay(t, nil)
	viewer, _ := pairSocket(t, tcp, web, "161616161")
	waiting := dialSocket(t, web, nil)
	go func() {
		for _, socket := range []*testSocket{viewer, waiting} {
			if opcode, payload, err := socket.frame(); err == nil && opcode == opClose && binary.BigEndian.Uint16(payload) == closeGoingAway {
				socket.raw(frameOf(finalBit|opClose, true, payload))
			} else {
				t.Errorf("khi dừng máy chủ: opcode %d %v %v", opcode, payload, err)
			}
		}
	}()
	started := time.Now()
	r.shutdown()
	if spent := time.Since(started); spent > 2500*time.Millisecond {
		t.Fatalf("dừng máy chủ mất %v", spent)
	}
	if _, err := net.DialTimeout("tcp", web, time.Second); err == nil {
		t.Fatal("cổng web vẫn mở sau khi dừng")
	}
}

func TestNothingLeaks(t *testing.T) {
	before := runtime.NumGoroutine()
	r, tcp, web, _ := startWebRelay(t, nil)
	for i := 0; i < 8; i++ {
		id := string([]byte{'1', '7', '0', '0', '0', '0', '0', '0', '0' + byte(i)})
		viewer, host := pairSocket(t, tcp, web, id)
		switch i % 4 {
		case 0:
			_ = viewer.conn.Close()
		case 1:
			_ = host.Close()
		case 2:
			viewer.raw(frameOf(finalBit|opClose, true, nil))
		case 3:
			viewer.raw([]byte{0xFF, 0xFF, 0xFF})
		}
		_ = host.Close()
	}
	waitUntil(t, "nhả mọi phiên", func() bool {
		for _, gate := range []*webGate{r.sockets, r.web.gate, r.web.requests} {
			gate.mu.Lock()
			busy := gate.total != 0 || len(gate.held) != 0
			gate.mu.Unlock()
			if busy {
				return false
			}
		}
		return r.pairs.Load() == 0
	})
	r.shutdown()
	waitUntil(t, "goroutine trở về mức ban đầu", func() bool { return runtime.NumGoroutine() <= before+2 })
}

func TestUnmask(t *testing.T) {
	t.Parallel()
	random := mathrand.New(mathrand.NewSource(3))
	for round := 0; round < 300; round++ {
		conn := &wsConn{}
		random.Read(conn.mask[:])
		data := make([]byte, random.Intn(200))
		random.Read(data)
		want := bytes.Clone(data)
		for i := range want {
			want[i] ^= conn.mask[i&3]
		}
		for rest := data; len(rest) > 0; {
			size := 1 + random.Intn(len(rest))
			conn.unmask(rest[:size])
			rest = rest[size:]
		}
		if !bytes.Equal(data, want) {
			t.Fatalf("gỡ mặt nạ sai ở vòng %d", round)
		}
	}
}

const fuzzLimit = 1 << 16

func readFuzzed(data []byte) ([]byte, []byte, error) {
	client, server := net.Pipe()
	var group sync.WaitGroup
	limits := socketLimits{message: fuzzLimit, ping: time.Hour, silence: time.Second, stall: time.Second, grace: 50 * time.Millisecond}
	socket := newSocket(server, nil, server.RemoteAddr(), limits, &group)
	var sent bytes.Buffer
	group.Add(1)
	go func() {
		defer group.Done()
		_, _ = io.Copy(&sent, client)
	}()
	go func() {
		_, _ = client.Write(data)
		_ = client.SetWriteDeadline(time.Now())
		time.Sleep(time.Millisecond)
		_ = client.Close()
	}()
	got, err := io.ReadAll(socket)
	_ = socket.Close()
	group.Wait()
	return got, sent.Bytes(), err
}

func referenceFrames(data []byte) ([]byte, int, int) {
	var payload []byte
	message, partial, pings := 0, false, 0
	for {
		if len(data) < 2 {
			return payload, 0, pings
		}
		first, second := data[0], data[1]
		opcode, size, rest := first&15, uint64(second&127), data[2:]
		control := opcode >= 8
		switch {
		case first&0x70 != 0, second < 128, opcode > 10, opcode > 2 && opcode < 8,
			control && (first < 128 || size > 125),
			!control && partial != (opcode == 0):
			return payload, closeProtocol, pings
		case opcode == 1:
			return payload, closeUnsupported, pings
		}
		extended := map[uint64]int{126: 2, 127: 8}[size]
		if len(rest) < extended+4 {
			return payload, 0, pings
		}
		if extended > 0 {
			least := uint64(126)
			if extended == 8 {
				least = 65536
			}
			size = 0
			for _, b := range rest[:extended] {
				size = size<<8 | uint64(b)
			}
			if size < least || size >= 1<<63 {
				return payload, closeProtocol, pings
			}
		}
		mask, rest := rest[extended:extended+4], rest[extended+4:]
		if !control {
			if opcode == 2 {
				message = 0
			}
			if size > uint64(fuzzLimit-message) {
				return payload, closeTooBig, pings
			}
			message += int(size)
			partial = first < 128
		}
		present := rest[:min(size, uint64(len(rest)))]
		plain := make([]byte, len(present))
		for i, b := range present {
			plain[i] = b ^ mask[i%4]
		}
		data = rest[len(present):]
		if !control {
			payload = append(payload, plain...)
		}
		if uint64(len(present)) < size {
			return payload, 0, pings
		}
		if opcode == 9 {
			pings++
		}
		if opcode != 8 {
			continue
		}
		if size == 0 {
			return payload, closeNormal, pings
		}
		code := 0
		if size > 1 {
			code = int(plain[0])<<8 | int(plain[1])
		}
		if code < 1000 || code > 4999 || (code > 1014 && code < 3000) || code == 1004 || code == 1005 || code == 1006 {
			return payload, closeProtocol, pings
		}
		if !utf8.Valid(plain[2:]) {
			return payload, closeInvalidData, pings
		}
		return payload, code, pings
	}
}

func checkFrames(t *testing.T, data []byte) {
	t.Helper()
	got, sent, err := readFuzzed(data)
	want, code, pings := referenceFrames(data)
	if !bytes.Equal(got, want) {
		t.Fatalf("đọc ra %d byte, cần %d byte (mã đóng %d, lỗi %v)", len(got), len(want), code, err)
	}
	closed, pongs := 0, 0
	for len(sent) > 0 {
		if closed != 0 || len(sent) < 2 || sent[0]&0xF0 != finalBit || sent[1] > 125 || len(sent) < 2+int(sent[1]) {
			t.Fatalf("máy chủ gửi khung sai: %x", sent)
		}
		body := sent[2 : 2+int(sent[1])]
		switch sent[0] & 15 {
		case opPong:
			pongs++
		case opClose:
			closed = int(binary.BigEndian.Uint16(body))
		default:
			t.Fatalf("máy chủ gửi opcode %d", sent[0]&15)
		}
		sent = sent[2+len(body):]
	}
	if pongs > pings {
		t.Fatalf("trả %d pong cho %d ping", pongs, pings)
	}
	if code == 0 {
		return
	}
	if closed != 0 && closed != code {
		t.Fatalf("máy chủ đóng với mã %d, cần %d", closed, code)
	}
	var fault *wsFault
	if err != nil && (!errors.As(err, &fault) || fault.code != code) {
		t.Fatalf("lỗi trả về %v khi mã đóng là %d", err, code)
	}
}

func FuzzSocketFrames(f *testing.F) {
	f.Add(frameOf(finalBit|opBinary, true, []byte("STAT\n")))
	f.Add(append(frameOf(opBinary, true, []byte("a")), frameOf(finalBit|opContinuation, true, []byte("b"))...))
	f.Add(append(frameOf(finalBit|opPing, true, []byte("p")), frameOf(finalBit|opBinary, true, nil)...))
	f.Add(append(frameOf(opBinary, true, []byte("a")), append(frameOf(finalBit|opPing, true, nil), frameOf(opContinuation, true, []byte("c"))...)...))
	f.Add(frameOf(finalBit|opClose, true, closePayload(1000, "x")))
	f.Add(frameOf(finalBit|opClose, true, closePayload(4000, "\xff")))
	f.Add([]byte{0x82, 0xFF, 0, 0, 0, 0, 0, 1, 0, 0, 1, 2, 3, 4})
	f.Add([]byte{0x82, 0xFF, 0, 0, 0, 0, 0, 1, 0, 1, 1, 2, 3, 4})
	f.Add([]byte{0x82, 0xFE, 1, 0, 1, 2, 3, 4})
	f.Add([]byte{0x82, 0xFE, 0, 126, 1, 2, 3, 4})
	f.Fuzz(checkFrames)
}

func TestRandomFrames(t *testing.T) {
	t.Parallel()
	random := mathrand.New(mathrand.NewSource(4))
	for round := 0; round < 200; round++ {
		var wire, want []byte
		partial := false
		for i := random.Intn(30); i >= 0; i-- {
			if random.Intn(4) == 0 {
				wire = append(wire, frameOf(finalBit|byte(opPing+random.Intn(2)), true, make([]byte, random.Intn(126)))...)
			}
			payload := make([]byte, random.Intn(400))
			random.Read(payload)
			first := byte(opBinary)
			if partial {
				first = opContinuation
			}
			partial = i > 0 && random.Intn(2) == 0
			if !partial {
				first |= finalBit
			}
			wire = append(wire, frameOf(first, true, payload)...)
			want = append(want, payload...)
		}
		wire = append(wire, frameOf(finalBit|opClose, true, nil)...)
		got, _, err := readFuzzed(wire)
		if err != nil || !bytes.Equal(got, want) {
			t.Fatalf("vòng %d: %d/%d byte, lỗi %v", round, len(got), len(want), err)
		}
	}
}
