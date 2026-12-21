// Private services reachable only from authenticated clients via tun0.
package main

import (
 "bytes"
 "context"
 "crypto/tls"
 "encoding/binary"
 "io"
 "log"
 "net"
 "net/http"
 "strconv"
 "time"
 "os"
 "strings"
)

type upstream struct { name,ip string; config *tls.Config; web http.Client }
var regular=newUpstream("cloudflare-dns.com","1.1.1.1")
var security=newUpstream("security.cloudflare-dns.com","1.1.1.2")
var dial=net.Dialer{Timeout:5*time.Second}
func newUpstream(resolver,ip string)*upstream{
 config:= &tls.Config{ServerName: resolver, MinVersion: tls.VersionTLS13, CurvePreferences: []tls.CurveID{tls.X25519MLKEM768}}
 web:= http.Client{
 Timeout: 6*time.Second,
 CheckRedirect: func(*http.Request,[]*http.Request)error{return http.ErrUseLastResponse},
 Transport: &http.Transport{TLSClientConfig:config, MaxConnsPerHost:12, IdleConnTimeout:45*time.Second,
 DialContext:func(ctx context.Context,_,_ string)(net.Conn,error){return dial.DialContext(ctx,"tcp4",ip+":443")}},
}

 return &upstream{resolver,ip,config,web}
}
func (u *upstream) dot(ctx context.Context,_,_ string)(net.Conn,error){
 d:=tls.Dialer{NetDialer:&dial,Config:u.config}
 return d.DialContext(ctx,"tcp4",u.ip+":853")
}
func read(r io.Reader, n int) []byte{
 b:=make([]byte,n)
 if _,err:=io.ReadFull(r,b);err!=nil{return nil}
 return b
}
func packet(r io.Reader)[]byte{
 h:=read(r,2);if h==nil{return nil}
 return read(r,int(binary.BigEndian.Uint16(h)))
}
func frame(b []byte)[]byte{return append([]byte{byte(len(b)>>8),byte(len(b))},b...)}
func (u *upstream) resolve(q []byte,https bool)[]byte{
 if len(q)<12||q[2]&128!=0{return nil}
 var answer []byte
 if https{
  r,err:=u.web.Post("https://"+u.name+"/dns-query","application/dns-message",bytes.NewReader(q))
  if err!=nil{return nil}
  defer r.Body.Close()
  if r.StatusCode!=200||r.Header.Get("Content-Type")!="application/dns-message"{return nil}
  answer,err=io.ReadAll(io.LimitReader(r.Body,65536));if err!=nil{return nil}
 }else{
  c,err:=u.dot(context.Background(),"","");if err!=nil{return nil}
  defer c.Close()
  c.SetDeadline(time.Now().Add(6*time.Second))
  if _,err=c.Write(frame(q));err!=nil{return nil}
  answer=packet(c)
 }
 if len(answer)<12||len(answer)>65535||!bytes.Equal(q[:2],answer[:2])||answer[2]&128==0{return nil}
 tunnelOrigin(q,answer)
 return answer
}

var slots=make(chan struct{},128)
func (u *upstream) udp(addr string,https bool){
 c,err:=net.ListenPacket("udp4",addr);if err!=nil{log.Fatal(err)}
 for{
  slots<-struct{}{}
  buf:=make([]byte,4096)
  n,peer,err:=c.ReadFrom(buf);if err!=nil{log.Fatal(err)}
  go func(){
   defer func(){<-slots}()
   if a:=u.resolve(buf[:n],https);a!=nil{
    if len(a)>1232{a=append([]byte(nil),buf[:n]...);a[2]|=0x82}
    c.WriteTo(a,peer)
   }
  }()
 }
}
func tcp(addr string,handler func(net.Conn)){
 l,err:=net.Listen("tcp4",addr);if err!=nil{log.Fatal(err)}
 for{
  c,err:=l.Accept();if err!=nil{log.Fatal(err)}
  select{case slots<-struct{}{}:default:c.Close();continue}
  go func(){
   defer func(){c.Close();<-slots}()
   c.SetDeadline(time.Now().Add(12*time.Second))
   handler(c)
  }()
 }
}
func (u *upstream) dns(addr string,https bool){
 go u.udp(addr,https)
 tcp(addr,func(c net.Conn){
  for{
   a:=u.resolve(packet(c),https);if a==nil{return}
   if _,err:=c.Write(frame(a));err!=nil{return}
  }
 })
}

