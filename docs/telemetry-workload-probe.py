import os, json, time, socket, ssl, urllib.request, urllib.error, subprocess, threading, concurrent.futures, re, sqlite3, tempfile
from pathlib import Path
root=Path(__file__).resolve().parent.parent; d=Path(tempfile.mkdtemp(prefix='cylon-load-'));  (d/'telemetry').mkdir(parents=True,exist_ok=True)
def port():
 s=socket.socket(); s.bind(('127.0.0.1',0)); n=s.getsockname()[1]; s.close(); return n
api,writer,receiver=[port() for _ in range(3)]
(d/'telemetry/config.json').write_text(json.dumps(dict(enabled=True,receiverPort=receiver)))
env=dict(os.environ,CYLON_HOME=str(d),CYLON_TEST_USER_CONTROL=str(d/'control'),CYLON_API_PORT=str(api),CYLON_TELEMETRY_STORAGE_PORT=str(writer))
cli=['dotnet',str(root/'tests/HostOwnershipProbe/bin/Debug/net10.0/HostOwnershipProbe.dll')]
def cmd(*args): return subprocess.run(cli+list(args),env=env,capture_output=True,text=True,timeout=30).stdout
try:
 print(cmd('start'),flush=True)
 time.sleep(3)
 print(cmd('status'),flush=True)
 yaml=(d/'telemetry/collector.yaml').read_text(); metrics=int(re.search(r'port: (\d+)\n  pipelines',yaml).group(1)); ctx=ssl.create_default_context(cafile=str(d/'telemetry/collector.crt'))
 def metric():
  try:
   data=urllib.request.urlopen(f'http://127.0.0.1:{metrics}/metrics',timeout=2).read().decode(); return {line.split('{')[0]:float(line.rsplit(' ',1)[-1]) for line in data.splitlines() if line.startswith(('otelcol_exporter_queue_size','otelcol_exporter_enqueue_failed_spans','otelcol_exporter_sent_spans','otelcol_receiver_refused_spans'))}
  except Exception: return {}
 def count():
  with sqlite3.connect(f'file:{d}/telemetry/traces.sqlite?mode=ro',uri=True) as con: return con.execute('select count(*) from spans').fetchone()[0]
 def size(): return sum(p.stat().st_size for p in (d/'telemetry').glob('traces.sqlite*'))
 print('initial',metric(),count(),size(),flush=True)
 for scenario,(agents,spans,payload) in enumerate([(1,10,64),(4,20,512),(12,50,2048)]):
  before=count(); bsize=size(); samples=[]; done=threading.Event()
  def sample():
   while not done.is_set(): samples.append(metric()); time.sleep(.05)
  sampler=threading.Thread(target=sample);sampler.start()
  def agent(a):
   ok=0; errors=[]
   for req in range(20):
    trace=f'{scenario+1:02x}{a+1:02x}{req+1:028x}'; rows=[]
    for i in range(spans): rows.append({'traceId':trace,'spanId':f'{i+1:016x}','name':'mock','startTimeUnixNano':'1760000000000000000','endTimeUnixNano':'1760000000001000000','attributes':[{'key':'payload','value':{'stringValue':'x'*payload}}]})
    body=json.dumps({'resourceSpans':[{'resource':{'attributes':[{'key':'service.name','value':{'stringValue':'mock-agent'}}]},'scopeSpans':[{'scope':{'name':'load-probe'},'spans':rows}]}]}).encode()
    try:
     r=urllib.request.urlopen(urllib.request.Request(f'https://127.0.0.1:{receiver}/v1/traces',body,{'Content-Type':'application/json'}),context=ctx,timeout=30); response=json.loads(r.read() or b'{}'); ok+=1
     if response.get('partialSuccess'): errors.append(str(response))
    except Exception as e: errors.append(str(e))
   return ok,errors
  start=time.monotonic()
  with concurrent.futures.ThreadPoolExecutor(max_workers=agents) as pool: results=list(pool.map(agent,range(agents)))
  elapsed=time.monotonic()-start; expected=agents*20*spans
  deadline=time.monotonic()+45
  while time.monotonic()<deadline and count()-before<sum(x[0] for x in results)*spans: time.sleep(.2)
  drain=time.monotonic()-start; done.set(); sampler.join(); after=count(); print(json.dumps(dict(agents=agents,spans_per_request=spans,attribute_bytes=payload,requests=agents*20,expected=expected,http_ok=sum(x[0] for x in results),errors=[e for x in results for e in x[1]][:5],send_seconds=elapsed,drain_seconds=drain,stored=after-before,storage_before=bsize,storage_after=size(),max_queue=max([x.get('otelcol_exporter_queue_size',0) for x in samples],default=0),samples=len(samples),metrics=metric())),flush=True)
 print('status',cmd('status'),flush=True)
finally: print('stop',cmd('stop'),flush=True)
