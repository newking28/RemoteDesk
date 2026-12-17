package main

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"html"
	"io"
	"io/fs"
	"log"
	"net"
	"net/http"
	"net/netip"
	"net/url"
	"os"
	"path"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"sync"
	"time"

	"golang.org/x/net/idna"
)

const (
	socketPath          = "/ws"
	indexName           = "index.html"
	maxWebSockets       = 500
	maxWebConnections   = 1024
	maxRequests         = 512
	maxQueuedRequests   = 3072
	socketShare         = 2
	connectionShare     = 4
	requestShare        = 4
	queueShare          = 2
	webMemoryBytes      = 256 << 20
	requestRecheck      = 10 * time.Millisecond
	webHeaderBytes      = 16 * 1024
	webReadTimeout      = 15 * time.Second
	webWriteTimeout     = time.Minute
	webIdleTimeout      = time.Minute
	webBindRetry        = 30 * time.Second
	webStreams          = 32
	webStuckTimeout     = 20 * time.Second
	webFrameBytes       = 16 * 1024
	webWindowBytes      = 64 * 1024
	contentPolicy       = "default-src 'self'; connect-src 'self'; img-src 'self' blob: data:; style-src 'self'; script-src 'self'; frame-ancestors 'none'; base-uri 'none'"
	transportPolicy     = "max-age=31536000"
	cacheRevalidate     = "no-cache"
	cacheLong           = "public, max-age=86400"
	linuxWebDir         = "/usr/local/share/remotedesk-relay/web"
	linuxCertificateDir = "/var/lib/remotedesk-relay/certs"
)

var (
	errWebFolder = errors.New("chưa có thư mục giao diện web")
	contentTypes = map[string]string{
		".html":        "text/html; charset=utf-8",
		".js":          "text/javascript; charset=utf-8",
		".mjs":         "text/javascript; charset=utf-8",
		".css":         "text/css; charset=utf-8",
		".json":        "application/json; charset=utf-8",
		".map":         "application/json; charset=utf-8",
		".webmanifest": "application/manifest+json; charset=utf-8",
		".txt":         "text/plain; charset=utf-8",
		".png":         "image/png",
		".svg":         "image/svg+xml",
		".ico":         "image/x-icon",
		".jpg":         "image/jpeg",
		".jpeg":        "image/jpeg",
		".webp":        "image/webp",
		".gif":         "image/gif",
		".woff2":       "font/woff2",
		".woff":        "font/woff",
		".ttf":         "font/ttf",
		".wasm":        "application/wasm",
		".mp3":         "audio/mpeg",
		".wav":         "audio/wav",
	}
)

type webOptions struct {
	domain     string
	email      string
	cache      string
	listen     string
	dir        string
	bind       string
	trustProxy bool
	securePort int
	plainPort  int
	directory  string
	limits     socketLimits
}

type webServer struct {
	relay    *relay
	options  webOptions
	gate     *webGate
	requests *webGate
	queue    *webGate
	keeper   *certKeeper
	packer   filePacker

	mu        sync.Mutex
	servers   []*http.Server
	listeners []net.Listener
}

func defaultWebDir() string {
	if runtime.GOOS == "linux" {
		return linuxWebDir
	}
	return besideProgram("web")
}

func defaultCertificateDir() string {
	if runtime.GOOS == "linux" {
		return linuxCertificateDir
	}
	return besideProgram("certs")
}

func besideProgram(name string) string {
	program, err := os.Executable()
	if err != nil {
		return name
	}
	return filepath.Join(filepath.Dir(program), name)
}

func (o *webOptions) enabled() bool {
	return o.domain != "" || o.listen != ""
}

