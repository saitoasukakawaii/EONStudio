"""Check actual relocated Windows module results against raw fields and reference cases."""
import csv
import json
import math
from pathlib import Path
import subprocess
import shutil


def table(file):
    with file.open(encoding='utf-8-sig',newline='') as f:
        return list(csv.DictReader(f))


def audit(root, jobs, evidence, env):
    result={}
    def charts(mode):
        job=jobs/mode
        doc=json.loads((job/'charts.json').read_bytes())
        assert doc['Modules']==json.loads(Path('packaging/modules.json').read_bytes())
        for plot in doc['Plots']:
            for key in ['X','Y','Z']:
                if plot[key] is not None:
                    assert len(plot[key])==len(plot['X'])>=2 and all(map(math.isfinite,plot[key]))
        result[mode]=dict(samples=len(doc['Plots'][0]['X']), curves=len(doc['Plots']), summary=doc['Summary'])
        return doc['Plots']
    pv=charts('heart')[0]
    heart=jobs/'heart'/'loop'
    beats=table(heart/'beats.csv')
    last=beats[-1]
    baseline=json.loads(Path('wave/validation/heart55.json').read_bytes())['baseline']
    assert len(beats)==20 and len(pv['X'])==8570
    for field in ['net_sv_ml','co_l_min','mean_pao_mmhg','ventricular_work_j']:
        assert math.isclose(float(last[field]),baseline[field],rel_tol=1e-6),field
    for x,y,row in zip(pv['X'],pv['Y'],table(heart/'heart.csv'),strict=True):
        assert x==float(row['vv_m3'])*1e6 and abs(y-float(row['pv_pa'])/133.322387415)<1e-10
    for f in ['events.csv','valve.csv','pulse.csv']:
        assert (jobs/'heart'/'waves'/f).stat().st_size>60
    shutil.copyfile(heart/'beats.csv',evidence/'beats.csv')
    assert len(charts('periodic')[0]['X'])==1000
    assert len(charts('paths')[0]['X'])==22
    params=json.loads((jobs/'fit'/'parameters.json').read_bytes())
    assert abs(params['R']-1.2)<1e-6 and abs(params['C']-1.8)<1e-6 and params['rmse']<1e-5
    assert len(charts('fit')[0]['X'])==401
    shutil.copyfile(jobs/'fit'/'parameters.json',evidence/'parameters.json')
    micro=charts('micro')
    assert len(micro[0]['X'])==2000
    for i,row in enumerate(table(jobs/'micro'/'trace.csv')):
        assert micro[1]['Y'][i]==float(row['Q2_out_m3s'])*1e6
        assert micro[1]['Z'][i]==-float(row['Q3_out_m3s'])*1e6
        assert abs(float(row['Q1_out_m3s'])+float(row['Q4_out_m3s']))<1e-18
    shutil.copyfile(jobs/'micro'/'trace.csv',evidence/'micro.csv')
    for site in ['arm','wrist']:
        for prefix in ['zero','one']:
            mode=prefix+'-'+site
            p=charts(mode)[0]
            assert max(p['Z'])==150 and max(p['Y'])>100 and p['X'][-1]>7.9
            if prefix=='one':
                j=jobs/mode/('results_'+site)/'junctions.csv'
                diagnostics=table(j)[0]
                assert int(diagnostics['solves'])>0 and abs(float(diagnostics['max_mass_error_m3_s']))<1e-13
                shutil.copyfile(j,evidence/(mode+'-junctions.csv'))
            raw=('results/cuff_'+site+'.csv' if prefix=='zero' else 'results_'+site+'/cuff.csv')
            for x,y,row in zip(p['X'],p['Y'],table(jobs/mode/raw),strict=True):
                assert x==float(row['time_s']) and y==float(row['cuff_mmhg'])
    for mode in ("liang-reflection", "liang-arm", "liang-lumped", "liang-segmented",
                 "liang-contact", "liang-loop", "liang-zero-loop", "liang-tree"):
        assert charts(mode), mode
    for mode in result:
        assert (evidence/(mode+".png")).stat().st_size > 1024, mode
    assert len(result)==17
    native=root/'engine/native'
    def invoke(name,*args):
        return subprocess.check_output([str(native/(name+'.exe')),*args],env=env,cwd=jobs,timeout=60)
    (jobs/'bounds.txt').write_text('R 0.2 3 log\nC 0.3 5 log\n')
    points=json.loads(invoke('eonopt_cli','lhs','bounds.txt','16','42'))
    assert len(points)==16 and all(.2<=r<=3 and .3<=c<=5 for r,c in points)
    assert b'stop=converged' in invoke('eonopt_windkessel')
    invoke('eon-pwdb','--help')
    (evidence/'module-results.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
