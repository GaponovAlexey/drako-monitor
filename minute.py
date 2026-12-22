"""One minute, no listener. Only numeric snapshots and counter baselines."""
import json, os, sqlite3, subprocess, sys, time, hashlib
from pathlib import Path
from counters import host, network, io, api_times

root=Path("/var/lib/drako-minute")
def web(r,prev,dt):
    # Optional root-managed numeric log. Rotation uses rename and reopen.
    path=Path("/var/log/drako-minute/requests.log")
    limit=2*1024*1024
    with path.open("rb") as f:
        stat=os.fstat(f.fileno())
        r.update(logId=stat.st_ino,logPos=stat.st_size)
        if "logPos" not in prev or not 0<dt<=95:
            return {}
        offset=prev["logPos"]
        chunk=b""
        if r["logId"]!=prev["logId"]:
            with path.with_suffix(".log.1").open("rb") as old:
                prior=os.fstat(old.fileno())
                if prior.st_ino!=prev["logId"] or not 0<=prior.st_size-offset<=limit:
                    return {}
                old.seek(offset)
                chunk=old.read(limit+1)
                offset=0
        if not 0<=stat.st_size-offset<=limit-len(chunk):return {}
        f.seek(offset)
        chunk+=f.read(stat.st_size-offset)
    total=bad=errors=0
    times=[]
    for line in chunk.splitlines():
        code,duration,api=line.split()[:3]
        total+=1
        bad+=code.startswith(b"4")
        errors+=code.startswith(b"5")
        if api==b"1" and code!=b"101":times.append(float(duration))
    return dict(apiTimingVersion=1,http=total,rps=total/dt,bad=bad,error=errors,**api_times(times))

def run():
    db,role,port=(x if x!="-" else "" for x in sys.argv[1:])
    tag=hashlib.sha256(json.dumps([db,role,port]).encode()).hexdigest()
    now=int(time.time())
    slot=now//60
    store=sqlite3.connect(str(root/"history.sqlite"))
    store.execute("CREATE TABLE IF NOT EXISTS samples(t INTEGER PRIMARY KEY, tag TEXT, data TEXT, raw TEXT)")
    last=store.execute("SELECT t,tag,raw FROM samples ORDER BY t DESC LIMIT 1").fetchone()
    if last and last[0]==slot:
        return
    r=host()
    for f in (network,io):
        try:r.update(f())
        except (ValueError,OSError,IndexError,StopIteration):pass
    r["at"]=now
    data={k:r[k] for k in ("up","cores","ram","avail","load1","load5","load15","disk","diskUsed","diskFree","tasks","swap")}
    data.update(busyRam=r["ram"]-r["avail"],ramPct=100*(1-r["avail"]/r["ram"]),diskPct=100*r["diskUsed"]/r["disk"],swapUsed=r["swap"]-r["swapFree"])
    if db:
        try:
            cmd=["/usr/bin/psql","-XAtqw","-v","ON_ERROR_STOP=1","-d",db]
            if role:cmd+=["-U",role]
            if port:cmd+=["-p",port]
            q="""BEGIN READ ONLY; SET LOCAL statement_timeout='2500ms'; SET LOCAL search_path=pg_catalog;
            SELECT json_build_object('dbSize',pg_database_size(datid),'clients',numbackends,
            'commits',xact_commit,'rolls',xact_rollback,'hits',blks_hit,'reads',blks_read,
            'waiting',(select count(*) from pg_stat_activity where datname=current_database() and wait_event_type='Lock'),
            'active',(select count(*) from pg_stat_activity where datname=current_database() and state='active' and pid<>pg_backend_pid()))
            FROM pg_stat_database WHERE datname=current_database(); COMMIT;"""
            pg=json.loads(subprocess.run(cmd,input=q,text=True,capture_output=True,timeout=5,check=True).stdout)
            r.update(pg)
            data.update({k:r[k] for k in ("dbSize","clients","active","waiting")})
            if r["hits"]+r["reads"]:data["cache"]=100*r["hits"]/(r["hits"]+r["reads"])
        except (OSError,ValueError,subprocess.SubprocessError):pass
    previous=json.loads(last[2]) if last else {}
    try:data.update(web(r,previous,now-previous.get("at",0)))
    except (OSError,ValueError):pass
    if last and 0<slot-last[0]<=1:
        prev=previous
        dt=now-prev["at"]
        if 0<dt<=95 and r["up"]>prev["up"]:
            def diff(k):return r[k]-prev[k]
            if diff("ticks")>0:
                data["cpu"]=100*(1-diff("rest")/diff("ticks"))
                data["cpuWait"]=100*diff("iow")/diff("ticks")
            for k in ("rx","tx","rd","wr","ops","commits","rolls"):
                if k in prev and k in r and diff(k)>=0 and (k not in ("commits","rolls") or tag==last[1]):
                    data[k+"Rate"]=diff(k)/dt
            if "commitsRate" in data and "rollsRate" in data:data["tps"]=data["commitsRate"]+data["rollsRate"]
            if "ioMs" in r and "ioMs" in prev and diff("ioMs")>=0:data["ioBusy"]=min(100,diff("ioMs")/(dt*10))
            if diff("ticks")>0:data["steal"]=100*diff("stolen")/diff("ticks")
    with store:
        store.execute("INSERT INTO samples VALUES(?,?,?,?)",(slot,tag,json.dumps(data,allow_nan=False),json.dumps(r,allow_nan=False)))
        store.execute("DELETE FROM samples WHERE t<=?",(slot-43200,))
    store.close()
if __name__=="__main__":run()