func (o *webOptions) check(relayPort int) error {
	if o.domain != "" {
		domain, err := cleanDomain(o.domain)
		if err != nil {
			return err
		}
		o.domain = domain
		if relayPort == o.securePort || relayPort == o.plainPort {
			return fmt.Errorf("Cổng %d dành cho giao diện web, hãy chọn cổng khác cho máy chủ trung gian (ví dụ %d)", relayPort, defaultPort)
		}
		if o.email != "" && (strings.ContainsAny(o.email, " \t\r\n,") || strings.Index(o.email, "@") < 1) {
			return fmt.Errorf("Email không hợp lệ: %s", o.email)
		}
	}
	if o.listen != "" {
		_, port, err := net.SplitHostPort(o.listen)
		number, convErr := strconv.Atoi(port)
		if err != nil || convErr != nil || number < 0 || number > 65535 {
			return fmt.Errorf("Địa chỉ web không hợp lệ: %s (ví dụ: 127.0.0.1:8080)", o.listen)
		}
	}
	if o.dir == "" {
		return errors.New("Chưa nhập thư mục giao diện web")
	}
	return nil
}

func cleanDomain(text string) (string, error) {
	domain, err := idna.Lookup.ToASCII(strings.TrimSuffix(strings.TrimSpace(text), "."))
	if err != nil || !strings.Contains(domain, ".") || strings.Contains(domain, "..") || net.ParseIP(domain) != nil {
		return "", fmt.Errorf("Tên miền không hợp lệ: %s (ví dụ: relay.example.com)", text)
	}
	return domain, nil
}

func (r *relay) startWeb(options webOptions) *webServer {
	web := &webServer{
		relay:    r,
		options:  options,
		gate:     newWebGate(maxWebConnections, connectionShare),
		requests: newWebGate(maxRequests, requestShare),
		queue:    newWebGate(maxQueuedRequests, queueShare),
	}
	r.mu.Lock()
	r.web = web
	r.mu.Unlock()
	if _, err := os.Stat(filepath.Join(options.dir, indexName)); err != nil {
		r.logf("Chưa có giao diện web trong thư mục %s, trình duyệt sẽ thấy trang báo chưa sẵn sàng", options.dir)
	}
	if options.domain != "" {
		web.keeper = newCertKeeper(r, options)
		secure := web.newServer(web)
		secure.TLSConfig = web.keeper.tlsConfig()
		plain := web.newServer(web.keeper.manager.HTTPHandler(http.HandlerFunc(web.redirect)))
		for _, host := range bindHosts(options.bind) {
			if web.open(net.JoinHostPort(host, strconv.Itoa(options.securePort)), secure) {
				r.logf("Giao diện web: https://%s", options.domain)
			}
			web.open(net.JoinHostPort(host, strconv.Itoa(options.plainPort)), plain)
		}
		go web.keeper.run()
	}
	if options.listen != "" && web.open(options.listen, web.newServer(web)) {
		r.logf("Giao diện web: http://%s", options.listen)
	}
	return web
}

func bindHosts(bind string) []string {
	var hosts []string
	for _, part := range strings.Split(bind, ",") {
		host := strings.TrimSuffix(strings.TrimPrefix(strings.TrimSpace(part), "["), "]")
		if host != "" {
			hosts = append(hosts, host)
		}
	}
	if len(hosts) == 0 {
		return []string{""}
	}
	return hosts
}

func (w *webServer) newServer(handler http.Handler) *http.Server {
	server := &http.Server{
		Handler:                      handler,
		DisableGeneralOptionsHandler: true,
		ReadHeaderTimeout:            firstLineTimeout,
		ReadTimeout:                  webReadTimeout,
		WriteTimeout:                 webWriteTimeout,
		IdleTimeout:                  webIdleTimeout,
		MaxHeaderBytes:               webHeaderBytes,
		ErrorLog:                     log.New(&webErrors{relay: w.relay}, "", 0),
		HTTP2: &http.HTTP2Config{
			MaxConcurrentStreams:          webStreams,
			MaxReadFrameSize:              webFrameBytes,
			MaxReceiveBufferPerConnection: webWindowBytes,
			MaxReceiveBufferPerStream:     webWindowBytes,
			WriteByteTimeout:              webStuckTimeout,
		},
	}
	w.mu.Lock()
	w.servers = append(w.servers, server)
	w.mu.Unlock()
	return server
}

