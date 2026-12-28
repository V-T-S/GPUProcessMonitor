import json,subprocess,datetime,time,pathlib,traceback
root=pathlib.Path(__file__).resolve().parents[1]
dest=root/'artifacts'/'measurements'/datetime.datetime.now().strftime('network-%Y%m%d-%H%M%S')
dest.mkdir(parents=True)
def status(text): (dest/'status.txt').write_text(text,encoding='utf8')
status('Starting')
try:
 p=subprocess.Popen([str(root/'artifacts/win-x64/GPUProcessMonitor.App.exe'),'--mcp'],stdin=subprocess.PIPE,stdout=subprocess.PIPE,encoding='utf8')
 def rpc(method,params,i=None):
    d=dict(jsonrpc='2.0',method=method,params=params)
    if i:d['id']=i
    p.stdin.write(json.dumps(d)+'\n');p.stdin.flush()
    if i:return json.loads(p.stdout.readline())['result']
 rpc('initialize',dict(protocolVersion='2025-06-18',capabilities={},clientInfo=dict(name='network-watch',version='1')),1)
 rpc('notifications/initialized',{})
 start=None
 previous=None
 with (dest/'samples.jsonl').open('x',encoding='utf8') as f:
    for i in range(900):
        r=rpc('tools/call',dict(name='gpu_report',arguments={}),i+2)
        d=json.loads(r['content'][0]['text'])
        t=datetime.datetime.fromisoformat(d['timestamp'])
        if t!=previous:
            good=d['networkStatus'].startswith('TCP + UDP') and any(x['downloadBps']!=None for x in d['network'])
            if start==None and good:start=t
            if start!=None:
                elapsed=(t-start).total_seconds()
                status(str(elapsed)+' seconds '+d['networkStatus'])
                f.write(json.dumps({k:d[k] for k in ['timestamp','network','networkStatus','findings','defenderHistory']})+'\n');f.flush()
                if elapsed>=300:break
            elif i>12:raise RuntimeError(d['networkStatus'])
            previous=t
        time.sleep(.5)
 if start is None or elapsed<300:raise RuntimeError('Incomplete')
 status('Complete')
except Exception:status(traceback.format_exc())
finally:
 if 'p' in globals():p.stdin.close();p.wait(timeout=10)
