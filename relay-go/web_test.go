package main

import (
	"bufio"
	"bytes"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/http/httputil"
	"net/url"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func fetch(t *testing.T, method, address string, header http.Header) (*http.Response, string) {
	t.Helper()
	request, err := http.NewRequest(method, address, nil)
	if err != nil {
		t.Fatal(err)
	}
	for name, values := range header {
		request.Header[name] = values
	}
	client := &http.Client{
		Timeout:       testWait,
		Transport:     &http.Transport{DisableKeepAlives: true, DisableCompression: true},
		CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse },
	}
	response, err := client.Do(request)
	if err != nil {
		t.Fatal(err)
	}
	defer response.Body.Close()
	body, err := io.ReadAll(response.Body)
	if err != nil {
		t.Fatal(err)
	}
	return response, string(body)
}

func rawGet(t *testing.T, address, target string) string {
	t.Helper()
	conn := dialTCP(t, address)
	mustWrite(t, conn, "GET "+target+" HTTP/1.1\r\nHost: "+address+"\r\nConnection: close\r\n\r\n")
	reply, err := io.ReadAll(conn)
	if err != nil {
		t.Fatal(err)
	}
	return string(reply)
}

func checkSafeHeaders(t *testing.T, header http.Header) {
	t.Helper()
	for name, want := range map[string]string{
		"Content-Security-Policy":    "default-src 'self'; connect-src 'self'; img-src 'self' blob: data:; style-src 'self'; script-src 'self'; frame-ancestors 'none'; base-uri 'none'",
		"X-Content-Type-Options":     "nosniff",
		"Referrer-Policy":            "no-referrer",
		"Cross-Origin-Opener-Policy": "same-origin",
	} {
		if got := header.Get(name); got != want {
			t.Fatalf("%s = %q", name, got)
		}
	}
}

func TestStaticFiles(t *testing.T) {
	t.Parallel()
	var dir string
	_, _, web, _ := startWebRelay(t, func(o *webOptions) { dir = o.dir })
	files := map[string]string{
		"index.html":             "<!doctype html>",
		"app.css":                "body{}",
		"manifest.webmanifest":   "{}",
		"js/ui/main.js":          "export const a = 1;",
		"js/core/channel.mjs":    "export const b = 2;",
		"icons/icon-192.png":     "\x89PNG",
		"icons/logo.svg":         "<svg xmlns='http://www.w3.org/2000/svg'/>",
		"sw.js":                  "self.x = 1;",
		"ghi chú.txt":            "có dấu",
		"tệp lạ.xyz":             "?",
		".bí mật":                "ẩn",
		".git/config":            "ẩn",
		"js/.env":                "ẩn",
		"js/ui/HOA.JS":           "export {};",
		"icons/apple-touch.jpeg": "jpg",
	}
	for name, content := range files {
		writeFile(t, dir, name, content)
	}
	for target, want := range map[string][3]string{
		"/":                             {"index.html", "text/html; charset=utf-8", "no-cache"},
		"/index.html":                   {"index.html", "text/html; charset=utf-8", "no-cache"},
		"/?id=123":                      {"index.html", "text/html; charset=utf-8", "no-cache"},
		"/app.css":                      {"app.css", "text/css; charset=utf-8", "no-cache"},
		"/manifest.webmanifest":         {"manifest.webmanifest", "application/manifest+json; charset=utf-8", "no-cache"},
		"/js/ui/main.js":                {"js/ui/main.js", "text/javascript; charset=utf-8", "no-cache"},
		"/js/core/channel.mjs":          {"js/core/channel.mjs", "text/javascript; charset=utf-8", "no-cache"},
		"/js/ui/HOA.JS":                 {"js/ui/HOA.JS", "text/javascript; charset=utf-8", "no-cache"},
		"/icons/icon-192.png":           {"icons/icon-192.png", "image/png", "public, max-age=86400"},
		"/icons/logo.svg":               {"icons/logo.svg", "image/svg+xml", "public, max-age=86400"},
		"/icons/apple-touch.jpeg":       {"icons/apple-touch.jpeg", "image/jpeg", "public, max-age=86400"},
		"/sw.js":                        {"sw.js", "text/javascript; charset=utf-8", "no-cache"},
		"/ghi%20ch%C3%BA.txt":           {"ghi chú.txt", "text/plain; charset=utf-8", "no-cache"},
		"/t%E1%BB%87p%20l%E1%BA%A1.xyz": {"tệp lạ.xyz", "application/octet-stream", "no-cache"},
	} {
		response, body := fetch(t, "GET", "http://"+web+target, nil)
		if response.StatusCode != 200 || body != files[want[0]] {
			t.Fatalf("%s trả về %d %q", target, response.StatusCode, body)
		}
		if got := response.Header.Get("Content-Type"); got != want[1] {
			t.Fatalf("%s có Content-Type %q", target, got)
		}
		if got := response.Header.Get("Cache-Control"); got != want[2] {
			t.Fatalf("%s có Cache-Control %q", target, got)
		}
		if response.Header.Get("Strict-Transport-Security") != "" {
			t.Fatal("không gửi HSTS khi chạy HTTP thường")
		}
		checkSafeHeaders(t, response.Header)
		head, empty := fetch(t, "HEAD", "http://"+web+target, nil)
		if head.StatusCode != 200 || empty != "" || head.Header.Get("Content-Length") != fmt.Sprint(len(files[want[0]])) {
			t.Fatalf("HEAD %s trả về %d %q %v", target, head.StatusCode, empty, head.Header)
		}
		again, _ := fetch(t, "GET", "http://"+web+target, http.Header{"If-None-Match": {response.Header.Get("ETag")}})
		if again.StatusCode != http.StatusNotModified {
			t.Fatalf("%s không dùng lại bản đã lưu: %d", target, again.StatusCode)
		}
	}
	part, body := fetch(t, "GET", "http://"+web+"/js/ui/main.js", http.Header{"Range": {"bytes=0-5"}})
	if part.StatusCode != http.StatusPartialContent || body != "export" {
		t.Fatalf("Range trả về %d %q", part.StatusCode, body)
	}
	old, _ := fetch(t, "GET", "http://"+web+"/app.css", nil)
	writeFile(t, dir, "app.css", "body{color:red}")
	changed, body := fetch(t, "GET", "http://"+web+"/app.css", http.Header{"If-None-Match": {old.Header.Get("ETag")}})
	if changed.StatusCode != 200 || body != "body{color:red}" {
		t.Fatalf("file mới không được gửi: %d %q", changed.StatusCode, body)
	}
}

