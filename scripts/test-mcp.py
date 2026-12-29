import subprocess,json,sys
exe=sys.argv[1]
api=json.loads(subprocess.check_output([exe,'--api'],timeout=12))
print('API adapters',len(api['adapters']))
p=subprocess.Popen([exe,'--mcp'],stdin=subprocess.PIPE,stdout=subprocess.PIPE,text=True,encoding='utf-8')
def rpc(method,params,i=None):
 d=dict(jsonrpc='2.0',method=method,params=params)
 if i:d['id']=i
 p.stdin.write(json.dumps(d)+'\n');p.stdin.flush()
 if i:
  r=json.loads(p.stdout.readline())
  assert 'error' not in r,r
  return r['result']
print(rpc('initialize',dict(protocolVersion='2025-06-18',capabilities={},clientInfo=dict(name='test',version='1')),1)['serverInfo'])
rpc('notifications/initialized',{})
print(rpc('tools/list',{},2))
result=rpc('tools/call',dict(name='gpu_report',arguments={}),3)
assert not result.get('isError'),result
data=json.loads(result['content'][0]['text'])
print('MCP adapters',len(data['adapters']),'findings',len(data['findings']))
rows=[r for a in data['adapters'] for r in a['processes']]
assert rows and all('path' not in r for r in rows)
p.stdin.close()
print(p.wait(timeout=8))
