"""Build with 64-bit Python 3.12 after build.ps1 -Offline -Publish -OutputName win-dist."""
from pathlib import Path
import msilib as m
from msilib import schema, sequence
import zipfile, uuid, hashlib

out = Path(__file__).resolve().parents[1] / "artifacts"
src = out / "win-dist"
exe = "GPUProcessMonitor.App.exe"
assert m.AMD64 and (src/exe).is_file() and not (src/"pocket.mode").exists()
files = sorted(p for p in src.rglob("*") if p.is_file())
assert not (src/"Data").exists()
setup = out/"GPUProcessMonitor-Setup-x64.msi"
pocket = out/"GPUProcessMonitor-Pocket-x64.zip"
with zipfile.ZipFile(pocket,"w",zipfile.ZIP_DEFLATED,compresslevel=3) as z:
    for p in files:
        z.write(p,"GPUProcessMonitor/"+p.relative_to(src).as_posix())
    z.writestr("GPUProcessMonitor/pocket.mode","Portable")
    z.writestr("GPUProcessMonitor/START HERE.txt","Extract the whole folder to a writable drive. Run GPUProcessMonitor.App.exe. Keep pocket.mode alongside it. Data contains private settings, IP history and logs. Back up Data before updating.")

db=m.init_database(str(setup),schema,"GPU Process Monitor",m.gen_uuid(),"1.0.0","GPU Process Monitor")
info=db.GetSummaryInformation(2)
info.SetProperty(m.PID_WORDCOUNT,10)
info.Persist()
for table in sequence.tables:
    rows=[row for row in getattr(sequence,table) if row[2]>0 and row[0]!="RemoveExistingProducts"]
    if table=="InstallExecuteSequence":
        rows.append(("RemoveExistingProducts",None,1450))
    m.add_data(db,table,rows)
upgrade="{CB1CB5ED-ECA4-4BB8-8D29-F451879BD844}"
m.add_data(db,"Property",[("UpgradeCode",upgrade),("SecureCustomProperties","OLDMONITOR"),("ARPNOMODIFY","1")])
m.add_data(db,"Upgrade",[(upgrade,None,"1.0.0",None,512,None,"OLDMONITOR")])
cab=m.CAB("monitor.cab")
def folder(parent,physical,name,label):
    return m.Directory(db,cab,parent,str(physical),name,label,0)
root=folder(None,src,"TARGETDIR","SourceDir")
local=folder(root,".","LocalAppDataFolder",".")
programs=folder(local,".","ProgramsDir","Programs")
app=folder(programs,".","INSTALLDIR","GPUMON~1|GPU Process Monitor")
menu=folder(root,".","ProgramMenuFolder",".")
feature=m.Feature(db,"Monitor","GPU Process Monitor","Monitor and local diagnostics",1)
feature.set_current()
dirs={src:app}
for idx,p in enumerate(files):
    if p.parent not in dirs:
        assert p.parent.parent==src
        dirs[p.parent]=folder(app,p.parent.name,"Dir%d"%idx,p.parent.name)
    d=dirs[p.parent]
    guid="{"+str(uuid.uuid5(uuid.UUID(upgrade),p.relative_to(src).as_posix()))+"}"
    component="File%d"%idx
    d.start_component(component,keyfile=p.name,uuid=guid)
    file_id=d.add_file(p.name)
    if p.name==exe:
        m.add_data(db,"Shortcut",[("StartMonitor",menu.logical,"GPUMON~1|GPU Process Monitor",component,
                    "[#"+file_id+"]",None,"GPU Process Monitor",None,None,None,1,app.logical)])
cab.commit(db)
db.Commit()
for path in (setup,pocket):
    print(path,hashlib.sha256(path.read_bytes()).hexdigest())
