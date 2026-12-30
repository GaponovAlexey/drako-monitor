import os, sys, time, json, subprocess, re, shutil, ipaddress
control=os.fdopen(3)
print("CONFIG",flush=True)
options=json.loads(control.readline())
sudo=["sudo","-n"] if options.get("sudo") and os.geteuid()!=0 else []
database=options.get("database","")
psql=[]
version=0
from pathlib import Path

def run(*args, data=None, limit=4):
    return subprocess.run(args, input=data or "", text=True, errors="replace",
        capture_output=True, timeout=limit, check=True, cwd="/tmp").stdout.strip()

# @COUNTERS@
def sql(q,db=None):
    statement = """BEGIN READ ONLY;
    SET LOCAL statement_timeout='2200ms';
    SET LOCAL lock_timeout='300ms';
    SET LOCAL search_path=pg_catalog;
    """ + "/*drako-monitor*/ " + q + "; COMMIT;"
    return json.loads(run(*psql,"-d",db or database,data=statement))

stats_schema=None
def stats_sql(q):
    global stats_schema
    if stats_schema is None:stats_schema=sql(stats_schema_sql)
    return sql(q.replace("@STATS@",stats_schema))

def discover():
    global database,psql,version
    if not shutil.which("psql"):
        return False
    args=["psql","-XAtqw","-v","ON_ERROR_STOP=1"]
    if options.get("port"):
        args+=["-p",options["port"]]
    if options.get("role"):
        args+=["-U",options["role"]]
    candidates=[args]
    if options.get("sudo"):
        candidates.append(["sudo","-n","-u","postgres"]+args)
    for cmd in candidates:
        psql=cmd
        try:
            if not database:
                auto=sql("""SELECT coalesce(json_agg(datname order by datname),'[]'::json)
                    FROM pg_database WHERE datallowconn AND NOT datistemplate AND datname<>'postgres'
                    AND has_database_privilege(datname,'CONNECT')""","postgres")
                if len(auto)>1:
                    return "choose"
                database=auto[0] if auto else "postgres"
                if not re.fullmatch(r"[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,62}",database):
                    return "choose"
            version=sql("select current_setting('server_version_num')::int")
            return "ok" if version>=140000 else "old"
        except Exception:
            pass
    return False

main_sql = """
WITH sessions AS MATERIALIZED (
  SELECT datname,pid,state,wait_event_type,xact_start,query_start,query_id,backend_start
  FROM pg_stat_activity WHERE backend_type='client backend' AND pid<>pg_backend_pid()
), a AS (
  SELECT count(*) AS clients,
    count(*) FILTER(WHERE state='active') AS active,
    count(*) FILTER(WHERE state='idle') AS idle,
    count(*) FILTER(WHERE state like 'idle in transaction%') AS idle_tx,
    count(*) FILTER(WHERE wait_event_type='Lock') AS waiting,
    coalesce(extract(epoch FROM now()-min(xact_start)),0) AS oldest,
    coalesce(extract(epoch FROM now()-min(query_start) FILTER(WHERE state='active')),0) AS longest
  FROM sessions WHERE datname=current_database()
)
SELECT json_build_object(
 'activity',(SELECT coalesce(json_agg(x),'[]'::json) FROM (
    SELECT pid,CASE WHEN state='active' OR xact_start IS NOT NULL THEN query_id::text END AS id,
      state='active' AS active,state AS session_state,wait_event_type AS wait_type,
      extract(epoch FROM clock_timestamp()-backend_start) AS age_sec,
      CASE WHEN state='active' THEN extract(epoch FROM now()-query_start)*1000 END AS duration,
      extract(epoch FROM now()-xact_start)*1000 AS transaction,
      CASE WHEN wait_event_type='Lock' THEN pg_blocking_pids(pid) ELSE '{}'::integer[] END AS blockers
    FROM sessions WHERE datname=current_database()
    ORDER BY xact_start NULLS LAST,pid
 ) x),
 'clients',clients,'active',active,'idle',idle,'idleTx',idle_tx,'waiting',waiting,
 'oldest',oldest,'longest',longest,'limit',current_setting('max_connections')::int,
 'clusterClients',(SELECT count(*) FROM sessions),
 'pgVersion',current_setting('server_version_num')::int,
 'pgUp',extract(epoch FROM now()-pg_postmaster_start_time()),
 'dbSize',coalesce(SIZE_BYTES::bigint,pg_database_size(current_database())), 'commits',xact_commit,'rolls',xact_rollback,
 'buffers',pg_size_bytes(current_setting('shared_buffers')), 'hits',blks_hit,'reads',blks_read,'returned',tup_returned,'fetched',tup_fetched,
 'inserted',tup_inserted,'updated',tup_updated,'deleted',tup_deleted,
 'temp',temp_bytes,'files',temp_files,'deadlocks',deadlocks,'conflicts',conflicts,
 'dbReset',d.stats_reset, 'wal',wal_bytes,'checkpoints',checkpoints_timed+checkpoints_req,
 'forced',checkpoints_req, 'written',buffers_checkpoint+buffers_clean+buffers_backend,
 'archiveAge',extract(epoch FROM now()-last_archived_time),'archiveCount',archived_count,
 'archiveFail',failed_count,'archiveBad',coalesce(last_failed_time>coalesce(last_archived_time,'epoch'::timestamptz),false)::int,
 'sessionsLost',sessions_abandoned+sessions_fatal+sessions_killed,
 'replicas',(SELECT count(*) FROM pg_stat_replication),
 'vacuum',(SELECT count(*) FROM pg_stat_progress_vacuum),
 'locks',(SELECT count(*) FROM pg_locks WHERE NOT granted)
) FROM pg_stat_database d, a, pg_stat_wal, pg_stat_bgwriter, pg_stat_archiver
WHERE d.datname=current_database()
"""
# Current sessions are live. Size is an expensive directory walk, shared for at most one minute.
# Nobody looks at the window: the desktop asks for the costly readings less often.
quiet=False
size_at=0
size_bytes=None
def database_sample():
    global size_at,size_bytes
    stamp=int(time.time())
    fresh=size_bytes is not None and 0<=stamp-size_at<(290 if quiet else 60)
    result=sql(main_sql.replace("SIZE_BYTES",str(size_bytes) if fresh else "NULL"))
    if not fresh:
        size_at,size_bytes=stamp,result.get("dbSize")
    result["dbSizeAt"]=size_at
    return result

tables_sql = """
WITH t AS MATERIALIZED (
 SELECT s.relid,s.schemaname||'.'||s.relname AS name, n_live_tup AS live,n_dead_tup AS dead,
  seq_scan AS scans,coalesce(idx_scan,0) AS indexes,seq_scan+coalesce(idx_scan,0) AS reads,
  n_tup_ins+n_tup_upd+n_tup_del AS writes,
  extract(epoch from now()-greatest(last_autovacuum,last_vacuum)) AS age,
  LAST_SCAN AS lastscan, jsonb_build_array(c.relfilenode,c.relpages,n_tup_ins,n_tup_upd,n_tup_del,
   vacuum_count,autovacuum_count,c.xmin::text,i.files) AS signature
 FROM pg_stat_user_tables s JOIN pg_class c ON c.oid=s.relid
 LEFT JOIN (SELECT indrelid,array_agg(ic.relfilenode ORDER BY indexrelid) files
    FROM pg_index JOIN pg_class ic ON ic.oid=indexrelid GROUP BY indrelid) i ON i.indrelid=s.relid
), listed AS (SELECT * FROM t ORDER BY relid LIMIT 3000),
sized AS MATERIALIZED (
 SELECT l.*, CASE WHEN old.value IS DISTINCT FROM l.signature THEN pg_table_size(l.relid) END AS heap,
 CASE WHEN old.value IS DISTINCT FROM l.signature THEN pg_indexes_size(l.relid) END AS idx
 FROM listed l LEFT JOIN jsonb_each('SIZE_CACHE'::jsonb) old ON old.key=l.relid::text)
SELECT json_build_object('databaseOid',(SELECT oid FROM pg_database WHERE datname=current_database()),'tablesN',count(*),'live',sum(live),'dead',sum(dead),
 'tracking',current_setting('track_counts')='on',
 'resetAt',(SELECT extract(epoch from stats_reset) FROM pg_stat_database WHERE datname=current_database()),
 'tables',(SELECT json_agg(sized ORDER BY relid) FROM sized))
FROM t
"""
scan_state={}
scan_reset=None
sizes={}
size_refreshed=float("-inf")
def table_sample():
    global scan_state,scan_reset,sizes,size_refreshed
    last="extract(epoch from greatest(last_seq_scan,last_idx_scan))" if version>=160000 else "NULL::numeric"
    refresh=time.monotonic()-size_refreshed>=(1740 if quiet else 600)
    prior={} if refresh else {k:v[0] for k,v in sizes.items()}
    encoded=json.dumps(prior,separators=(",",":"),allow_nan=False)
    if not re.fullmatch(r'[0-9":{},.\[\]nul-]+',encoded):encoded="{}"
    result=sql(tables_sql.replace("LAST_SCAN",last).replace("SIZE_CACHE",encoded))
    current={}
    reused=0
    for row in result["tables"] or []:
        key=str(row["relid"])
        signature=row.pop("signature")
        heap=row.pop("heap")
        if heap is None and key in sizes and sizes[key][0]==signature:
            _,heap,row["idx"]=sizes[key]
            reused+=1
        row["bytes"]=heap+row["idx"] if heap is not None and row["idx"] is not None else None
        if row["bytes"] is not None and result["tracking"]:current[key]=(signature,heap,row["idx"])
    result["tableSizesReused"]=reused
    sizes=current
    if refresh:size_refreshed=time.monotonic()
    observed=int(time.time())
    new={}
    for row in result["tables"] or []:
        key=(row["relid"],row["name"])
        prev=scan_state.get(key) if result["resetAt"]==scan_reset else None
        scans,indexes=row["scans"],row["indexes"]
        if not result["tracking"]:
            for k in ("reads","writes","scans","indexes","lastscan"):
                row[k]=None
            continue
        if prev and prev[0]<=scans and prev[1]<=indexes:
            row["recent"]=scans+indexes-prev[0]-prev[1]
            row["seqDelta"]=scans-prev[0]
            row["deadDelta"]=row["dead"]-prev[3]
            if row["writes"]>=prev[4]:
                row["writeDelta"]=row["writes"]-prev[4]
            if version<160000:
                row["lastscan"]=observed if row["recent"] else prev[2]
        new[key]=(scans,indexes,row["lastscan"],row["dead"],row["writes"])
    scan_state,scan_reset=new,result["resetAt"]
    return result

