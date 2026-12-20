"""Compare frozen V7 outputs and exercise native fail-fast guards on the V8 example."""
from pathlib import Path
import subprocess,sys,tempfile,json,hashlib
def main(root,old):
    exe=root/'native/eon-multiscale.exe'
    with tempfile.TemporaryDirectory() as folder:
        w=Path(folder)
        def build(name):
            subprocess.run([sys.executable,'-I','-B',root/'native/multiscale_graph.py',root/'cases'/(name+'.eon'),'--out','model.json'],cwd=w,check=True)
        def run(exe,name,bad=False):
            res=subprocess.run([exe,'model.json',name],cwd=w,capture_output=True)
            if bad:
                assert res.returncode!=0 and not (w/name/'complete.json').exists()
                return
            if res.returncode:raise RuntimeError(res.stdout[-300:]+res.stderr[-300:])
            return {p.name:hashlib.sha256(p.read_bytes()).hexdigest() for p in (w/name).glob('*.csv')}
        for i,name in enumerate(['nonlinear_1d','nonlinear_0d']):
            build(name)
            a=run(old/'native/eon-multiscale.exe','old'+str(i))
            b=run(exe,'new'+str(i))
            assert len(a)>3 and a==b,(name,[k for k in a if a[k]!=b.get(k)])
            print('Legacy CSV byte match',name,len(a))
        build('transfer_1d')
        base=(w/'model.json').read_bytes()
        for i in range(8):
            cfg=json.loads(base)
            n=next(d['config'] for d in cfg['domains'] if d['dimension']=='1d' and 'Cuff' in d['config'])
            v=next(x for x in n['network'] if x['label']=='brachial')
            p=n['Cuff']
            if i==0:v['cuff_radius_factors'][2]=-1
            if i==1:v['cuff_radius_factors'].pop()
            if i==2:p.pop('transmission_high')
            if i==3:p['transmission_high']=1.1
            if i==4:p['transmission_knee_mmhg']=0.
            if i==5:p.pop('sheath_exponent')
            if i==6:v['transmission']=0.
            if i==7:v['cuff_scheme']='legacy'
            (w/'model.json').write_text(json.dumps(cfg))
            run(exe,'invalid'+str(i),True)
        print('8 malformed native manifests rejected')
if __name__=='__main__':main(*[Path(x).resolve() for x in sys.argv[1:]])

