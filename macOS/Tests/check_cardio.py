"""Run the exact JSON requests used by the Mac editor, without controlling the desktop."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import csv, json, math, os, subprocess, tempfile

parser=argparse.ArgumentParser()
parser.add_argument("runtime",type=Path)
parser.add_argument("--dotnet",type=Path)
parser.add_argument("--all",action="store_true")
parser.add_argument("--jobs",type=int,default=3)
parser.add_argument("--solve-all",action="store_true")
args=parser.parse_args()
runtime=args.runtime.resolve()
host=(args.dotnet or runtime/'dotnet/dotnet').resolve()
def request_engine(action,fail=False,work=None,**kwargs):
    request=dict(action=action,root=str(work or root),**kwargs)
    proc=subprocess.run([host,runtime/'Cardio.dll'], input=json.dumps(request,ensure_ascii=False)+'\n',
                        text=True,capture_output=True,timeout=600)
    if not proc.stdout: raise RuntimeError(proc.stderr[-500:])
    last=json.loads(proc.stdout.splitlines()[-1])
    if fail:
        assert 'failure' in last and proc.returncode, (action,last.keys())
        return last['failure']
    if proc.returncode: raise RuntimeError(last.get('failure',proc.stderr[-500:]))
    return last['result']

def check(key):
    # Long transients and their replay archives can be hundreds of MiB each.
    with tempfile.TemporaryDirectory(dir=root,prefix='模型 ') as temp:
        return check_project(key,Path(temp))

def check_project(key,root):
    from functools import partial
    call=partial(request_engine,work=root)
    try:
        model=call('example',example=key)
        state=model['state']
        path=str(root/(key.replace('/','-')+" 心血管.eon"))
        call('save',state=state,path=path)
        assert call('open',path=path)['state']==state, 'Round trip'
        call('validate',state=state)
        if args.solve_all or key in ['default','Arm5','loop','pulse','avWK','boundary','pairedMultiWK','pairedTree','avTree','series','fork','RegulatedOutlets','heartRegulated']:
            result=call('run',state=state,title=key)
            traces=result['traces']
            assert traces and all(t['count'] and math.isfinite(t['mean']) for t in traces)
            folder=result['folder']
            if key=='RegulatedOutlets':
                assert not result["canCompareRegulation"]
                updates=[t for t in traces if t["name"].endswith("_updates")]
                assert sorted(t["high"] for t in updates)==[2,3] and all(t["hold"] for t in updates)
            if key=='heartRegulated':
                assert result["canCompareRegulation"]
                control=call("regulationControl",folder=folder)
                study=control["study"]
                assert (study["count"],study["updates"])==(40,11)
                assert study["activeId"]==Path(folder).name and study["controlId"]==Path(control["folder"]).name
                rows=list(csv.DictReader(control["csv"].splitlines()))
                assert len(rows)==40*len(study["rows"]) and all(math.isfinite(float(row["change"])) for row in rows)
                assert all(len(r["on"]["means"])==len(r["off"]["means"])==40 for r in study["rows"])
                snapshot=call('replay',folder=control["folder"])
                assert not snapshot["output"]["canCompareRegulation"] and snapshot["workspace"]["state"]!=state
                assert call("regulationControl",fail=True,folder=control["folder"])
                print("PASS regulation control",study["count"],"beats",len(study["rows"]),"channels",len(rows),"CSV rows",flush=True)
                # The portable runner must pass the full plan, including both
                # outlet controllers, through the same path as the WPF editor.
                with (Path(folder)/'output/regulation.csv').open(encoding='ascii',newline='') as source:
                    rows=list(csv.DictReader(source))
                assert len(rows)==80 and sum(int(row['updated']) for row in rows)==11
                assert {int(row['update_cycles']) for row in rows}=={6,8}
            replay=call('replay',folder=folder)
            assert replay['output']==result,'Replay differs'
            assert replay['workspace']['state']==state,'Snapshot differs'
            package=path+'.zip'
            call('package',folder=folder,path=package)
            imported=call('unpack',path=package)
            assert imported['workspace']['state']==state,'Imported model differs'
            assert imported['output']['traces']==traces,'Imported traces differ'
            if result['profiles']:
                fields=call('profiles',folder=folder)
                assert len(fields['times'])==len(fields['values']) and fields['segments']
                assert len(fields['x'])==len(fields['values'][0])
                if 'Pa' in fields['units']:
                    split=call('separate',folder=folder,method='manual',cell=1,speed=5)
                    assert len(split['net'])+1==len(fields['times'])
            if key=='pulse':
                error=call('separate',folder=folder,cell=1,method='pwv',fail=True)
                assert '上升沿' in error or '时延' in error
                partial=call('separate',folder=folder,cell=1,method='pwv',allowPartial=True)
                assert partial['issue']==error and len(partial['nearPressure'])==len(partial['farPressure'])==len(partial['times'])
                assert 'speed' not in partial
                state['canvas']['settings'].update({'field_stride':1,'macro_dt_s':.0001,'duration_s':.08})
                precise=call('run',state=state)['folder']
                split=call('separate',folder=precise,method='pwv',cell=1,near=1,far=10,export=path+'-wave.csv')
                assert 6.29<split['speed']<6.32 and Path(path+'-wave.csv').is_file()
                assert split['travel']['far']>split['travel']['near'] and split['travel']['delay']>0
                assert len(split['nearPressure'])==len(split['times'])==len(split['farPressure'])
                rows=Path(path+'-wave.csv').read_text(encoding="utf-8-sig").splitlines()
                assert len(rows)==1+len(split['times']) and rows[1].split(',')[6]=='foot_to_foot'
                for p,u,f,g,b,h in zip(split['pressure'],split['u'],split['pf'],split['uf'],split['pb'],split['ub']):
                    assert abs((f+b)-(p-split['pressure'][0]))<1e-7 and abs((g+h)-(u-split['u'][0]))<1e-11
                fit=call('separate',folder=precise,method='local',cell=1,near=1,far=10)
                assert math.isfinite(fit['r2']) and fit['source']=='PA_fit' and fit['travel']==split['travel']
                print('PASS pulse feet and separation',round(split['speed'],5),'m/s',round(fit['r2'],7),'R2',flush=True)
            print('PASS',key,len(traces),result['status'],flush=True)
        else: print('PASS',key,'compile',flush=True)
    except Exception as error:
        print('FAIL',key,str(error)[:320],flush=True)
        return key

with tempfile.TemporaryDirectory(prefix='eon 本地测试 ') as temp:
    root=Path(temp)
    call=request_engine
    studio=call('startup')
    test=studio['workspace']['state']
    keys={r["key"] for r in studio["library"]["examples"]}
    assert len(keys)==len(studio["library"]["examples"])>=69
    assert {"RegulatedOutlets","Willis33/complete","Matthys37-12","JCJ58-DC","heartRegulated","heartSlow","heartEvery"}<=keys
    assert len(studio['library']['modules'])>=41
    bad=dict(test,solver='tree')
    assert '拓扑' in call('validate',fail=True,state=bad)
    for method in ['linear','quadratic','spline','fourier']:
        wave=call('signal',kind='BC_pressure',unit='Pa',params={'unit':'mmHg','method':method,'harmonics':1,
            'repeat':True,'text':'time_s,value\n0,80\n0.2,100\n0.4,120\n0.6,95\n0.8,80'})
        assert wave['parameters']['unit']=='Pa' and min(row[1] for row in wave['samples'])>5000
    cases=[t['key'] for t in studio['library']['examples']] if args.all or args.solve_all else ['default','loop','Arm5','avWK','RegulatedOutlets','heartRegulated']
    with ThreadPoolExecutor(max_workers=args.jobs) as pool:
        failures=list(filter(None,pool.map(check,cases)))
    if failures: raise SystemExit('Failed '+str(failures))
    print('PASS',len(cases),'projects · export/restore/compile + solve/replay + signals')
