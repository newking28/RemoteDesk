package main

import (
	"bufio"
	"bytes"
	"context"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/base64"
	"encoding/json"
	"encoding/pem"
	"errors"
	"fmt"
	"io"
	"math/big"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"golang.org/x/crypto/acme"
)

const testDomain = "relay.test"

type fakeCA struct {
	server *httptest.Server
	key    *ecdsa.PrivateKey
	root   *x509.Certificate
	pool   *x509.CertPool
	ready  chan struct{}
	secure string
	plain  string

	mu       sync.Mutex
	slow     bool
	limited  string
	offer    []string
	refusal  string
	first    time.Duration
	contact  []string
	orders   int
	tried    []string
	verdicts map[string]string
	chains   map[string][]byte
}

func newFakeCA(t *testing.T) *fakeCA {
	t.Helper()
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	template := &x509.Certificate{
		SerialNumber:          big.NewInt(1),
		Subject:               pkix.Name{CommonName: "CA thử"},
		NotBefore:             time.Now().Add(-24 * time.Hour),
		NotAfter:              time.Now().Add(24 * 365 * time.Hour),
		IsCA:                  true,
		BasicConstraintsValid: true,
		KeyUsage:              x509.KeyUsageCertSign,
	}
	der, err := x509.CreateCertificate(rand.Reader, template, template, key.Public(), key)
	if err != nil {
		t.Fatal(err)
	}
	root, err := x509.ParseCertificate(der)
	if err != nil {
		t.Fatal(err)
	}
	ca := &fakeCA{
		key:      key,
		root:     root,
		pool:     x509.NewCertPool(),
		ready:    make(chan struct{}),
		offer:    []string{"http-01", "tls-alpn-01"},
		verdicts: make(map[string]string),
		chains:   make(map[string][]byte),
	}
	ca.pool.AddCert(root)
	ca.server = httptest.NewServer(ca)
	t.Cleanup(ca.server.Close)
	return ca
}

func (ca *fakeCA) count() int {
	ca.mu.Lock()
	defer ca.mu.Unlock()
	return ca.orders
}

func (ca *fakeCA) ServeHTTP(out http.ResponseWriter, request *http.Request) {
	out.Header().Set("Replay-Nonce", randomToken())
	base := ca.server.URL
	reply := func(status int, value any) {
		out.Header().Set("Content-Type", "application/json")
		out.WriteHeader(status)
		_ = json.NewEncoder(out).Encode(value)
	}
	var envelope struct{ Payload string }
	_ = json.NewDecoder(request.Body).Decode(&envelope)
	payload, _ := base64.RawURLEncoding.DecodeString(envelope.Payload)
	parts := strings.Split(strings.Trim(request.URL.Path, "/"), "/")
	id := ""
	if len(parts) > 1 {
		id = parts[1]
	}
	order := func() map[string]any {
		status := map[string]string{"": "pending", "valid": "ready", "invalid": "invalid"}[ca.verdicts[id]]
		value := map[string]any{
			"status":         status,
			"identifiers":    []map[string]string{{"type": "dns", "value": testDomain}},
			"authorizations": []string{base + "/authz/" + id},
			"finalize":       base + "/finalize/" + id,
		}
		if ca.chains[id] != nil {
			value["status"] = "valid"
			value["certificate"] = base + "/cert/" + id
		}
		return value
	}
	switch parts[0] {
	case "dir":
		reply(200, map[string]any{"newNonce": base + "/nonce", "newAccount": base + "/account", "newOrder": base + "/new-order", "revokeCert": base + "/revoke", "keyChange": base + "/key"})
	case "nonce":
	case "account":
		var account struct{ Contact []string }
		_ = json.Unmarshal(payload, &account)
		ca.mu.Lock()
		ca.contact = account.Contact
		ca.mu.Unlock()
		out.Header().Set("Location", base+"/account/1")
		reply(201, map[string]any{"status": "valid"})
	case "new-order":
		ca.mu.Lock()
		defer ca.mu.Unlock()
		ca.orders++
		if ca.limited != "" {
			out.Header().Set("Retry-After", ca.limited)
			out.Header().Set("Content-Type", "application/problem+json")
			out.WriteHeader(429)
			_ = json.NewEncoder(out).Encode(map[string]any{"type": "urn:ietf:params:acme:error:rateLimited", "detail": "too many failed authorizations (5) for \"relay.test\" in the last 1h0m0s", "status": 429})
			return
		}
		id = fmt.Sprint(ca.orders)
		out.Header().Set("Location", base+"/order/"+id)
		reply(201, order())
	case "order":
		ca.mu.Lock()
		defer ca.mu.Unlock()
		out.Header().Set("Location", base+"/order/"+id)
		reply(200, order())
	case "authz":
		ca.mu.Lock()
		defer ca.mu.Unlock()
		status := ca.verdicts[id]
		if status == "" {
			status = "pending"
		}
		var challenges []map[string]any
		for _, kind := range ca.offer {
			challenge := map[string]any{"type": kind, "url": base + "/challenge/" + id + "/" + kind, "token": "token-" + id + "-" + kind, "status": status}
			if status == "invalid" {
				challenge["error"] = map[string]any{"type": "urn:ietf:params:acme:error:dns", "detail": ca.refusal, "status": 400}
			}
			challenges = append(challenges, challenge)
		}
		reply(200, map[string]any{"status": status, "identifier": map[string]string{"type": "dns", "value": testDomain}, "challenges": challenges})
	case "challenge":
		kind := parts[2]
		token := "token-" + id + "-" + kind
		<-ca.ready
		err := ca.validate(kind, token)
		ca.mu.Lock()
		defer ca.mu.Unlock()
		ca.tried = append(ca.tried, kind)
		ca.verdicts[id] = "valid"
		if ca.refusal != "" {
			ca.verdicts[id] = "invalid"
		} else if err != nil {
			ca.verdicts[id] = "invalid"
			ca.refusal = err.Error()
		}
		reply(200, map[string]any{"type": kind, "url": base + request.URL.Path, "token": token, "status": "processing"})
	case "finalize":
		var finalize struct{ CSR string }
		_ = json.Unmarshal(payload, &finalize)
		ca.mu.Lock()
		defer ca.mu.Unlock()
		chain, err := ca.issue(finalize.CSR)
		if err != nil {
			reply(400, map[string]any{"type": "urn:ietf:params:acme:error:badCSR", "detail": err.Error()})
			return
		}
		ca.chains[id] = chain
		out.Header().Set("Location", base+"/order/"+id)
		reply(200, order())
	case "cert":
		ca.mu.Lock()
		defer ca.mu.Unlock()
		out.Header().Set("Content-Type", "application/pem-certificate-chain")
		_, _ = out.Write(ca.chains[id])
	default:
		reply(404, map[string]any{"detail": request.URL.Path})
	}
}