func TestHiddenPaths(t *testing.T) {
	t.Parallel()
	var dir string
	_, _, web, _ := startWebRelay(t, func(o *webOptions) {
		dir = filepath.Join(o.dir, "web")
		o.dir = dir
	})
	writeFile(t, dir, "index.html", "trang chủ")
	writeFile(t, dir, "js/app.js", "ứng dụng")
	writeFile(t, dir, ".env", "bí mật")
	writeFile(t, filepath.Dir(dir), "ngoài.txt", "bí mật")
	link := filepath.Join(dir, "lối-ra.txt")
	if err := os.Symlink(filepath.Join(filepath.Dir(dir), "ngoài.txt"), link); err != nil {
		t.Logf("bỏ qua liên kết tượng trưng: %v", err)
	}
	for _, target := range []string{
		"/js", "/js/", "/js/..", "/js/../index.html", "/..", "/../ngo%C3%A0i.txt", "/%2e%2e/ngo%C3%A0i.txt", "/..%2fngo%C3%A0i.txt",
		"/..%5cngo%C3%A0i.txt", "/js%5capp.js", "//index.html", "/./index.html", "/index.html/", "/.env", "/js/.env", "/%2eenv",
		"/C:/Windows/win.ini", "/index.html::$DATA", "/index.html%00.js", "/con", "/nul", "/js/aux.js", "/l%E1%BB%91i-ra.txt", "/khong-co.js", "/WS",
	} {
		reply := rawGet(t, web, target)
		if !strings.HasPrefix(reply, "HTTP/1.1 404 ") || !strings.Contains(reply, "Không tìm thấy") || strings.Contains(reply, "bí mật") || strings.Contains(reply, "app.js") {
			t.Fatalf("%s trả về %q", target, reply)
		}
	}
	for _, target := range []string{"*", "/%zz"} {
		if reply := rawGet(t, web, target); strings.HasPrefix(reply, "HTTP/1.1 200") {
			t.Fatalf("%s trả về %q", target, reply)
		}
	}
	for _, method := range []string{"POST", "PUT", "DELETE", "OPTIONS", "TRACE", "PATCH"} {
		response, _ := fetch(t, method, "http://"+web+"/", nil)
		if response.StatusCode != 405 || response.Header.Get("Allow") != "GET, HEAD" {
			t.Fatalf("%s trả về %d", method, response.StatusCode)
		}
		checkSafeHeaders(t, response.Header)
	}
}

