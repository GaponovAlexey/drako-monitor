"""Bounded local PostgreSQL benchmark. Runs as the SSH user, never against their database."""
import time, json, os, shutil, subprocess, sys, tempfile, threading
from pathlib import Path

# @HOST_METRICS@

bindir = Path(sys.argv[1])
env = {"PATH": "/usr/bin:/bin", "LC_ALL": "C", "PGUSER": "bench",
       "PGPORT": "55481", "PGDATABASE": "postgres", "PGCONNECT_TIMEOUT": "2"}
cancel = threading.Event()
active = None

def watch():
    global active
    os.read(0,1)
    cancel.set()
    job = active
    if job is not None:
        try:
            job.terminate()
        except ProcessLookupError:
            pass

def emit(state, **values):
    print(json.dumps(dict(state=state, **values)), flush=True)

def snapshot(**metrics):
    for source in (host,io,network):
        try:
            metrics.update(source())
        except (OSError,ValueError,IndexError,StopIteration,KeyError):
            pass
    emit("sample",time=time.monotonic(),**metrics)

def run(binary, *args, limit=10, progress=None):
    global active
    if cancel.is_set():
        raise InterruptedError()
    with subprocess.Popen([str(bindir / binary), *args], env=env, stdin=subprocess.DEVNULL,
                          stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL) as p:
        active = None if binary=="pg_ctl" else p
        try:
            if cancel.is_set() and binary!="pg_ctl":
                p.terminate()
            deadline=time.monotonic()+limit
            tick=time.monotonic()+.1
            while True:
                remaining=deadline-time.monotonic()
                if remaining<=0:
                    raise subprocess.TimeoutExpired(binary,limit)
                try:
                    code=p.wait(timeout=min(max(0,tick-time.monotonic()),remaining))
                    break
                except subprocess.TimeoutExpired:
                    if cancel.is_set() and binary!="pg_ctl":
                        p.kill()
                        p.wait()
                        raise InterruptedError()
                    if progress:
                        progress()
                    else:
                        snapshot(clients=0)
                    tick+=.1
                    if tick<=time.monotonic():
                        tick=time.monotonic()+.1
            if code or cancel.is_set():
                raise RuntimeError()
        except BaseException:
            p.kill()
            p.wait()
            raise
        finally:
            active = None

schema = """
CREATE TABLE task(id int PRIMARY KEY, owner_id int, title text, done boolean, touched timestamptz);
INSERT INTO task SELECT i, (i-1)/100+1, 'Task '||i||' '||md5(i::text), false, now()
FROM generate_series(1,100000) i;
CREATE INDEX task_owner ON task(owner_id,touched DESC);
CREATE TABLE activity(task_id int REFERENCES task, created timestamptz DEFAULT now());
ANALYZE task;
"""
realistic=len(sys.argv)==5
burst_size=int(sys.argv[2])
weights=() if realistic else tuple(map(int,sys.argv[3:6]))
stage_seconds=0 if realistic else int(sys.argv[6])//4
scripts = [
    "SELECT id,title,done FROM task WHERE owner_id=:uid ORDER BY touched DESC LIMIT 20;",
    "SELECT id,title FROM task WHERE owner_id=:uid AND title ILIKE '%ab%' LIMIT 10;",
    r"""\set tid (:uid - 1) * 100 + random(1, 100)
BEGIN;
UPDATE task SET done=NOT done,touched=clock_timestamp() WHERE owner_id=:uid AND id=:tid;
INSERT INTO activity(task_id) VALUES (:tid);
COMMIT;"""
]

