package main

import (
	"bytes"
	"context"
	"crypto/tls"
	"encoding/json"
	"errors"
	"io"
	"net/http"
	"os"
	"path"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"time"

	"golang.org/x/crypto/acme"
	"golang.org/x/crypto/acme/autocert"
)

const (
	certNamePoll      = 75 * time.Second
	certNameTimeout   = 15 * time.Second
	certHandshakeWait = 8 * time.Second
	certAttemptGap    = 65 * time.Second
	certHurryGap      = 5 * time.Minute
	certHurryTries    = 12
	certMaxBlock      = 7 * 24 * time.Hour
	certPageRefresh   = "20"
	acmeTimeout       = time.Minute
	acmeRetries       = 6
	acmeBodyLimit     = 1 << 20
	maxCertErrorRunes = 1000
	attemptChallenges = 2
	failuresPerHour   = 5
	failuresPerDay    = 30
)

var (
	errUnknownDomain = errors.New("tên miền không được phục vụ ở đây")
	errNoCertificate = errors.New("chưa có chứng chỉ HTTPS")
	errTooManyTries  = errors.New("đã thử quá nhiều lần, tạm dừng để không bị Let's Encrypt khóa")
	certRetryDelays  = []time.Duration{5 * time.Minute, 15 * time.Minute, 30 * time.Minute, time.Hour, 2 * time.Hour, 4 * time.Hour, 6 * time.Hour}
)

type certKeeper struct {
	relay   *relay
	domain  string
	cache   string
	manager *autocert.Manager
	issue   func(*tls.ClientHelloInfo) (*tls.Certificate, error)
	lookup  func() (string, bool)
	poll    time.Duration
	gap     time.Duration
	ready   chan struct{}
	wake    chan struct{}

	mu       sync.Mutex
	busy     bool
	absent   bool
	urgent   bool
	tries    int
	triedAt  time.Time
	nextTry  time.Time
	blocked  time.Time
	failures []time.Time
	counted  map[string]bool
	detail   string
	trouble  string
}

func newCertKeeper(r *relay, options webOptions) *certKeeper {
	keeper := &certKeeper{
		relay:   r,
		domain:  options.domain,
		cache:   options.cache,
		poll:    certNamePoll,
		gap:     certAttemptGap,
		ready:   make(chan struct{}),
		wake:    make(chan struct{}, 1),
		counted: make(map[string]bool),
	}
	keeper.lookup = keeper.resolve
	directory := autocert.DefaultACMEDirectory
	if options.directory != "" {
		directory = options.directory
		keeper.lookup = func() (string, bool) { return options.domain, true }
	}
	keeper.manager = &autocert.Manager{
		Prompt:     autocert.AcceptTOS,
		Cache:      autocert.DirCache(options.cache),
		HostPolicy: autocert.HostWhitelist(options.domain),
		Email:      options.email,
		Client: &acme.Client{
			DirectoryURL: directory,
			HTTPClient:   &http.Client{Transport: &acmeTransport{keeper}, Timeout: acmeTimeout},
			RetryBackoff: acmeBackoff,
		},
	}
	keeper.issue = keeper.manager.GetCertificate
	return keeper
}

func acmeBackoff(tries int, _ *http.Request, response *http.Response) time.Duration {
	if response.StatusCode == http.StatusTooManyRequests || tries > acmeRetries {
		return 0
	}
	return time.Duration(tries) * time.Second
}

func (k *certKeeper) tlsConfig() *tls.Config {
	return &tls.Config{
		MinVersion:     tls.VersionTLS12,
		GetCertificate: k.get,
		NextProtos:     []string{"h2", "http/1.1", acme.ALPNProto},
	}
}

func (k *certKeeper) get(hello *tls.ClientHelloInfo) (*tls.Certificate, error) {
	if !strings.EqualFold(strings.TrimSuffix(hello.ServerName, "."), k.domain) {
		return nil, errUnknownDomain
	}
	if len(hello.SupportedProtos) == 1 && hello.SupportedProtos[0] == acme.ALPNProto {
		return k.issue(hello)
	}
	if !k.available() {
		if !k.hurry() {
			return nil, errNoCertificate
		}
		limit := time.NewTimer(certHandshakeWait)
		defer limit.Stop()
		select {
		case <-k.ready:
		case <-limit.C:
			return nil, errNoCertificate
		case <-hello.Context().Done():
			return nil, errNoCertificate
		}
	}
	return k.issue(k.request())
}

