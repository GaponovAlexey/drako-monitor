set -euo pipefail
umask 022
dir=/usr/local/lib/drako-minute
unit=/etc/systemd/system/drako-minute
[[ -d /run/systemd/system && -x /usr/bin/python3 ]]
for x in "$@";do [[ $x == - || $x =~ ^[A-Za-z0-9_][A-Za-z0-9_.-]{0,62}$ ]] || exit 3;done
[[ $# == 3 && ( $3 == - || $3 =~ ^[0-9]{1,5}$ ) ]]
[[ ! -L $dir ]]
if [[ -e $dir ]];then
    [[ $(stat -c %u:%a "$dir") == 0:755 && -f $dir/.owned ]] || exit 4
else
    for target in "$unit.service" "$unit.timer" /var/lib/drako-minute;do [[ ! -e $target && ! -L $target ]] || exit 4;done
    install -d -m755 "$dir"
    touch "$dir/.owned"
fi
for f in "$dir/counters.py.new" "$dir/minute.py.new" "$unit.service" "$unit.timer" "$dir/counters.py" "$dir/minute.py";do [[ ! -L $f ]] || exit 4;done
base64 -d >"$dir/counters.py.new" <<'COUNTERS'
@COUNTERS@
COUNTERS
base64 -d >"$dir/minute.py.new" <<'MINUTE'
@MINUTE@
MINUTE
mv "$dir/counters.py.new" "$dir/counters.py"
mv "$dir/minute.py.new" "$dir/minute.py"
who=drako-minute
dynamic=yes
if [[ $1 != - ]];then id postgres >/dev/null 2>&1 && [[ -x /usr/bin/psql ]] || exit 5;who=postgres;dynamic=no;fi
if [[ -e $unit.service ]]; then grep -Fxq "User=$who" "$unit.service" || exit 5;fi
cat >"$unit.service" <<UNIT
[Unit]
Description=Drako Monitor numeric snapshots
[Service]
Type=oneshot
User=$who
DynamicUser=$dynamic
StateDirectory=drako-minute
StateDirectoryMode=0700
UMask=0077
NoNewPrivileges=yes
ProtectSystem=strict
ProtectHome=read-only
ProtectKernelTunables=yes
ProtectControlGroups=yes
PrivateTmp=yes
PrivateDevices=yes
RestrictAddressFamilies=AF_UNIX
MemoryMax=96M
Nice=12
TimeoutStartSec=15
ExecStart=/usr/bin/python3 -EsB $dir/minute.py $1 $2 $3
UNIT
cat >"$unit.timer" <<'UNIT'
[Unit]
Description=Drako Monitor every minute
[Timer]
OnCalendar=*-*-* *:*:00
AccuracySec=1s
[Install]
WantedBy=timers.target
UNIT
systemctl daemon-reload
systemctl start drako-minute.service
systemctl enable --now drako-minute.timer
systemctl is-active --quiet drako-minute.timer
