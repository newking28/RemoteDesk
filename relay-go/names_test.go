package main

import (
	"context"
	"errors"
	"net"
	"strings"
	"sync"
	"testing"
	"time"

	"golang.org/x/net/dns/dnsmessage"
)

type fakeDNS struct {
	address string

	mu     sync.Mutex
	zone   map[string][]string
	header dnsmessage.Header
	mute   bool
	noise  bool
	asked  int
}

func startDNS(t *testing.T, zone map[string][]string) *fakeDNS {
	t.Helper()
	conn, err := net.ListenPacket("udp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = conn.Close() })
	server := &fakeDNS{address: conn.LocalAddr().String(), zone: zone, header: dnsmessage.Header{Authoritative: true}}
	go server.serve(conn)
	return server
}

func (d *fakeDNS) serve(conn net.PacketConn) {
	buffer := make([]byte, 1500)
	for {
		size, peer, err := conn.ReadFrom(buffer)
		if err != nil {
			return
		}
		var query dnsmessage.Message
		if query.Unpack(buffer[:size]) != nil {
			continue
		}
		d.mu.Lock()
		d.asked++
		reply := dnsmessage.Message{Header: d.header, Questions: query.Questions}
		reply.Response, reply.ID = true, query.ID
		question := query.Questions[0]
		values, known := d.zone[strings.TrimSuffix(question.Name.String(), ".")]
		if !known && reply.RCode == dnsmessage.RCodeSuccess {
			reply.RCode = dnsmessage.RCodeNameError
		}
		for _, value := range values {
			head := dnsmessage.ResourceHeader{Name: question.Name, Class: dnsmessage.ClassINET, TTL: 60}
			ip := net.ParseIP(value)
			switch {
			case ip == nil:
				reply.Answers = append(reply.Answers, dnsmessage.Resource{Header: head, Body: &dnsmessage.CNAMEResource{CNAME: dnsmessage.MustNewName(value + ".")}})
			case ip.To4() != nil && question.Type == dnsmessage.TypeA:
				reply.Answers = append(reply.Answers, dnsmessage.Resource{Header: head, Body: &dnsmessage.AResource{A: [4]byte(ip.To4())}})
			case ip.To4() == nil && question.Type == dnsmessage.TypeAAAA:
				reply.Answers = append(reply.Answers, dnsmessage.Resource{Header: head, Body: &dnsmessage.AAAAResource{AAAA: [16]byte(ip)}})
			}
		}
		packet, err := reply.Pack()
		mute, noise := d.mute, d.noise
		d.mu.Unlock()
		if err != nil || mute {
			continue
		}
		if noise {
			_, _ = conn.WriteTo([]byte("rác"), peer)
			wrong := append([]byte{packet[0] + 1}, packet[1:]...)
			_, _ = conn.WriteTo(wrong, peer)
		}
		_, _ = conn.WriteTo(packet, peer)
	}
}

func TestNameFinder(t *testing.T) {
	t.Parallel()
	const domain = "relay.example.com"
	zone := map[string][]string{
		"relay.example.com":  {"203.0.113.4", "2001:db8::4", "203.0.113.2"},
		"parked.example.com": {},
		"alias.example.com":  {"host.cdn.test"},
		"near.example.com":   {"relay2.example.com", "203.0.113.9"},
	}
	system := func(answers map[string][]string) func(context.Context, string) ([]string, error) {
		return func(_ context.Context, name string) ([]string, error) {
			if found := answers[name]; len(found) > 0 {
				return append([]string(nil), found...), nil
			}
			return nil, errors.New("no such host")
		}
	}
	good := startDNS(t, zone)
	noisy := startDNS(t, zone)
	noisy.noise = true
	refusing := startDNS(t, zone)
	refusing.header = dnsmessage.Header{RCode: dnsmessage.RCodeRefused}
	copied := startDNS(t, zone)
	copied.header = dnsmessage.Header{RecursionAvailable: true}
	hosts := map[string][]string{domain: {"127.0.1.1"}, "host.cdn.test": {"198.51.100.2", "::1", "198.51.100.1", "198.51.100.2"}}
	cached := map[string][]string{domain: {"198.51.100.9"}}
	for _, item := range []struct {
		name    string
		domain  string
		servers map[string][]string
		system  map[string][]string
		want    string
		certain bool
	}{
		{"hỏi thẳng máy chủ DNS của tên miền", domain, map[string][]string{"example.com": {good.address}}, cached, "2001:db8::4 203.0.113.2 203.0.113.4", true},
		{"tên miền con có vùng riêng", domain, map[string][]string{domain: {good.address}, "example.com": {refusing.address}}, nil, "2001:db8::4 203.0.113.2 203.0.113.4", true},
		{"VPS trùng tên với tên miền", domain, map[string][]string{"example.com": {good.address}}, hosts, "2001:db8::4 203.0.113.2 203.0.113.4", true},
		{"chưa có bản ghi dù hosts có tên", "moi.example.com", map[string][]string{"example.com": {good.address}}, map[string][]string{"moi.example.com": {"127.0.1.1"}}, "", true},
		{"tên có nhưng không có địa chỉ", "parked.example.com", map[string][]string{"example.com": {good.address}}, nil, "", true},
		{"bí danh sang nơi khác", "alias.example.com", map[string][]string{"example.com": {good.address}}, hosts, "198.51.100.1 198.51.100.2", true},
		{"bí danh kèm địa chỉ", "near.example.com", map[string][]string{"example.com": {good.address}}, nil, "203.0.113.9", true},
		{"bí danh không tra được", "alias.example.com", map[string][]string{"example.com": {good.address}}, nil, "", false},
		{"gói lạ chen vào", domain, map[string][]string{"example.com": {noisy.address}}, nil, "2001:db8::4 203.0.113.2 203.0.113.4", true},
		{"máy chủ đầu từ chối", domain, map[string][]string{"example.com": {refusing.address, good.address}}, nil, "2001:db8::4 203.0.113.2 203.0.113.4", true},
		{"máy chủ không có thẩm quyền", domain, map[string][]string{"example.com": {copied.address}}, cached, "198.51.100.9", false},
		{"không tìm được máy chủ DNS", domain, nil, cached, "198.51.100.9", false},
		{"chỉ có địa chỉ nội bộ", domain, nil, hosts, "", false},
		{"mất mạng", domain, nil, nil, "", false},
	} {
		t.Run(item.name, func(t *testing.T) {
			finder := &nameFinder{
				servers: func(_ context.Context, zone string) ([]string, error) { return item.servers[zone], nil },
				system:  system(item.system),
			}
			found, certain := finder.find(context.Background(), item.domain)
			if got := strings.Join(found, " "); got != item.want || certain != item.certain {
				t.Fatalf("được %q %v, cần %q %v", got, certain, item.want, item.certain)
			}
		})
	}
}

func TestNameFinderSilentServers(t *testing.T) {
	t.Parallel()
	silent := startDNS(t, nil)
	silent.mute = true
	finder := &nameFinder{
		servers: func(context.Context, string) ([]string, error) {
			return []string{silent.address, silent.address, silent.address, silent.address, silent.address}, nil
		},
		system: func(context.Context, string) ([]string, error) { return []string{"203.0.113.4"}, nil },
	}
	started := time.Now()
	found, certain := finder.find(context.Background(), "relay.example.com")
	if strings.Join(found, " ") != "203.0.113.4" || certain {
		t.Fatalf("máy chủ DNS im lặng: %v %v", found, certain)
	}
	if spent := time.Since(started); spent > 3*nameQueryTimeout+2*time.Second || silent.asked != maxNameServers {
		t.Fatalf("hỏi %d lần trong %v", silent.asked, spent)
	}
}

func TestDNSAddedLater(t *testing.T) {
	t.Parallel()
	server := startDNS(t, map[string][]string{})
	r := newRelay()
	book := &logBook{}
	r.output = book
	t.Cleanup(r.shutdown)
	keeper := newCertKeeper(r, webOptions{domain: testDomain, cache: t.TempDir()})
	keeper.poll, keeper.gap = 20*time.Millisecond, time.Millisecond
	finder := &nameFinder{
		servers: func(context.Context, string) ([]string, error) { return []string{server.address}, nil },
		system: func(context.Context, string) ([]string, error) {
			return nil, errors.New("no such host (đã nhớ từ trước)")
		},
	}
	keeper.lookup = func() (string, bool) {
		found, certain := finder.find(context.Background(), testDomain)
		return strings.Join(found, " "), certain
	}
	certificate := selfSigned(t)
	keeper.issue = fakeIssue(certificate)
	finished := make(chan struct{})
	go func() {
		keeper.run()
		close(finished)
	}()
	book.waitFor(t, "chưa có bản ghi DNS")
	if shake(keeper.tlsConfig()) == nil {
		t.Fatal("chưa có DNS mà đã có chứng chỉ")
	}
	time.Sleep(100 * time.Millisecond)
	if strings.Contains(book.String(), "Chưa lấy được") {
		t.Fatalf("không được thử khi chắc chắn chưa có DNS: %s", book)
	}
	server.mu.Lock()
	server.zone = map[string][]string{testDomain: {"203.0.113.4"}}
	server.mu.Unlock()
	select {
	case <-finished:
	case <-time.After(testWait):
		t.Fatal("DNS đã có mà máy chủ vẫn chờ vì tin câu trả lời cũ")
	}
	if !strings.Contains(book.String(), "Tên miền "+testDomain+" đang trỏ về 203.0.113.4\n") {
		t.Fatalf("nhật ký: %s", book)
	}
}
