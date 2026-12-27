"""Cancel isolated processes created only by this test. No process enumeration or desktop access."""
from pathlib import Path
import os, json, time, signal, subprocess, sys, tempfile

runtime=Path(sys.argv[1]).resolve()
host=runtime/'dotnet/dotnet'
python=runtime/'engine/python/bin/python3'
guest=[host,runtime/'Cardio.dll']
options=dict(PATH='/usr/bin:/bin:/usr/sbin:/sbin', LANG='en_US.UTF-8', HOME=os.environ['HOME'],
             TMPDIR=os.environ.get('TMPDIR','/tmp'), VECLIB_MAXIMUM_THREADS='1',
             OPENBLAS_NUM_THREADS='1',OMP_NUM_THREADS='1',DOTNET_CLI_TELEMETRY_OPTOUT='1',
             DOTNET_ROOT=str(host.parent),DOTNET_EnableDiagnostics='0')

def alive(group):
    try:
        os.killpg(group,0)
        return True
    except ProcessLookupError:
        return False

def wait_for(test,timeout):
    until=time.monotonic()+timeout
    while time.monotonic()<until:
        if test():
            return True
        time.sleep(.03)
    return bool(test())

def stop(folder,command,ready,request=None):
    with (folder/'cancel.log').open('w') as log:
        proc=subprocess.Popen(command,stdin=subprocess.PIPE,stdout=log,stderr=subprocess.STDOUT,
                              cwd=folder,env=options,text=True,start_new_session=True)
        try:
            if request:proc.stdin.write(json.dumps(request)+'\n')
            proc.stdin.close()
            assert wait_for(ready,45), (folder/'cancel.log').read_text()[-1500:]
            time.sleep(.72)
            assert proc.poll() is None, (folder/'cancel.log').read_text()[-400:]
            began=time.monotonic()
            proc.terminate()
            status=proc.wait(timeout=18)
            delay=time.monotonic()-began
            print(folder.name,'code',status,'elapsed',round(delay,2),'s',flush=True)
            assert status in (-15,130), (folder/'cancel.log').read_text()[-1000:]
            assert wait_for(lambda: not alive(proc.pid),3),'job left a process running'
            if (folder/'started').is_file():
                child=int((folder/'started').read_text().strip())
                assert wait_for(lambda: not alive(child),3),'the mock solver remained in its own process group'
            assert delay<6,'cancellation took too long'
            assert not list(folder.rglob('result.eonview')) and not list(folder.rglob('complete.json'))
        finally:
            # Only the private session created above. This guard also runs for a failed assertion.
            if alive(proc.pid):os.killpg(proc.pid,signal.SIGKILL)
            proc.wait(timeout=10)

with tempfile.TemporaryDirectory(prefix='EON Studio 取消 ') as root:
    base=Path(root)
    if 'suite' not in sys.argv[2:]:
        folder=base/'Cardio'
        folder.mkdir()
        catalog=subprocess.run(guest,input='{"action":"catalog"}\n',env=options,capture_output=True,
                               text=True,cwd=folder,check=True,timeout=90)
        modes=json.loads(catalog.stdout.splitlines()[-1])['result']['experiments']
        task=next(e for e in modes if e['key']=='liang-tree')
        body={f['key']:f['value'] for f in task['fields'] if f['value'] is not None}
        body['kind']=task['key']
        req=dict(action='research',example='Arm5',body=body,root=str(folder))
        stop(folder,guest,lambda:bool(list(folder.rglob('request.json'))),req)
        print('PASS cancelled the 55-segment study and its numerical subprocesses')
    if 'cardio' not in sys.argv[2:]:
        folder=base/'3D'
        folder.mkdir()
        mock=folder/'solver-probe'
        mock.write_text("#!/bin/sh\necho $$ > started\nexec /bin/sleep 35\n")
        mock.chmod(0o700)
        config=runtime/'modules/rotated_channel.yaml'
        req=dict(module='sim',source=str(config),text=config.read_text(),solver=str(mock),ranks=1)
        (folder/'request.json').write_text(json.dumps(req))
        stop(folder,[python,'-I','-B','-X','utf8',runtime/'SuiteWorker.py'],lambda:(folder/'started').is_file())
        print('PASS cancelled the bundled worker and its test solver')