func (w *webServer) open(address string, server *http.Server) bool {
	listener, err := w.bind(address)
	if err == nil {
		go w.serve(listener, server)
		return true
	}
	w.relay.logf("Lỗi: không mở được %s cho giao diện web: %s. Máy chủ trung gian vẫn chạy, sẽ thử lại sau mỗi %d giây", address, describeListenError(err), int(webBindRetry/time.Second))
	go func() {
		ticker := time.NewTicker(webBindRetry)
		defer ticker.Stop()
		for {
			select {
			case <-w.relay.done:
				return
			case <-ticker.C:
			}
			if listener, err := w.bind(address); err == nil {
				w.relay.logf("Đã mở được %s cho giao diện web", address)
				w.serve(listener, server)
				return
			}
		}
	}()
	return false
}

func (w *webServer) bind(address string) (net.Listener, error) {
	listener, err := plainTCP().Listen(context.Background(), "tcp", address)
	if err != nil {
		return nil, err
	}
	w.mu.Lock()
	w.listeners = append(w.listeners, listener)
	w.mu.Unlock()
	return &gatedListener{Listener: listener, web: w}, nil
}

func (w *webServer) serve(listener net.Listener, server *http.Server) {
	var err error
	if server.TLSConfig != nil {
		err = server.ServeTLS(listener, "", "")
	} else {
		err = server.Serve(listener)
	}
	if err != nil && !errors.Is(err, http.ErrServerClosed) && !w.relay.closing.Load() {
		w.relay.logf("Giao diện web ở %s đã dừng: %v", listener.Addr(), err)
	}
}

func (w *webServer) stop() {
	w.mu.Lock()
	servers := w.servers
	listeners := w.listeners
	w.mu.Unlock()
	for _, server := range servers {
		_ = server.Close()
	}
	for _, listener := range listeners {
		_ = listener.Close()
	}
}

type webErrors struct {
	relay *relay
	last  time.Time
}

func (l *webErrors) Write(p []byte) (int, error) {
	line, _, _ := strings.Cut(string(p), "\n")
	serious := strings.HasPrefix(line, "http: panic") || strings.HasPrefix(line, "http: Accept error")
	if serious && time.Since(l.last) >= pendingWarnInterval {
		l.last = time.Now()
		l.relay.logf("Lỗi giao diện web: %s", line)
	}
	return len(p), nil
}

type origin struct {
	address string
	network string
}

func originOf(addr net.Addr) origin {
	from := origin{address: addressKey(addr)}
	if tcp, ok := addr.(*net.TCPAddr); ok && tcp.IP.To4() == nil && len(tcp.IP) == net.IPv6len {
		from.network = fmt.Sprintf("%x/48", []byte(tcp.IP[:6]))
	}
	return from
}

type webGate struct {
	limit int
	share int

	mu     sync.Mutex
	total  int
	held   map[string]int
	warned time.Time
}

func newWebGate(limit, share int) *webGate {
	return &webGate{limit: limit, share: share, held: make(map[string]int)}
}

func (g *webGate) enter(from origin) (bool, bool) {
	g.mu.Lock()
	defer g.mu.Unlock()
	free := g.limit - g.total
	if g.held[from.address]*g.share < free && g.held[from.network] < free {
		g.count(from, 1)
		return true, false
	}
	warn := time.Since(g.warned) >= pendingWarnInterval
	if warn {
		g.warned = time.Now()
	}
	return false, warn
}

func (g *webGate) leave(from origin) {
	g.mu.Lock()
	defer g.mu.Unlock()
	g.count(from, -1)
}

func (g *webGate) count(from origin, delta int) {
	g.total += delta
	for _, key := range []string{from.address, from.network} {
		if key != "" {
			adjustCount(g.held, key, delta)
		}
	}
}

type gatedListener struct {
	net.Listener
	web *webServer
}

func (l *gatedListener) Accept() (net.Conn, error) {
	for {
		conn, err := l.Listener.Accept()
		if err != nil {
			return nil, err
		}
		var from origin
		if !l.web.behindProxy(conn.RemoteAddr()) {
			from = originOf(conn.RemoteAddr())
		}
		entered, warn := l.web.gate.enter(from)
		if entered {
			return &gatedConn{Conn: conn, gate: l.web.gate, from: from}, nil
		}
		_ = conn.Close()
		if warn {
			l.web.relay.logf("Từ chối kết nối web từ %s: quá nhiều kết nối cùng lúc (các lần từ chối tiếp theo trong 10 giây sẽ không ghi nhật ký)", endpointOf(conn.RemoteAddr()))
		}
	}
}

