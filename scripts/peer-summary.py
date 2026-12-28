"""Create a per-process endpoint ledger from GPU Monitor JSONL. Intervals are never inferred."""
import collections
import csv
import datetime
import ipaddress
import json
import pathlib
import sys

def scope(ip):
    a=ipaddress.ip_address(ip)
    if a.is_loopback: return "loopback"
    if a.is_multicast: return "multicast"
    return "public" if a.is_global else "local/reserved"

def safe(s):
    return "'"+s if isinstance(s,str) and s.lstrip().startswith(("=", "+", "-", "@")) else s

def summarize(source):
    peers={}
    statuses=collections.Counter()
    previous=None
    gaps=0
    mismatches=0
    findings=set()
    with source.open(encoding="utf8") as f:
        for line in f:
            if not line.endswith("\n"): break
            record=json.loads(line)
            now=datetime.datetime.fromisoformat(record["timestamp"])
            if previous==now:continue
            if not previous:start=now
            elif (now-previous).total_seconds()>1.8:gaps+=1
            previous=now
            statuses[record["networkStatus"]]+=1
            findings.update(str(x) for x in record.get("findings",[]))
            for p in record["network"]:
                for k in ("downloadBps","uploadBps"):
                    if p[k] is not None and abs(sum(x[k] or 0 for x in p["peers"])-p[k])>.01:mismatches+=1
                for e in p["peers"]:
                    key=(p["name"],p["pid"],p.get("createdFileTime"),e["protocol"],e["ip"],e["port"])
                    row=peers.setdefault(key,[set(),0,0,0,0,now,now])
                    if e["dnsCandidates"]:row[0].update(e["dnsCandidates"].split(", "))
                    row[6]=now
                    if e["receivedBytes"] is None:row[4]+=1
                    else:
                        row[1]+=e["receivedBytes"]
                        row[2]+=e["sentBytes"]
                        row[3]+=1
    if previous is None: raise SystemExit("No samples")
    print(start.astimezone(),previous.astimezone(),statuses,"gaps",gaps,"mismatches",mismatches,"GPU findings",len(findings))
    output=source.with_suffix(".peers.csv")
    with output.open("w",newline="",encoding="utf-8-sig") as stream:
        writer=csv.writer(stream)
        writer.writerow(["process","pid","creation_filetime","protocol","remote_ip","remote_port","scope","dns_candidates","received_bytes","sent_bytes","measured_samples","unknown_samples","first_seen","last_seen"])
        for key,r in sorted(peers.items(),key=lambda item:-sum(item[1][1:3])):
            writer.writerow(map(safe,[*key,scope(key[4]),", ".join(sorted(r[0])),r[1] if r[3] else None,r[2] if r[3] else None,r[3],r[4],r[5].isoformat(),r[6].isoformat()]))
            if scope(key[4])=="public":print(key[0],key[1],key[3],key[4],key[5],r[1] if r[3] else None,r[2] if r[3] else None,", ".join(sorted(r[0]))[:120])

if __name__=="__main__":summarize(pathlib.Path(sys.argv[1]))

