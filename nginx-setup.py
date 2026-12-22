"""Ubuntu/Debian system nginx only. Never transmit configuration or log contents."""
import os, re, sys, stat, subprocess, tempfile, shutil, hashlib, signal, fcntl, grp, select
from pathlib import Path

main=Path("/etc/nginx/nginx.conf")
directory=Path("/var/log/drako-minute")
log=directory/"requests.log"
rotate=Path("/etc/logrotate.d/drako-minute")
sampler=Path("/usr/local/lib/drako-minute/minute.py")
drop=Path("/etc/systemd/system/drako-minute.service.d")
group="drako-metrics"
nginx="/usr/sbin/nginx"
os.environ["PATH"]="/usr/sbin:/usr/bin:/sbin:/bin"
def check(ok):
    if not ok:raise ValueError("Unsupported configuration")

def run(*args):
    return subprocess.run(args,stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.PIPE,
                          timeout=12,check=True,cwd="/").stdout.decode()

def safe(p):
    check(p.is_absolute() and not p.is_symlink())
    for parent in [p]+list(p.parents):
        s=parent.lstat()
        check(s.st_uid==0 and not s.st_mode&0o022 and not stat.S_ISLNK(s.st_mode))
    check(p.is_file() and p.stat().st_nlink==1)

def master():
    pid=int(run("systemctl","show","nginx.service","-p","MainPID","--value"))
    check(pid>1 and Path("/proc/%d"%pid).stat().st_uid==0 and os.path.samefile("/proc/%d/exe"%pid,nginx))
    cmd=Path("/proc/%d/cmdline"%pid).read_bytes().split(b"\0")[0]
    check(b"master process" in cmd and not re.search(rb"\s-[cp]",cmd))
    return pid

# The fourth field is a fixed allow-list. Neither the URL nor raw methods are stored.
formats=r"""
    # Drako Monitor numeric log v2
    map $request_uri $dm_numeric_api { default 0; ~^/api/ 1; }
    map $request_method $dm_numeric_verb {
        default OTHER;
        GET GET; POST POST; HEAD HEAD; PUT PUT;
        DELETE DELETE; PATCH PATCH; OPTIONS OPTIONS;
    }
    log_format dm_metrics_v2 '$status $request_time $dm_numeric_api $dm_numeric_verb';"""
extra="access_log /var/log/drako-minute/requests.log dm_metrics_v2;"
rotation="""/var/log/drako-minute/requests.log {
    daily
    rotate 1
    missingok
    notifempty
    nocompress
    create 0640 www-data drako-metrics
    postrotate
        /usr/sbin/nginx -s reopen
    endscript
}
"""
def plan():
    check(os.getuid()==0)
    pid=master()
    safe(main)
    dump=run(nginx,"-T")
    check(dump.startswith("# configuration file /etc/nginx/nginx.conf:"))
    if str(log) in dump and log.is_file() and rotate.is_file() and (
        "log_format dm_numeric " in dump or formats in dump):
        return "2",{},pid
    check(shutil.which("logrotate") and shutil.which("groupadd"))
    check(not re.search(r"(?m)^\s*open_log_file_cache\s",dump))
    check("dm_metrics_v2" not in dump and "dm_numeric_" not in dump)
    check(not any(os.path.lexists(p) for p in [directory,rotate,drop]))
    try:grp.getgrnam(group)
    except KeyError:pass
    else:raise ValueError("Reserved group")
    paths=re.findall(r"^# configuration file (/etc/nginx/[^:\n]+):$",dump,re.M)
    check(len(paths)==len(re.findall(r"^# configuration file ",dump,re.M)))
    check(not re.search(r"(?m)^\s*(stream|mail|syslog|load_module\s+.*lua)\s*[{;]",dump))
    check(re.search(r"(?m)^[ \t]*user[ \t]+www-data[ \t]*;",main.read_text()))
    edits={}
    seen=set()
    # Only modify unambiguous standalone directives in root-owned files.
    pattern=re.compile(r"^([ \t]*)access_log[ \t]+(/var/log/nginx/[\w./-]+(?:[ \t]+[\w-]+)?|off)[ \t]*;[ \t]*(?:#.*)?$")
    for name in paths:
        p=Path(name).resolve(strict=True)
        check(str(p).startswith("/etc/nginx/"))
        if p in seen:continue
        seen.add(p)
        s=p.read_text()
        if p!=main and "access_log" not in s:continue
        safe(p)
        check("\r" not in p.read_bytes().decode())
        lines=s.splitlines(keepends=True)
        blocks=set()
        depth=[]
        for i,line in enumerate(lines):
            clean=line.split("#",1)[0]
            if re.search(r"\baccess_log\b",clean):
                m=pattern.fullmatch(line.rstrip("\n"))
                check(m is not None)
                if m[2]!="off":
                    check(tuple(depth) not in blocks)
                    blocks.add(tuple(depth))
                    lines[i]=line.rstrip("\n")+"\n"+m[1]+extra+"\n"
            for c in re.findall("[{}]",clean):
                if c=="{":depth.append(i)
                elif depth:depth.pop()
        new="".join(lines)
        if p==main:
            check(len(blocks)==1 and re.search(r"(?m)^[ \t]*access_log[ \t]+/var/log/nginx/access\.log\b",s))
            new,n=re.subn(r"(?m)^[ \t]*http[ \t]*\{[ \t]*(?:#.*)?$",lambda m:m[0]+formats,new)
            check(n==1 and new.index(formats)<new.index(extra))
        if new!=s:edits[p]=(s,new)
    check(main in edits)
    check(sum(new.count(extra) for _,new in edits.values())==len(re.findall(r"(?m)^[ \t]*access_log[ \t]+/var/log/nginx/",dump)))
    if sampler.exists():
        safe(sampler)
        s=sampler.read_text()
        if "code,duration,api=line.split()" in s:
            check(hashlib.sha256(s.encode()).hexdigest()=="a1d2d9c8a6cdcbf308f4a8eaaf9b4c591f7929b56e045040daa6847d765ac8f8")
            edits[sampler]=(s,s.replace("code,duration,api=line.split()","code,duration,api=line.split()[:3]"))
        else:check("line.split()[:3]" in s)
    return "1",edits,pid