func TestMissingWebFolder(t *testing.T) {
	t.Parallel()
	var dir string
	_, tcp, web, book := startWebRelay(t, func(o *webOptions) {
		dir = filepath.Join(o.dir, "chưa", "có")
		o.dir = dir
	})
	if !strings.Contains(book.String(), "Chưa có giao diện web trong thư mục") {
		t.Fatalf("nhật ký không nhắc thiếu thư mục: %s", book)
	}
	missing := func(target string) {
		t.Helper()
		response, body := fetch(t, "GET", "http://"+web+target, nil)
		if response.StatusCode != 503 || response.Header.Get("Content-Type") != "text/html; charset=utf-8" || response.Header.Get("Cache-Control") != "no-store" {
			t.Fatalf("%s trả về %d %v", target, response.StatusCode, response.Header)
		}
		if !strings.Contains(body, "Chưa có giao diện web") || !strings.Contains(body, "<html lang=\"vi\">") || len(body) > 1000 {
			t.Fatalf("trang báo lỗi lạ: %s", body)
		}
		checkSafeHeaders(t, response.Header)
	}
	missing("/")
	missing("/js/app.js")
	registerHost(t, tcp, "101010101")
	socket := dialSocket(t, web, nil)
	socket.line("STAT 101010101")
	if reply := socket.readLine(); reply != "STAT 1" {
		t.Fatalf("WebSocket vẫn phải chạy: %q", reply)
	}
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	missing("/")
	writeFile(t, dir, "index.html", "đã có")
	if response, body := fetch(t, "GET", "http://"+web+"/", nil); response.StatusCode != 200 || body != "đã có" {
		t.Fatalf("thư mục vừa có chưa được dùng: %d %q", response.StatusCode, body)
	}
}

func TestOversizedHeader(t *testing.T) {
	t.Parallel()
	_, _, web, _ := startWebRelay(t, nil)
	conn := dialTCP(t, web)
	_, _ = io.WriteString(conn, "GET / HTTP/1.1\r\nHost: a\r\nX-Big: "+strings.Repeat("a", 64*1024)+"\r\n\r\n")
	reply := make([]byte, 12)
	if _, err := io.ReadFull(conn, reply); err != nil || string(reply) != "HTTP/1.1 431" {
		t.Fatalf("header quá lớn trả về %q %v", reply, err)
	}
}

func TestTrustProxy(t *testing.T) {
	t.Parallel()
	_, tcp, web, _ := startWebRelay(t, func(o *webOptions) { o.trustProxy = true })
	cases := []struct {
		forwarded []string
		want      string
	}{
		{nil, "127.0.0.1"},
		{[]string{"203.0.113.9"}, "203.0.113.9"},
		{[]string{"10.9.9.9, 203.0.113.9"}, "203.0.113.9"},
		{[]string{"10.9.9.9", "198.51.100.7 , 203.0.113.9 "}, "203.0.113.9"},
		{[]string{"2001:db8::5"}, "2001:db8::5"},
		{[]string{"[2001:db8::5]"}, "2001:db8::5"},
		{[]string{"::ffff:203.0.113.9"}, "203.0.113.9"},
		{[]string{"fe80::1%eth0"}, "fe80::1"},
		{[]string{"unknown"}, "127.0.0.1"},
		{[]string{"203.0.113.9, "}, "127.0.0.1"},
		{[]string{"203.0.113.9\tPING"}, "127.0.0.1"},
	}
	host := registerHost(t, tcp, "202020202")
	for _, item := range cases {
		viewer := dialSocket(t, web, http.Header{"X-Forwarded-For": item.forwarded})
		viewer.line("CONN 202020202")
		token, remote := host.nextCall()
		_, port, _ := net.SplitHostPort(viewer.conn.LocalAddr().String())
		if want := net.JoinHostPort(item.want, port); remote != want {
			t.Fatalf("X-Forwarded-For %q cho ra %s, cần %s", item.forwarded, remote, want)
		}
		_ = host.accept(token).Close()
	}
	for text, want := range map[string]string{"203.0.113.9:4455": "203.0.113.9:4455", "[2001:db8::5]:4455": "[2001:db8::5]:4455"} {
		viewer := dialSocket(t, web, http.Header{"X-Forwarded-For": {text}})
		viewer.line("CONN 202020202")
		token, remote := host.nextCall()
		if remote != want {
			t.Fatalf("X-Forwarded-For %q cho ra %s", text, remote)
		}
		_ = host.accept(token).Close()
	}
}

func TestProxyOnlyFromNearby(t *testing.T) {
	t.Parallel()
	header := http.Header{"X-Forwarded-For": {"203.0.113.9"}}
	for address, want := range map[string]string{
		"127.0.0.1": "203.0.113.9", "::1": "203.0.113.9", "10.0.0.2": "203.0.113.9", "172.17.0.1": "203.0.113.9", "192.168.1.4": "203.0.113.9",
		"fd00::2": "203.0.113.9", "8.8.8.8": "8.8.8.8", "2001:db8::9": "2001:db8::9",
	} {
		peer := &net.TCPAddr{IP: net.ParseIP(address), Port: 9}
		trusted := &webServer{options: webOptions{trustProxy: true}}
		if got := trusted.clientAddress(peer, header).(*net.TCPAddr).IP.String(); got != want {
			t.Fatalf("%s: %s", address, got)
		}
		plain := &webServer{}
		if got := plain.clientAddress(peer, header).(*net.TCPAddr).IP.String(); got != address {
			t.Fatalf("%s tin X-Forwarded-For khi chưa bật -trust-proxy: %s", address, got)
		}
	}
}

