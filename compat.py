"""Read-only Ubuntu release inventory. No host APT configuration or cache writes."""
import apt, apt_pkg, base64, gzip, hashlib, io, json, os, re, subprocess, sys, tempfile, urllib.request
from pathlib import Path

apt_pkg.init()
target=sys.argv[1]
codename={"24.04":"noble","26.04":"resolute"}.get(".".join(target.split()[0].split(".")[:2]) if target else "")
arch=apt_pkg.config.find("APT::Architecture")
pg="apt.postgresql.org"
cache=apt.Cache()
installed=[]
for p in cache:
    v=p.installed
    if not v:continue
    external=[o for o in v.origins if o.site and o.origin not in ("Ubuntu","UbuntuESM","UbuntuESMApps")]
    if not external:continue
    vendor=any(o.origin==pg and o.site==pg and o.trusted for o in external)
    installed.append((p.name.split(":")[0],v.version,v.architecture,vendor,
                      v.record.get("Depends",""),v.record.get("Pre-Depends","")))
del cache
def fetch(url,limit):
    with urllib.request.urlopen(url,timeout=6) as response:
        if response.geturl()!=url:raise ValueError("redirect")
        data=response.read(limit+1)
        if len(data)>limit:raise ValueError("size")
        return data

def packages(vendor,suite):
    root=("https://apt.postgresql.org/pub/repos/apt/" if vendor else
          "https://archive.ubuntu.com/ubuntu/" if arch=="amd64" else "https://ports.ubuntu.com/ubuntu-ports/")
    url=root+"dists/"+suite+"/"
    manifest=fetch(url+"InRelease",2**20)
    with tempfile.TemporaryDirectory() as folder:
        key="/usr/share/keyrings/ubuntu-archive-keyring.gpg"
        if vendor:
            local=Path("/usr/share/postgresql-common/pgdg/apt.postgresql.org.asc")
            asc=local.read_bytes() if local.is_file() else fetch("https://www.postgresql.org/media/keys/ACCC4CF8.asc",65536)
            key=folder+"/pg.gpg"
            Path(key).write_bytes(base64.b64decode(b"".join(line for line in asc.splitlines()
                if line and not line.startswith((b"-",b"=")) and b":" not in line)))
        result=subprocess.run(["gpgv","--homedir",folder,"--keyring",key,"--status-fd","1","-"],
            input=manifest,capture_output=True,check=True,timeout=5)
        if vendor and b"B97B0AFCAA1A47F044F244A07FCC7D46ACCC4CF8" not in result.stdout:
            raise ValueError("signer")
    text=manifest.decode()
    if "Suite: "+suite+"\n" not in text:raise ValueError("suite")
    path="main/binary-"+arch+"/Packages.gz"
    digest,size=next(line.split()[:2] for line in text.splitlines()
        if line.endswith(" "+path) and len(line.split()[0])==64)
    data=fetch(url+path,8*1024**2)
    if len(data)!=int(size) or hashlib.sha256(data).hexdigest()!=digest:raise ValueError("index")
    with gzip.GzipFile(fileobj=io.BytesIO(data)) as f:
        block=f.read(48*1024**2+1)
        if len(block)>48*1024**2:raise ValueError("limit")
    # TagFile consumes complete, blank-line-terminated Debian control records.
    with tempfile.TemporaryFile() as stream:
        stream.write(block)
        stream.seek(0)
        for row in apt_pkg.TagFile(stream):
            if row.get("Architecture") in (arch,"all"):
                yield (row["Package"],row["Version"],row.get("Depends",""),row.get("Pre-Depends",""),row.get("Provides",""))

sources={}
failures={}
catalog={}
pg_needed=any(i[3] for i in installed)
if installed and codename and arch in ("amd64","arm64","ppc64el"):
    for suite in [codename,codename+"-updates",codename+"-security"]+([codename+"-pgdg"] if pg_needed else []):
        vendor=suite.endswith("-pgdg")
        try:
            rows=list(packages(vendor,suite))
            if not rows:raise ValueError("empty")
            for name,version,deps,pre,provides in rows:
                k=(name,vendor)
                if k not in catalog or apt_pkg.version_compare(version,catalog[k][0])>0:
                    catalog[k]=(version,deps,pre,provides)
            sources[suite]=True
        except Exception as exc:
            sources[suite]=False
            reason=type(exc).__name__
            if isinstance(exc,subprocess.CalledProcessError):
                reason+=":"+str(exc.returncode)+":"+",".join(re.findall(r"\[GNUPG:\] ([A-Z_]+)",(exc.stdout or b"").decode(errors="ignore")))
            elif isinstance(exc,urllib.error.HTTPError):reason+=":"+str(exc.code)
            elif isinstance(exc,urllib.error.URLError):reason+=":"+type(exc.reason).__name__
            failures[suite]=reason

versions={}
for (name,vendor),(v,_,__,provides) in catalog.items():
    versions.setdefault(name,set()).add(v)
    for item in provides.split(","):
        m=re.fullmatch(r"([a-z0-9.+-]+)(?: \(= ([^)]+)\))?",item.strip())
        if m:versions.setdefault(m[1],set()).add(m[2] or "")
def missing(deps,pre):
    out=[]
    for field in (deps,pre):
        if not field:continue
        for group in apt_pkg.parse_depends(field):
            if not any(any(not op or (version and apt_pkg.check_dep(version,op,want))
                           for version in versions.get(name,())) for name,want,op in group):
                out.append(" | ".join(" ".join(filter(None,(name,op,want))) for name,want,op in group))
    return ", ".join(out[:6])

items=[]
for name,version,architecture,vendor,deps,pre in installed:
    row=dict(name=name,installed=version,arch=architecture,source="PGDG" if vendor else "other",status="unknown")
    if codename and architecture in ("all",arch) and sources.get(codename) and (not vendor or sources.get(codename+"-pgdg")):
        use_pg=vendor and (name,True) in catalog
        candidate=catalog.get((name,use_pg))
        if candidate:
            new,depends,requires,_=candidate
            row.update(candidate=new,provider="PGDG" if use_pg else "Ubuntu",unresolved=missing(depends,requires),
                       oldUnresolved=missing(deps,pre))
            comparison=apt_pkg.version_compare(new,version)
            row["direction"]="older" if comparison<0 else "newer" if comparison>0 else "same"
            row["status"]=("older" if comparison<0 else
                "dependency" if row["unresolved"] else "switch" if not use_pg else "available")
        else:row["status"]="missing" if vendor else "unknown"
    items.append(row)
items.sort(key=lambda r:(r["status"]=="available",r["name"]))
print(json.dumps(dict(third=len(items),compat=items[:500],indexes=sources,indexErrors=failures,architecture=arch)))
