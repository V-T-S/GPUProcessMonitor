"""Pack downloaded open datasets into an offline resource. Run from the repository root."""
import csv, gzip, ipaddress, json, struct
from pathlib import Path

def countries(scale):
    path = Path(f".references/natural-world/geojson/ne_{scale}m_admin_0_countries.geojson")
    return json.loads(path.read_text(encoding="utf-8"))["features"]

def simplify(points):
    # Douglas-Peucker simplification, keeping the original ring for tiny islands.
    if len(points) < 5:
        return points
    x,y = points[0]
    dx,dy = points[-1][0]-x,points[-1][1]-y
    length = dx*dx + dy*dy
    far,split = .04**2,0
    for i,(a,b) in enumerate(points[1:-1],1):
        t = max(0,min(1,((a-x)*dx + (b-y)*dy)/length)) if length else 0
        d = (a-x-dx*t)**2 + (b-y-dy*t)**2
        if d > far:
            far,split = d,i
    if not split:
        return [points[0],points[-1]]
    return simplify(points[:split+1])[:-1] + simplify(points[split:])

labels, sizes, polygons = {}, {}, []
for feature in countries(10):
    p,g = feature["properties"],feature["geometry"]
    code = p["ISO_A2_EH"]
    if len(code) != 2:
        code = "--"
    for polygon in ([g["coordinates"]] if g["type"] == "Polygon" else g["coordinates"]):
        outer = polygon[0]
        area = abs(sum(a*d-b*c for (a,b),(c,d) in zip(outer,outer[1:])))
        if code != "--" and area > sizes.get(code,-1):
            sizes[code] = area
            labels[code] = (p["NAME_EN"],p["LABEL_X"],p["LABEL_Y"])
        rings = []
        for ring in polygon:
            pts = simplify(ring)
            rings.append(pts if len(pts) >= 4 else ring)
        polygons.append((code,rings))
with gzip.open("GPUProcessMonitor.App/World.gz","wb",compresslevel=5) as out:
    def number(n):
        out.write(struct.pack("<i", n))
    number(len(labels))
    for code,(name,x,y) in labels.items():
        out.write(code.encode("ascii"))
        b = name.encode("utf8")
        number(len(b))
        out.write(b)
        out.write(struct.pack("<ff",x,y))
    number(len(polygons))
    for code,rings in polygons:
        out.write(code.encode("ascii"))
        number(len(rings))
        for ring in rings:
            number(len(ring))
            for x,y in ring:
                out.write(struct.pack("<ff",x,y))
    for version in (4,6):
        with open(f".cache/server-country-ipv{version}.csv",encoding="utf8") as f:
            rows = list(csv.reader(f))
        number(len(rows))
        prev = -1
        for a,b,c in rows:
            start,end = ipaddress.ip_address(a),ipaddress.ip_address(b)
            assert start.version == end.version == version and prev < int(start) <= int(end) and len(c)==2
            prev = int(end)
            out.write(start.packed + end.packed + c.encode("ascii"))
        print(version,len(rows))
print(len(labels),"countries",len(polygons),"polygons")