def stage(clients, burst=False):
    if shutil.disk_usage(".").free < 1024**3:
        raise RuntimeError()
    def db_blocks():
        # Only the private test cluster, between measured stages. No production SQL.
        try:
            sql="SELECT blks_hit,blks_read FROM pg_stat_database WHERE datname=current_database() AND current_setting('server_version_num')::int>=150000"
            result=subprocess.check_output([str(bindir/"psql"),"-X","-w","-At","-c",sql],
                env=env,stdin=subprocess.DEVNULL,stderr=subprocess.DEVNULL,timeout=1,text=True)
            hits,reads=map(int,result.strip().split("|"))
            return hits,reads
        except (subprocess.SubprocessError,ValueError,OSError):
            return None
    emit("running", clients=clients, burst=burst)
    files = []
    for i,(weight,sql) in enumerate(zip(weights,scripts)):
        file = Path("action%d.sql" % i)
        file.write_text("\\set uid random(1, 1000)\n"+sql+"\n")
        files.extend(["-f", str(file)+"@"+str(weight)])
    prefix = "burst_" if burst else "log%d_" % clients
    positions={}
    by_action = [[], [], []]
    times, queries, start, end = [], 0, None, 0
    def collect():
        nonlocal queries,start,end
        # Chart execution time consistently. Only the burst report includes queueing.
        if shutil.disk_usage(".").free < 1024**3:
            raise RuntimeError("Insufficient free space")
        values=[]
        before=queries
        window_start=None
        for file in Path(".").glob(prefix+"*"):
            with file.open("rb") as stream:
                stream.seek(positions.get(file,0))
                block=stream.read()
                stop=block.rfind(b"\n")+1
                positions[file]=positions.get(file,0)+stop
            for line in block[:stop].splitlines():
                _, _, elapsed, script, seconds, micros, *_ = line.split()
                stamp=int(seconds)*1000000+int(micros)
                elapsed=int(elapsed)
                values.append(elapsed)
                times.append(stamp if burst else elapsed)
                kind=int(script)
                by_action[kind].append(elapsed)
                queries+=2 if kind==2 else 1
                window_start=min(window_start or stamp,stamp-elapsed)
                start=min(start or stamp,stamp-elapsed)
                end=max(end,stamp)
        values.sort()
        if values and end>window_start:
            seconds=(end-window_start)/1000000
            snapshot(clients=clients,burst=burst,aps=len(values)/seconds,qps=(queries-before)/seconds,
                     latency=values[(len(values)*95-1)//100]/1000)
        elif not values:
            snapshot(clients=clients,burst=burst,aps=0,qps=0)
    duration=["-t",str(burst_size//clients)] if burst else ["-T",str(stage_seconds)]
    cache_before=db_blocks()
    run("pgbench", "-n", "-M", "prepared", "-c", str(clients), "-j", str(min(2,clients)),
        *duration, "-l", "--log-prefix="+prefix, *files, "postgres", limit=12 if burst else stage_seconds+9,progress=collect)
    if cancel.is_set():
        raise InterruptedError()
    collect()
    if not times or (burst and len(times)!=burst_size) or end<=start:
        raise RuntimeError()
    if burst:
        times=[stamp-start for stamp in times]
    times.sort()
    # pgbench has exited. Release only this stage's private logs.
    for file in positions:
        file.unlink()
    span = (end-start)/1000000
    breakdown=[]
    for kind, durations in enumerate(by_action):
        if not durations:
            continue
        durations.sort()
        count=len(durations)
        breakdown.append(dict(kind=kind, actions=count, mean=sum(durations)/count/1000,
                              p95=durations[(count*95-1)//100]/1000, peak=durations[-1]/1000))
    cache={}
    after=db_blocks() if cache_before and not cancel.is_set() else None
    if after:
        hits,reads=after[0]-cache_before[0],after[1]-cache_before[1]
        if min(hits,reads)>=0 and hits+reads:
            cache=dict(benchHitPct=100*hits/(hits+reads),benchHits=hits,benchReads=reads)
    emit("stage", **cache, breakdown=breakdown, span=span, queries=queries, burst=burst, clients=clients, actions=len(times), aps=len(times)/span, qps=queries/span,
         mean=sum(times)/len(times)/1000, p95=times[(len(times)*95-1)//100]/1000, peak=times[-1]/1000)

def main():
    os.umask(0o077)
    os.nice(10)
    snapshot(clients=0)
    threading.Thread(target=watch, daemon=True).start()
    with tempfile.TemporaryDirectory(prefix="drako-bench-",dir="/tmp") as folder:
        os.chdir(folder)
        env["PGHOST"]=folder
        env["HOME"]=folder
        try:
            run("initdb", "-D", "db", "-U", "bench", "--auth-local=trust", "--auth-host=reject",
                "--no-locale", "-E", "UTF8", "--no-sync")
            flags = ("-c listen_addresses= -c unix_socket_directories="+folder+
                     " -c shared_buffers=32MB -c max_connections=24 -c work_mem=1MB"
                     " -c max_parallel_workers_per_gather=0 -c statement_timeout=1500 -p 55481")
            run("pg_ctl","-D","db","-l","server.log","-o",flags,"-w","-t","6","start")
            Path("seed.sql").write_text(schema)
            run("psql","-X","-w","-v","ON_ERROR_STOP=1","-f","seed.sql")
            snapshot(clients=0,aps=0,qps=0)
            for count in (1,4,8,16):
                stage(count)
            stage(8 if burst_size%8==0 else 4, burst=True)
        finally:
            if Path("db/postmaster.pid").exists():
                subprocess.run([str(bindir/"pg_ctl"),"-D","db","-m","immediate","-w","-t","10","stop"],
                    env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,check=True)
            os.chdir("/tmp")

# @REPLAY@

try:
    if realistic:
        replay()
    else:
        main()
    snapshot(clients=0,aps=0,qps=0)
    emit("done")
except Exception as error:
    if os.environ.get("REPLAY_TRACE"):
        import traceback
        traceback.print_exc()
    reason=str(error) if type(error).__name__=="Refused" else ""
    emit("cancelled" if cancel.is_set() else "failed",reason=reason)