type gatedConn struct {
	net.Conn
	gate *webGate
	from origin
	once sync.Once
}

func (c *gatedConn) Close() error {
	c.once.Do(func() { c.gate.leave(c.from) })
	return c.Conn.Close()
}

func (c *gatedConn) CloseWrite() error {
	if half, ok := c.Conn.(interface{ CloseWrite() error }); ok {
		return half.CloseWrite()
	}
	return nil
}

func (w *webServer) behindProxy(peer net.Addr) bool {
	tcp, ok := peer.(*net.TCPAddr)
	return w.options.trustProxy && ok && (tcp.IP.IsLoopback() || tcp.IP.IsPrivate() || tcp.IP.IsLinkLocalUnicast())
}

func (w *webServer) clientAddress(peer net.Addr, header http.Header) net.Addr {
	forwarded := header.Values("X-Forwarded-For")
	if len(forwarded) == 0 || !w.behindProxy(peer) {
		return peer
	}
	last := forwarded[len(forwarded)-1]
	last = strings.TrimSpace(last[strings.LastIndexByte(last, ',')+1:])
	port := peer.(*net.TCPAddr).Port
	address, err := netip.ParseAddr(strings.TrimSuffix(strings.TrimPrefix(last, "["), "]"))
	if err != nil {
		pair, pairErr := netip.ParseAddrPort(last)
		if pairErr != nil {
			return peer
		}
		address, port = pair.Addr(), int(pair.Port())
	}
	return &net.TCPAddr{IP: address.Unmap().WithZone("").AsSlice(), Port: port}
}

func peerOf(request *http.Request) net.Addr {
	peer, err := netip.ParseAddrPort(request.RemoteAddr)
	if err != nil {
		return &net.TCPAddr{}
	}
	return net.TCPAddrFromAddrPort(peer)
}

func safeHeaders(header http.Header) {
	header.Set("Content-Security-Policy", contentPolicy)
	header.Set("X-Content-Type-Options", "nosniff")
	header.Set("Referrer-Policy", "no-referrer")
	header.Set("Cross-Origin-Opener-Policy", "same-origin")
}

func (w *webServer) ServeHTTP(out http.ResponseWriter, request *http.Request) {
	header := out.Header()
	safeHeaders(header)
	from := originOf(w.clientAddress(peerOf(request), request.Header))
	if !w.admit(request, from) {
		header.Set("Retry-After", "2")
		header.Set("Content-Length", "0")
		out.WriteHeader(http.StatusServiceUnavailable)
		return
	}
	defer w.requests.leave(from)
	if request.TLS != nil {
		header.Set("Strict-Transport-Security", transportPolicy)
		if servedHost(request.Host, "https") != w.options.domain {
			webPage(out, http.StatusMisdirectedRequest, "Sai địa chỉ", "Hãy mở https://"+w.options.domain)
			return
		}
	}
	if request.URL.Path == socketPath {
		w.serveSocket(out, request)
		return
	}
	w.serveFile(out, request)
}

func (w *webServer) admit(request *http.Request, from origin) bool {
	if entered, _ := w.requests.enter(from); entered {
		return true
	}
	if queued, _ := w.queue.enter(from); !queued {
		return false
	}
	defer w.queue.leave(from)
	pause := requestRecheck
	for limit := time.Now().Add(w.options.limits.patience); time.Now().Before(limit); pause = min(2*pause, 16*requestRecheck) {
		select {
		case <-request.Context().Done():
			return false
		case <-time.After(pause):
		}
		if entered, _ := w.requests.enter(from); entered {
			return true
		}
	}
	return false
}