catalog_sql = """SELECT json_agg(json_build_array(label,fn)) FROM (
 SELECT relname::text AS label,false AS fn FROM pg_stat_user_tables
 UNION SELECT schemaname||'.'||relname,false FROM pg_stat_user_tables
 UNION SELECT relname::text,false FROM pg_class WHERE relnamespace='pg_catalog'::regnamespace
 UNION SELECT proname::text,true FROM pg_proc WHERE pronamespace<>'pg_catalog'::regnamespace
 UNION SELECT n.nspname||'.'||p.proname,true FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname<>'pg_catalog'
) c"""
# Never forward literal text, comments, quoted identifiers, or arbitrary tokens.
keywords=set("select from where as and not or in is null join inner outer left right on group order by limit offset having distinct union all asc desc with recursive update set insert into values returning delete conflict do nothing exists case when then else end filter over partition between like any cross lateral".split())
tokens=re.compile(r"""--[^\n]*|/\*|\$[a-zA-Z_0-9]*\$|\$\d+|[a-zA-Z_][a-zA-Z_0-9$]*|'(?:''|[^'])*'|"(?:""|[^"])*"|\d+(?:\.\d+)?|::|[(),.*=<>+/%-]|\s+|.""")
def shape(text):
    if len(text)>65536 or "\\" in text or "/*" in text or not text.isascii():
        return None
    out=[]
    for m in tokens.finditer(text):
        t=m[0].lower()
        if t.isspace() or t.startswith("--"): continue
        if t.endswith("$") or t in ("'",'"') or t.startswith("$$"): return None
        if t in keywords or t in ("::","(",")",",",".","*","=","<",">","+","/","%","-"): out.append(t.upper())
        elif t[0].isalpha() or t[0]=="_": out.append("id")
        else: out.append("?")
    return " ".join(out) if out and out[0] in ("SELECT","WITH","INSERT","UPDATE","DELETE") else None

query_meta={}
meta_at=float("-inf")
# Optional capabilities are detected independently. No CREATE EXTENSION or changes to the app.
budget_sql = """
WITH latest AS (SELECT trigger,started_at,finished_at,status,steps_total,steps
 FROM public.server_e2e_runs WHERE finished_at IS NOT NULL AND trigger IN ('release','schedule')
 ORDER BY started_at DESC LIMIT 8)
SELECT coalesce(json_agg(json_build_object('at',extract(epoch FROM started_at)::bigint,
 'trigger',trigger,'status',status,'total',steps_total,
 'steps',(SELECT json_agg(json_build_object('step',item->>'step','db',item->'db','code',item->>'code',
 'ms',item->'ms','ok',item->'ok','held',item->'held_ms','leases',coalesce(item->'leases',item->'open_leases'),'budget',item->'db_budget'))
 FROM jsonb_array_elements(steps::jsonb) item)) ORDER BY started_at DESC),'[]') FROM latest
"""
def audit_sample():
    status=dict(auditAt=int(time.time()))
    try:
        # Only a plain table is read: a view would run its functions with the rights of this connection.
        if not sql("""SELECT to_json(EXISTS(SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
         WHERE n.nspname='public' AND c.relname='server_e2e_runs' AND c.relkind='r'))"""):raise ValueError
        runs=sql(budget_sql)
        status["checks"]=[]
        for r in runs:
            if r["trigger"] not in ("release","schedule"):continue
            status["checks"].append(dict(at=r["at"],trigger=r["trigger"],total=r["total"],status=r["status"] if re.fullmatch(r"[a-z_]{1,24}",r["status"] or "") else "other"))
            for s in r["steps"] or []:
                if not re.fullmatch(r"[a-zA-Z0-9_.-]{1,80}",s["step"] or ""):continue
                if s["code"] not in ("DB_BUDGET","DB_REGRESSION",None):s["code"]="other"
                s["at"]=r["at"]
                status.setdefault("dbSteps",[]).append(s)
    except Exception:status["checksUnavailable"]=True
    return status

cpu_previous={}
cpu_clock=0
cpu_supported=None
def query_resources(snap):
    global cpu_supported,cpu_previous,cpu_clock
    if cpu_supported is None:
        try:
            cpu_supported=sql("""SELECT coalesce((SELECT to_json(n.nspname) FROM pg_extension e
              JOIN pg_namespace n ON n.oid=e.extnamespace WHERE e.extname='pg_stat_kcache'
              AND n.nspname IN ('public','drako_monitor_stats')
              AND current_setting('pg_stat_kcache.track',true) IN ('top','all')),'null'::json)""") or False
        except Exception:cpu_supported=False
    result=dict(cpuSource="unavailable",resourceAt=int(time.time()))
    if not cpu_supported:return result
    try:
        values=sql(f"""SELECT coalesce(json_agg(json_build_array(queryid::text,userid,
         exec_user_time*1000,exec_system_time*1000)),'[]') FROM {cpu_supported}.pg_stat_kcache()
         WHERE top AND dbid=(SELECT oid FROM pg_database WHERE datname=current_database())""")
        totals={}
        current={(k,u):(user,sys) for k,u,user,sys in values}
        for key,(user,system) in current.items():
            if key not in cpu_previous:continue
            x,y=cpu_previous[key]
            if user<x or system<y:continue
            t=totals.setdefault(key[0],[0,0])
            t[0]+=user-x
            t[1]+=system-y
        if cpu_clock:
            result.update(cpuSource="pg_stat_kcache",resourceFrom=cpu_clock,
                cpuRows=[dict(id=k,user=round(x,4),system=round(y,4)) for k,(x,y) in totals.items() if x+y>0])
        else:result["cpuSource"]="warming"
        cpu_previous=current
        cpu_clock=result["resourceAt"]
    except Exception:result["cpuSource"]="unreadable"
    return result

meta_epoch=None
last_query_at=0
def shared_sample():
    global size_at,size_bytes
    # Read the privileged history through the same owner-dropping helper as the archive.
    if not database or not (sudo or os.geteuid()==0) or not os.path.isfile("/usr/local/lib/drako-minute/.owned"):
        return None
    try:
        import hashlib
        tag=hashlib.sha256(json.dumps([options.get(k,"") for k in ("database","role","port")]).encode()).hexdigest()
        stamp,snap,measured,size=json.loads(run(*sudo,"/usr/bin/python3","-I","-",tag,data=baseline_export,limit=2))
        now=int(time.time())
        if not (last_query_at<stamp<=now and now-stamp<65):return None
        if type(size) is int and 0<=size<2**63 and type(measured) is int and size_at<measured<=now and now-measured<60:
            size_at,size_bytes=measured,size
        return stamp,snap
    except Exception:return None

def query_sample(shared):
    global meta_at,meta_epoch,last_query_at
    stamp,snap=shared if shared else (int(time.time()),stats_sql(queries_sql))
    last_query_at=stamp
    items=sorted(snap["items"] or [],key=lambda x:-x[3])
    ids={x[0] for x in items[:5000]}
    if meta_epoch!=snap["epoch"]:
        query_meta.clear()
        meta_epoch=snap["epoch"]
        meta_at=float("-inf")
    for k in query_meta.keys()-ids: del query_meta[k]
    age=time.monotonic()-meta_at
    refresh=age>=(890 if quiet else 600)
    missing=ids-query_meta.keys()
    shapes={}
    budget=3500000
    if (refresh and missing) or (not quiet or age>=890) and any(x[0] in missing for x in items[:200]):
        try:
            names={tuple(x) for x in sql(catalog_sql)}
            targets=",".join(str(int(k)) for k in missing)
            texts=stats_sql("""SELECT json_agg(json_build_array(queryid::text,left(query,65537))) FROM @STATS@.pg_stat_statements(true)
             WHERE toplevel AND dbid=(SELECT oid FROM pg_database WHERE datname=current_database()) AND queryid IS NOT NULL AND calls>0 AND queryid=ANY('{TARGETS}'::bigint[])""".replace("TARGETS",targets))
            for k,text in texts or []:
                if k not in missing or k in query_meta or not text: continue
                prefix=text[:2048].strip().lower()
                own=prefix.startswith("/*drako-monitor*/")
                if own: prefix=prefix[17:].lstrip()
                op=prefix.split(None,1)[0] if prefix else ""
                if op not in "select insert update delete with copy vacuum analyze create alter drop begin commit rollback show set explain call merge truncate".split(): op=None
                if "pg_database_size(" in text.lower() and "pg_stat_activity" in prefix: op="dbstats"
                elif "pg_stat_user_tables" in prefix and ("pg_table_size(" in prefix or "pg_total_relation_size(" in prefix): op="tablestats"
                elif "pg_stat_statements(" in prefix: op="querystats"
                label,fn=None,None
                for m in re.finditer(r"\b(?:from|join|into|update|copy|vacuum|analyze|select|call|truncate)\s+([a-z_][a-z_0-9$.]*)(\s*\()?",prefix):
                    pair=(m[1],bool(m[2]))
                    if pair in names:
                        label,fn=pair
                        break
                query_meta[k]=dict(op=op,relation=label,fn=fn,monitor=own or op in ("dbstats","tablestats","querystats"))
                safe=shape(text[17:] if own else text)
                if safe and len(safe)<=budget:
                    shapes[k]=safe
                    budget-=len(safe)
            meta_at=time.monotonic()
        except Exception:
            meta_at=time.monotonic() # keep numeric counters available on metadata timeout
    rows=[]
    for k,u,c,t,p,n,w in items:
        rows.append(dict(id=k,userid=u,calls=c,ms=t,avg=t/c,peak=p,rows=n,spill=w*snap["block"],**query_meta.get(k,{})))
    slow=[x for x in rows if x["avg"]>=100]
    return dict(**query_resources(snap),queryAt=stamp,sharedQuerySample=bool(shared),queries=rows[:5000],shapes=shapes,qEpoch=snap["epoch"],qcount=len(rows),slowN=len(slow),
                slowMs=sum(x["ms"] for x in slow),calls=sum(x["calls"] for x in rows),
                execMs=sum(x["ms"] for x in rows),qAge=time.time()-snap["epoch"])

def local_disk_dir(path,root):
    import stat
    try:
        info=os.lstat(path)
        return stat.S_ISDIR(info.st_mode) and info.st_dev==root
    except PermissionError:
        # Docker's parent is normally private. Use the same existing read context
        # as du, for these two fixed directory descriptors only.
        if sudo and path=="/var/lib/docker/containers":
            try:
                pair=run(*sudo,"stat","-c","%d %f","--","/var/lib/docker",path,limit=.5).splitlines()
                return len(pair)==2 and all(int(dev)==root and stat.S_ISDIR(int(mode,16))
                                            for dev,mode in (line.split() for line in pair))
            except (OSError,ValueError,subprocess.SubprocessError):
                pass
    except OSError:
        pass
    return False

def disk_parts(groups):
    # Only fixed, local directories. Never follow links or scan the whole volume.
    root=os.stat("/").st_dev
    paths={}
    for key,items in groups.items():
        try:
            local=[p for p in items if local_disk_dir(p,root)]
            if local:
                paths[key]=local
        except OSError:
            continue
    if not paths or not shutil.which("du"):
        return {}
    try:
        result=subprocess.run([*sudo,"du","-sx","-B1","--",*(p for items in paths.values() for p in items)],
            stdin=subprocess.DEVNULL,capture_output=True,timeout=.8,text=True,errors="replace",env={**os.environ,"LC_ALL":"C"})
        if result.returncode:
            return {}
        sizes={p:int(size) for size,p in (line.split("\t",1) for line in result.stdout.splitlines())}
        return {k:sum(sizes[p] for p in items) for k,items in paths.items() if all(p in sizes for p in items)}
    except (ValueError,OSError,subprocess.TimeoutExpired):
        return {}

def disk_totals():
    sizes=disk_parts({"logBytes":["/var/log"],"cacheBytes":["/var/cache"],
                      "backupBytes":["/var/backups","/var/lib/pgbackrest"]})
    # Keep permission errors and slow temporary trees isolated from core totals.
    sizes.update(disk_parts({"monitorBytes":["/var/lib/drako-minute"]}))
    sizes.update(disk_parts({"containerBytes":["/var/lib/docker/containers"]}))
    sizes.update(disk_parts({"updateBytes":["/var/lib/apt/lists","/var/lib/snapd/snaps"]}))
    sizes.update(disk_parts({"tempBytes":["/tmp","/var/tmp"]}))
    return sizes

