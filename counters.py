import os
from pathlib import Path

def read(path):
    return Path(path).read_text().strip()

def host():
    cpu = list(map(int,read("/proc/stat").splitlines()[0].split()[1:9]))
    mem = {v[0].rstrip(":"):int(v[1])*1024 for v in map(str.split,read("/proc/meminfo").splitlines())}
    load = read("/proc/loadavg").split()
    fs = os.statvfs("/")
    return dict(ticks=sum(cpu),rest=cpu[3]+cpu[4],iow=cpu[4],stolen=cpu[7],cores=os.cpu_count(),
        up=float(read("/proc/uptime").split()[0]),load1=float(load[0]),load5=float(load[1]),load15=float(load[2]),
        tasks=int(load[3].split("/")[1]),ram=mem["MemTotal"],avail=mem["MemAvailable"],
        linuxCached=mem.get("Cached"),linuxBuffers=mem.get("Buffers"),reclaimable=mem.get("SReclaimable"),
        dirty=mem.get("Dirty"),writeback=mem.get("Writeback"),runQueue=int(load[3].split("/")[0]),
        swap=mem["SwapTotal"],swapFree=mem["SwapFree"],disk=fs.f_blocks*fs.f_frsize,
        diskFree=fs.f_bavail*fs.f_frsize,diskUsed=(fs.f_blocks-fs.f_bfree)*fs.f_frsize)

def io():
    dev=os.stat("/").st_dev
    s=list(map(int,read("/sys/dev/block/%s:%s/stat"%(os.major(dev),os.minor(dev))).split()))
    return dict(rd=s[2]*512,wr=s[6]*512,ops=s[0]+s[4],ioMs=s[9])

def network():
    nic=next(line.split()[0] for line in read("/proc/net/route").splitlines()[1:] if line.split()[1]=="00000000")
    net="/sys/class/net/"+nic+"/statistics/"
    return dict(rx=int(read(net+"rx_bytes")),tx=int(read(net+"tx_bytes")),
        drops=int(read(net+"rx_dropped"))+int(read(net+"tx_dropped")))

def api_times(times):
    if not times:
        return {"apiSlow":0}
    return dict(apiPeak=round(max(times)*1000),apiAvg=round(sum(times)*1000/len(times),2),
                apiSlow=sum(t>=1 for t in times))

# The extension schema comes from the catalog, so nothing outside pg_catalog is ever searched by name.
stats_schema_sql = """SELECT to_json(quote_ident(n.nspname)) FROM pg_extension e
 JOIN pg_namespace n ON n.oid=e.extnamespace WHERE e.extname='pg_stat_statements'"""
queries_sql = """
SELECT json_build_object('epoch',(SELECT extract(epoch FROM stats_reset) FROM @STATS@.pg_stat_statements_info),
 'block',current_setting('block_size')::int,
 'items',json_agg(json_build_array(queryid::text,userid,calls,total_exec_time,max_exec_time,rows,temp_blks_written)))
 FROM @STATS@.pg_stat_statements(false) WHERE toplevel AND dbid=(SELECT oid FROM pg_database WHERE datname=current_database())
 AND queryid IS NOT NULL AND calls>0
"""