func TestSharedRateLimits(t *testing.T) {
	t.Parallel()
	_, tcp, web, _ := startWebRelay(t, nil)
	byTCP := func(id string) string { return ask(t, tcp, "CONN "+id) }
	byWeb := func(id string) string {
		socket := dialSocket(t, web, nil)
		socket.line("CONN " + id)
		return socket.readLine()
	}
	for i := 0; i < connPerIDPerMinute/2; i++ {
		if a, b := byTCP("300000000"), byWeb("300000000"); a != "ERR OFFLINE" || b != "ERR OFFLINE" {
			t.Fatalf("lần %d: %q %q", i+1, a, b)
		}
	}
	if a, b := byTCP("300000000"), byWeb("300000000"); a != "ERR BUSY" || b != "ERR BUSY" {
		t.Fatalf("giới hạn theo máy không chung cho TCP và web: %q %q", a, b)
	}
	for i := connPerIDPerMinute/2 + 1; i < connPerWebPerMinute; i++ {
		if reply := byWeb(fmt.Sprintf("3000%05d", i)); reply != "ERR OFFLINE" {
			t.Fatalf("web lần %d: %q", i+1, reply)
		}
	}
	if reply := byWeb("300099999"); reply != "ERR BUSY" {
		t.Fatalf("web không có giới hạn theo địa chỉ: %q", reply)
	}
	for i := connPerIDPerMinute/2 + 1; i < connPerIPPerMinute; i++ {
		if reply := byTCP(fmt.Sprintf("3001%05d", i)); reply != "ERR OFFLINE" {
			t.Fatalf("điện thoại cùng địa chỉ làm TCP bị chặn ở lần %d: %q", i+1, reply)
		}
	}
	if reply := byTCP("300199999"); reply != "ERR BUSY" {
		t.Fatalf("giới hạn theo địa chỉ của TCP thay đổi: %q", reply)
	}
}

func TestForwardedRateLimits(t *testing.T) {
	t.Parallel()
	_, _, web, _ := startWebRelay(t, func(o *webOptions) { o.trustProxy = true })
	connect := func(address, id string) string {
		t.Helper()
		socket := dialSocket(t, web, http.Header{"X-Forwarded-For": {"1.1.1.1, " + address}})
		socket.line("CONN " + id)
		return socket.readLine()
	}
	for i := 0; i < connPerWebPerMinute; i++ {
		if reply := connect("203.0.113.5", fmt.Sprintf("4000%05d", i)); reply != "ERR OFFLINE" {
			t.Fatalf("lần %d: %q", i+1, reply)
		}
	}
	if reply := connect("203.0.113.5", "400099999"); reply != "ERR BUSY" {
		t.Fatalf("địa chỉ sau proxy không bị giới hạn: %q", reply)
	}
	if reply := connect("203.0.113.6", "400099999"); reply != "ERR OFFLINE" {
		t.Fatalf("người dùng khác sau cùng proxy bị vạ lây: %q", reply)
	}
}

func TestPendingLimit(t *testing.T) {
	t.Parallel()
	r, tcp, web, book := startWebRelay(t, nil)
	waiting := func(key string) {
		t.Helper()
		waitUntil(t, "đủ kết nối chờ của "+key, func() bool {
			r.mu.Lock()
			defer r.mu.Unlock()
			return r.pendingByAddr[key] == maxPendingPerAddress
		})
	}
	var idle []*testSocket
	for i := 0; i < maxPendingPerAddress; i++ {
		idle = append(idle, dialSocket(t, web, nil))
	}
	waiting("web 127.0.0.1")
	dialSocket(t, web, nil).expectClose(closeTryLater)
	book.waitFor(t, "Từ chối kết nối từ web 127.0.0.1: quá 32 kết nối chưa gửi lệnh")
	if reply := ask(t, tcp, "STAT"); reply != "STAT" {
		t.Fatalf("điện thoại cùng địa chỉ làm TCP bị chặn: %q", reply)
	}
	for i := 0; i < maxPendingPerAddress; i++ {
		dialTCP(t, tcp)
	}
	waiting("127.0.0.1")
	if rest, err := io.ReadAll(dialTCP(t, tcp)); err != nil || len(rest) != 0 {
		t.Fatalf("giới hạn chờ của TCP thay đổi: %q %v", rest, err)
	}
	idle[0].line("STAT")
	if reply := idle[0].readLine(); reply != "STAT" {
		t.Fatalf("kết nối đang chờ phải dùng được: %q", reply)
	}
	again := dialSocket(t, web, nil)
	again.line("STAT")
	if reply := again.readLine(); reply != "STAT" {
		t.Fatalf("chỗ trống chưa được nhả: %q", reply)
	}
}