previous={}
process_time=None
def processes():
    global previous,process_time
    now=time.monotonic()
    current={}
    grouped={}
    hz=os.sysconf("SC_CLK_TCK")
    page=os.sysconf("SC_PAGE_SIZE")
    for path in Path("/proc").glob("[0-9]*/stat"):
        try:
            row=read(path)
            head,rest=row.rsplit(")",1)
            fields=rest.split()
            name=head.split("(",1)[1]
            if not re.fullmatch(r"[a-zA-Z0-9_. -]{1,16}",name):
                continue
            ticks=int(fields[11])+int(fields[12])
            ident=(path.parent.name,fields[19])
            current[ident]=ticks
            mem=int(fields[21])*page
            if not mem:
                continue
            item=grouped.setdefault(name,dict(name=name,count=0,mem=0,cpu=None))
            item["count"]+=1
            item["mem"]=max(item["mem"],mem)
            if ident in previous and process_time and 0<now-process_time<26:
                item["cpu"]=(item["cpu"] or 0)+100*max(0,ticks-previous[ident])/hz/(now-process_time)
        except (OSError,ValueError,IndexError,UnicodeError):
            continue
    previous=current
    process_time=now
    return {"processes":list(grouped.values())}

def docker_storage():
    if not shutil.which("docker"):
        return {}
    try:
        lines=run(*sudo,"docker","system","df","--format","{{.Type}}|{{.Size}}",limit=3)
        result={}
        for line in lines.splitlines():
            kind,_,size=line.partition("|")
            key={"Images":"imageBytes","Build Cache":"buildBytes"}.get(kind)
            m=re.fullmatch(r"([0-9.]+)\s*([kKMGTPE]?)B",size)
            if key and m:
                result[key]=int(float(m[1])*1000**" KMGTPE".index(m[2].upper() or " "))
        return result
    except (OSError,ValueError,subprocess.SubprocessError):
        return {}

# Reuse the journal readers below. Both can report the same operation,
# and their initial backfill must not invalidate a fresh measurement.
storage_since = int(time.time())
storage_event = 0
def storage_sample(data):
    global storage_since, storage_event
    for key in ("diskEvents", "imageEvents"):
        for event in data.get(key, ()):
            if key == "imageEvents" or event["kind"] in (4, 5, 9):
                storage_event = max(storage_event, event["utc"])
    now = time.monotonic()
    wall = int(time.time())
    previous = cache.get("storage")
    if previous:
        started, result = previous
        age = now - started
        # A command is logged at start. Allow it to finish and coalesce bursts.
        changed = storage_event >= storage_since and wall - storage_event >= 60
        if age < (3600 if result else 300) and not (changed and age >= 60):
            return result
    storage_since = wall
    result = docker_storage()
    cache["storage"] = (now, result)
    return result

