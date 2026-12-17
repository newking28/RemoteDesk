package main

import (
	"bufio"
	"bytes"
	"context"
	"crypto/tls"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"runtime"
	"strings"
	"testing"
	"time"

	"golang.org/x/net/http2"
	"golang.org/x/net/http2/hpack"
)

type greedyClient struct {
	t      *testing.T
	conn   *tls.Conn
	framer *http2.Framer
	block  bytes.Buffer
	coder  *hpack.Encoder
	next   uint32
	limit  uint32
	status map[uint32]string
}

func openGreedy(t *testing.T, ca *fakeCA, source string) *greedyClient {
	t.Helper()
	conn := tls.Client(dialFrom(t, source, ca.secure), ca.config("h2"))
	if err := conn.Handshake(); err != nil {
		t.Fatal(err)
	}
	if _, err := io.WriteString(conn, http2.ClientPreface); err != nil {
		t.Fatal(err)
	}
	client := &greedyClient{t: t, conn: conn, framer: http2.NewFramer(conn, conn), next: 1, status: make(map[uint32]string)}
	client.coder = hpack.NewEncoder(&client.block)
	client.framer.ReadMetaHeaders = hpack.NewDecoder(4096, nil)
	if err := client.framer.WriteSettings(http2.Setting{ID: http2.SettingInitialWindowSize, Val: 0}); err != nil {
		t.Fatal(err)
	}
	for client.limit == 0 {
		client.readFrame()
	}
	return client
}

func (c *greedyClient) readFrame() {
	c.t.Helper()
	frame, err := c.framer.ReadFrame()
	if err != nil {
		c.t.Fatal(err)
	}
	switch frame := frame.(type) {
	case *http2.SettingsFrame:
		if frame.IsAck() {
			return
		}
		c.limit, _ = frame.Value(http2.SettingMaxConcurrentStreams)
		if err := c.framer.WriteSettingsAck(); err != nil {
			c.t.Fatal(err)
		}
	case *http2.MetaHeadersFrame:
		c.status[frame.StreamID] = frame.PseudoValue("status")
	case *http2.GoAwayFrame:
		c.t.Fatalf("máy chủ đóng kết nối: %v", frame.ErrCode)
	}
}

func (c *greedyClient) ask(target string) uint32 {
	c.t.Helper()
	c.block.Reset()
	for _, field := range [][2]string{{":method", "GET"}, {":scheme", "https"}, {":authority", testDomain}, {":path", target}} {
		_ = c.coder.WriteField(hpack.HeaderField{Name: field[0], Value: field[1]})
	}
	id := c.next
	c.next += 2
	if err := c.framer.WriteHeaders(http2.HeadersFrameParam{StreamID: id, BlockFragment: c.block.Bytes(), EndHeaders: true, EndStream: true}); err != nil {
		c.t.Fatal(err)
	}
	return id
}

func (c *greedyClient) send(target string) {
	c.t.Helper()
	for i := uint32(0); i < c.limit; i++ {
		c.ask(target)
	}
}

func (c *greedyClient) count() (int, int) {
	c.t.Helper()
	for len(c.status) < int(c.next/2) {
		c.readFrame()
	}
	accepted := 0
	for _, status := range c.status {
		if status != "200" && status != "503" {
			c.t.Fatalf("trạng thái lạ %s", status)
		}
		if status == "200" {
			accepted++
		}
	}
	return accepted, len(c.status) - accepted
}

type phone struct {
	client *http.Client
}

func (ca *fakeCA) openPhone(t *testing.T, source string) *phone {
	t.Helper()
	transport := &http.Transport{
		ForceAttemptHTTP2: true,
		TLSClientConfig:   ca.config(),
		DialContext: func(ctx context.Context, network, _ string) (net.Conn, error) {
			dialer := net.Dialer{LocalAddr: &net.TCPAddr{IP: net.ParseIP(source)}}
			return dialer.DialContext(ctx, network, ca.secure)
		},
	}
	t.Cleanup(transport.CloseIdleConnections)
	p := &phone{client: &http.Client{Transport: transport, Timeout: testWait}}
	if err := p.load("/", len("trang chủ")); err != nil {
		t.Fatalf("điện thoại không mở được trang: %v", err)
	}
	return p
}

func (p *phone) load(target string, size int) error {
	response, err := p.client.Get("https://" + testDomain + target)
	if err != nil {
		return err
	}
	defer response.Body.Close()
	body, err := io.ReadAll(response.Body)
	if err == nil && (response.StatusCode != 200 || len(body) != size) {
		err = fmt.Errorf("%s trả về %d, %d byte", target, response.StatusCode, len(body))
	}
	return err
}

