package main

import (
	"bytes"
	"compress/gzip"
	"io"
	"net/http"
	"os"
	"strconv"
	"strings"
	"sync"
	"time"
)

const (
	packFileBytes  = 4 << 20
	packTotalBytes = 16 << 20
)

var packable = map[string]bool{
	".html":        true,
	".js":          true,
	".mjs":         true,
	".css":         true,
	".json":        true,
	".map":         true,
	".webmanifest": true,
	".txt":         true,
	".svg":         true,
	".wasm":        true,
}

type packedFile struct {
	stamp time.Time
	size  int64
	once  sync.Once
	data  []byte
}

type filePacker struct {
	work sync.Mutex

	mu    sync.Mutex
	files map[string]*packedFile
}

func (p *filePacker) pack(name string, info os.FileInfo, content io.Reader) []byte {
	if info.Size() > packFileBytes {
		return nil
	}
	p.mu.Lock()
	entry := p.files[name]
	if entry == nil || entry.size != info.Size() || !entry.stamp.Equal(info.ModTime()) {
		entry = &packedFile{stamp: info.ModTime(), size: info.Size()}
		if p.files == nil {
			p.files = make(map[string]*packedFile)
		}
		p.files[name] = entry
	}
	p.mu.Unlock()
	entry.once.Do(func() {
		p.work.Lock()
		defer p.work.Unlock()
		data := squeeze(content)
		if int64(len(data)) >= info.Size() {
			data = nil
		}
		p.keep(name, entry, data)
	})
	return entry.data
}

func (p *filePacker) keep(name string, entry *packedFile, data []byte) {
	p.mu.Lock()
	defer p.mu.Unlock()
	entry.data = data
	total := 0
	for _, other := range p.files {
		total += len(other.data)
	}
	if total > packTotalBytes {
		p.files = map[string]*packedFile{name: entry}
	}
}

func squeeze(content io.Reader) []byte {
	var packed bytes.Buffer
	writer, err := gzip.NewWriterLevel(&packed, gzip.BestCompression)
	if err != nil {
		return nil
	}
	if _, err := io.Copy(writer, content); err != nil {
		return nil
	}
	if err := writer.Close(); err != nil {
		return nil
	}
	return bytes.Clone(packed.Bytes())
}

func acceptsGzip(header http.Header) bool {
	accepted, named := false, false
	for _, value := range header.Values("Accept-Encoding") {
		for _, part := range strings.Split(value, ",") {
			coding, parameters, _ := strings.Cut(part, ";")
			coding = strings.ToLower(strings.TrimSpace(coding))
			if coding != "gzip" && (coding != "*" || named) {
				continue
			}
			named = named || coding == "gzip"
			accepted = quality(parameters) > 0
		}
	}
	return accepted
}

func quality(parameters string) float64 {
	for _, parameter := range strings.Split(parameters, ";") {
		name, value, _ := strings.Cut(parameter, "=")
		if strings.EqualFold(strings.TrimSpace(name), "q") {
			number, err := strconv.ParseFloat(strings.TrimSpace(value), 64)
			if err != nil {
				return 0
			}
			return number
		}
	}
	return 1
}