func (k *certKeeper) request() *tls.ClientHelloInfo {
	return &tls.ClientHelloInfo{
		ServerName:   k.domain,
		CipherSuites: []uint16{tls.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256},
	}
}

func (k *certKeeper) available() bool {
	select {
	case <-k.ready:
		return true
	default:
		return false
	}
}

func (k *certKeeper) hurry() bool {
	k.mu.Lock()
	defer k.mu.Unlock()
	if k.busy || k.available() {
		return true
	}
	now := time.Now()
	recent := !k.triedAt.IsZero() && now.Sub(k.triedAt) < certHurryGap
	if k.absent || recent || k.tries >= certHurryTries || now.Before(k.earliest(attemptChallenges)) {
		return false
	}
	if !k.urgent {
		k.urgent = true
		select {
		case k.wake <- struct{}{}:
		default:
		}
	}
	return true
}

func (k *certKeeper) earliest(challenges int) time.Time {
	at := k.blocked
	for _, rule := range []struct {
		count int
		span  time.Duration
	}{{failuresPerHour, time.Hour}, {failuresPerDay, 24 * time.Hour}} {
		if old := len(k.failures) - 1 - rule.count + challenges; old >= 0 {
			if free := k.failures[old].Add(rule.span); free.After(at) {
				at = free
			}
		}
	}
	return at
}

func (k *certKeeper) run() {
	if err := k.checkCache(); err != nil {
		k.relay.logf("Lỗi: không ghi được vào thư mục chứng chỉ %s: %v", k.cache, err)
	}
	if _, err := os.Stat(filepath.Join(k.cache, k.domain)); err == nil && k.obtain() {
		return
	}
	seen := make(map[string]bool)
	for {
		addresses, certain := k.lookup()
		fresh, absent := !seen[addresses], addresses == "" && certain
		if fresh {
			seen[addresses] = true
			k.report(addresses, certain)
		}
		k.mu.Lock()
		k.absent = absent
		k.urgent = k.urgent || fresh
		k.mu.Unlock()
		wait := k.poll
		if !absent {
			delay := k.delay()
			if delay <= 0 {
				if k.obtain() {
					return
				}
				delay = k.delay()
			}
			wait = min(wait, max(delay, time.Millisecond))
		}
		select {
		case <-k.relay.done:
			return
		case <-k.wake:
		case <-time.After(wait):
		}
	}
}

func (k *certKeeper) report(addresses string, certain bool) {
	switch {
	case addresses != "":
		k.relay.logf("Tên miền %s đang trỏ về %s", k.domain, addresses)
	case certain:
		k.relay.logf("Tên miền %s chưa có bản ghi DNS. Hãy thêm bản ghi A trỏ về IP của máy chủ này, chứng chỉ HTTPS sẽ tự được cấp sau đó", k.domain)
	default:
		k.relay.logf("Máy chủ này chưa tra được bản ghi DNS của %s", k.domain)
	}
}

func (k *certKeeper) delay() time.Duration {
	k.mu.Lock()
	defer k.mu.Unlock()
	at := k.earliest(attemptChallenges)
	if !k.triedAt.IsZero() && k.triedAt.Add(k.gap).After(at) {
		at = k.triedAt.Add(k.gap)
	}
	if !k.urgent && k.nextTry.After(at) {
		at = k.nextTry
	}
	return time.Until(at)
}

func (k *certKeeper) obtain() bool {
	k.mu.Lock()
	k.busy, k.urgent, k.detail = true, false, ""
	k.mu.Unlock()
	certificate, err := k.issue(k.request())
	k.mu.Lock()
	defer k.mu.Unlock()
	k.busy = false
	k.triedAt = time.Now()
	if err == nil {
		k.trouble, k.failures, k.counted = "", nil, make(map[string]bool)
		if certificate.Leaf != nil {
			k.relay.logf("Đã có chứng chỉ HTTPS cho %s, hạn đến %s, tự gia hạn trước khi hết hạn", k.domain, certificate.Leaf.NotAfter.Local().Format("02/01/2006"))
		}
		close(k.ready)
		return true
	}
	delay := certRetryDelays[min(k.tries, len(certRetryDelays)-1)]
	k.tries++
	if free := k.earliest(attemptChallenges); free.After(k.triedAt.Add(delay)) {
		delay = free.Sub(k.triedAt)
	}
	k.nextTry = k.triedAt.Add(delay)
	reason := err.Error()
	if k.detail != "" {
		reason = k.detail
	}
	k.trouble = printable(reason, maxCertErrorRunes)
	k.relay.logf("Chưa lấy được chứng chỉ HTTPS cho %s, sẽ thử lại sau %s hoặc ngay khi bản ghi DNS thay đổi. Kiểm tra tên miền đã trỏ về máy chủ này và cổng 80, 443 đã mở. Let's Encrypt báo: %s", k.domain, spellDuration(delay), k.trouble)
	return false
}

