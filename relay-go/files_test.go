package main

import (
	"bytes"
	"compress/gzip"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"testing"
	"time"
)

func unpack(t *testing.T, body string) string {
	t.Helper()
	reader, err := gzip.NewReader(strings.NewReader(body))
	if err != nil {
		t.Fatalf("không phải gzip: %v", err)
	}
	plain, err := io.ReadAll(reader)
	if err != nil {
		t.Fatalf("gzip hỏng: %v", err)
	}
	return string(plain)
}

func TestCompressedFiles(t *testing.T) {
	t.Parallel()
	var dir string
	_, _, web, _ := startWebRelay(t, func(o *webOptions) { dir = o.dir })
	script := strings.Repeat("export const tên = 'giá trị'; ", 900)
	files := map[string]string{
		"index.html": "<!doctype html>" + strings.Repeat("<p>trang chủ</p>", 200), "js/app.js": script, "js/lib.mjs": script, "app.css": strings.Repeat("body{color:red}", 100),
		"manifest.webmanifest": strings.Repeat("{}\n", 200), "icons/logo.svg": strings.Repeat("<g></g>", 300), "icons/icon.png": strings.Repeat("\x89PNG", 300), "tiny.js": "1",
	}
	for name, content := range files {
		writeFile(t, dir, name, content)
	}
	offer := http.Header{"Accept-Encoding": {"gzip, deflate, br"}}
	for name, content := range files {
		target := "http://" + web + "/" + name
		plain, body := fetch(t, "GET", target, nil)
		if plain.StatusCode != 200 || body != content || plain.Header.Get("Content-Encoding") != "" || plain.Header.Get("Content-Length") != strconv.Itoa(len(content)) {
			t.Fatalf("%s khi trình duyệt không nhận gzip: %d %v", name, plain.StatusCode, plain.Header)
		}
		packed, body := fetch(t, "GET", target, offer)
		if packed.Header.Get("Content-Type") != plain.Header.Get("Content-Type") || packed.Header.Get("Cache-Control") != plain.Header.Get("Cache-Control") {
			t.Fatalf("%s đổi loại nội dung khi nén: %v", name, packed.Header)
		}
		checkSafeHeaders(t, packed.Header)
		if strings.HasSuffix(name, ".png") {
			if packed.Header.Get("Content-Encoding") != "" || packed.Header.Get("Vary") != "" || body != content || packed.Header.Get("ETag") != plain.Header.Get("ETag") {
				t.Fatalf("ảnh PNG không được nén: %v", packed.Header)
			}
			continue
		}
		if plain.Header.Get("Vary") != "Accept-Encoding" || packed.Header.Get("Vary") != "Accept-Encoding" {
			t.Fatalf("%s thiếu Vary: %v %v", name, plain.Header, packed.Header)
		}
		if name == "tiny.js" {
			if packed.Header.Get("Content-Encoding") != "" || body != content || packed.Header.Get("ETag") != plain.Header.Get("ETag") {
				t.Fatalf("file quá nhỏ nén chỉ to thêm: %v", packed.Header)
			}
			continue
		}
		if packed.StatusCode != 200 || packed.Header.Get("Content-Encoding") != "gzip" || unpack(t, body) != content || len(body) >= len(content)/2 {
			t.Fatalf("%s nén sai: %d byte từ %d byte %v", name, len(body), len(content), packed.Header)
		}
		if packed.Header.Get("Content-Length") != strconv.Itoa(len(body)) || packed.Header.Get("ETag") == plain.Header.Get("ETag") || packed.Header.Get("ETag") == "" {
			t.Fatalf("%s có độ dài hoặc ETag sai: %v", name, packed.Header)
		}
		head, empty := fetch(t, "HEAD", target, offer)
		for _, field := range []string{"Content-Encoding", "Content-Length", "Content-Type", "Cache-Control", "ETag", "Vary", "Last-Modified"} {
			if head.Header.Get(field) != packed.Header.Get(field) {
				t.Fatalf("HEAD %s khác GET ở %s: %q %q", name, field, head.Header.Get(field), packed.Header.Get(field))
			}
		}
		if empty != "" {
			t.Fatalf("HEAD %s có nội dung", name)
		}
		for _, item := range []struct {
			encoding string
			tag      string
			status   int
		}{
			{"gzip", packed.Header.Get("ETag"), 304},
			{"gzip", "W/" + packed.Header.Get("ETag"), 304},
			{"gzip", "\"cũ\", " + packed.Header.Get("ETag"), 304},
			{"gzip", plain.Header.Get("ETag"), 200},
			{"", plain.Header.Get("ETag"), 304},
			{"", packed.Header.Get("ETag"), 200},
		} {
			header := http.Header{"If-None-Match": {item.tag}}
			if item.encoding != "" {
				header["Accept-Encoding"] = []string{item.encoding}
			}
			for _, method := range []string{"GET", "HEAD"} {
				reply, body := fetch(t, method, target, header)
				if reply.StatusCode != item.status || (item.status == 304 && (body != "" || reply.Header.Get("Vary") != "Accept-Encoding" || reply.Header.Get("ETag") == "" || reply.Header.Get("Cache-Control") != plain.Header.Get("Cache-Control"))) {
					t.Fatalf("%s %s nhận %q có %s: %d %v", method, name, item.encoding, item.tag, reply.StatusCode, reply.Header)
				}
			}
		}
	}
	part, body := fetch(t, "GET", "http://"+web+"/js/app.js", http.Header{"Accept-Encoding": {"gzip"}, "Range": {"bytes=0-1"}})
	if part.StatusCode != 206 || body != "\x1f\x8b" || part.Header.Get("Content-Encoding") != "gzip" || part.Header.Get("Content-Length") != "2" {
		t.Fatalf("Range trên bản nén: %d %q %v", part.StatusCode, body, part.Header)
	}
	missing, body := fetch(t, "GET", "http://"+web+"/js/khong-co.js", offer)
	if missing.StatusCode != 404 || missing.Header.Get("Content-Encoding") != "" || missing.Header.Get("Cache-Control") != "no-store" || !strings.Contains(body, "Không tìm thấy") {
		t.Fatalf("trang lỗi: %d %v", missing.StatusCode, missing.Header)
	}
	socket := dialSocket(t, web, http.Header{"Accept-Encoding": {"gzip, deflate, br"}})
	if socket.header.Get("Content-Encoding") != "" || socket.header.Get("Vary") != "" {
		t.Fatalf("không được nén /ws: %v", socket.header)
	}
	socket.line("STAT")
	if reply := socket.readLine(); reply != "STAT" {
		t.Fatalf("WebSocket trả về %q", reply)
	}
}