# Only numeric event kinds leave the host. sudo logs record intent, not exit status.
operation_since=0
operation_before=0
operation_remaining=250
def operation_window(start,end,cap):
    # Seek forward in a bounded interval. A reverse grep for the last N
    # matches can scan the entire journal even on an almost idle server.
    pattern=r'COMMAND=/(usr/)?bin/(rm [^\n]{0,500}precheck-|(ba)?sh [^\n]{0,1500}precheck-|pgbackrest |docker ((system|builder|image|volume|container|buildx) prune|rmi |build |pull )|apt(-get)? |journalctl --vacuum)|msg="image created"|^Started drako-noble-upgrade-|^(Starting|Started) (logrotate|systemd-tmpfiles-clean)\.service\b'
    try:
        lines=run(*sudo,"journalctl","--no-pager","--quiet","--since=@"+str(start),
                  "--until=@"+str(end),"--grep="+pattern,"--output-fields=MESSAGE,_COMM","-o","json",
                  "SYSLOG_IDENTIFIER=sudo","SYSLOG_IDENTIFIER=dockerd","SYSLOG_IDENTIFIER=systemd",limit=45)
    except subprocess.CalledProcessError as err:
        if err.returncode!=1 or err.stderr.strip():
            raise
        lines=""
    events=set()
    for line in lines.splitlines()[-cap:]:
        record=json.loads(line)
        msg=record.get("MESSAGE")
        if not isinstance(msg,str):
            continue
        comm=record.get("_COMM")
        kind=0
        if comm=="dockerd" and 'msg="image created"' in msg:
            kind=5
        elif comm=="systemd" and re.match(r"Started drako-noble-upgrade-",msg):
            kind=6
        elif comm=="systemd" and re.match(r"^(Starting|Started) (logrotate|systemd-tmpfiles-clean)\.service\b",msg):
            unit=msg.split()[1]
            kind={"logrotate.service":11,"systemd-tmpfiles-clean.service":12}.get(unit,0)
        elif comm=="sudo" and "COMMAND=" in msg:
            cmd=msg.split("COMMAND=",1)[1]
            if re.search(r"(?:^|[;&\s])(?:/usr/bin/|/bin/)?rm\s+[^;&|]*\s/var/lib/postgresql/precheck-[\w.-]+(?=['\s;]|$)",cmd):
                kind=1
            elif re.match(r"\S*/pgbackrest .*?\brestore\b",cmd):
                kind=2 if "--pg1-path=/var/lib/postgresql/precheck-" in cmd else 3
            elif re.match(r"\S*/docker (?:rmi |(?:system|builder|image|volume|container|buildx) prune\b)",cmd):
                kind=4
            elif re.match(r"\S*/docker (?:pull|build) ",cmd):
                kind=9
            elif re.match(r"\S*/apt(?:-get)? (?:\S+ )*(?:remove|purge|clean|autoremove)\b",cmd):
                kind=7
            elif re.match(r"\S*/apt(?:-get)? (?:\S+ )*(?:upgrade|install)\b",cmd):
                kind=6
            elif re.match(r"\S*/journalctl --vacuum-",cmd):
                kind=8
            elif re.match(r"\S*/pgbackrest (?:\S+ )*backup\b",cmd):
                kind=10
        if kind:
            events.add((int(record["__REALTIME_TIMESTAMP"])//1000000,kind))
    return events

def disk_operations():
    global operation_since,operation_before,operation_remaining
    if not shutil.which("journalctl"):
        return {}
    now=int(time.time())
    cutoff=now-86400
    if not operation_since or now<operation_since:
        operation_since=operation_before=now
        operation_remaining=250
    events=operation_window(max(cutoff,operation_since-60),now,250)
    operation_since=now
    # Keep live events current while filling older history newest first.
    # One small slice per existing collector pass, never a catch-up loop.
    if operation_remaining and operation_before>cutoff:
        start=max(cutoff,operation_before-900)
        try:
            older=operation_window(start,operation_before,operation_remaining)
        except (OSError,ValueError,KeyError,TypeError,subprocess.SubprocessError):
            pass  # Keep the boundary for the next pass and deliver the live events.
        else:
            operation_remaining-=len(older)
            operation_before=start
            events.update(older)
    return {"diskEvents":[{"utc":t,"kind":k} for t,k in sorted(events)]}


# Backfill outside the sample path. Never queue overlapping journal scans.
import threading, queue
operation_results=queue.Queue()
operation_thread=None
operation_due=0
def read_operations():
    try:
        operation_results.put(disk_operations())
    except (OSError,ValueError,KeyError,TypeError,subprocess.SubprocessError):
        operation_results.put({})

def operation_sample():
    global operation_thread,operation_due
    result={}
    if operation_thread is None or not operation_thread.is_alive():
        if not operation_results.empty():
            result=operation_results.get_nowait()
        if time.monotonic()<operation_due:
            return result
        operation_due=time.monotonic()+30
        operation_thread=threading.Thread(target=read_operations,daemon=True)
        operation_thread.start()
    return result

# Filter on the daemon at the journal index, excluding container stdout.
# Search it once per connection, at low priority and outside the sample path, then only what is new.
image_since=0
image_found=set()
image_results=queue.Queue()
image_thread=None
image_due=0
def image_events():
    # A creation event on this host, not an image build timestamp from a registry.
    global image_since
    now=int(time.time())
    try:
        lines=run(*sudo,*(["nice","-n","19"] if shutil.which("nice") else []),
                  "journalctl","SYSLOG_IDENTIFIER=dockerd","--since=@"+str(max(now-30*86400,image_since-60)),
                  *(["-n","80"] if now-image_since>300 else []),
                  "--grep=image created","-o","json","--output-fields=MESSAGE","--no-pager",limit=60)
    except subprocess.CalledProcessError as err:
        if err.returncode!=1 or err.stderr.strip():
            return {}
        lines="" # no matches
    for line in lines.splitlines():
        entry=json.loads(line)
        msg=entry.get("MESSAGE")
        if isinstance(msg,str) and 'msg="image created"' in msg:
            image_found.add(int(entry["__REALTIME_TIMESTAMP"])//1000000)
    image_since=now
    recent=sorted(t for t in image_found if t>=now-30*86400)[-80:]
    image_found.clear()
    image_found.update(recent)
    return {"imageEvents":[{"utc":t} for t in recent]}

def read_images():
    try:
        image_results.put(image_events())
    except (OSError,ValueError,KeyError,TypeError,subprocess.SubprocessError):
        image_results.put({})

def image_sample():
    global image_thread,image_due
    result={}
    if not shutil.which("journalctl") or not shutil.which("docker"):
        return result
    if image_thread is None or not image_thread.is_alive():
        if not image_results.empty():
            result=image_results.get_nowait()
        if time.monotonic()<image_due:
            return result
        image_due=time.monotonic()+120
        image_thread=threading.Thread(target=read_images,daemon=True)
        image_thread.start()
    return result

def services():
    fmt="{{.Name}} {{.Id}} {{.State.Status}} {{.RestartCount}}"
    ids=run(*sudo,"docker","ps","-aq").split()
    result=[]
    if ids:
        for line in run(*sudo,"docker","inspect","--type=container","--format",fmt,*ids).splitlines():
            name,ident,status,restarts=line.split()
            base="/sys/fs/cgroup/system.slice/docker-"+ident+".scope/"
            item=dict(name=name.lstrip("/"),status=status,restarts=int(restarts),log_id=ident)
            if status=="running":
                try:
                    item["mem"]=int(read(base+"memory.current"))
                    item["usec"]=int(read(base+"cpu.stat").split()[1])
                except OSError:
                    pass
            result.append(item)
    return {"containers":result}

def web():
    # Restrict the aggregate to complete new log lines after the initial sample.
    global cursor
    numeric=os.path.isfile("/etc/systemd/system/drako-minute.service.d/metrics.conf")
    path="/var/log/drako-minute/requests.log" if numeric else "/var/log/nginx/access.log"
    inode,size=map(int,run(*sudo,"stat","-c","%i %s",path).split())
    old=cursor
    cursor=(inode,size)
    if not old or old[0]!=inode or old[1]>size or size-old[1]>2097152:
        return {}
    if size==old[1]:
        return dict(http=0,bad=0,error=0,apiSlow=0)
    chunk=subprocess.run([*sudo,"tail","-c","+"+str(old[1]+1),path],stdin=subprocess.DEVNULL,
        timeout=2,capture_output=True,check=True).stdout[:size-old[1]]
    if numeric:
        entries=re.findall(rb"(?m)^([1-5]\d\d) (\d+(?:\.\d+)?) ([01]) (GET|POST|HEAD|PUT|DELETE|PATCH|OPTIONS|OTHER)$",chunk)
        codes=[code for code,_,_,_ in entries]
        requests=((verb,code,float(duration)) for code,duration,api,verb in entries if api==b"1")
    else:
        codes=re.findall(rb'"\s+([1-5]\d\d)\s+',chunk)
        def logged():
            for m in re.finditer(rb'"(GET|POST|HEAD|PUT|DELETE|PATCH|OPTIONS) /api/[^"\n]*" ([1-5]\d\d) ([^\n]*)',chunk):
                rt=re.search(rb'(?:^|\s)(?:rt|request_time)=(\d+(?:\.\d+)?)$',m[3].rstrip())
                yield m[1],m[2],float(rt[1]) if rt else None
        requests=logged()
    if not codes:return {}
    methods={}
    times=[]
    for verb,code,seconds in requests:
        if code==b"101":continue
        verb=verb.decode()
        row=methods.setdefault(verb,dict(method=verb,n=0,errors=0,slow=0,timed=0))
        row["n"]+=1
        row["errors"]+=int(code.startswith(b"5"))
        if seconds is not None:
            times.append(seconds)
            row["timed"]+=1
            row["slow"]+=int(seconds>=1)
            row["peak"]=max(row.get("peak",0),round(seconds*1000))
    timing=api_times(times) if len(times)==sum(x["n"] for x in methods.values()) else {}
    return dict(**timing,methods=list(methods.values()),http=len(codes),bad=sum(c.startswith(b"4") for c in codes),error=sum(c.startswith(b"5") for c in codes))

# Match just this transport. A shared key or a shared network is not a device ID.
def connection():
    try:
        import pwd
        source,port,_,_=os.environ["SSH_CONNECTION"].split()
        return str(ipaddress.ip_address(source)),int(port),pwd.getpwuid(os.getuid()).pw_name
    except (KeyError,ValueError,ImportError,OSError):
        return None

transport=connection()
started=time.time()

def device_labels():
    # Only an explicit server-side alias leaves the server, never the fingerprint.
    try:
        path=Path("/etc/drako-monitor/ssh-devices.tsv")
        if not path.is_file() or path.stat().st_size>65536:
            return {}
        labels={}
        for line in path.read_text(encoding="utf-8").splitlines():
            key,_,label=line.partition("\t")
            if re.fullmatch(r"SHA256:[A-Za-z0-9+/]{43}",key) and 0<len(label)<=48 and label.isprintable():
                labels[key]=label if key not in labels else ""
        return labels
    except (OSError,UnicodeError):
        return {}

def cloudflare_exits(rows):
    path=Path("/etc/drako-monitor/cloudflare.db")
    if not rows or not path.is_file():
        return
    try:
        import sqlite3
        from contextlib import closing
        with closing(sqlite3.connect(path.as_uri()+"?mode=ro&immutable=1",uri=True)) as db:
            found={}
            for row in rows:
                addr=row["address"]
                if addr not in found:
                    ip=ipaddress.ip_address(addr)
                    prefixes=[str(ipaddress.ip_network((ip,n),strict=False)) for n in range(ip.max_prefixlen,0,-1)]
                    params=",".join("?" for _ in prefixes)
                    found[addr]=db.execute("SELECT region FROM exits WHERE prefix IN ("+params+") ORDER BY CAST(substr(prefix,instr(prefix,'/')+1) AS INTEGER) DESC LIMIT 1",prefixes).fetchone()
                if found[addr]:
                    row["network"]=row.get("warp") or "Cloudflare"
                    row["region"]=found[addr][0]
    except (ImportError,OSError,ValueError):
        return
    except sqlite3.Error:
        return

def warp_entries(name):
    path=Path("/etc/drako-monitor")/name
    try:
        if path.is_file() and path.stat().st_size<=65536:
            return set(path.read_text(encoding="utf-8").splitlines())
    except (OSError,UnicodeError):
        pass
    return set()

def annotate_logins(rows):
    cloudflare_exits(rows)
    matched=False
    for row in rows:
        row.pop("warp",None)
        source=(row["address"],row.pop("port"),row["user"])
        if not matched and transport==source and 0<=started-row["at"]<60:
            row["current"]=1
            matched=True
    annotate_geo(rows)

def annotate_geo(rows,country_only=False):
    # Optional local database only. No web lookups.
    city=Path("/usr/share/GeoIP/GeoLite2-City.mmdb")
    countries=city.with_name("GeoLite2-Country.mmdb")
    dbip=city.with_name("dbip-city-lite.mmdb")
    if not city.is_file() and dbip.is_file():
        city=dbip
    if not rows or not (city.is_file() or countries.is_file()):
        return
    try:
        import geoip2.database
        with geoip2.database.Reader(str(city if city.is_file() else countries)) as db:
            known={}
            for row in rows:
                if "network" in row:
                    continue
                try:
                    address=row["address"]
                    if address not in known:
                        known[address]=None
                        known[address]=db.city(address) if city.is_file() else db.country(address)
                    place=known[address]
                    if place is None:
                        continue
                    code=place.country.iso_code or ""
                    if city==dbip:
                        row["dbip"]=1
                    if city.is_file() and place.location.latitude is not None and place.location.longitude is not None:
                        row.update(lat=round(place.location.latitude),lon=round(place.location.longitude),country=code)
                    row["country"]=code
                    if country_only:continue
                    if city.is_file():
                        area=place.subdivisions.most_specific
                        parts=(place.city.name,area.iso_code or area.name,code)
                        row["region"]=", ".join(dict.fromkeys(x for x in parts if x))
                    else:
                        row["region"]=code
                except Exception:
                    continue
    except Exception:
        return

def require_journal():
    if not shutil.which("journalctl"):
        raise RuntimeError()
    if not sudo and os.geteuid()!=0:
        import grp
        names={grp.getgrgid(n).gr_name for n in os.getgroups()}
        if not names.intersection({"systemd-journal","adm","wheel"}):
            raise PermissionError()

journal_windows={}
def journal_window(name,*filters):
    require_journal()
    now=time.time_ns()//1000
    cutoff=now-86400*1000000
    previous,rows=journal_windows.get(name,(cutoff,[]))
    if now<previous:
        previous,rows=cutoff,[]
    # Start at the previous read's start, including its boundary second.
    # A cursor identifies an event even when timestamps and messages coincide.
    start=max(cutoff,previous)//1000000
    # Asking for the last N matches can scan backwards past --since.
    # Seek forward on live reads. Bound the initial or catch-up export.
    tail=["-n","5001"] if now-previous>120*1000000 else []
    try:
        raw=run(*sudo,"journalctl","--quiet","--no-pager","--since=@"+str(start),
                *tail,"-o","json","--output-fields=MESSAGE",*filters,limit=3)
    except subprocess.CalledProcessError as err:
        # journalctl --grep returns 1 when the interval has no matches.
        if err.returncode!=1 or err.stderr.strip() or err.stdout.strip() or not any(f.startswith("--grep=") for f in filters):
            raise
        raw=""
    events={r["__CURSOR"]:r for r in rows if int(r["__REALTIME_TIMESTAMP"])>=cutoff}
    for line in raw.splitlines()[-5001:]:
        row=json.loads(line)
        if int(row["__REALTIME_TIMESTAMP"])>=cutoff:
            events[row["__CURSOR"]]=row
    rows=sorted(events.values(),key=lambda r:int(r["__REALTIME_TIMESTAMP"]))[-5001:]
    journal_windows[name]=(now,rows)
    return rows

def firewall():
    result={"fwAt":int(time.time())}
    try:
        status=run(*sudo,"ufw","status","verbose",limit=2)
        if status.startswith("Status: active"):
            result["ufw"]="on"
            result["fwLogging"]=int("Logging: on" in status)
            # Port-based inbound allow rules only. Port numbers alone do not imply reachability.
            allowed=set()
            for line in status.splitlines():
                m=re.match(r"^(.*?)\s+ALLOW IN\s+(.+?)(?:\s+#.*)?$",line)
                if not m:
                    continue
                target=m[1].replace(" (v6)","").split(" on ")[0].split()[-1]
                if re.fullmatch(r"[0-9][0-9,:]*(?:/(?:tcp|udp))?",target):
                    allowed.add(target.upper())
            result["fwRules"]="   ·   ".join(sorted(allowed,key=lambda p:(int(re.match(r"\d+",p)[0]),p)))
        elif status.startswith("Status: inactive"):
            result["ufw"]="off"
    except (OSError,subprocess.SubprocessError,IndexError,ValueError):
        pass
    try:
        sockets=set()
        for line in run(*sudo,"ss","-H","-lntu","-p",limit=2).splitlines():
            fields=line.split()
            if len(fields)<5 or fields[0] not in ("tcp","udp"):
                continue
            host,_,port=fields[4].rpartition(":")
            host=host.split("%")[0].strip("[]")
            if not port.isdigit() or not host:
                continue
            if host!="*":
                addr=ipaddress.ip_address(host)
                if (getattr(addr,"ipv4_mapped",None) or addr).is_loopback:
                    continue
            proc=re.search(r'users:\(\("([\w.-]{1,24})"',line)
            name=proc[1] if proc else ""
            if name=="systemd-network" and port in ("68","546"):
                name="DHCP"
            sockets.add((int(port),fields[0].upper(),name))
        result["fwPorts"]="   ·   ".join(f"{port}/{proto}"+(f" ({name})" if name else "") for port,proto,name in sorted(sockets))
    except (OSError,subprocess.SubprocessError,ValueError):
        pass
    try:
        logs=journal_window("firewall","_TRANSPORT=kernel",r"--grep=^\[UFW BLOCK\] IN=\S+ OUT= ")
        if not logs and result.get("fwLogging")!=1:
            return result
        seen={}
        groups={}
        for row in logs[-5000:]:
            words=row["MESSAGE"].split()
            fields={}
            for word in words:
                if "=" in word:
                    k,v=word.split("=",1)
                    fields.setdefault(k,v)
            stamp=int(row["__REALTIME_TIMESTAMP"])
            try:
                address=str(ipaddress.ip_address(fields.get("SRC","")))
            except ValueError:
                address=""
            proto=fields.get("PROTO","")
            if not re.fullmatch(r"[A-Z0-9_-]{1,12}",proto):
                proto="—"
            port=fields.get("DPT","")
            if not re.fullmatch(r"[0-9]{1,5}",port) or int(port)>65535:
                port=""
            group=groups.setdefault((address,proto,port),dict(address=address,proto=proto,port=port,packets=0,attempts=0))
            group["at"]=stamp//1000000
            group["packets"]+=1
            if proto!="TCP" or "SYN" not in words or "ACK" in words or not address or not port:
                continue
            key=(address,fields.get("SPT"),fields.get("DST"),port)
            if key not in seen or stamp-seen[key]>=60000000:
                group["attempts"]+=1
                seen[key]=stamp
        rows=sorted(groups.values(),key=lambda r:(r["packets"],r["at"]),reverse=True)
        annotate_geo(rows,country_only=True)
        result.update(fwAttempts=sum(r["attempts"] for r in rows),
                      fwUdp=sum(r["packets"] for r in rows if r["proto"]=="UDP"),
                      fwPackets=sum(r["packets"] for r in rows),fwLimit=int(len(logs)>5000),fwSources=rows)
    except (OSError,RuntimeError,ValueError,KeyError,TypeError,AttributeError,subprocess.SubprocessError):
        pass
    return result

login_salt=os.urandom(32)
def logins():
    lines=journal_window("logins","_COMM=sshd","_COMM=sshd-session","_COMM=sshd-auth")
    if not lines:
        return {}
    accepted=[]
    import hmac,hashlib
    labels=device_labels()
    warp=warp_entries("warp.tsv")
    roaming=warp_entries("warp-roaming.tsv")
    failed=0
    for entry in lines[-5000:]:
        text=entry.get("MESSAGE","")
        if not isinstance(text,str):
            continue
        if re.match(r"^Failed (?:password|publickey|keyboard-interactive\S*|none|hostbased) for ",text):
            failed+=1
        m=re.match(r"^Accepted ([a-zA-Z0-9_./-]+) for ([a-zA-Z0-9_.@-]{1,64}) from ([0-9a-fA-F:.]+) port ([0-9]+)",text)
        if m:
            try:
                addr=str(ipaddress.ip_address(m.group(3)))
                micros=int(entry["__REALTIME_TIMESTAMP"])
                fp=re.match(r" ssh2: \S+ (SHA256:[A-Za-z0-9+/]{43})(?:\s|$)",text[m.end():]) if m.group(1)=="publickey" else None
                network=""
                if fp and fp.group(1)+"\t"+addr in warp:
                    network="Cloudflare WARP"
                elif fp and fp.group(1) in roaming:
                    network="≈ Cloudflare WARP"
                accepted.append(dict(at=micros//1000000,event=str(micros),user=m.group(2),
                                     group=hmac.new(login_salt,fp.group(1).encode(),hashlib.sha256).hexdigest()[:32] if fp else "",
                                     warp=network,
                                     device=labels.get(fp.group(1),"") if fp else "",
                                     method=m.group(1),address=addr,port=int(m.group(4))))
            except (ValueError,KeyError):
                continue
    recent=accepted[-25:][::-1]
    annotate_logins(recent)
    return dict(loginAt=int(time.time()),logins=recent,accepted=len(accepted),failed=failed,limited=len(lines)>5000)

def system():
    result={}
    def state(unit,prop="ActiveState"):
        return run("systemctl","show","-p",prop,"--value",unit,limit=2)
    if shutil.which("systemctl"):
        if state("nginx.service","LoadState")=="loaded":
            result["nginx"]=state("nginx.service")
        if state("postgresql.service","LoadState")=="loaded":
            result["postgres"]=state("postgresql.service")
        if options.get("timer"):
            name=options["timer"]
            result["backup"]=state(name+".timer")
            result["backupResult"]=state(name+".service","Result")
    return result

dbstate=discover()
if version>=170000:
    main_sql=main_sql.replace("checkpoints_timed+checkpoints_req","num_timed+num_requested").replace("checkpoints_req","num_requested").replace("buffers_checkpoint+buffers_clean+buffers_backend","buffers_written+buffers_clean").replace("pg_stat_bgwriter,","pg_stat_bgwriter, pg_stat_checkpointer,")
def session_cache():
    # Local opt-in only. No proxy, redirects, credentials, identifiers or SQL text.
    if not Path("/etc/drako-monitor/session-cache.enabled").is_file():
        return {}
    import http.client
    conn=http.client.HTTPConnection("127.0.0.1",3000,timeout=1)
    try:
        begin=time.monotonic()
        conn.request("GET","/api/health/deep")
        res=conn.getresponse()
        if res.status!=200:
            raise ValueError()
        summary=json.loads(res.read(65536))["auth_10m"]
        elapsed=round(1000*(time.monotonic()-begin))
        count=summary["session_lookups"]
        ratio=summary["cache_hit_ratio"]
        if type(count)!=int or count<0 or summary["window_s"]!=600:
            raise ValueError()
        if count==0:
            return {"healthMs":elapsed,"authChecks":0,"authSaved":0}
        if type(ratio) not in (float,int) or not 0<=ratio<=1:
            raise ValueError()
        return {"healthMs":elapsed,"authChecks":count,"authSaved":round(count*ratio),"authPct":100*ratio}
    finally:
        conn.close()

# Numeric history is returned in bounded daily pages. Never open another user's
# database as root. Drop privileges to the collector account first.
minute_day=None
minute_stop=False
minute_refresh=0
history_reader=r"""
import os,sys,json,sqlite3,stat
base="/var/lib/drako-minute"
info=os.stat(base)
if not info.st_uid or not stat.S_ISDIR(info.st_mode):sys.exit(1)
if os.getuid()==0:
    os.setgroups([])
    os.setgid(info.st_gid)
    os.setuid(info.st_uid)
"""
baseline_export=history_reader+r"""
import gzip,io
def read_one(file,q):
    db=sqlite3.connect("file:"+base+"/"+file+".sqlite?mode=ro",uri=True,timeout=.3)
    try:
        db.execute("PRAGMA trusted_schema=off")
        return db.execute(q,(sys.argv[1],)).fetchone()
    finally:db.close()
stamp,blob=read_one("queries","SELECT stamp,data FROM baseline WHERE id=1 AND tag=? AND length(data)<=4194304")
with gzip.GzipFile(fileobj=io.BytesIO(blob)) as f:
    body=f.read(8388609)
    if len(body)>8388608:sys.exit(1)
    snap=json.loads(body)
if type(stamp)!=int or type(snap["epoch"]) not in (int,float) or type(snap["block"])!=int:sys.exit(1)
seen=set()
for r in snap["items"] or []:
    if len(r)!=7 or type(r[0])!=str or str(int(r[0]))!=r[0] or not -(2**63)<=int(r[0])<2**63:sys.exit(1)
    # PostgreSQL's JSON conversion may encode an OID as a decimal string.
    if type(r[1]) not in (str,int) or str(int(r[1]))!=str(r[1]) or not 0<=int(r[1])<2**32:sys.exit(1)
    key=(r[0],int(r[1]))
    if key in seen or any(type(x) not in (float,int) for x in r[2:]):sys.exit(1)
    seen.add(key)
raw=json.loads(read_one("history","SELECT raw FROM samples WHERE tag=? ORDER BY t DESC LIMIT 1")[0])
print(json.dumps([stamp,snap,raw.get("at",0),raw.get("dbSize")],allow_nan=False,separators=(",",":")))
"""
minute_export=history_reader+r"""
db=sqlite3.connect("file:"+base+"/history.sqlite?mode=ro",uri=True,timeout=1)
db.execute("PRAGMA trusted_schema=off")
a=int(sys.argv[1])
tag=sys.argv[2]
rows=[]
for t,data in db.execute("select t,data from samples where t>=? and t<? and tag=? order by t limit 1440",(a,a+1440,tag)):
    item=json.loads(data)
    if type(item)==dict:
        # Early snapshots included the entire lifetime of upgraded connections.
        if item.pop("apiTimingVersion",0)!=1:
            for key in ("apiPeak","apiAvg","apiSlow"):item.pop(key,None)
        rows.append(dict({k:v for k,v in item.items() if type(v) in (float,int) and len(k)<25},minute=t))
limits=db.execute("select min(t),max(t) from samples where tag=?",(tag,)).fetchone()
latest=db.execute("select data from samples where tag=? order by t desc limit 1",(tag,)).fetchone()
print(json.dumps([rows,limits,int(bool(latest and "dbSize" in json.loads(latest[0])))],allow_nan=False))
"""
query_export=history_reader+r"""
import gzip,io
db=sqlite3.connect("file:"+base+"/queries.sqlite?mode=ro",uri=True,timeout=1)
db.execute("PRAGMA trusted_schema=off")
oldest,until,since=map(int,sys.argv[1:4])
tag=sys.argv[4]
out=[]
size=0
def batch(lo,hi):
    global size
    for t,blob in db.execute("SELECT t,data FROM frames WHERE tag=? AND t>=? AND t<? ORDER BY t DESC LIMIT 181",(tag,lo,hi)):
        if size>=350000 or len(out)>=180:return t+1
        with gzip.GzipFile(fileobj=io.BytesIO(blob)) as f:
            raw=f.read(1000001)
        if len(raw)>1000000:continue
        size+=len(raw)
        out.append([t,json.loads(raw)])
    return 0
more=batch(since+1,2147483647) if since else 0
if not more and until>oldest:more=batch(oldest,until)
print(json.dumps([out,more],separators=(",",":"),allow_nan=False))
"""
# Read only numeric records as the service account. One pass for both windows.
compare_export=history_reader+r"""
import gzip,io,time
tag=sys.argv[1]
a,b,c,d=map(int,sys.argv[2:])
windows=[(a,b),(c,d)]
def connect(name):
    db=sqlite3.connect("file:"+base+"/"+name+".sqlite?mode=ro",uri=True,timeout=2)
    db.execute("PRAGMA trusted_schema=off")
    return db
q=connect("queries")
h=connect("history")
args=(tag,a,b,c,d)
where=" WHERE tag=? AND ((t>? AND t<=?) OR (t>? AND t<=?)) ORDER BY t"
totals=[{},{}]
coverage=[0,0]
partial=[False,False]
for t,blob in q.execute("SELECT t,data FROM frames"+where,args):
    with gzip.GzipFile(fileobj=io.BytesIO(blob)) as f:
        start,end,missing,rows=json.loads(f.read(1000000))
    for i,(lo,hi) in enumerate(windows):
        if not lo<t<=hi:continue
        coverage[i]+=1
        partial[i]|=missing
        m=totals[i]
        for key,calls,ms,n,tmp,peak,upper in rows:
            if not isinstance(key,str) or not key.lstrip("-").isdigit() or len(key)>20:continue
            if key not in m and len(m)>=50000:raise ValueError()
            r=m.setdefault(key,[0,0,0,0,-1,0])
            r[0]+=calls
            r[1]+=ms
            r[2]+=n
            r[3]+=tmp
            if peak is not None:r[4]=max(r[4],peak)
            r[5]=max(r[5],upper)
metrics=[{},{}]
counts=[0,0]
fields="cpu ramPct diskPct ioBusy rdRate wrRate clients active waiting apiAvg apiPeak".split()
for t,raw in h.execute("SELECT t,data FROM samples"+where,args):
    item=json.loads(raw)
    for i,(lo,hi) in enumerate(windows):
        if not lo<t<=hi:continue
        counts[i]+=1
        for name in fields:
            x=item.get(name)
            if type(x) not in (int,float) or (name.startswith("api") and item.get("apiTimingVersion")!=1):continue
            r=metrics[i].setdefault(name,[0,0,0])
            r[0]+=x
            r[1]+=1
            r[2]=max(r[2],x)
print(json.dumps([dict(minutes=coverage[i],partial=partial[i] or coverage[i]!=hi-lo,
    samples=counts[i],metrics=metrics[i],queries=[[k,*v] for k,v in totals[i].items()])
    for i,(lo,hi) in enumerate(windows)],allow_nan=False,separators=(",",":")))
"""
def compare_archive(command):
    packet={"compare":[]}
    try:
        import hashlib
        if not re.fullmatch(r"compare(?: [0-9]{7,9}){4}",command):return
        dates=command.split()[1:]
        a,b,c,d=map(int,dates)
        now=int(time.time())//60
        if not (now-43201<=a<b<=now+1 and now-43201<=c<d<=now+1):return
        tag=hashlib.sha256(json.dumps([options.get(k,"") for k in ("database","role","port")]).encode()).hexdigest()
        result=json.loads(run(*sudo,"/usr/bin/python3","-I","-",tag,*dates,data=compare_export,limit=55))
        packet["compare"]=result
    except Exception:pass
    finally:send_packet(packet)

query_until=None
query_since=0
query_next=0
def archived_queries():
    import hashlib
    global query_until,query_since,query_next
    now=int(time.time())//60
    if time.monotonic()<query_next or not (sudo or os.geteuid()==0) or not os.path.isfile("/usr/local/lib/drako-minute/.owned"):
        return {}
    tag=hashlib.sha256(json.dumps([options.get(k,"") for k in ("database","role","port")]).encode()).hexdigest()
    if query_until is None:query_until=now+1
    query_next=time.monotonic()+max(5,63-time.time()%60)
    frames,more=json.loads(run(*sudo,"/usr/bin/python3","-I","-",str(now-2940),str(query_until),str(query_since),tag,data=query_export,limit=4))
    if frames:query_since=max(query_since,frames[0][0])
    query_until=more if query_since else None
    if more:query_next=0
    return {"queryFrames":[f for _,f in frames],"queryLoading":bool(more)}

def minutes():
    import hashlib
    global minute_day,minute_stop,minute_refresh
    if (minute_stop and time.monotonic()<minute_refresh) or not (sudo or os.geteuid()==0) or not os.path.isfile("/usr/local/lib/drako-minute/.owned"):
        return {}
    now=int(time.time())//60
    if minute_stop or minute_day is None:minute_day=now//1440*1440
    tag=hashlib.sha256(json.dumps([options.get(k,"") for k in ("database","role","port")]).encode()).hexdigest()
    rows,(first,last),pg=json.loads(run(*sudo,"/usr/bin/python3","-I","-",str(-1440 if minute_stop else minute_day),tag,data=minute_export,limit=4))
    result={"minutes":[] if minute_stop else rows,"minuteAt":last*60 if last else None,"minutePg":pg}
    minute_day-=1440
    if first is None or minute_day+1440<=first or minute_day+1440<=now-43200:minute_stop=True
    minute_refresh=time.monotonic()+300
    return result


def unused():
    return sql("""SELECT json_build_object('statsSince',(SELECT extract(epoch from stats_reset)::bigint FROM pg_stat_database WHERE datname=current_database()),
    'unused',coalesce((SELECT json_agg(x) FROM (
      SELECT s.schemaname||'.'||s.relname AS relation,s.indexrelname AS name,pg_relation_size(s.indexrelid) AS bytes
      FROM pg_stat_user_indexes s JOIN pg_index i ON i.indexrelid=s.indexrelid
      WHERE s.idx_scan=0 AND i.indisvalid AND NOT (i.indisunique OR i.indisprimary OR i.indisexclusion OR i.indisreplident)
      AND NOT EXISTS (SELECT 1 FROM pg_constraint c WHERE c.conindid=s.indexrelid)
      ORDER BY bytes DESC NULLS LAST LIMIT 12) x),'[]'::json))""")

health_time=0
health_data={}
def health():
    global health_time
    if time.monotonic()>=health_time:
        health_time=time.monotonic()+600
        threading.Thread(target=probe,daemon=True).start()
    return health_data

def probe():
    global health_data
    out={}
    if shutil.which("apt"):
        try:
            lines=run("apt","list","--upgradable",limit=7).splitlines()
            rows=[x for x in lines if "/" in x and " " in x]
            out.update(updates=len(rows),securityUpdates=sum("-security" in x for x in rows),
                       reboot=int(Path("/run/reboot-required").exists()))
        except Exception:pass
    try:
        import email.utils
        pem=run(*sudo,"find","/etc/letsencrypt/live","-name","fullchain.pem","-exec","openssl","x509","-noout","-enddate","-in","{}",";")
        out["certUntil"]=min(email.utils.parsedate_to_datetime(x.split("=",1)[1]).timestamp() for x in pem.splitlines() if x.startswith("notAfter="))
    except Exception:pass
    if shutil.which("pgbackrest") and database:
        try:
            elevated=["sudo","-n","-u","postgres"] if sudo or os.geteuid()==0 else []
            config=[]
            if re.fullmatch("[A-Za-z0-9_][A-Za-z0-9_.-]{0,62}",database):
                file="/etc/pgbackrest/"+database+".conf"
                try:
                    run(*elevated,"test","-r",file)
                    config=["--config="+file,"--stanza="+database]
                except Exception:pass
            reports=json.loads(run(*elevated,"pgbackrest",*config,"info","--output=json",limit=9))
            if len(reports)==1 and (config or reports[0].get("name")==database):
                report=reports[0]
                out["repoStatus"]=report["status"]["code"]
                copies=[x for x in report["backup"] if not x.get("error")]
                out["copies"]=len(copies)
                if copies:
                    last=max(copies,key=lambda b:b["timestamp"]["stop"])
                    out.update(copyAt=last["timestamp"]["stop"],copySize=last["info"]["size"])
        except Exception:pass
    health_data=out

cursor=None
cache={}
# Only explicit user commands may start the isolated benchmark.
bench_script = None  # @BENCH@
bench_proc = None
output_lock = threading.Lock()

def send_packet(packet):
    with output_lock:
        print(json.dumps(packet,separators=(",",":"),allow_nan=False),flush=True)

def bench_check():
    if dbstate!="ok":return "database",""
    if os.geteuid()==0:return "root",""
    folder=Path("/usr/lib/postgresql")/str(version//10000)/"bin"
    missing=[x for x in ("initdb","pg_ctl","postgres","psql","pgbench") if not os.access(folder/x,os.X_OK)]
    return ("tools",", ".join(missing)) if missing else ("",str(folder))

def bench_tools():
    reason,folder=bench_check()
    return None if reason else folder

def relay_benchmark(worker):
    terminal={"state":"failed"}
    try:
        for line in worker.stdout:
            event=json.loads(line)
            if event["state"] in ("done","failed","cancelled"):
                terminal=event
                break
            send_packet({"bench":event})
    finally:
        worker.stdin.close()
        worker.wait()
        send_packet({"bench":terminal})

# @STALE@

def clear_stale():
    """A run removes its own copy. The system clears it at a restart. Remove here what is left."""
    leases=[]
    try:
        if not any(stale_copies()):return
        import fcntl
        # PostgreSQL may still be starting after a reboot, so do not ask it for its version.
        # A running test, also from another desktop, holds the same lock on its pgbench.
        for path in Path("/usr/lib/postgresql").glob("*/bin/pgbench"):
            leases.append(open(path,"rb"))
            fcntl.flock(leases[-1],fcntl.LOCK_EX|fcntl.LOCK_NB)
        remove_stale()
    except OSError:pass
    finally:
        for lease in leases:lease.close()

def benchmark(command):
    global bench_proc
    if command=="cancel-bench":
        if bench_proc is not None:
            bench_proc.stdin.close()
        return
    if bench_proc is not None and bench_proc.poll() is None:
        send_packet({"bench":{"state":"busy"}})
        return
    real=re.fullmatch(r"bench real (100|500|1000|2000|3000|5000|10000) (12|20|40|60|120)",command)
    match=real or re.fullmatch(r"bench (100|500|1000|2000|3000|5000|10000) ([1-9][0-9]?) ([1-9][0-9]?) ([1-9][0-9]?) (12|20|40|60|120)",command)
    if not match or not real and sum(map(int,match.groups()[1:4]))!=100:
        send_packet({"bench":{"state":"failed"}})
        return
    try:
        if maintenance_busy() or release_session():
            send_packet({"bench":{"state":"busy"}})
            return
    except (OSError,subprocess.SubprocessError):
        send_packet({"bench":{"state":"failed"}})
        return
    folder=bench_tools()
    if not folder:
        send_packet({"bench":{"state":"missing"}})
        return
    try:
        mem = int(re.search(r"MemAvailable:\s+(\d+)",Path("/proc/meminfo").read_text()).group(1))
        if mem<768*1024 or shutil.disk_usage("/tmp").free<1024**3 or os.getloadavg()[0]>=len(os.sched_getaffinity(0)):
            send_packet({"bench":{"state":"busy"}})
            return
        import fcntl
        before=host()
        time.sleep(0.3)
        after=host()
        if after["rest"]-before["rest"]<=0.2*(after["ticks"]-before["ticks"]):
            send_packet({"bench":{"state":"busy"}})
            return
        lease=open(Path(folder)/"pgbench","rb")
        try:
            fcntl.flock(lease,fcntl.LOCK_EX|fcntl.LOCK_NB)
        except BlockingIOError:
            send_packet({"bench":{"state":"busy"}})
            return
        arguments=[*match.groups()]
        if real:
            # The replay reads the workload and takes its copy through the same access as the monitor.
            at=psql.index("psql")
            arguments.append(json.dumps(dict(prefix=psql[:at],connection=psql[at+4:],database=database)))
        bench_proc=subprocess.Popen([sys.executable,"-I","-u","-c",bench_script,folder,*arguments],
            cwd="/tmp",stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,
            text=True,start_new_session=True,pass_fds=(lease.fileno(),))
        threading.Thread(target=relay_benchmark,args=(bench_proc,),daemon=True).start()
    except Exception:
        send_packet({"bench":{"state":"failed"}})

# Fixed desktop operations. Monitor MCP exposes only filtered reads. No log messages in samples.
ops_lock = threading.Lock()
log_stop = None

def os_info():
    try:
        fields=dict(line.split("=",1) for line in read("/etc/os-release").splitlines() if "=" in line)
        return fields.get("PRETTY_NAME","Linux").strip('"')[:96],fields.get("ID","").strip('"')=="ubuntu"
    except OSError:
        return "Linux",False

os_name,ubuntu=os_info()
apt_available=bool(shutil.which("apt-get") and shutil.which("apt"))
package_offer=None
can_manage=bool(sudo or os.geteuid()==0)
can_reboot=can_manage and bool(shutil.which("systemctl")) and Path("/run/systemd/system").is_dir()
can_install=can_reboot and bool(shutil.which("systemd-run")) and apt_available
reboot_key=os.urandom(16).hex()
maintenance_unit="drako-monitor-apt.service"

def maintenance_busy():
    if not can_reboot:return False
    state=run("systemctl","list-units","--no-legend","--no-pager","--plain",
              "--state=activating,active,reloading,deactivating",maintenance_unit,limit=5)
    return bool(state.strip())

def package_locks():
    return held_locks(("/var/lib/dpkg/lock","/var/lib/dpkg/lock-frontend","/var/cache/apt/archives/lock","/var/lib/apt/lists/lock"))

def release_locks():
    # Optional list kept by the server owner: one lock file path per line, held while a release runs.
    try:listing=Path("/etc/drako-monitor/reboot-locks").read_text()
    except FileNotFoundError:return None
    return [x.strip() for x in listing.splitlines() if x.strip().startswith("/")]

def release_locked():
    try:return held_locks(release_locks() or ())
    except (OSError,ValueError,subprocess.SubprocessError):return True

def release_quiet(seconds=60):
    # A release may let go of its lock between steps, so one free reading is not enough.
    try:
        now=time.monotonic()
        end,renew=now+seconds,now
        while now<end:
            if now>=renew:
                paths=release_locks()
                if paths is None:return True
                ids,renew=lock_ids(paths),now+5
            if ids_held(ids):return False
            time.sleep(.2)
            now=time.monotonic()
        return True
    except (OSError,ValueError,subprocess.SubprocessError):return False

def reboot_blocked():
    if bench_proc is not None and bench_proc.poll() is None:return "busy"
    if maintenance_busy() or package_locks():return "maintenance"
    return "release" if release_session() or release_locked() else ""

def lock_id(path):
    try:
        info=os.stat(path)
        return info.st_dev,info.st_ino
    except PermissionError:
        # A release lock may sit in a root-only folder: read its two numbers through sudo.
        if not sudo:raise
        try:device,inode=run(*sudo,"stat","-L","-c","%d %i","--",path).split()
        except subprocess.CalledProcessError as error:
            if "No such file or directory" in (error.stderr or ""):raise FileNotFoundError(path)
            raise
        return int(device),int(inode)

def held_locks(paths):
    return ids_held(lock_ids(paths))

def lock_ids(paths):
    ids=set()
    for path in paths:
        try:device,inode=lock_id(path)
        except FileNotFoundError:continue
        ids.add((os.major(device),os.minor(device),inode))
    return ids

def ids_held(ids):
    # Inspect kernel locks, never delete or unlock files.
    for line in read("/proc/locks").splitlines():
        parts=line.split()
        if len(parts)<6 or parts[1]=="->":continue
        dev=parts[5].split(":")
        if len(dev)==3 and (int(dev[0],16),int(dev[1],16),int(dev[2])) in ids:return True
    return False

def release_offer(details=None):
    def unavailable(reason):
        if details is not None:details["offerError"]=reason
        return ""
    if not ubuntu or not shutil.which("do-release-upgrade"):return unavailable("missing")
    try:
        check=subprocess.run(["do-release-upgrade","-c"],stdin=subprocess.DEVNULL,
            capture_output=True,text=True,errors="replace",env={**os.environ,"LC_ALL":"C"},timeout=30)
        output=check.stdout+"\n"+check.stderr
        match=re.search(r"New release '([0-9]+\.[0-9]+(?:\.[0-9]+)?(?: LTS)?)' available",output)
        if match:return match[1]
        if re.search(r"failed to connect|network is unreachable|temporary failure|timed out|check your internet|connection refused",output,re.I):
            return unavailable("network")
        if "No new release found" in output:return "none"
        return unavailable("exit "+str(check.returncode))
    except subprocess.TimeoutExpired:
        return unavailable("timeout")
    except OSError:
        return unavailable("missing")

def package_candidates():
    # Only installed package names and versions leave the server. Never return repository URLs.
    listing=subprocess.run(["apt","list","--upgradable"],stdin=subprocess.DEVNULL,capture_output=True,
        check=True,text=True,errors="replace",env={**os.environ,"LC_ALL":"C"},timeout=30)
    rows=[]
    for line in listing.stdout.splitlines():
        if not line or line.startswith("Listing"):continue
        m=re.fullmatch(r"([a-z0-9][a-z0-9+.-]*)/(\S+) (\S+) ([a-z0-9-]+) \[upgradable from: ([^] ]+)\]",line)
        if not m:raise ValueError("APT listing")
        name,suites,new,arch,old=m.groups()
        if not re.fullmatch(r"[a-zA-Z0-9.+:~-]+",new):raise ValueError("APT version")
        rows.append(dict(name=name if arch=="all" else name+":"+arch,current=old,candidate=new,
                         security=any(x.endswith("-security") for x in suites.split(","))))
    if len(rows)>4096:raise ValueError("Too many updates")
    return sorted(rows,key=lambda x:(not x["security"],x["name"]))

# Desktop-only release workflow. No command text or target version comes from the client.
release_ticket=None
release_name="drako-ubuntu-release"
def release_session():
    if not ubuntu:return ""
    if shutil.which("tmux") and subprocess.run(["tmux","has-session","-t","="+release_name],
            stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,timeout=4).returncode==0:
        return "tmux"
    if shutil.which("screen"):
        ls=subprocess.run(["screen","-ls"],stdin=subprocess.DEVNULL,capture_output=True,text=True,timeout=4)
        if re.search(r"^\s*\d+\.drako-ubuntu-release\s",ls.stdout,re.M):return "screen"
    return ""

compat_script=None  # @COMPAT@
def release_status():
    def passes(*args):
        try:
            run(*args,limit=15)
            return True
        except (OSError,subprocess.SubprocessError):
            return False
    free=shutil.disk_usage("/").free
    boot=shutil.disk_usage("/boot").free
    var=shutil.disk_usage("/var").free
    offer={}
    target=release_offer(offer)
    try:
        inventory=json.loads(run("/usr/bin/python3","-I","-c",compat_script,target,limit=35))
    except (OSError,ValueError,subprocess.SubprocessError):
        inventory=dict(third=-1,compat=[],indexes={})
    tools=shutil.which("tmux") or shutil.which("screen")
    auth=can_manage and (not sudo or passes(*sudo,"-l","/usr/bin/do-release-upgrade"))
    ssh=can_manage and passes(*sudo,"/usr/sbin/sshd","-t")
    busy=maintenance_busy() or package_locks()
    healthy=False
    pending=held=-1
    if can_manage and not busy:
        try:
            healthy=not run(*sudo,"dpkg","--audit",limit=15) and passes("apt-get","-s","check")
            pending=len(package_candidates())
            held=len(run("apt-mark","showhold",limit=15).splitlines())
        except (OSError,ValueError,subprocess.SubprocessError):
            healthy=False
    reboot=Path("/run/reboot-required").exists()
    space=free>=5*1024**3 and var>=3*1024**3 and boot>=300*1024**2
    ready=bool(target not in ("","none") and tools and auth and ssh and not busy and
               healthy and pending==0 and held==0 and not reboot and space)
    return dict(**inventory,**offer,target=target,free=free,boot=boot,var=var,space=space,ssh=ssh,auth=auth,
                tools=bool(tools),healthy=healthy,pending=pending,held=held,reboot=reboot,busy=busy,
                backup=health_data.get("copyAt") if health_data.get("repoStatus")==0 else None,ready=ready)

# Wait for a human at the attached terminal. Never feed answers to Ubuntu's installer.
release_console=r"""
import os,sys,time,subprocess,socket
target=sys.argv[1]
if not sys.stdin.isatty() or not sys.stdout.isatty():
    sys.exit(1)
print("Ubuntu -> "+target+" | SSH and services may stop. Review the installer before proceeding.")
print("Type "+target+" to start, or press Enter to cancel: ",end="",flush=True)
with socket.socket(socket.AF_UNIX,socket.SOCK_DGRAM) as ready:
    ready.sendto(b"ready",sys.argv[2])
start=time.monotonic()
if input().strip()!=target:
    sys.exit(0)
offer=subprocess.run(["/usr/bin/do-release-upgrade","-c"],capture_output=True,text=True,
                     env={**os.environ,"LC_ALL":"C"},timeout=45)
if time.monotonic()-start>300 or ("New release '"+target+"' available") not in offer.stdout or os.path.exists("/run/reboot-required"):
    input("Release check expired or changed. Press Enter to close.")
    sys.exit(1)
code=subprocess.call(sys.argv[3:])
input("Ubuntu installer exit code: "+str(code)+". Press Enter to close.")
"""

def release_request(arg):
    global release_ticket,package_offer
    if not ubuntu or not apt_available:return dict(error="unavailable")
    if bench_proc is not None and bench_proc.poll() is None:return dict(error="busy")
    active=release_session()
    if arg=="session":return dict(session=active)
    if active:return dict(session=active)
    if arg=="audit":return release_status()
    ticket=release_ticket
    release_ticket=None
    if arg!="check":
        if not ticket or arg!="start:"+ticket[0] or time.monotonic()-ticket[1]>300:return dict(error="expired")
        if maintenance_busy() or package_locks():return dict(error="maintenance")
        # Refresh metadata only after consent. Pending packages invalidate the confirmation.
        run(*sudo,"apt-get","-o","Acquire::Retries=0","--error-on=any","update",limit=120)
    report=release_status()
    if arg=="check":
        if report["ready"]:
            report["ticket"]=os.urandom(16).hex()
            release_ticket=(report["ticket"],time.monotonic(),report["target"])
        return report
    if not report["ready"] or report["target"]!=ticket[2]:return dict(error="expired")
    package_offer=None
    engine="tmux" if shutil.which("tmux") else "screen"
    launcher=["tmux","new-session","-d","-s",release_name] if engine=="tmux" else ["screen","-dmS",release_name]
    # A detached launcher can exit successfully even when its child failed to start.
    # Wait for the terminal prompt itself, once, without touching the installer's stdin.
    import socket,tempfile
    try:
        with tempfile.TemporaryDirectory(dir="/tmp") as folder, socket.socket(socket.AF_UNIX,socket.SOCK_DGRAM) as ready:
            address=os.path.join(folder,"prompt")
            ready.bind(address)
            ready.settimeout(6)
            run(*launcher,"/usr/bin/python3","-I","-c",release_console,ticket[2],address,*sudo,"/usr/bin/do-release-upgrade",limit=10)
            if ready.recv(16)!=b"ready" or release_session()!=engine:return dict(error="console")
    except (OSError,subprocess.SubprocessError):
        return dict(error="console")
    return dict(session=engine)

def package_request(arg):
    global package_offer,health_data,reboot_key
    if bench_proc is not None and bench_proc.poll() is None:return dict(error="busy")
    if arg.startswith("reboot:"):
        if not can_reboot or arg!="reboot:"+reboot_key:return dict(error="expired")
        error=reboot_blocked()
        if not error and not release_quiet():error="release"
        # Anything could have started during the wait: repeat every check right before the restart.
        error=error or reboot_blocked()
        if error:return dict(error=error)
        reboot_key=os.urandom(16).hex()
        run(*sudo,"systemctl","--no-block","reboot",limit=15)
        return dict(ok=True)
    if not apt_available or not can_manage:return dict(error="unavailable")
    if maintenance_busy():return dict(error="maintenance")
    apt=[*sudo,"apt-get","-o","Acquire::Retries=0","-o","Acquire::http::Timeout=15","-o","Acquire::https::Timeout=15"]
    if arg=="check":
        package_offer=None
        run(*apt,"--error-on=any","update",limit=120)
        rows=package_candidates()
        release=release_offer()
        key=os.urandom(12).hex()
        package_offer=(key,time.monotonic(),rows)
        health_data={**health_data,"updates":len(rows),"securityUpdates":sum(x["security"] for x in rows)}
        return dict(items=rows,key=key,release=release,ok=True)
    install=arg.startswith("install:")
    if install:arg=arg[len("install:"):]
    match=re.fullmatch(r"([a-f0-9]{24}):(security|all|[0-9]{1,4})",arg)
    if not match or not package_offer:return dict(error="expired")
    key,stamp,rows=package_offer
    if match[1]!=key or time.monotonic()-stamp>900 or package_candidates()!=rows:return dict(error="expired")
    choice=match[2]
    selected=[r for i,r in enumerate(rows) if choice=="all" or choice==str(i) or (choice=="security" and r["security"])]
    if not selected:return dict(error="expired")
    targets=[x["name"]+"="+x["candidate"] for x in selected]
    if install:
        if not can_install:return dict(error="unavailable")
        if package_locks():return dict(error="maintenance")
        package_offer=None
        # A transient system service keeps dpkg alive even if SSH is restarted.
        # Keep existing local configuration. Never force removals, held packages or downgrades.
        command=[*sudo,"systemd-run","--quiet","--wait","--collect","--unit="+maintenance_unit,
                 "--property=Type=exec","--setenv=DEBIAN_FRONTEND=noninteractive",
                 "/usr/bin/apt-get","-o","Dpkg::Options::=--force-confold",
                 "--only-upgrade","--no-remove","-y","install",*targets]
        try:
            run(*command,limit=3600)
            remaining=package_candidates()
            health_data={**health_data,"updates":len(remaining),"securityUpdates":sum(x["security"] for x in remaining),
                         "reboot":int(Path("/run/reboot-required").exists())}
            return dict(ok=True,count=len(targets),reboot=health_data["reboot"],remaining=len(remaining),
                        security=health_data["securityUpdates"])
        except (OSError,subprocess.SubprocessError,ValueError):
            return dict(error="verify")
    run(*apt,"--download-only","--only-upgrade","--no-remove","-y","install",*targets,limit=300)
    return dict(ok=True,count=len(targets))

def desktop_request(command):
    try:
        action,arg=command.split()
        if action=="updates" and arg=="list" and apt_available:return dict(items=package_candidates())
        if action=="release":return release_request(arg)
        if action=="packages":
            if release_session():return dict(error="maintenance")
            return package_request(arg)
        if action in ("journal","journal-services","journal-errors","journal-warnings","journal-warnings-services") and arg in ("1","24","168"):
            flags=[r"--grep=^(?!\[UFW (?:BLOCK|REJECT)\])"] if action.endswith("-services") else []
            priority="err" if action=="journal-errors" else "warning..warning" if "warnings" in action else "warning"
            try:
                text=run(*sudo,"journalctl","--no-pager","--quiet","-o","json",
                         "--output-fields=PRIORITY,MESSAGE,_SYSTEMD_UNIT,SYSLOG_IDENTIFIER,_COMM",*flags,
                         "-p",priority,"--since=@"+str(int(time.time())-3600*int(arg)),"-n","200",limit=12)
            except subprocess.CalledProcessError as error:
                if flags and error.returncode==1 and not error.stderr.strip():
                    return dict(items=[])
                raise
            rows=[]
            for line in text.splitlines():
                try:
                    entry=json.loads(line)
                    when=int(entry["__REALTIME_TIMESTAMP"])//1000000
                    level=int(entry.get("PRIORITY",3))
                except (KeyError,TypeError,ValueError):
                    continue
                msg=entry.get("MESSAGE")
                if not isinstance(msg,str):msg="[binary]"
                source=entry.get("_SYSTEMD_UNIT") or entry.get("SYSLOG_IDENTIFIER") or entry.get("_COMM") or "system"
                rows.append(dict(at=when,level=level,source=str(source)[:100],
                    text=msg[:2048]+("…" if len(msg)>2048 else "")))
            return dict(items=rows)
        if action=="log-snapshot" and re.fullmatch(r"[a-f0-9]{64}(?::[0-9]{10}:[0-9]{10})?",arg):
            cid,*bounds=arg.split(":")
            flags=[]
            cap=100
            if bounds:
                a,b=map(int,bounds)
                if not time.time()-604810<=a<b<=time.time()+60 or b-a>86400:return dict(error="range")
                flags=["--since",bounds[0],"--until",bounds[1]]
                cap=1000
            import selectors
            # Bound both the raw stream and time spent on this read, independent of follow mode.
            with subprocess.Popen([*sudo,"docker","logs","--timestamps",*flags,"--tail",str(cap+1),cid],
                    stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.STDOUT,cwd="/tmp") as proc:
                deadline=time.monotonic()+6
                data=bytearray()
                try:
                    with selectors.DefaultSelector() as events:
                        events.register(proc.stdout,selectors.EVENT_READ)
                        while True:
                            remaining=deadline-time.monotonic()
                            if remaining<=0 or not events.select(remaining):return dict(error="timeout")
                            chunk=os.read(proc.stdout.fileno(),16384)
                            if not chunk:break
                            data.extend(chunk)
                            if len(data)>4194304:return dict(error="oversize")
                    if proc.wait(timeout=max(.1,deadline-time.monotonic())):return dict(error="failed")
                finally:
                    if proc.poll() is None:proc.kill()
            rows=[]
            lines=data.decode("utf8","replace").splitlines()
            for line in lines[-cap:]:
                match=re.match(r"^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{1,9}Z) (.*)",line)
                if match:rows.append(dict(utc=match[1],text=match[2][:2048]))
            return dict(items=rows,limited=len(lines)>cap or len(rows)<min(len(lines),cap))
        if action=="containers" and arg=="all":
            rows=[]
            for line in run(*sudo,"docker","ps","-a","--no-trunc","--format","{{.ID}}|{{.Names}}|{{.State}}|{{.Image}}|{{.Status}}",limit=10).splitlines():
                fields=line.split("|",4)
                if len(fields)==5 and re.fullmatch("[a-f0-9]{64}",fields[0]):
                    rows.append(dict(zip(("id","name","state","image","status"),fields)))
            return dict(items=rows[:500],count=len(rows))
        if action in ("start","stop","restart") and re.fullmatch("[a-f0-9]{64}",arg):
            run(*sudo,"docker",action,arg,limit=45)
            return dict(ok=True)
    except subprocess.TimeoutExpired:
        return dict(error="timeout")
    except FileNotFoundError:
        return dict(error="missing")
    except Exception:
        pass
    return dict(error="failed")

def desktop_worker(command):
    try:
        send_packet(dict(desktop=desktop_request(command)))
    finally:
        ops_lock.release()

def follow_logs(token,cid,stop):
    import selectors,codecs
    try:
        with subprocess.Popen([*sudo,"docker","logs","--tail","100","--follow",cid],
                stdout=subprocess.PIPE,stderr=subprocess.STDOUT,stdin=subprocess.DEVNULL,cwd="/tmp") as proc:
            try:
                decoder=codecs.getincrementaldecoder("utf8")("replace")
                with selectors.DefaultSelector() as events:
                    events.register(proc.stdout,selectors.EVENT_READ)
                    while not stop.is_set():
                        if not events.select(.5):continue
                        block=os.read(proc.stdout.fileno(),16384)
                        if not block:break
                        send_packet(dict(stream=token,text=decoder.decode(block)))
                        stop.wait(.08)
            finally:
                if proc.poll() is None:
                    proc.terminate()
                    try:proc.wait(timeout=2)
                    except subprocess.TimeoutExpired:proc.kill()
            failed=proc.wait()!=0 and not stop.is_set()
    except Exception:
        failed=True
    send_packet(dict(stream=token,ended=True,failed=failed))

# Keep reading control frames even during a slow database or filesystem sample.
samples_requested=queue.Queue()
def read_commands():
    global log_stop
    try:
        for request in control:
            command=request.strip()
            if command in ("sample","sample quiet"):
                samples_requested.put(command)
            elif command.startswith("desktop "):
                if ops_lock.acquire(False):
                    threading.Thread(target=desktop_worker,args=(command[8:],),daemon=True).start()
                else:send_packet(dict(desktop=dict(error="busy")))
            elif command=="unfollow":
                if log_stop:log_stop.set()
            elif re.fullmatch(r"follow [a-f0-9]{32} [a-f0-9]{64}",command):
                if log_stop:log_stop.set()
                log_stop=threading.Event()
                _,token,cid=command.split()
                threading.Thread(target=follow_logs,args=(token,cid,log_stop),daemon=False).start()
            elif command.startswith("compare "):
                threading.Thread(target=compare_archive,args=(command,),daemon=True).start()
            elif command.startswith("bench ") or command=="cancel-bench":
                samples_requested.put(command)
            else:
                break
    finally:
        if log_stop:log_stop.set()
        samples_requested.put("cancel-bench")
        samples_requested.put(False)

print("READY",flush=True)
threading.Thread(target=read_commands,daemon=True).start()
threading.Thread(target=clear_stale,daemon=True).start()
first_sample=True
while True:
    request=samples_requested.get()
    if not request: break
    if not request.startswith("sample"):
        benchmark(request)
        continue
    # Do not stack both 24-hour journal scans, initial SQL metadata and
    # Docker accounting in the same CPU interval. SSH is available first.
    quiet=request=="sample quiet"
    now=time.monotonic()
    reason,detail=bench_check()
    data={"benchReady":not reason,"benchReason":reason,"missingTools":detail if reason=="tools" else "",
          "canInstall":can_install,"rebootKey":reboot_key if can_reboot else "",
          "osName":os_name,"aptAvailable":apt_available,"ubuntu":ubuntu,"time":now,"dbState":dbstate or "absent","database":database if dbstate=="ok" else ""}
    errors=[]
    durations={}
    shared=shared_sample() if dbstate=="ok" and ("queries" not in cache or now-cache["queries"][0]>=(300 if quiet else 60)) else None
    for key,fn,ttl in [("host",host,0),("minutes",minutes,0),("diskParts",disk_totals,0),("io",io,0),("network",network,0),("web",web,0),("db",database_sample,0),
                       ("processes",processes,0),("services",services,0),("diskEvents",operation_sample,0),("images",image_sample,0),("system",system,30),("logins",logins,30),("firewall",firewall,30),
                       ("reliability",health,0),("indexes",unused,1800 if quiet else 300),("authCache",session_cache,60),("tables",table_sample,900 if quiet else 120),("queries",lambda:query_sample(shared),300 if quiet else 60),("audit",audit_sample,600 if quiet else 120)]:
        if first_sample and key=="firewall":
            data["fwPending"]=True
            continue
        if key in ("db","queries","tables","indexes","audit") and dbstate!="ok":
            continue
        if key=="services" and not shutil.which("docker"):
            continue
        if key=="web" and not (Path("/var/log/nginx").exists() or Path("/var/log/drako-minute").exists()):
            continue
        try:
            if not ttl or key not in cache or now-cache[key][0]>=ttl:
                began=time.monotonic()
                if key=="host":
                    data["diskUtc"]=int(time.time())
                cache[key]=(now,fn())
                durations[key]=round(1000*(time.monotonic()-began),2)
            elif key in ("tables","queries"):
                data["reuseTables" if key=="tables" else "reuseQueries"]=True
                data.update({k:v for k,v in cache[key][1].items() if k!=key and k not in ("shapes","cpuRows")})
                continue
            data.update(cache[key][1])
        except Exception as e:
            errors.append(key)
    if not first_sample:
        try:
            data.update(storage_sample(data))
            if cache["storage"][0] >= now:
                durations["storage"]=round(1000*(time.monotonic()-cache["storage"][0]),2)
        except Exception:
            errors.append("storage")
    if dbstate=="ok":
        try:data.update(archived_queries())
        except Exception:pass # older installations only have host history
    data["collectorMs"]=durations
    data["errors"]=errors
    data["took"]=round((time.monotonic()-now)*1000)
    send_packet(data)
    first_sample=False