func TestFirstLineTimeout(t *testing.T) {
	t.Parallel()
	_, _, web, _ := startWebRelay(t, nil)
	started := time.Now()
	slow := dialSocket(t, web, nil)
	quiet := dialTCP(t, web)
	half := dialTCP(t, web)
	mustWrite(t, half, "GET / HTTP/1.1\r\nHost: a\r\n")
	go func() {
		for time.Since(started) < 9*time.Second {
			time.Sleep(700 * time.Millisecond)
			_, _ = slow.conn.Write(frameOf(finalBit|opBinary, true, []byte("S")))
		}
	}()
	slow.expectClose(closePolicy)
	if spent := time.Since(started); spent < 9*time.Second || spent > 13*time.Second {
		t.Fatalf("hết giờ dòng đầu sau %v", spent)
	}
	for name, conn := range map[string]net.Conn{"im lặng": quiet, "header dở dang": half} {
		_ = conn.SetReadDeadline(started.Add(17 * time.Second))
		if _, err := io.ReadAll(conn); err != nil {
			t.Fatalf("kết nối %s không bị đóng: %v", name, err)
		}
	}
}

func refusedBy(t *testing.T, conn net.Conn) bool {
	t.Helper()
	_, _ = io.WriteString(conn, "GET / HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n")
	reply, _ := io.ReadAll(conn)
	return len(reply) == 0
}

func TestGatePerAddress(t *testing.T) {
	t.Parallel()
	const most = maxWebConnections/(connectionShare+1) + 1
	r, tcp, web, book := startWebRelay(t, nil)
	count := func(want int) {
		t.Helper()
		waitUntil(t, fmt.Sprintf("%d kết nối web", want), func() bool {
			total, held := heldBy(r.web.gate, "127.0.0.1")
			return total == want && held == want
		})
	}
	var open []net.Conn
	for i := 0; i < most; i++ {
		open = append(open, dialTCP(t, web))
	}
	count(most)
	if !refusedBy(t, dialTCP(t, web)) {
		t.Fatalf("kết nối thứ %d không bị từ chối", most+1)
	}
	book.waitFor(t, "quá nhiều kết nối cùng lúc")
	if refusedBy(t, dialFrom(t, "127.0.9.9", web)) {
		t.Fatal("địa chỉ khác bị vạ lây")
	}
	count(most)
	for _, conn := range open[:4] {
		_ = conn.Close()
	}
	count(most - 4)
	viewer, _ := pairSocket(t, tcp, web, "606060606")
	count(most - 3)
	for _, conn := range open[4:] {
		_ = conn.Close()
	}
	count(1)
	viewer.raw(frameOf(finalBit|opPing, true, nil))
	if opcode, _, err := viewer.frame(); err != nil || opcode != opPong {
		t.Fatalf("phiên đã ghép nối phải còn sống: %d %v", opcode, err)
	}
	viewer.raw(frameOf(finalBit|opClose, true, nil))
	viewer.expectClose(closeNormal)
	count(0)
}

func TestProxyIsNotGated(t *testing.T) {
	t.Parallel()
	const many = 2 * maxWebConnections / connectionShare
	r, _, web, _ := startWebRelay(t, func(o *webOptions) { o.trustProxy = true })
	for i := 0; i < many; i++ {
		dialTCP(t, web)
	}
	waitUntil(t, "nhận hết kết nối từ proxy", func() bool {
		total, _ := heldBy(r.web.gate, "")
		return total == many
	})
}