func spellDuration(d time.Duration) string {
	minutes := int((d + time.Minute - 1) / time.Minute)
	if minutes < 120 {
		return strconv.Itoa(minutes) + " phút"
	}
	return strconv.Itoa((minutes+30)/60) + " giờ"
}

func (k *certKeeper) reason() string {
	k.mu.Lock()
	defer k.mu.Unlock()
	return k.trouble
}

func (k *certKeeper) resolve() (string, bool) {
	ctx, cancel := context.WithTimeout(context.Background(), certNameTimeout)
	defer cancel()
	addresses, certain := newNameFinder().find(ctx, k.domain)
	return strings.Join(addresses, " "), certain
}

func (k *certKeeper) checkCache() error {
	if err := os.MkdirAll(k.cache, 0o700); err != nil {
		return err
	}
	probe, err := os.CreateTemp(k.cache, "probe")
	if err != nil {
		return err
	}
	_ = probe.Close()
	return os.Remove(probe.Name())
}

type acmeTransport struct {
	keeper *certKeeper
}

func (t *acmeTransport) RoundTrip(request *http.Request) (*http.Response, error) {
	keeper := t.keeper
	if path.Base(request.URL.Path) == "new-order" && !keeper.mayOrder() {
		if request.Body != nil {
			_ = request.Body.Close()
		}
		return nil, errTooManyTries
	}
	response, err := http.DefaultTransport.RoundTrip(request)
	if err != nil {
		keeper.note(err.Error())
		return nil, err
	}
	if !strings.Contains(response.Header.Get("Content-Type"), "json") {
		return response, nil
	}
	body, err := io.ReadAll(io.LimitReader(response.Body, acmeBodyLimit))
	_ = response.Body.Close()
	if err != nil {
		return nil, err
	}
	response.Body = io.NopCloser(bytes.NewReader(body))
	var answer struct {
		Status     any
		Detail     string
		Challenges []struct {
			Error struct{ Detail string }
		}
	}
	if json.Unmarshal(body, &answer) != nil {
		return response, nil
	}
	if response.StatusCode == http.StatusTooManyRequests {
		keeper.block(response.Header.Get("Retry-After"), answer.Detail)
	}
	if answer.Status == acme.StatusInvalid {
		for _, challenge := range answer.Challenges {
			if challenge.Error.Detail != "" {
				keeper.refuse(request.URL.String(), challenge.Error.Detail)
				break
			}
		}
	}
	return response, nil
}

func (k *certKeeper) mayOrder() bool {
	k.mu.Lock()
	defer k.mu.Unlock()
	return !time.Now().Before(k.earliest(1))
}

func (k *certKeeper) block(after, detail string) {
	wait := time.Hour
	if seconds, err := strconv.Atoi(after); err == nil {
		wait = time.Duration(seconds) * time.Second
	} else if at, err := http.ParseTime(after); err == nil {
		wait = time.Until(at)
	}
	wait = min(max(wait, time.Minute), certMaxBlock)
	k.mu.Lock()
	k.blocked = time.Now().Add(wait)
	k.mu.Unlock()
	k.note(detail)
}

func (k *certKeeper) refuse(authorization, detail string) {
	k.mu.Lock()
	again := k.counted[authorization]
	if !again {
		k.counted[authorization] = true
		k.failures = append(k.failures, time.Now())
		if extra := len(k.failures) - failuresPerDay; extra > 0 {
			k.failures = append(k.failures[:0], k.failures[extra:]...)
		}
	}
	k.mu.Unlock()
	if !again {
		k.note(detail)
	}
}

func (k *certKeeper) note(detail string) {
	k.mu.Lock()
	k.detail = detail
	k.mu.Unlock()
	if k.available() {
		k.relay.logf("Chưa gia hạn được chứng chỉ HTTPS cho %s. Let's Encrypt báo: %s", k.domain, printable(detail, maxCertErrorRunes))
	}
}