func (p *phone) loadFiles(files int) error {
	results := make(chan error, files)
	for i := 0; i < files; i++ {
		go func() { results <- p.load("/app.js", 30000) }()
	}
	var failure error
	for i := 0; i < files; i++ {
		failure = errors.Join(failure, <-results)
	}
	return failure
}

func TestFewAddressesCannotStarveRequests(t *testing.T) {
	ca := newFakeCA(t)
	r, _, book := startSecureRelay(t, ca, func(o *webOptions) {
		writeFile(t, o.dir, "big.js", strings.Repeat("x", 4<<20))
		writeFile(t, o.dir, "app.js", strings.Repeat("y", 30000))
	})
	book.waitFor(t, "Đã có chứng chỉ HTTPS cho "+testDomain)
	for number := 1; number <= 8; number++ {
		for i := 0; i < 16; i++ {
			openGreedy(t, ca, fmt.Sprintf("127.0.3.%d", number)).send("/big.js")
		}
	}
	waitUntil(t, "8 địa chỉ giữ gần hết chỗ", func() bool {
		running, _ := heldBy(r.web.requests, "")
		waiting, _ := heldBy(r.web.queue, "")
		return running > maxRequests*3/4 && waiting > maxQueuedRequests/2
	})
	for i := 0; i < 5; i++ {
		started := time.Now()
		if err := ca.openPhone(t, "127.0.3.99").loadFiles(32); err != nil {
			t.Fatalf("điện thoại khác không tải được trang: %v", err)
		}
		if spent := time.Since(started); spent > 2*time.Second {
			t.Fatalf("điện thoại khác tải trang mất %v", spent)
		}
	}
}

func TestManyPhonesBehindOneAddress(t *testing.T) {
	ca := newFakeCA(t)
	_, _, book := startSecureRelay(t, ca, func(o *webOptions) { writeFile(t, o.dir, "app.js", strings.Repeat("y", 30000)) })
	book.waitFor(t, "Đã có chứng chỉ HTTPS cho "+testDomain)
	var phones []*phone
	for i := 0; i < 30; i++ {
		phones = append(phones, ca.openPhone(t, "127.0.4.1"))
	}
	started := time.Now()
	results := make(chan error, len(phones))
	for _, p := range phones {
		go func() { results <- p.loadFiles(32) }()
	}
	for range phones {
		if err := <-results; err != nil {
			t.Fatalf("30 điện thoại cùng địa chỉ mở trang một lúc: %v", err)
		}
	}
	t.Logf("30 điện thoại sau cùng một địa chỉ tải xong trang trong %v", time.Since(started).Round(time.Millisecond))
}

func TestGreedyStreams(t *testing.T) {
	const most = maxRequests/(requestShare+1) + 1
	ca := newFakeCA(t)
	_, _, book := startSecureRelay(t, ca, func(o *webOptions) {
		o.limits.patience = 2 * time.Second
		writeFile(t, o.dir, "big.js", strings.Repeat("x", 4<<20))
	})
	book.waitFor(t, "Đã có chứng chỉ HTTPS cho "+testDomain)
	var before, after runtime.MemStats
	runtime.GC()
	runtime.ReadMemStats(&before)
	var clients []*greedyClient
	accepted, refused := 0, 0
	for i := 0; i < 40; i++ {
		client := openGreedy(t, ca, "127.0.0.1")
		clients = append(clients, client)
		client.send("/big.js")
	}
	time.Sleep(time.Second)
	runtime.GC()
	runtime.ReadMemStats(&after)
	growth := (int64(after.HeapAlloc) + int64(after.StackInuse) - int64(before.HeapAlloc) - int64(before.StackInuse)) >> 20
	for _, client := range clients {
		yes, no := client.count()
		accepted += yes
		refused += no
	}
	t.Logf("%d luồng được nhận, %d bị từ chối, bộ nhớ tăng %d MB", accepted, refused, growth)
	if accepted != most || refused == 0 || growth > 24 {
		t.Fatalf("một địa chỉ giữ được %d yêu cầu và %d MB", accepted, growth)
	}
	conn := tls.Client(dialTCP(t, ca.secure), ca.config("http/1.1"))
	if _, err := io.WriteString(conn, "GET / HTTP/1.1\r\nHost: "+testDomain+"\r\n\r\n"); err != nil {
		t.Fatal(err)
	}
	if response, err := http.ReadResponse(bufio.NewReader(conn), nil); err != nil || response.StatusCode != 503 || response.ContentLength != 0 {
		t.Fatalf("HTTP/1.1 khi địa chỉ đã hết phần: %v %v", response, err)
	}
	_ = conn.Close()
	for _, client := range clients {
		_ = client.conn.Close()
	}
	waitUntil(t, "phục vụ lại bình thường", func() bool {
		response, _ := ca.get(t, "https://"+testDomain+"/", "")
		return response.StatusCode == http.StatusOK
	})
}