func TestGateFairness(t *testing.T) {
	t.Parallel()
	gates := map[string][2]int{"phiên": {maxWebSockets, socketShare}, "kết nối": {maxWebConnections, connectionShare}, "yêu cầu": {maxRequests, requestShare}}
	for _, attack := range []struct {
		name    string
		address func(int) net.IP
		room    int
	}{
		{"một IPv4", func(int) net.IP { return net.IPv4(198, 51, 100, 7) }, 20},
		{"16 IPv4", func(i int) net.IP { return net.IPv4(198, 51, 100, byte(i%16)) }, 10},
		{"cả dải IPv4 /24", func(i int) net.IP { return net.IPv4(198, 51, 100, byte(i)) }, 1},
		{"một máy IPv6 đổi địa chỉ", func(i int) net.IP { return net.ParseIP(fmt.Sprintf("2001:db8:1:1::%x", i%65535+1)) }, 20},
		{"một máy có dải IPv6 /56", func(i int) net.IP { return net.ParseIP(fmt.Sprintf("2001:db8:1:%x::1", i%256)) }, 20},
		{"một máy có dải IPv6 /48", func(i int) net.IP { return net.ParseIP(fmt.Sprintf("2001:db8:1:%x::1", i%65536)) }, 20},
		{"ba máy có dải IPv6 /48", func(i int) net.IP { return net.ParseIP(fmt.Sprintf("2001:db8:%x:%x::1", i%3, i%65536)) }, 10},
	} {
		for kind, size := range gates {
			gate := newWebGate(size[0], size[1])
			inside := 0
			for i := 0; i < 70000; i++ {
				if ok, _ := gate.enter(originOf(&net.TCPAddr{IP: attack.address(i), Port: 9})); ok {
					inside++
				}
			}
			for _, phone := range []string{"203.0.113.50", "2402:800:1:2::3"} {
				for i := 0; i < attack.room; i++ {
					if ok, _ := gate.enter(originOf(&net.TCPAddr{IP: net.ParseIP(phone), Port: 9})); !ok {
						t.Fatalf("%s chiếm %d/%d %s, điện thoại %s bị từ chối ở lần %d", attack.name, inside, gate.limit, kind, phone, i+1)
					}
				}
			}
		}
	}
}

func TestFewAddressesCannotStarveSessions(t *testing.T) {
	t.Parallel()
	for name, direct := range map[string]bool{"trực tiếp": true, "sau proxy": false} {
		t.Run(name, func(t *testing.T) {
			r, tcp, web, _ := startWebRelay(t, func(o *webOptions) { o.trustProxy = !direct })
			open := func(number int) *testSocket {
				t.Helper()
				if direct {
					return openSocket(t, dialFrom(t, fmt.Sprintf("127.0.1.%d", number), web), web, nil)
				}
				return openSocket(t, dialTCP(t, web), web, http.Header{"X-Forwarded-For": {fmt.Sprintf("198.51.100.%d", number)}})
			}
			held := 0
			for number := 1; number <= 8; number++ {
				for i := 0; i < 190; i++ {
					socket := open(number)
					if !strings.HasPrefix(socket.status, "101") {
						break
					}
					socket.line(fmt.Sprintf("REG %d%08d %s", number, i, testSecret))
					if reply := socket.readLine(); reply != "OK" {
						t.Fatalf("REG trả về %q", reply)
					}
					held++
				}
			}
			if held < maxWebSockets/2 {
				t.Fatalf("8 địa chỉ chỉ giữ được %d phiên, phép thử không có nghĩa", held)
			}
			host := registerHost(t, tcp, "600600600")
			for i := 0; i < 5; i++ {
				viewer := open(99)
				if !strings.HasPrefix(viewer.status, "101") {
					t.Fatalf("8 địa chỉ giữ %d phiên, điện thoại khác bị từ chối: %s", held, viewer.status)
				}
				viewer.line("CONN 600600600")
				token, _ := host.nextCall()
				_ = host.accept(token)
				if reply := viewer.readLine(); reply != "OK" {
					t.Fatalf("CONN trả về %q", reply)
				}
			}
			if total, _ := heldBy(r.sockets, ""); total != held+5 {
				t.Fatalf("đếm được %d phiên, cần %d", total, held+5)
			}
		})
	}
}

func TestFewAddressesCannotStarveConnections(t *testing.T) {
	t.Parallel()
	var dir string
	_, _, web, _ := startWebRelay(t, func(o *webOptions) { dir = o.dir })
	writeFile(t, dir, "index.html", "trang chủ")
	for number := 1; number <= 16; number++ {
		for i := 0; i < 64; i++ {
			_, _ = io.WriteString(dialFrom(t, fmt.Sprintf("127.0.2.%d", number), web), "GET / HT")
		}
	}
	for i := 0; i < 10; i++ {
		conn := dialFrom(t, "127.0.2.99", web)
		mustWrite(t, conn, "GET / HTTP/1.1\r\nHost: x\r\n\r\n")
		if reply, err := http.ReadResponse(bufio.NewReader(conn), nil); err != nil || reply.StatusCode != 200 {
			t.Fatalf("16 địa chỉ giữ kết nối dở dang, điện thoại khác không tải được trang: %v %v", reply, err)
		}
	}
}

