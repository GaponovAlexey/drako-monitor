"""Bounded local PostgreSQL benchmark. Runs as the SSH user, never against their database."""
import json, os, shutil, subprocess, sys, tempfile, threading
from pathlib import Path

bindir = Path(sys.argv[1])
env = {"PATH": "/usr/bin:/bin", "LC_ALL": "C", "PGUSER": "bench",
       "PGPORT": "55481", "PGDATABASE": "postgres", "PGCONNECT_TIMEOUT": "2"}
cancel = threading.Event()
active = None

def watch():
    global active
    sys.stdin.buffer.read(1)
    cancel.set()
    if active is not None:
        active.terminate()

def emit(state, **values):
    print(json.dumps(dict(state=state, **values)), flush=True)

def run(binary, *args, limit=10):
    global active
    if cancel.is_set():
        raise InterruptedError()
    with subprocess.Popen([str(bindir / binary), *args], env=env, stdin=subprocess.DEVNULL,
                          stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL) as p:
        active = None if binary=="pg_ctl" else p
        try:
            if cancel.is_set() and binary!="pg_ctl":
                p.terminate()
            if p.wait(timeout=limit):
                raise RuntimeError()
        except subprocess.TimeoutExpired:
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
scripts = [
    (60, "SELECT id,title,done FROM task WHERE owner_id=:uid ORDER BY touched DESC LIMIT 20;"),
    (25, "SELECT id,title FROM task WHERE owner_id=:uid AND title ILIKE '%ab%' LIMIT 10;"),
    (15, r"""\set tid (:uid - 1) * 100 + random(1, 100)
BEGIN;
UPDATE task SET done=NOT done,touched=clock_timestamp() WHERE owner_id=:uid AND id=:tid;
INSERT INTO activity(task_id) VALUES (:tid);
COMMIT;""")
]

def stage(clients, burst=False):
    repeats=125 if burst else 400
    if shutil.disk_usage(".").free < 1024**3:
        raise RuntimeError()
    emit("running", clients=clients)
    files = []
    for i,(weight,sql) in enumerate(scripts):
        file = Path("action%d.sql" % i)
        file.write_text("\\set uid random(1, 1000)\n"+sql+"\n")
        files.extend(["-f", str(file)+"@"+str(weight)])
    prefix = "burst_" if burst else "log%d_" % clients
    run("pgbench", "-n", "-M", "prepared", "-c", str(clients), "-j", str(min(2,clients)),
        "-t", str(repeats), "-l", "--log-prefix="+prefix, *files, "postgres", limit=12)
    times, queries, start, end = [], 0, None, 0
    for file in Path(".").glob(prefix+"*"):
        for line in file.read_text().splitlines():
            _, _, elapsed, script, seconds, micros, *_ = line.split()
            stamp = int(seconds)*1000000 + int(micros)
            elapsed = int(elapsed)
            times.append(stamp if burst else elapsed)
            queries += 2 if int(script)==2 else 1
            start = min(start if start is not None else stamp, stamp-elapsed)
            end = max(end, stamp)
    if len(times)!=clients*repeats or end<=start:
        raise RuntimeError()
    if burst:
        times=[stamp-start for stamp in times]
    times.sort()
    span = (end-start)/1000000
    emit("stage", burst=burst, clients=clients, actions=len(times), aps=len(times)/span, qps=queries/span,
         mean=sum(times)/len(times)/1000, p95=times[(len(times)*95-1)//100]/1000, peak=times[-1]/1000)

def main():
    os.umask(0o077)
    os.nice(10)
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
            for count in (1,4,8,16):
                stage(count)
            stage(8, burst=True)
        finally:
            if Path("db/postmaster.pid").exists():
                subprocess.run([str(bindir/"pg_ctl"),"-D","db","-m","immediate","-w","-t","10","stop"],
                    env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,check=True)
            os.chdir("/tmp")

try:
    main()
    emit("done")
except Exception:
    emit("cancelled" if cancel.is_set() else "failed")
