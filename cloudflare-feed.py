"""Build the optional offline Cloudflare exit index. No login data is read."""
import csv
import ipaddress
import os
from pathlib import Path
import sqlite3
import sys
import tempfile

def install(source, destination):
    destination.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=destination.parent) as directory:
        tmp=Path(directory)/"feed.db"
        db=sqlite3.connect(tmp)
        try:
            db.execute("CREATE TABLE exits (prefix TEXT PRIMARY KEY, region TEXT NOT NULL) WITHOUT ROWID")
            with open(source,encoding="utf-8-sig",newline="") as stream:
                for row in csv.reader(stream):
                    if not row or row[0].startswith("#"):
                        continue
                    cidr,country,area,city=row[:4]
                    prefix=ipaddress.ip_network(cidr)
                    if not prefix.prefixlen:
                        raise ValueError("Invalid default route")
                    region=", ".join(dict.fromkeys(s for s in (city,area.split("-",1)[-1],country) if s))
                    if len(region)>150 or not region.isprintable() and region:
                        raise ValueError("Invalid region")
                    db.execute("INSERT INTO exits VALUES (?,?)",(str(prefix),region))
            if not db.execute("SELECT 1 FROM exits LIMIT 1").fetchone():
                raise ValueError("Empty geofeed")
            db.commit()
        finally:
            db.close()
        tmp.chmod(0o644)
        os.replace(tmp,destination)

if __name__=="__main__":
    install(sys.argv[1],Path("/etc/drako-monitor/cloudflare.db"))