func TestGateTotal(t *testing.T) {
	t.Parallel()
	gate := newWebGate(maxWebSockets, socketShare)
	phone := func(i int) origin { return origin{address: fmt.Sprint(i)} }
	for i := 0; i < maxWebSockets; i++ {
		if ok, _ := gate.enter(phone(i)); !ok {
			t.Fatalf("từ chối quá sớm ở kết nối %d", i+1)
		}
	}
	if ok, warn := gate.enter(origin{}); ok || !warn {
		t.Fatal("phải từ chối và ghi nhật ký khi đầy")
	}
	if ok, warn := gate.enter(phone(0)); ok || warn {
		t.Fatal("chỉ ghi nhật ký một lần trong 10 giây")
	}
	for i := 0; i < maxWebSockets; i++ {
		gate.leave(phone(i))
	}
	if gate.total != 0 || len(gate.held) != 0 {
		t.Fatalf("đếm sai: %d %v", gate.total, gate.held)
	}
}

func TestSocketCeiling(t *testing.T) {
	t.Parallel()
	r, _, web, _ := startWebRelay(t, nil)
	r.sockets.mu.Lock()
	r.sockets.total = maxWebSockets
	r.sockets.mu.Unlock()
	refused := openSocket(t, dialTCP(t, web), web, nil)
	if !strings.HasPrefix(refused.status, "503") {
		t.Fatalf("vượt số phiên web trả về %s", refused.status)
	}
	r.sockets.mu.Lock()
	r.sockets.total = 0
	r.sockets.mu.Unlock()
	dialSocket(t, web, nil).line("STAT")
}

func TestBusyPortKeepsRelay(t *testing.T) {
	t.Parallel()
	busy, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer busy.Close()
	r, tcp, book := startRelay(t)
	options := webOptions{listen: busy.Addr().String(), dir: t.TempDir(), limits: defaultSocketLimits}
	if err := options.check(defaultPort); err != nil {
		t.Fatal(err)
	}
	r.startWeb(options)
	if !strings.Contains(book.String(), "cổng đang được ứng dụng khác sử dụng") || strings.Contains(book.String(), "Giao diện web: http") {
		t.Fatalf("nhật ký: %s", book)
	}
	if reply := ask(t, tcp, "STAT"); reply != "STAT" {
		t.Fatalf("máy chủ trung gian phải chạy dù cổng web bận: %q", reply)
	}
}

func TestListenersStayPlainTCP(t *testing.T) {
	t.Parallel()
	if config := plainTCP(); config.MultipathTCP() || config.KeepAlive != keepAlivePeriod {
		t.Fatalf("cổng lắng nghe phải là TCP thường như bản gốc: %+v", config)
	}
}

func TestOptions(t *testing.T) {
	t.Parallel()
	good := func(change func(*webOptions)) webOptions {
		options := webOptions{dir: "web", securePort: 443, plainPort: 80}
		change(&options)
		return options
	}
	for text, want := range map[string]string{
		"relay.example.com":  "relay.example.com",
		"Relay.Example.COM.": "relay.example.com",
		"máychủ.vn":          "xn--mych-0na3458d.vn",
	} {
		options := good(func(o *webOptions) { o.domain = text })
		if err := options.check(defaultPort); err != nil || (options.domain != want && text != "máychủ.vn") || !strings.HasSuffix(options.domain, want[strings.LastIndexByte(want, '.'):]) {
			t.Fatalf("%s thành %q %v", text, options.domain, err)
		}
	}
	for _, text := range []string{"localhost", "1.2.3.4", "a b.com", "https://a.com", "a.com/x", "a..com", "a_b.com", "-a.com", ":443"} {
		options := good(func(o *webOptions) { o.domain = text })
		if err := options.check(defaultPort); err == nil {
			t.Fatalf("nhận tên miền sai %q thành %q", text, options.domain)
		}
	}
	for _, text := range []string{"8080", "127.0.0.1", "127.0.0.1:x", "127.0.0.1:70000", "1:2:3"} {
		options := good(func(o *webOptions) { o.listen = text })
		if err := options.check(defaultPort); err == nil {
			t.Fatalf("nhận địa chỉ web sai %q", text)
		}
	}
	for _, port := range []int{80, 443} {
		options := good(func(o *webOptions) { o.domain = "a.example.com" })
		if err := options.check(port); err == nil {
			t.Fatalf("cổng relay %d trùng cổng web mà không báo", port)
		}
	}
	options := good(func(o *webOptions) { o.domain, o.email = "a.example.com", "không phải email" })
	if err := options.check(defaultPort); err == nil {
		t.Fatal("nhận email sai")
	}
	if got := bindHosts(" [::1], 127.0.0.1 ,"); fmt.Sprint(got) != "[::1 127.0.0.1]" {
		t.Fatalf("bindHosts: %v", got)
	}
	if got := bindHosts(""); len(got) != 1 || got[0] != "" {
		t.Fatalf("bindHosts rỗng: %v", got)
	}
}