func (ca *fakeCA) validate(kind, token string) error {
	if kind == "http-01" {
		request, _ := http.NewRequest("GET", "http://"+ca.plain+"/.well-known/acme-challenge/"+token, nil)
		request.Host = testDomain
		response, err := http.DefaultTransport.RoundTrip(request)
		if err != nil {
			return err
		}
		defer response.Body.Close()
		body, _ := io.ReadAll(response.Body)
		name, thumbprint, _ := strings.Cut(string(body), ".")
		if response.StatusCode != 200 || name != token || len(thumbprint) != 43 {
			return fmt.Errorf("http-01 trả về %d %q", response.StatusCode, body)
		}
		return nil
	}
	conn, err := tls.Dial("tcp", ca.secure, &tls.Config{ServerName: testDomain, NextProtos: []string{acme.ALPNProto}, InsecureSkipVerify: true})
	if err != nil {
		return err
	}
	defer conn.Close()
	state := conn.ConnectionState()
	leaf := state.PeerCertificates[0]
	proof := slices.ContainsFunc(leaf.Extensions, func(extension pkix.Extension) bool {
		return extension.Critical && extension.Id.String() == "1.3.6.1.5.5.7.1.31"
	})
	if state.NegotiatedProtocol != acme.ALPNProto || !proof || !slices.Equal(leaf.DNSNames, []string{testDomain}) {
		return errors.New("tls-alpn-01 trả về chứng chỉ sai")
	}
	return nil
}

func (ca *fakeCA) issue(encoded string) ([]byte, error) {
	der, err := base64.RawURLEncoding.DecodeString(encoded)
	if err != nil {
		return nil, err
	}
	request, err := x509.ParseCertificateRequest(der)
	if err != nil {
		return nil, err
	}
	if !slices.Equal(request.DNSNames, []string{testDomain}) {
		return nil, fmt.Errorf("tên trong CSR: %v", request.DNSNames)
	}
	serial, _ := rand.Int(rand.Reader, big.NewInt(1<<62))
	lifetime := 90 * 24 * time.Hour
	if ca.first > 0 {
		lifetime, ca.first = ca.first, 0
	}
	leaf, err := x509.CreateCertificate(rand.Reader, &x509.Certificate{
		SerialNumber: serial,
		DNSNames:     request.DNSNames,
		NotBefore:    time.Now().Add(-3 * time.Hour),
		NotAfter:     time.Now().Add(lifetime),
		KeyUsage:     x509.KeyUsageDigitalSignature,
		ExtKeyUsage:  []x509.ExtKeyUsage{x509.ExtKeyUsageServerAuth},
	}, ca.root, request.PublicKey, ca.key)
	if err != nil {
		return nil, err
	}
	return append(pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: leaf}), pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: ca.root.Raw})...), nil
}