func TestAcceptsGzip(t *testing.T) {
	t.Parallel()
	for value, want := range map[string]bool{
		"": false, "gzip": true, "GZip": true, "gzip, deflate, br": true, "br, gzip;q=0.5": true, "gzip;q=0": false, "gzip; q=0.0": false, "gzip;Q=1": true, "gzip ; q=0.001": true,
		"deflate, br": false, "identity": false, "*": true, "*;q=0": false, "gzip;q=0, *": false, "*, gzip;q=0": false, "*;q=0, gzip": true, "x-gzip": false, "gzipped": false, "gzip;q=lạ": false,
	} {
		header := http.Header{}
		if value != "" {
			header.Set("Accept-Encoding", value)
		}
		if got := acceptsGzip(header); got != want {
			t.Fatalf("%q: %v", value, got)
		}
	}
	if !acceptsGzip(http.Header{"Accept-Encoding": {"br", "gzip"}}) {
		t.Fatal("hai dòng Accept-Encoding")
	}
}

func TestCompressedOnce(t *testing.T) {
	t.Parallel()
	var dir string
	r, _, web, _ := startWebRelay(t, func(o *webOptions) { dir = o.dir })
	content := strings.Repeat("export const a = 1;\n", 2000)
	writeFile(t, dir, "js/app.js", content)
	offer := http.Header{"Accept-Encoding": {"gzip"}}
	address := "http://" + web + "/js/app.js"
	var group sync.WaitGroup
	for i := 0; i < 30; i++ {
		group.Add(1)
		go func() {
			defer group.Done()
			request, _ := http.NewRequest("GET", address, nil)
			request.Header.Set("Accept-Encoding", "gzip")
			response, err := http.DefaultTransport.RoundTrip(request)
			if err != nil {
				t.Error(err)
				return
			}
			defer response.Body.Close()
			body, err := io.ReadAll(response.Body)
			if err != nil || response.Header.Get("Content-Encoding") != "gzip" || len(body) >= len(content) {
				t.Errorf("tải cùng lúc: %d byte %v %v", len(body), response.Header, err)
			}
		}()
	}
	group.Wait()
	packer := &r.web.packer
	first := packer.files["js/app.js"]
	if first == nil || len(packer.files) != 1 {
		t.Fatalf("bản nén không được giữ lại: %v", packer.files)
	}
	old, body := fetch(t, "GET", address, offer)
	if unpack(t, body) != content || packer.files["js/app.js"] != first {
		t.Fatal("file không đổi mà vẫn nén lại")
	}
	changed := strings.Repeat("export const a = 2;\n", 2000)
	writeFile(t, dir, "js/app.js", changed)
	later := time.Now().Add(3 * time.Second)
	if err := os.Chtimes(filepath.Join(dir, "js", "app.js"), later, later); err != nil {
		t.Fatal(err)
	}
	updated, body := fetch(t, "GET", address, http.Header{"Accept-Encoding": {"gzip"}, "If-None-Match": {old.Header.Get("ETag")}})
	if updated.StatusCode != 200 || unpack(t, body) != changed || updated.Header.Get("ETag") == old.Header.Get("ETag") || len(packer.files) != 1 {
		t.Fatalf("file vừa cập nhật chưa được gửi: %d %v", updated.StatusCode, updated.Header)
	}
}

func TestPackedMemoryIsBounded(t *testing.T) {
	t.Parallel()
	dir := t.TempDir()
	var packer filePacker
	pack := func(name string, content []byte) []byte {
		t.Helper()
		writeFile(t, dir, name, string(content))
		file, info, err := openWebFile(dir, name)
		if err != nil {
			t.Fatal(err)
		}
		defer file.Close()
		return packer.pack(name, info, file)
	}
	half := append(bytes.Repeat([]byte("a"), packFileBytes/2), randomBytes(t, packFileBytes/2-1)...)
	for i := 0; i < 24; i++ {
		if len(pack(fmt.Sprintf("%d.js", i), half)) < packFileBytes/2-1 {
			t.Fatal("phép thử cần dữ liệu khó nén")
		}
		total := 0
		for _, entry := range packer.files {
			total += len(entry.data)
		}
		if total > packTotalBytes {
			t.Fatalf("giữ %d MB bản nén", total>>20)
		}
	}
	if pack("big.js", bytes.Repeat([]byte("a"), packFileBytes+1)) != nil || packer.files["big.js"] != nil {
		t.Fatal("file quá lớn không được giữ trong bộ nhớ")
	}
	if pack("random.js", randomBytes(t, 5000)) != nil || pack("empty.js", nil) != nil {
		t.Fatal("bản nén to hơn bản gốc phải bị bỏ")
	}
}