func TestWebErrorsFilter(t *testing.T) {
	t.Parallel()
	r := newRelay()
	book := &logBook{}
	r.output = book
	filter := &webErrors{relay: r}
	_, _ = io.WriteString(filter, "http: TLS handshake error from 1.2.3.4:5: EOF\n")
	if book.String() != "" {
		t.Fatalf("lỗi bắt tay TLS làm đầy nhật ký: %s", book)
	}
	_, _ = io.WriteString(filter, "http: panic serving 1.2.3.4:5: x\ngoroutine 1\n")
	for i := 0; i < 50; i++ {
		_, _ = io.WriteString(filter, "http: Accept error: accept tcp: too many open files; retrying in 1s\n")
	}
	if text := book.String(); !strings.Contains(text, "http: panic serving") || strings.Contains(text, "goroutine") || strings.Count(text, "\n") != 1 {
		t.Fatalf("nhật ký: %s", text)
	}
}

func TestManyFilesAtOnce(t *testing.T) {
	t.Parallel()
	var dir string
	_, _, web, _ := startWebRelay(t, func(o *webOptions) { dir = o.dir })
	content := string(bytes.Repeat([]byte("0123456789abcdef"), 40000))
	writeFile(t, dir, "big.js", content)
	results := make(chan error, 24)
	for i := 0; i < cap(results); i++ {
		go func() {
			response, err := http.Get("http://" + web + "/big.js")
			if err != nil {
				results <- err
				return
			}
			defer response.Body.Close()
			body, err := io.ReadAll(response.Body)
			if err == nil && string(body) != content {
				err = fmt.Errorf("sai nội dung, %d byte", len(body))
			}
			results <- err
		}()
	}
	for i := 0; i < cap(results); i++ {
		if err := <-results; err != nil {
			t.Fatal(err)
		}
	}
}

func TestBehindReverseProxy(t *testing.T) {
	t.Parallel()
	var dir string
	_, tcp, web, _ := startWebRelay(t, func(o *webOptions) {
		dir = o.dir
		o.trustProxy = true
	})
	writeFile(t, dir, "index.html", "qua proxy")
	target, err := url.Parse("http://" + web)
	if err != nil {
		t.Fatal(err)
	}
	proxy := httptest.NewServer(&httputil.ReverseProxy{Rewrite: func(request *httputil.ProxyRequest) {
		request.SetURL(target)
		request.Out.Host = request.In.Host
		request.Out.Header.Set("X-Forwarded-For", "203.0.113.77")
	}})
	defer proxy.Close()
	front := proxy.Listener.Addr().String()
	if response, body := fetch(t, "GET", "http://"+front+"/", nil); response.StatusCode != 200 || body != "qua proxy" {
		t.Fatalf("trang qua proxy: %d %q", response.StatusCode, body)
	}
	nginx := dialTCP(t, web)
	mustWrite(t, nginx, "GET / HTTP/1.1\r\nHost: relay.example.com\r\nConnection: upgrade\r\nX-Forwarded-For: 203.0.113.77\r\n\r\n")
	page, err := http.ReadResponse(bufio.NewReader(nginx), nil)
	if err != nil || page.StatusCode != 200 || page.ContentLength != int64(len("qua proxy")) {
		t.Fatalf("trang qua nginx: %v %v", page, err)
	}
	_ = page.Body.Close()
	const domain = "relay.example.com"
	if refused := openSocket(t, dialTCP(t, front), domain, http.Header{"Origin": {"https://evil.example"}}); !strings.HasPrefix(refused.status, "403") {
		t.Fatalf("Origin lạ qua proxy trả về %s", refused.status)
	}
	host := registerHost(t, tcp, "707070707")
	viewer := openSocket(t, dialTCP(t, front), domain, http.Header{"Origin": {"https://" + domain}})
	if !strings.HasPrefix(viewer.status, "101") {
		t.Fatalf("WebSocket qua proxy trả về %s", viewer.status)
	}
	viewer.line("CONN 707070707")
	token, remote := host.nextCall()
	if !strings.HasPrefix(remote, "203.0.113.77:") {
		t.Fatalf("máy kia thấy địa chỉ %s", remote)
	}
	stream := host.accept(token)
	if reply := viewer.readLine(); reply != "OK" {
		t.Fatalf("CONN trả về %q", reply)
	}
	data := randomBytes(t, 5<<20)
	go func() { _, _ = stream.Write(data) }()
	got := make([]byte, len(data))
	if _, err := io.ReadFull(viewer, got); err != nil || !bytes.Equal(got, data) {
		t.Fatalf("dữ liệu qua proxy sai: %v", err)
	}
	viewer.send(data[:200000])
	if _, err := io.ReadFull(stream, got[:200000]); err != nil || !bytes.Equal(got[:200000], data[:200000]) {
		t.Fatalf("chiều lên qua proxy sai: %v", err)
	}
	_ = stream.Close()
	viewer.expectClose(closeNormal)
}