func (w *webServer) redirect(out http.ResponseWriter, request *http.Request) {
	safeHeaders(out.Header())
	if request.Method != http.MethodGet && request.Method != http.MethodHead {
		out.Header().Set("Allow", "GET, HEAD")
		webPage(out, http.StatusMethodNotAllowed, "Không hỗ trợ", "Hãy mở https://"+w.options.domain)
		return
	}
	if strings.EqualFold(request.Header.Get("X-Forwarded-Proto"), "https") {
		webPage(out, http.StatusServiceUnavailable, "Tên miền chưa trỏ thẳng về máy chủ", "Nếu tên miền dùng Cloudflare, hãy để biểu tượng đám mây màu xám (DNS only), đợi vài phút rồi tải lại trang này.")
		return
	}
	if !w.keeper.available() {
		if servedHost(request.Host, "http") == w.options.domain {
			w.keeper.hurry()
		}
		text := "Máy chủ đã chạy và đang xin chứng chỉ bảo mật cho " + w.options.domain + ", thường mất khoảng 1 phút. Trang này tự tải lại."
		if reason := w.keeper.reason(); reason != "" {
			text = "Máy chủ đã chạy nhưng chưa xin được chứng chỉ bảo mật cho " + w.options.domain + ", sẽ tự thử lại. Let's Encrypt báo: " + html.EscapeString(reason)
		}
		out.Header().Set("Refresh", certPageRefresh)
		out.Header().Set("Retry-After", certPageRefresh)
		webPage(out, http.StatusServiceUnavailable, "Đang chờ chứng chỉ HTTPS", text)
		return
	}
	target := request.URL.RequestURI()
	if !strings.HasPrefix(target, "/") {
		target = "/"
	}
	http.Redirect(out, request, "https://"+w.options.domain+target, http.StatusMovedPermanently)
}

func webPage(out http.ResponseWriter, status int, title, text string) {
	header := out.Header()
	header.Set("Content-Type", contentTypes[".html"])
	header.Set("Cache-Control", "no-store")
	out.WriteHeader(status)
	_, _ = io.WriteString(out, "<!doctype html>\n<html lang=\"vi\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n<title>RemoteDesk</title>\n</head>\n<body>\n<h1>"+title+"</h1>\n<p>"+text+"</p>\n</body>\n</html>\n")
}

func (w *webServer) serveFile(out http.ResponseWriter, request *http.Request) {
	header := out.Header()
	if request.Method != http.MethodGet && request.Method != http.MethodHead {
		header.Set("Allow", "GET, HEAD")
		webPage(out, http.StatusMethodNotAllowed, "Không hỗ trợ", "Máy chủ này chỉ nhận yêu cầu xem trang.")
		return
	}
	name := strings.TrimPrefix(request.URL.Path, "/")
	if name == "" {
		name = indexName
	}
	file, info, err := openWebFile(w.options.dir, name)
	if errors.Is(err, errWebFolder) || (err != nil && name == indexName) {
		header.Set("Retry-After", "60")
		webPage(out, http.StatusServiceUnavailable, "Chưa có giao diện web", "Máy chủ trung gian vẫn đang chạy nhưng chưa được cài giao diện web. Hãy chạy lại script cài đặt kèm tên miền, rồi tải lại trang này.")
		return
	}
	if err != nil {
		webPage(out, http.StatusNotFound, "Không tìm thấy", "Không có trang này trên máy chủ.")
		return
	}
	defer file.Close()
	extension := strings.ToLower(path.Ext(name))
	kind, ok := contentTypes[extension]
	if !ok {
		kind = "application/octet-stream"
	}
	header.Set("Content-Type", kind)
	header.Set("Cache-Control", cacheRevalidate)
	if family, _, _ := strings.Cut(kind, "/"); family == "image" || family == "font" || family == "audio" {
		header.Set("Cache-Control", cacheLong)
	}
	tag := fmt.Sprintf("%x-%x", info.ModTime().UnixNano(), info.Size())
	var content io.ReadSeeker = file
	if packable[extension] {
		header.Set("Vary", "Accept-Encoding")
		if acceptsGzip(request.Header) {
			if packed := w.packer.pack(name, info, file); packed != nil {
				header.Set("Content-Encoding", "gzip")
				header.Set("Content-Length", strconv.Itoa(len(packed)))
				tag += "-gz"
				content = bytes.NewReader(packed)
			}
		}
	}
	header.Set("ETag", "\""+tag+"\"")
	http.ServeContent(out, request, name, info.ModTime(), content)
}

