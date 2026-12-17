package main

import (
	"context"
	"fmt"
	"math/rand/v2"
	"net"
	"os"
	"slices"
	"strings"
	"time"

	"golang.org/x/net/dns/dnsmessage"
)

const (
	nameQueryTimeout = 3 * time.Second
	nameReplyBytes   = 4096
	maxNameServers   = 3
)

type nameFinder struct {
	servers func(context.Context, string) ([]string, error)
	system  func(context.Context, string) ([]string, error)
}

func newNameFinder() *nameFinder {
	return &nameFinder{servers: zoneServers, system: net.DefaultResolver.LookupHost}
}

func zoneServers(ctx context.Context, zone string) ([]string, error) {
	records, err := net.DefaultResolver.LookupNS(ctx, zone+".")
	var servers []string
	for _, record := range records {
		servers = append(servers, net.JoinHostPort(record.Host, "53"))
	}
	return servers, err
}

func printAddresses(text string) int {
	domain, err := cleanDomain(text)
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		return 2
	}
	ctx, cancel := context.WithTimeout(context.Background(), certNameTimeout)
	defer cancel()
	addresses, certain := newNameFinder().find(ctx, domain)
	fmt.Println(strings.Join(addresses, " "))
	if len(addresses) == 0 && !certain {
		return 1
	}
	return 0
}

func (f *nameFinder) find(ctx context.Context, domain string) ([]string, bool) {
	for zone := domain; strings.Contains(zone, "."); _, zone, _ = strings.Cut(zone, ".") {
		servers, _ := f.servers(ctx, zone)
		if len(servers) == 0 {
			continue
		}
		for _, server := range servers[:min(len(servers), maxNameServers)] {
			if addresses, ok := f.ask(ctx, server, domain); ok {
				return addresses, true
			}
		}
		break
	}
	return f.publicOnly(ctx, domain), false
}

func (f *nameFinder) publicOnly(ctx context.Context, name string) []string {
	found, _ := f.system(ctx, name)
	found = slices.DeleteFunc(found, func(address string) bool {
		ip := net.ParseIP(address)
		return ip == nil || ip.IsLoopback()
	})
	slices.Sort(found)
	return slices.Compact(found)
}

func (f *nameFinder) ask(ctx context.Context, server, name string) ([]string, bool) {
	var found []string
	for _, kind := range []dnsmessage.Type{dnsmessage.TypeA, dnsmessage.TypeAAAA} {
		reply, err := askServer(ctx, server, name, kind)
		if err != nil || !reply.Authoritative || (reply.RCode != dnsmessage.RCodeSuccess && reply.RCode != dnsmessage.RCodeNameError) {
			return nil, false
		}
		alias := ""
		for _, answer := range reply.Answers {
			switch body := answer.Body.(type) {
			case *dnsmessage.AResource:
				found = append(found, net.IP(body.A[:]).String())
			case *dnsmessage.AAAAResource:
				found = append(found, net.IP(body.AAAA[:]).String())
			case *dnsmessage.CNAMEResource:
				alias = strings.TrimSuffix(body.CNAME.String(), ".")
			}
		}
		if alias != "" && len(found) == 0 {
			found = f.publicOnly(ctx, alias)
			return found, len(found) > 0
		}
	}
	slices.Sort(found)
	return slices.Compact(found), true
}

func askServer(ctx context.Context, server, name string, kind dnsmessage.Type) (*dnsmessage.Message, error) {
	target, err := dnsmessage.NewName(name + ".")
	if err != nil {
		return nil, err
	}
	query := dnsmessage.Message{
		Header:    dnsmessage.Header{ID: uint16(rand.Uint32())},
		Questions: []dnsmessage.Question{{Name: target, Type: kind, Class: dnsmessage.ClassINET}},
	}
	packet, err := query.Pack()
	if err != nil {
		return nil, err
	}
	ctx, cancel := context.WithTimeout(ctx, nameQueryTimeout)
	defer cancel()
	conn, err := new(net.Dialer).DialContext(ctx, "udp", server)
	if err != nil {
		return nil, err
	}
	defer conn.Close()
	if limit, ok := ctx.Deadline(); ok {
		_ = conn.SetDeadline(limit)
	}
	if _, err := conn.Write(packet); err != nil {
		return nil, err
	}
	buffer := make([]byte, nameReplyBytes)
	for {
		size, err := conn.Read(buffer)
		if err != nil {
			return nil, err
		}
		reply := new(dnsmessage.Message)
		if reply.Unpack(buffer[:size]) == nil && reply.Response && reply.ID == query.ID {
			return reply, nil
		}
	}
}