def replace(path,old,new):
    safe(path)
    check(path.read_text()==old)
    fd,tmp=tempfile.mkstemp(dir=path.parent,prefix=".dm-")
    try:
        with os.fdopen(fd,"w") as f:
            f.write(new)
            f.flush()
            os.fsync(f.fileno())
            st=path.stat()
            os.fchown(fd,st.st_uid,st.st_gid)
            shutil.copystat(path,tmp)
        check(path.read_text()==old)
        os.replace(tmp,path)
    finally:
        if os.path.exists(tmp):os.unlink(tmp)

def create(p,body,mode=0o644):
    with p.open("x") as f:
        f.write(body)
        os.fchmod(f.fileno(),mode)

def reload_checked(pid):
    # A successful reload command only means the signal was sent. Wait for a
    # worker turnover event, then verify new workers and the actual log handle.
    children=Path("/proc/%d/task/%d/children"%(pid,pid))
    def workers():
        result=set()
        for child in children.read_text().split():
            try:
                if b"nginx: worker process" in Path("/proc/"+child+"/cmdline").read_bytes():
                    result.add(int(child))
            except FileNotFoundError:continue
        return result
    before=workers()
    check(before)
    handles=[]
    try:
        if hasattr(os,"pidfd_open"):
            for child in sorted(before)[:8]:
                try:handles.append(os.pidfd_open(child))
                except OSError:pass
        run("systemctl","reload","nginx.service")
        if handles:select.select(handles,[],[],4)
        run("systemctl","is-active","--quiet","nginx.service")
        check(master()==pid and extra in run(nginx,"-T"))
        check(workers()-before)
        check(any(os.path.realpath(fd)==str(log) for fd in Path("/proc/%d/fd"%pid).iterdir()))
    finally:
        for fd in handles:os.close(fd)

def apply(edits,pid):
    backup=Path(tempfile.mkdtemp(prefix="drako-nginx-",dir="/root"))
    for p in edits:
        dst=backup/p.relative_to("/")
        dst.parent.mkdir(parents=True,exist_ok=True)
        shutil.copy2(p,dst)
    applied=[]
    created=[]
    made_group=False
    reloaded=False
    try:
        run("groupadd","--system",group)
        made_group=True
        gid=grp.getgrnam(group).gr_gid
        directory.mkdir(mode=0o750)
        created.append(directory)
        os.chown(directory,0,gid)
        directory.chmod(0o751)
        create(log,"",0o640)
        created.append(log)
        shutil.chown(log,"www-data",group)
        create(rotate,rotation)
        created.append(rotate)
        drop.mkdir(mode=0o755)
        created.append(drop)
        drop.chmod(0o755)
        grant=drop/"metrics.conf"
        create(grant,"[Service]\nSupplementaryGroups="+group+"\n")
        created.append(grant)
        run("systemctl","daemon-reload")
        for p,(old,new) in edits.items():
            replace(p,old,new)
            applied.append(p)
        run(nginx,"-t")
        check(master()==pid)
        reloaded=True
        reload_checked(pid)
    except BaseException:
        for sig in (signal.SIGHUP,signal.SIGTERM,signal.SIGINT):signal.signal(sig,signal.SIG_IGN)
        try:
            for p in reversed(applied):replace(p,edits[p][1],edits[p][0])
            run(nginx,"-t")
            if reloaded:run("systemctl","reload","nginx.service")
            for p in reversed(created):
                if p==log and p.stat().st_size:
                    shutil.copyfile(p,backup/"requests.log")
                if p.is_dir():p.rmdir()
                else:p.unlink()
            run("systemctl","daemon-reload")
            if made_group:run("groupdel",group)
        except BaseException:sys.exit(31)
        sys.exit(30)

def interrupted(*args):raise InterruptedError()
try:
    for sig in (signal.SIGHUP,signal.SIGTERM,signal.SIGINT):signal.signal(sig,interrupted)
    lock=os.open(main.parent,os.O_RDONLY)
    try:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        status,edits,pid=plan()
        if sys.argv[1]=="probe":print(status)
        elif sys.argv[1]=="apply" and status=="1":apply(edits,pid)
        elif status!="2":sys.exit(30)
    finally:os.close(lock)
except Exception:sys.exit(30)

