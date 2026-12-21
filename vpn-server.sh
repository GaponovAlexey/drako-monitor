#!/bin/sh
# Usage: sudo sh vpn-server.sh 203.0.113.77 laptop
set -eu
umask 077
ip4=${1:?Public IPv4 of this Linux host}
case "$ip4" in *[!0-9.]*) exit 2;; esac
ip -o -4 addr show | grep -F " $ip4/" >/dev/null || { echo 'Specify an IPv4 assigned to this host' >&2; exit 1; }
test -c /dev/net/tun
test -n "${2:?Unique device name}"
if ! test -d /opt/drako-vpn; then
 mkdir -m 700 /opt/drako-vpn
fi
cd /opt/drako-vpn
test "$(stat -c %u .)" = 0
test "$(stat -c %a .)" = 700
if ! docker image inspect drako-vpn:1 >/dev/null 2>&1; then
 printf '%s\n' 'FROM alpine:3.23' 'RUN apk add --no-cache openvpn openssl iptables' > Dockerfile
 docker build -t drako-vpn:1 - < Dockerfile
fi
host=${1:?public IPv4 address}
name=${2:?unique device name}
case "$host" in *[!0-9.]*) exit 2;; esac
case "$name" in *[!a-zA-Z0-9_-]*) exit 2;; esac
test "${#name}" -le 32
test ! -e "$name.ovpn"
test ! -e "$name.issued"
mkdir -p pki
docker run --rm -i -v "$PWD:/work" -w /work drako-vpn:1 sh -es -- "$host" "$name" <<'ISSUE'
umask 077
cert(){
 openssl genpkey -algorithm ML-DSA-65 -out "$1.key"
 openssl req -new -key "$1.key" -subj "/CN=$2" -out "$1.req"
 printf 'basicConstraints=critical,CA:FALSE\nkeyUsage=critical,digitalSignature\nextendedKeyUsage=%sAuth\n' "$3" > "$1.ext"
 openssl x509 -req -in "$1.req" -CA ca.crt -CAkey ca.key -set_serial "0x$(openssl rand -hex 16)" -days 365 -extfile "$1.ext" -out "$1.crt"
}
if ! test -e ca.key; then
 openssl genpkey -algorithm ML-DSA-65 -out ca.key
 openssl req -new -x509 -key ca.key -subj /CN=DrakoVPN-CA -days 3650 -addext basicConstraints=critical,CA:TRUE -addext keyUsage=critical,keyCertSign,cRLSign -out ca.crt
 cert pki/server drako-vpn server
 cp ca.crt pki/
 openvpn --genkey secret pki/control.key
fi
cert "/tmp/client" "$2" client
{
cat <<CLIENT
client
dev tun
proto udp4
remote $1 1194
nobind
remote-cert-tls server
verify-x509-name drako-vpn name
tls-version-min 1.3
tls-groups X25519MLKEM768
tls-ciphersuites TLS_AES_256_GCM_SHA384
data-ciphers AES-256-GCM
allow-compression no
redirect-gateway def1 ipv6
ifconfig-ipv6 fd15:53b6:dead::2/64 fd15:53b6:dead::1
block-ipv6
block-outside-dns
dhcp-option DNS 1.1.1.1
dhcp-option DNS 1.0.0.1
disable-dco
windows-driver tap-windows6
replay-window 1024 15
verb 3
CLIENT
for pair in ca:ca.crt cert:/tmp/client.crt key:/tmp/client.key tls-crypt:pki/control.key; do
 echo "<${pair%:*}>"
 cat "${pair#*:}"
 echo "</${pair%:*}>"
done
 } > "$2.ovpn"
openssl x509 -in /tmp/client.crt -noout -serial -enddate > "$2.issued"
ISSUE
if ! docker container inspect drako-vpn >/dev/null 2>&1; then
 cat > pki/server.conf <<'END'
port 1194
proto udp4
dev tun0
topology subnet
server 10.86.42.0 255.255.255.0
ca /vpn/ca.crt
cert /vpn/server.crt
key /vpn/server.key
tls-crypt /vpn/control.key
dh none
tls-version-min 1.3
tls-groups X25519MLKEM768
tls-ciphersuites TLS_AES_256_GCM_SHA384
remote-cert-tls client
verify-client-cert require
data-ciphers AES-256-GCM
allow-compression no
disable-dco
keepalive 10 60
user nobody
group nobody
persist-key
persist-tun
verb 3
END
 cat > pki/launch.sh <<'END'
#!/bin/sh
set -eu
ip4=${1:?public IPv4 address}
case "$ip4" in *[!0-9.]*) exit 2;; esac
iptables -P FORWARD DROP
iptables -A INPUT -i tun0 -j DROP
iptables -A FORWARD -i eth0 -o tun0 -m conntrack --ctstate ESTABLISHED,RELATED -j ACCEPT
for net in "$ip4" 0.0.0.0/8 10.0.0.0/8 100.64.0.0/10 127.0.0.0/8 169.254.0.0/16 172.16.0.0/12 192.168.0.0/16 198.18.0.0/15 224.0.0.0/3; do
 iptables -A FORWARD -i tun0 -d "$net" -j DROP
done
iptables -A FORWARD -i tun0 -o eth0 -s 10.86.42.0/24 -j ACCEPT
iptables -t nat -A POSTROUTING -s 10.86.42.0/24 -o eth0 -j MASQUERADE
exec openvpn --config /vpn/server.conf
END
 docker run -d --restart unless-stopped --name drako-vpn --cpus 1 --memory 192m --pids-limit 64 --read-only --tmpfs /tmp --security-opt no-new-privileges --cap-drop ALL --cap-add NET_ADMIN --cap-add SETUID --cap-add SETGID --device /dev/net/tun --sysctl net.ipv4.ip_forward=1 -v "$PWD/pki:/vpn:ro" -p "$ip4:1194:1194/udp" --log-opt max-size=5m --log-opt max-file=2 drako-vpn:1 sh /vpn/launch.sh "$ip4"
fi
echo "Private client file /opt/drako-vpn/$2.ovpn"