// SOCKS5 CONNECT only. Resolve names using strict DoT and dial the checked IPv4.
var names=&net.Resolver{PreferGo:true,Dial:regular.dot}
func socks(c net.Conn){
 h:=read(c,2);if h==nil||h[0]!=5||!bytes.Contains(read(c,int(h[1])),[]byte{0}){return}
 c.Write([]byte{5,0})
 h=read(c,4);if h==nil||h[0]!=5||h[1]!=1||h[2]!=0{return}
 var ip net.IP
 switch h[3]{
 case 1:ip=net.IP(read(c,4))
 case 3:
  size:=read(c,1);if size==nil{return}
  domain:=string(read(c,int(size[0])));if len(domain)==0{return}
  ctx,cancel:=context.WithTimeout(context.Background(),6*time.Second);defer cancel()
  ips,err:=names.LookupIP(ctx,"ip4",domain);if err!=nil||len(ips)==0{return}
  ip=ips[0].To4()
 default:return
 }
 p:=read(c,2)
 if p==nil||len(ip)!=4||!ip.IsGlobalUnicast()||ip.IsPrivate()||ip.String()==os.Args[1]||ip[0]==0||ip[0]>=224||
 (ip[0]==100&&ip[1]>=64&&ip[1]<=127)||(ip[0]==198&&ip[1]&254==18)||(ip[0]==192&&ip[1]==0){return}
 upstream,err:=net.DialTimeout("tcp4",net.JoinHostPort(ip.String(),strconv.Itoa(int(binary.BigEndian.Uint16(p)))),6*time.Second)
 if err!=nil{return}
 defer upstream.Close()
 c.Write([]byte{5,0,0,1,0,0,0,0,0,0})
 c.SetDeadline(time.Time{})
 upstream.SetDeadline(time.Now().Add(2*time.Hour))
 go func(){io.Copy(upstream,c);upstream.(*net.TCPConn).CloseWrite()}()
 io.Copy(c,upstream)
}

func main(){
 go regular.dns("10.86.43.1:53",true)
 go regular.dns("10.86.43.2:53",false)
 go security.dns("10.86.43.4:53",true)
 go security.dns("10.86.43.5:53",false)
 tcp("10.86.43.3:1080",socks)
}

// An optional co-hosted HTTPS origin would otherwise follow OpenVPN's direct
// endpoint route. Only map a matching A answer for that exact hostname.
func tunnelOrigin(query,answer []byte){
 name:=os.Getenv("VPN_HTTPS_ORIGIN")
 if name==""||len(query)<17||binary.BigEndian.Uint16(query[4:])!=1||binary.BigEndian.Uint16(answer[4:])!=1{return}
 pos:=12
 var labels []string
 for pos<len(query)&&query[pos]!=0{
  n:=int(query[pos]);pos++
  if n>63||pos+n>=len(query){return}
  labels=append(labels,string(query[pos:pos+n]));pos+=n
 }
 if !strings.EqualFold(strings.Join(labels,"."),name)||pos+5>len(query)||pos+21>len(answer){return}
 if !bytes.Equal(query[12:pos+5],answer[12:pos+5])||binary.BigEndian.Uint32(query[pos+1:])!=65537{return}
 rr:=answer[pos+5:]
 if binary.BigEndian.Uint16(answer[6:])!=1||!bytes.Equal(rr[:6],[]byte{192,12,0,1,0,1})||binary.BigEndian.Uint16(rr[10:])!=4{return}
 if !net.IP(rr[12:16]).Equal(net.ParseIP(os.Args[1])){return}
 binary.BigEndian.PutUint32(rr[6:],15)
 copy(rr[12:16],[]byte{10,86,42,1})
 answer[3]&=^byte(32)
}