func openWebFile(dir, name string) (*os.File, os.FileInfo, error) {
	root, err := os.OpenRoot(dir)
	if err != nil {
		return nil, nil, errWebFolder
	}
	defer root.Close()
	if !fs.ValidPath(name) || strings.HasPrefix(name, ".") || strings.Contains(name, "/.") {
		return nil, nil, fs.ErrNotExist
	}
	local, err := filepath.Localize(name)
	if err != nil {
		return nil, nil, fs.ErrNotExist
	}
	info, err := root.Stat(local)
	if err != nil || !info.Mode().IsRegular() {
		return nil, nil, fs.ErrNotExist
	}
	file, err := root.Open(local)
	if err != nil {
		return nil, nil, fs.ErrNotExist
	}
	return file, info, nil
}

func servedHost(host, scheme string) string {
	host = strings.ToLower(host)
	switch scheme {
	case "https":
		return strings.TrimSuffix(host, ":443")
	case "http":
		return strings.TrimSuffix(host, ":80")
	}
	return host
}

func sameOrigin(request *http.Request) bool {
	origins := request.Header.Values("Origin")
	if len(origins) == 0 {
		return true
	}
	origin, err := url.Parse(origins[0])
	if len(origins) > 1 || err != nil || origin.Host == "" || origin.User != nil || origin.Path != "" || origin.RawQuery != "" || origin.Fragment != "" {
		return false
	}
	if origin.Scheme != "https" && (origin.Scheme != "http" || request.TLS != nil) {
		return false
	}
	return servedHost(origin.Host, origin.Scheme) == servedHost(request.Host, origin.Scheme)
}

func (w *webServer) serveSocket(out http.ResponseWriter, request *http.Request) {
	header := out.Header()
	if request.Method != http.MethodGet {
		header.Set("Allow", "GET")
		webPage(out, http.StatusMethodNotAllowed, "Không hỗ trợ", "Địa chỉ này chỉ dành cho kết nối WebSocket.")
		return
	}
	hijacker, ok := out.(http.Hijacker)
	if !ok || !request.ProtoAtLeast(1, 1) || !hasToken(request.Header, "Connection", "upgrade") || !hasToken(request.Header, "Upgrade", "websocket") || request.Header.Get("Sec-WebSocket-Version") != "13" {
		if request.ProtoMajor == 1 {
			header.Set("Connection", "Upgrade")
			header.Set("Upgrade", "websocket")
		}
		header.Set("Sec-WebSocket-Version", "13")
		webPage(out, http.StatusUpgradeRequired, "Cần WebSocket", "Địa chỉ này chỉ dành cho kết nối WebSocket của RemoteDesk.")
		return
	}
	keys := request.Header.Values("Sec-WebSocket-Key")
	if !validSocketKey(keys) {
		webPage(out, http.StatusBadRequest, "Yêu cầu không hợp lệ", "Thiếu khóa bắt tay WebSocket hợp lệ.")
		return
	}
	if !sameOrigin(request) {
		webPage(out, http.StatusForbidden, "Bị từ chối", "Chỉ nhận kết nối từ chính trang web này.")
		return
	}
	conn, buffered, err := hijacker.Hijack()
	if err != nil {
		return
	}
	early, _ := buffered.Reader.Peek(buffered.Reader.Buffered())
	socket := newSocket(conn, bytes.Clone(early), w.clientAddress(conn.RemoteAddr(), request.Header), w.options.limits, &w.relay.workers)
	_ = conn.SetWriteDeadline(time.Now().Add(writeTimeout))
	if !w.relay.adopt(socket) {
		_, _ = io.WriteString(conn, "HTTP/1.1 503 Service Unavailable\r\nConnection: close\r\nContent-Length: 0\r\n\r\n")
		_ = conn.Close()
		return
	}
	_, err = io.WriteString(conn, "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: "+acceptKey(keys[0])+"\r\n\r\n")
	go func() {
		defer w.relay.workers.Done()
		if err != nil {
			w.relay.release(socket)
			return
		}
		w.relay.handle(socket)
	}()
}