func startSecureRelay(t *testing.T, ca *fakeCA, change func(*webOptions)) (*relay, string, *logBook) {
	t.Helper()
	r, tcp, book := startRelay(t)
	options := webOptions{domain: testDomain, cache: filepath.Join(t.TempDir(), "certs"), dir: t.TempDir(), bind: "127.0.0.1", directory: ca.server.URL + "/dir", limits: defaultSocketLimits}
	writeFile(t, options.dir, "index.html", "trang chủ")
	if change != nil {
		change(&options)
	}
	if err := options.check(defaultPort); err != nil {
		t.Fatal(err)
	}
	web := r.startWeb(options)
	ca.secure = web.listeners[0].Addr().String()
	ca.plain = web.listeners[1].Addr().String()
	if !ca.slow {
		close(ca.ready)
	}
	return r, tcp, book
}

func (ca *fakeCA) config(protocols ...string) *tls.Config {
	return &tls.Config{ServerName: testDomain, RootCAs: ca.pool, NextProtos: protocols}
}

func (ca *fakeCA) get(t *testing.T, target, host string) (*http.Response, string) {
	t.Helper()
	transport := &http.Transport{
		ForceAttemptHTTP2: true,
		TLSClientConfig:   ca.config(),
		DialContext: func(ctx context.Context, network, address string) (net.Conn, error) {
			if strings.HasSuffix(address, ":80") {
				return net.Dial("tcp", ca.plain)
			}
			return net.Dial("tcp", ca.secure)
		},
	}
	defer transport.CloseIdleConnections()
	request, err := http.NewRequest("GET", target, nil)
	if err != nil {
		t.Fatal(err)
	}
	if host != "" {
		request.Host = host
	}
	response, err := transport.RoundTrip(request)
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

func (ca *fakeCA) socket(t *testing.T, header http.Header) *testSocket {
	t.Helper()
	conn := tls.Client(dialTCP(t, ca.secure), ca.config("http/1.1"))
	if err := conn.Handshake(); err != nil {
		t.Fatal(err)
	}
	base := http.Header{"Origin": {"https://" + testDomain}}
	for name, values := range header {
		base[name] = values
	}
	return openSocket(t, conn, testDomain, base)
}

func TestSecureSite(t *testing.T) {
	t.Parallel()
	ca := newFakeCA(t)
	cache := filepath.Join(t.TempDir(), "kho")
	_, tcp, book := startSecureRelay(t, ca, func(o *webOptions) { o.cache, o.email = cache, "toi@example.com" })
	book.waitFor(t, "Đã có chứng chỉ HTTPS cho "+testDomain)
	ca.mu.Lock()
	if !slices.Equal(ca.tried, []string{"tls-alpn-01"}) || !slices.Equal(ca.contact, []string{"mailto:toi@example.com"}) {
		t.Fatalf("thử thách %v, liên hệ %v", ca.tried, ca.contact)
	}
	ca.mu.Unlock()
	for _, name := range []string{"acme_account+key", testDomain} {
		if _, err := os.Stat(filepath.Join(cache, name)); err != nil {
			t.Fatal(err)
		}
	}

	response, body := ca.get(t, "https://"+testDomain+"/", "")
	if response.StatusCode != 200 || body != "trang chủ" || response.ProtoMajor != 2 {
		t.Fatalf("HTTPS trả về %s %d %q", response.Proto, response.StatusCode, body)
	}
	if got := response.Header.Get("Strict-Transport-Security"); got != "max-age=31536000" {
		t.Fatalf("HSTS = %q", got)
	}
	checkSafeHeaders(t, response.Header)
	if response, _ := ca.get(t, "https://"+testDomain+"/ws", ""); response.StatusCode != 426 || response.Header.Get("Upgrade") != "" || response.Header.Get("Connection") != "" {
		t.Fatalf("/ws qua HTTP/2 trả về %d %v", response.StatusCode, response.Header)
	}
	if response, _ := ca.get(t, "https://"+testDomain+"/", "khac.test"); response.StatusCode != 421 {
		t.Fatalf("Host lạ trả về %d", response.StatusCode)
	}
	if response, _ := ca.get(t, "https://"+testDomain+"/", testDomain+":443"); response.StatusCode != 200 {
		t.Fatalf("Host kèm cổng 443 trả về %d", response.StatusCode)
	}
	for _, host := range []string{testDomain, "203.0.113.4", "evil.example"} {
		response, _ := ca.get(t, "http://"+testDomain+"/a%20b?x=1", host)
		if response.StatusCode != 301 || response.Header.Get("Location") != "https://"+testDomain+"/a%20b?x=1" {
			t.Fatalf("cổng 80 trả về %d %q", response.StatusCode, response.Header.Get("Location"))
		}
	}
	if response, _ := ca.get(t, "http://"+testDomain+"/.well-known/acme-challenge/la", ""); response.StatusCode != 404 {
		t.Fatalf("mã thử thách lạ trả về %d", response.StatusCode)
	}
	for target, want := range map[string]string{"//evil.example/x": "//evil.example/x", "http:.evil.example/x": "/", "http://evil.example/y?z": "/y?z", "*": "/"} {
		conn := dialTCP(t, ca.plain)
		mustWrite(t, conn, "GET "+target+" HTTP/1.1\r\nHost: "+testDomain+"\r\n\r\n")
		response, err := http.ReadResponse(bufio.NewReader(conn), nil)
		if err != nil || response.StatusCode != 301 || response.Header.Get("Location") != "https://"+testDomain+want {
			t.Fatalf("cổng 80 với %q trả về %v %v", target, response, err)
		}
	}
	looped, body := fetch(t, "GET", "http://"+ca.plain+"/", http.Header{"X-Forwarded-Proto": {"https"}})
	if looped.StatusCode != 503 || !strings.Contains(body, "đám mây màu xám") || looped.Header.Get("Location") != "" {
		t.Fatalf("Cloudflare chuyển về HTTP phải được báo, không được lặp vô tận: %d %s", looped.StatusCode, body)
	}
	checkSafeHeaders(t, looped.Header)

	for name, config := range map[string]*tls.Config{
		"tên lạ":    {ServerName: "khac.test", InsecureSkipVerify: true},
		"không tên": {InsecureSkipVerify: true},
		"TLS 1.1":   {ServerName: testDomain, InsecureSkipVerify: true, MinVersion: tls.VersionTLS10, MaxVersion: tls.VersionTLS11},
	} {
		if conn, err := tls.Dial("tcp", ca.secure, config); err == nil {
			_ = conn.Close()
			t.Fatalf("%s vẫn bắt tay TLS được", name)
		}
	}
	if orders := ca.count(); orders != 1 {
		t.Fatalf("xin chứng chỉ %d lần", orders)
	}

	for origin, want := range map[string]string{"https://" + testDomain: "101", "http://" + testDomain: "403", "https://evil.example": "403"} {
		if socket := ca.socket(t, http.Header{"Origin": {origin}}); !strings.HasPrefix(socket.status, want) {
			t.Fatalf("Origin %s trả về %s", origin, socket.status)
		}
	}
	host := registerHost(t, tcp, "909090909")
	viewer := ca.socket(t, nil)
	viewer.line("CONN 909090909")
	token, remote := host.nextCall()
	if remote != viewer.conn.LocalAddr().String() {
		t.Fatalf("địa chỉ qua TLS: %s", remote)
	}
	stream := host.accept(token)
	if reply := viewer.readLine(); reply != "OK" {
		t.Fatalf("CONN trả về %q", reply)
	}
	up, down := randomBytes(t, 4<<20), randomBytes(t, 6<<20)
	go func() {
		for rest := up; len(rest) > 0; {
			size := min(90001, len(rest))
			if _, err := viewer.conn.Write(frameOf(finalBit|opBinary, true, rest[:size])); err != nil {
				return
			}
			rest = rest[size:]
		}
	}()
	go func() { _, _ = stream.Write(down) }()
	upDone := make(chan bool, 1)
	go func() {
		got := make([]byte, len(up))
		_, err := io.ReadFull(stream, got)
		upDone <- err == nil && bytes.Equal(got, up)
	}()
	got := make([]byte, len(down))
	if _, err := io.ReadFull(viewer, got); err != nil || !bytes.Equal(got, down) {
		t.Fatalf("chiều xuống qua TLS sai: %v", err)
	}
	if !<-upDone {
		t.Fatal("chiều lên qua TLS sai")
	}
	_ = stream.Close()
	viewer.expectClose(closeNormal)
	viewer.raw(frameOf(finalBit|opClose, true, closePayload(1000, "")))
	viewer.expectEnd()

	again := newFakeCA(t)
	again.pool, again.key = ca.pool, ca.key
	_, _, second := startSecureRelay(t, again, func(o *webOptions) { o.cache = cache })
	second.waitFor(t, "Đã có chứng chỉ HTTPS cho "+testDomain)
	if response, body := again.get(t, "https://"+testDomain+"/", ""); response.StatusCode != 200 || body != "trang chủ" {
		t.Fatalf("khởi động lại trả về %d %q", response.StatusCode, body)
	}
	if orders := again.count(); orders != 0 {
		t.Fatalf("khởi động lại vẫn xin chứng chỉ mới %d lần", orders)
	}
}

func TestCertificateByPort80(t *testing.T) {
	t.Parallel()
	ca := newFakeCA(t)
	ca.offer = []string{"dns-01", "http-01"}
	_, _, book := startSecureRelay(t, ca, nil)
	book.waitFor(t, "Đã có chứng chỉ HTTPS cho "+testDomain)
	if response, _ := ca.get(t, "https://"+testDomain+"/", ""); response.StatusCode != 200 {
		t.Fatalf("trả về %d", response.StatusCode)
	}
	if !slices.Equal(ca.tried, []string{"http-01"}) {
		t.Fatalf("thử thách %v", ca.tried)
	}
}

func TestCertificateRefused(t *testing.T) {
	t.Parallel()
	ca := newFakeCA(t)
	ca.refusal = "DNS problem: NXDOMAIN looking up A for relay.test\r\nchèn dòng"
	_, tcp, book := startSecureRelay(t, ca, nil)
	book.waitFor(t, "Chưa lấy được chứng chỉ HTTPS cho "+testDomain+", sẽ thử lại sau 5 phút")
	if !strings.Contains(book.String(), "Let's Encrypt báo: DNS problem: NXDOMAIN looking up A for relay.test??chèn dòng\n") {
		t.Fatalf("nhật ký thiếu lý do: %s", book)
	}
	orders := ca.count()
	for i := 0; i < 5; i++ {
		started := time.Now()
		if conn, err := tls.Dial("tcp", ca.secure, ca.config()); err == nil {
			_ = conn.Close()
			t.Fatal("không có chứng chỉ mà vẫn bắt tay được")
		}
		if spent := time.Since(started); spent > time.Second {
			t.Fatalf("từ chối chậm: %v", spent)
		}
	}
	if now := ca.count(); now != orders {
		t.Fatalf("trong lúc chờ vẫn xin thêm %d lần", now-orders)
	}
	if reply := ask(t, tcp, "STAT"); reply != "STAT" {
		t.Fatalf("máy chủ trung gian phải chạy khi chưa có chứng chỉ: %q", reply)
	}
}

func TestCertificateBackoff(t *testing.T) {
	t.Parallel()
	r := newRelay()
	book := &logBook{}
	r.output = book
	keeper := newCertKeeper(r, webOptions{domain: testDomain, cache: t.TempDir()})
	calls := 0
	keeper.issue = func(hello *tls.ClientHelloInfo) (*tls.Certificate, error) {
		calls++
		if hello.ServerName != testDomain {
			t.Fatalf("xin chứng chỉ cho %q", hello.ServerName)
		}
		return nil, fmt.Errorf("lỗi %d", calls)
	}
	for i, want := range []string{"5 phút", "15 phút", "30 phút", "60 phút", "2 giờ", "4 giờ", "6 giờ", "6 giờ"} {
		if keeper.obtain() {
			t.Fatal("xin lỗi mà vẫn báo thành công")
		}
		if text := fmt.Sprintf("sẽ thử lại sau %s hoặc ngay khi bản ghi DNS thay đổi", want); strings.Count(book.String(), "\n") != i+1 || !strings.Contains(book.String(), text) || !strings.HasSuffix(book.String(), fmt.Sprintf("báo: lỗi %d\n", i+1)) {
			t.Fatalf("lần %d thiếu %q: %s", i+1, text, book)
		}
	}
	if delay := keeper.delay(); delay < 5*time.Hour {
		t.Fatalf("phải chờ theo lịch, còn %v", delay)
	}
	keeper.urgent = true
	if delay := keeper.delay(); delay <= 0 || delay > certAttemptGap {
		t.Fatalf("khi DNS đổi phải thử lại ngay sau %v, còn %v", certAttemptGap, delay)
	}
	keeper.urgent = false
	if keeper.hurry() {
		t.Fatal("vừa hỏng xong thì khách gọi tới không được làm thử lại")
	}
	for ; keeper.tries <= certHurryTries; keeper.tries++ {
		keeper.triedAt, keeper.urgent = time.Now().Add(-certHurryGap), false
		if want := keeper.tries < certHurryTries; keeper.hurry() != want {
			t.Fatalf("sau %d lần hỏng, khách gọi tới phải cho kết quả %v", keeper.tries, want)
		}
	}
}

func TestCertificateBudget(t *testing.T) {
	t.Parallel()
	keeper := newCertKeeper(newRelay(), webOptions{domain: testDomain, cache: t.TempDir()})
	now := time.Now()
	tokens, filled, total := float64(failuresPerHour), now, 0
	var days []time.Time
	for total < 400 {
		if at := keeper.earliest(attemptChallenges); at.After(now) {
			now = at
		}
		for i := 0; i < attemptChallenges; i++ {
			if at := keeper.earliest(1); at.After(now) {
				t.Fatalf("lần thử dở dang bị chặn tới %v", at.Sub(now))
			}
			tokens = min(failuresPerHour, tokens+now.Sub(filled).Minutes()/12)
			filled = now
			if tokens--; tokens < 0 {
				t.Fatalf("vượt giới hạn của Let's Encrypt sau %d lần hỏng", total)
			}
			total++
			days = append(days, now)
			keeper.failures = append(keeper.failures, now)
			if extra := len(keeper.failures) - failuresPerDay; extra > 0 {
				keeper.failures = keeper.failures[extra:]
			}
			now = now.Add(10 * time.Second)
		}
		now = now.Add(certAttemptGap)
	}
	for i := failuresPerDay; i < len(days); i++ {
		if days[i].Sub(days[i-failuresPerDay]) < 24*time.Hour {
			t.Fatalf("quá %d lần hỏng trong một ngày", failuresPerDay)
		}
	}
}

func TestCertificateRateLimited(t *testing.T) {
	t.Parallel()
	ca := newFakeCA(t)
	ca.limited = "7200"
	r, _, book := startSecureRelay(t, ca, nil)
	book.waitFor(t, "sẽ thử lại sau 2 giờ hoặc ngay khi bản ghi DNS thay đổi")
	if !strings.Contains(book.String(), "Let's Encrypt báo: too many failed authorizations (5) for \"relay.test\" in the last 1h0m0s\n") {
		t.Fatalf("nhật ký thiếu lý do: %s", book)
	}
	keeper := r.web.keeper
	if keeper.hurry() || keeper.mayOrder() {
		t.Fatal("phải đợi đúng thời gian Let's Encrypt yêu cầu")
	}
	request, _ := http.NewRequest("POST", ca.server.URL+"/new-order", strings.NewReader("{}"))
	if _, err := keeper.manager.Client.HTTPClient.Do(request); !errors.Is(err, errTooManyTries) {
		t.Fatalf("gia hạn khi đang bị giới hạn: %v", err)
	}
	if orders := ca.count(); orders != 1 {
		t.Fatalf("gửi %d yêu cầu khi đang bị giới hạn", orders)
	}
	for after, want := range map[string]time.Duration{"": time.Hour, "lạ": time.Hour, "0": time.Minute, "-5": time.Minute, "90": 90 * time.Second, "99999999": certMaxBlock, time.Now().Add(3 * time.Hour).UTC().Format(http.TimeFormat): 3 * time.Hour} {
		keeper.block(after, "thử")
		if wait := time.Until(keeper.blocked); wait > want || wait < want-3*time.Second {
			t.Fatalf("Retry-After %q chờ %v, cần %v", after, wait, want)
		}
	}
}

func shake(config *tls.Config) error {
	client, server := net.Pipe()
	defer client.Close()
	defer server.Close()
	_ = client.SetDeadline(time.Now().Add(testWait))
	go func() { _ = tls.Server(server, config).Handshake() }()
	return tls.Client(client, &tls.Config{ServerName: testDomain, InsecureSkipVerify: true}).Handshake()
}

func TestHandshakesDuringFirstIssue(t *testing.T) {
	t.Parallel()
	for round := 0; round < 30; round++ {
		r := newRelay()
		r.output = &logBook{}
		keeper := newCertKeeper(r, webOptions{domain: testDomain, cache: t.TempDir(), directory: "http://127.0.0.1:9/dir"})
		certificate := selfSigned(t)
		var running, calls atomic.Int32
		keeper.issue = func(*tls.ClientHelloInfo) (*tls.Certificate, error) {
			if keeper.available() {
				return certificate, nil
			}
			calls.Add(1)
			if running.Add(1) > 1 {
				t.Error("hai lần xin chứng chỉ đầu tiên chạy cùng lúc làm autocert sập cả máy chủ")
			}
			time.Sleep(3 * time.Millisecond)
			running.Add(-1)
			return certificate, nil
		}
		results := make(chan error, 24)
		for i := 0; i < cap(results); i++ {
			go func() { results <- shake(keeper.tlsConfig()) }()
		}
		keeper.run()
		for i := 0; i < cap(results); i++ {
			if err := <-results; err != nil {
				t.Fatal(err)
			}
		}
		if calls.Load() != 1 {
			t.Fatalf("xin chứng chỉ %d lần", calls.Load())
		}
	}
}

func TestHandshakesWaitForCertificate(t *testing.T) {
	t.Parallel()
	ca := newFakeCA(t)
	ca.slow = true
	r, _, book := startSecureRelay(t, ca, nil)
	waitUntil(t, "bắt đầu xin chứng chỉ", func() bool { return ca.count() > 0 })
	response, body := fetch(t, "GET", "http://"+ca.plain+"/", nil)
	if response.StatusCode != 503 || response.Header.Get("Refresh") != "20" || response.Header.Get("Location") != "" || !strings.Contains(body, "đang xin chứng chỉ bảo mật cho "+testDomain) {
		t.Fatalf("cổng 80 khi chưa có chứng chỉ: %d %v %s", response.StatusCode, response.Header, body)
	}
	const phones = 20
	results := make(chan error, phones)
	for i := 0; i < phones; i++ {
		go func() {
			conn, err := tls.Dial("tcp", ca.secure, ca.config())
			if err == nil {
				_ = conn.Close()
			}
			results <- err
		}()
	}
	waitUntil(t, "mọi điện thoại đang chờ", func() bool {
		total, _ := heldBy(r.web.gate, "")
		return total == phones
	})
	close(ca.ready)
	for i := 0; i < phones; i++ {
		if err := <-results; err != nil {
			t.Fatalf("điện thoại vào lúc đang xin chứng chỉ bị từ chối: %v", err)
		}
	}
	if orders := ca.count(); orders != 1 {
		t.Fatalf("xin chứng chỉ %d lần", orders)
	}
	if response, _ := ca.get(t, "http://"+testDomain+"/", ""); response.StatusCode != 301 {
		t.Fatalf("có chứng chỉ rồi mà cổng 80 trả về %d", response.StatusCode)
	}
	if strings.Count(book.String(), "Đã có chứng chỉ HTTPS") != 1 {
		t.Fatalf("nhật ký: %s", book)
	}
}

func TestVisitorTriggersRetry(t *testing.T) {
	t.Parallel()
	ca := newFakeCA(t)
	ca.refusal = "203.0.113.4: Timeout during connect (likely <firewall> problem)"
	r, _, book := startSecureRelay(t, ca, func(o *webOptions) { o.cache = t.TempDir() })
	book.waitFor(t, "Chưa lấy được chứng chỉ HTTPS")
	keeper := r.web.keeper
	orders := ca.count()
	if _, body := ca.get(t, "http://"+testDomain+"/", ""); !strings.Contains(body, "Let's Encrypt báo: 203.0.113.4: Timeout during connect (likely &lt;firewall&gt; problem)") {
		t.Fatalf("trang chờ thiếu lý do: %s", body)
	}
	keeper.mu.Lock()
	if keeper.urgent {
		t.Fatal("vừa hỏng xong thì chưa được thử lại")
	}
	keeper.triedAt = keeper.triedAt.Add(-2 * certHurryGap)
	keeper.mu.Unlock()
	fixed := make(chan struct{})
	keeper.issue = func(*tls.ClientHelloInfo) (*tls.Certificate, error) {
		<-fixed
		return selfSigned(t), nil
	}
	_, _ = ca.get(t, "http://"+testDomain+"/", "203.0.113.4")
	keeper.mu.Lock()
	if keeper.urgent || keeper.busy {
		t.Fatal("máy quét gọi bằng IP không được làm máy chủ xin chứng chỉ")
	}
	keeper.mu.Unlock()
	result := make(chan error, 1)
	go func() { result <- shake(keeper.tlsConfig()) }()
	waitUntil(t, "có người mở trang thì thử lại ngay", func() bool {
		keeper.mu.Lock()
		defer keeper.mu.Unlock()
		return keeper.busy
	})
	close(fixed)
	if err := <-result; err != nil {
		t.Fatalf("điện thoại gọi lại phải vào được: %v", err)
	}
	if now := ca.count(); now != orders {
		t.Fatalf("xin thêm %d lần", now-orders)
	}
}

func selfSigned(t *testing.T) *tls.Certificate {
	t.Helper()
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	template := &x509.Certificate{SerialNumber: big.NewInt(7), DNSNames: []string{testDomain}, NotBefore: time.Now().Add(-time.Hour), NotAfter: time.Now().Add(time.Hour)}
	der, err := x509.CreateCertificate(rand.Reader, template, template, key.Public(), key)
	if err != nil {
		t.Fatal(err)
	}
	return &tls.Certificate{Certificate: [][]byte{der}, PrivateKey: key, Leaf: template}
}

func TestCertificateFollowsDNS(t *testing.T) {
	t.Parallel()
	r := newRelay()
	book := &logBook{}
	r.output = book
	t.Cleanup(r.shutdown)
	keeper := newCertKeeper(r, webOptions{domain: testDomain, cache: t.TempDir()})
	keeper.poll, keeper.gap = time.Millisecond, time.Millisecond
	var mu sync.Mutex
	answer, calls := "", 0
	change := func(text string) {
		mu.Lock()
		defer mu.Unlock()
		answer = text
	}
	count := func() int {
		mu.Lock()
		defer mu.Unlock()
		return calls
	}
	keeper.lookup = func() (string, bool) {
		mu.Lock()
		defer mu.Unlock()
		return answer, true
	}
	keeper.issue = func(*tls.ClientHelloInfo) (*tls.Certificate, error) {
		mu.Lock()
		defer mu.Unlock()
		calls++
		if answer != "203.0.113.4" {
			return nil, errors.New("sai máy chủ")
		}
		return &tls.Certificate{Leaf: &x509.Certificate{NotAfter: time.Now()}}, nil
	}
	finished := make(chan struct{})
	go func() {
		keeper.run()
		close(finished)
	}()
	steady := func(want int) {
		t.Helper()
		waitUntil(t, fmt.Sprintf("%d lần xin", want), func() bool { return count() == want })
		time.Sleep(60 * time.Millisecond)
		if got := count(); got != want {
			t.Fatalf("xin %d lần, cần %d", got, want)
		}
	}
	book.waitFor(t, "chưa có bản ghi DNS")
	steady(0)
	change("198.51.100.1")
	steady(1)
	change("198.51.100.1 198.51.100.2")
	steady(2)
	change("198.51.100.1")
	steady(2)
	change("203.0.113.4")
	steady(3)
	<-finished
	if strings.Count(book.String(), "chưa có bản ghi DNS") != 1 || !strings.Contains(book.String(), "Đã có chứng chỉ HTTPS") {
		t.Fatalf("nhật ký: %s", book)
	}
}

func TestCertificateRenewal(t *testing.T) {
	t.Parallel()
	ca := newFakeCA(t)
	ca.first = time.Minute
	_, _, book := startSecureRelay(t, ca, nil)
	book.waitFor(t, "Đã có chứng chỉ HTTPS cho "+testDomain)
	waitUntil(t, "chứng chỉ được gia hạn", func() bool {
		conn, err := tls.Dial("tcp", ca.secure, ca.config())
		if err != nil {
			t.Fatal(err)
		}
		defer conn.Close()
		return time.Until(conn.ConnectionState().PeerCertificates[0].NotAfter) > 80*24*time.Hour
	})
	if orders := ca.count(); orders != 2 {
		t.Fatalf("gia hạn cần 2 lần xin, thấy %d", orders)
	}
}

func TestCertificateFolderNotWritable(t *testing.T) {
	t.Parallel()
	ca := newFakeCA(t)
	blocker := filepath.Join(t.TempDir(), "file")
	writeFile(t, filepath.Dir(blocker), "file", "x")
	_, _, book := startSecureRelay(t, ca, func(o *webOptions) { o.cache = filepath.Join(blocker, "certs") })
	book.waitFor(t, "không ghi được vào thư mục chứng chỉ")
	book.waitFor(t, "Chưa lấy được chứng chỉ HTTPS")
	if orders := ca.count(); orders != 0 {
		t.Fatalf("không lưu được mà vẫn xin chứng chỉ %d lần", orders)
	}
}

func fakeIssue(certificate *tls.Certificate) func(*tls.ClientHelloInfo) (*tls.Certificate, error) {
	return func(*tls.ClientHelloInfo) (*tls.Certificate, error) { return certificate, nil }
}
