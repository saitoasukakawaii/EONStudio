"""Exercise the Studio experiment menu through the same local protocol as the app."""
import sys
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor
import subprocess, json, tempfile

runtime,host,output=[Path(x).resolve() for x in sys.argv[1:4]]
output.mkdir(exist_ok=True,parents=True)

def call(action,**kw):
    r={'action':action,'root':str(output),**kw}
    p=subprocess.run([host,runtime/'Cardio.dll'],text=True,input=json.dumps(r)+'\n',capture_output=True,timeout=3600)
    last=json.loads(p.stdout.splitlines()[-1])
    if p.returncode:raise RuntimeError(last.get("failure",p.stderr[:400]))
    return last['result']

experiments=call("catalog")["experiments"]
assert len(experiments)==23
arm=call("run",example="Arm5")
def test(mode):
    key=mode["key"]
    if sys.argv[4:] and key not in sys.argv[4:]:return
    body={field["key"]:field["value"] for field in mode["fields"] if field['value'] is not None}
    body["kind"]=key
    kw={}
    if key=="wave":
        body['useProbes']=True
        kw['probes']=[t['name'] for unit in ['Pa','m³/s'] for t in arm['traces'] if t['unit']==unit][:6]
    if key=='wave-track':body['probe']=2
    try:
        result=call('research',body=body,example="Arm5",folder=arm['folder'],**kw)
        report=result["report"]
        charts=report["Plots"]
        assert charts and all(len(p['X'])==len(p['Y']) for p in charts),list(report)
        print('PASS',key,len(charts),report['Summary'][:95],Path(result["folder"]).name,flush=True)
        (output/(key+'.json')).write_text(json.dumps({'folder':result["folder"],'first':charts[0]['Name'],'summary':report["Summary"]}))
    except Exception as error:
        print("FAIL",key,str(error)[-450:],flush=True)
        return key

with ThreadPoolExecutor(3) as workers:
    failures=list(filter(None,workers.map(test,sorted(experiments,key=lambda m:m['key']!='liang-tree'))))
if failures:raise SystemExit("Failed "+str(failures))
print("PASS experiment catalog")
