"""Summarize saved MCP or desktop network samples without inventing unavailable byte rates."""
import collections
import csv
import datetime
import json
import pathlib
import sys

source = pathlib.Path(sys.argv[1])
groups = collections.defaultdict(lambda: [0, 0, 0, 0, 0, 0, 0, 0])
previous = None
statuses = collections.Counter()
findings = set()
with source.open(encoding="utf8") as stream:
    for line in stream:
        if not line.endswith("\n"):
            break
        sample = json.loads(line)
        now = datetime.datetime.fromisoformat(sample["timestamp"])
        if previous is None:
            start = now
        dt = (now - previous).total_seconds() if previous else 0
        previous = now
        statuses[sample["networkStatus"]] += 1
        for finding in sample.get("findings", []):
            findings.add(str(finding))
        for p in sample["network"]:
            key = (p["name"], p["pid"], p.get("createdFileTime"))
            g = groups[key]
            g[0] += 1
            if p["tcpConnections"] is not None:
                g[1] += p["tcpConnections"]
                g[2] = max(g[2], p["tcpConnections"])
            if 0 < dt < 15 and p["downloadBps"] is not None and p["uploadBps"] is not None:
                g[3] += dt
                g[4] += p["downloadBps"] * dt
                g[5] += p["uploadBps"] * dt
                g[6] = max(g[6], p["downloadBps"])
                g[7] = max(g[7], p["uploadBps"])
if not previous:
    raise SystemExit("No complete samples")
print(start.astimezone(), previous.astimezone(), statuses, "GPU findings", len(findings))
rows = []
for (name, pid, created), g in groups.items():
    if name.startswith(("=", "+", "-", "@")):
        name = "'" + name
    rows.append([name, pid, created, *g[:3], round(g[3], 2), *([round(v) for v in g[4:]] if g[3] else [None]*4)])
rows.sort(key=lambda r: (r[7] or 0, r[4]), reverse=True)
with source.with_suffix(".summary.csv").open("w", newline="", encoding="utf-8-sig") as out:
    w = csv.writer(out)
    w.writerow(["process","pid","creation_filetime","samples","tcp_count_sum","peak_tcp","rate_seconds",
                "estimated_rx_bytes","estimated_tx_bytes","peak_rx_bytes_s","peak_tx_bytes_s"])
    w.writerows(rows)
for row in rows[:20]:
    print(*row)
