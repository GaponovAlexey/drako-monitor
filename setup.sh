# Executed via the selected SSH client. Only an explicit reply releases the write phase.
monitor_setup() {
    export LC_ALL=C
    has() { command -v "$1" >/dev/null 2>&1; }
    python_ok() { python3 -c 'import sys;sys.exit(sys.version_info < (3,8))' >/dev/null 2>&1; }
    geo_ok() { python3 -c 'import geoip2.database' >/dev/null 2>&1; }
    local admin=0 apt=0 py=0 geo=0 db=0 vpn=0 fw=0 pg=0 answer month
    local -a elevate=() packages=()
    if (( EUID == 0 )); then admin=1
    elif sudo -n true </dev/null 2>/dev/null; then admin=1; elevate=(sudo -n); fi
    if has apt-get && grep -Eq '^ID="?(ubuntu|debian)"?$' /etc/os-release; then apt=1; fi
    if python_ok; then py=1; else packages+=(python3); fi
    if geo_ok; then geo=1; else packages+=(python3-geoip2); fi
    if [[ -f /usr/share/GeoIP/GeoLite2-City.mmdb || -f /usr/share/GeoIP/dbip-city-lite.mmdb || -f /usr/share/GeoIP/GeoLite2-Country.mmdb ]]; then db=1; fi
    has ss || packages+=(iproute2)
    has ps || packages+=(procps)
    if has psql; then pg=1
    elif compgen -G '/var/run/postgresql/.s.PGSQL.[0-9]*' >/dev/null; then packages+=(postgresql-client); fi
    if (( !db )); then
        has curl || packages+=(curl)
        [[ -s /etc/ssl/certs/ca-certificates.crt ]] || packages+=(ca-certificates)
        has gzip || packages+=(gzip)
    fi
    if (( admin )) && "${elevate[@]}" ufw status </dev/null 2>/dev/null | grep -q '^Status: active'; then fw=1; fi
    if ss -Hlun 'sport = :1194' 2>/dev/null | grep -q .; then vpn=1; fi
    echo "DM36 $admin$apt$py$geo$db$pg$fw$vpn ${packages[*]}" >&3
    IFS= read -r -t 300 answer || return 13
    [[ $answer == APPLY && $admin$apt == 11 ]] || return 13
    exec </dev/null 2>/dev/null
    if (( ${#packages[@]} )); then
        "${elevate[@]}" apt-get -o Acquire::Retries=0 update || return 10
        "${elevate[@]}" env DEBIAN_FRONTEND=noninteractive NEEDRESTART_MODE=l apt-get -y --no-remove --no-install-recommends install "${packages[@]}" || return 10
    fi
    python_ok || return 11
    geo_ok || return 12
    if (( !db )); then
        tmp=$(mktemp -d) || return 12
        trap 'rm -f -- "$tmp/db.gz" "$tmp/db"; rmdir -- "$tmp"' EXIT
        month=$(date -u +%Y-%m)
        curl -q -fsS --proto '=https' --max-time 120 --max-filesize 180000000 -o "$tmp/db.gz" "https://download.db-ip.com/free/dbip-city-lite-$month.mmdb.gz" || return 12
        (ulimit -f 512000; gzip -dc "$tmp/db.gz" >"$tmp/db") || return 12
        python3 -I -c 'import sys,geoip2.database as g
with g.Reader(sys.argv[1]) as r:
    if "City" not in r.metadata().database_type: sys.exit(1)' "$tmp/db" || return 12
        "${elevate[@]}" mkdir -p /usr/share/GeoIP || return 12
        "${elevate[@]}" python3 -I -c 'import os,sys,tempfile,shutil
dest="/usr/share/GeoIP/dbip-city-lite.mmdb"
with tempfile.NamedTemporaryFile(dir=os.path.dirname(dest)) as f:
    shutil.copyfileobj(sys.stdin.buffer,f)
    f.flush()
    os.fchmod(f.fileno(),0o644)
    os.link(f.name,dest)' <"$tmp/db" || return 12
    fi
}
( monitor_setup 3>&1 >/dev/null ); exit $?
