"""Reproduce the transmission and reflection experiment from the archive, keeping original outputs intact."""
import argparse,sys,shutil,json
from pathlib import Path
from reflect_tests import test
from reflect_batch import main as runset
from reflect_screen import collect
from reflection import model
from bp import run
from reflect_report import report
from reflect_metrics import compare
import concurrent.futures
def replay(root,raw,out,keys):
    """Read only known files from each local job bundle. Release temporary storage per case."""
    import hashlib,tempfile,zipfile
    from sb_check import verify
    from reflect_phase import capture
    manifest=root/'design/raw-SHA256SUMS'
    known={name:d for d,name in (line.split() for line in manifest.read_text().splitlines() if line)}
    for k in keys:
        archive=raw/(k+'.zip')
        with archive.open('rb') as f:
            if hashlib.file_digest(f,'sha256').hexdigest()!=known[archive.name]:raise ValueError(archive)
        with tempfile.TemporaryDirectory(dir=out.parent) as tmp,zipfile.ZipFile(archive) as z:
            job=Path(tmp)/k
            (job/'out').mkdir(parents=True)
            for name in ('model.json','out/complete.json','out/ledger.csv','out/cuff.csv',
                         'out/fields.csv','out/exchanges.csv','out/lumped.csv','out/interfaces.csv'):
                with z.open(k+'/'+name) as src,(job/name).open('wb') as dst:shutil.copyfileobj(src,dst)
            if json.loads((job/'model.json').read_bytes())!=json.loads((root/'cases'/(k+'.json')).read_bytes()):
                raise ValueError('Raw and packaged manifests differ '+k)
            verify(job,out)
            if k.startswith(('N8L','N12L')):capture(job,out)
def main(root):
    design=json.loads((root/'design/main.json').read_bytes())
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('task',choices=['check','run','report','screen','audit'])
    ap.add_argument('names',nargs='*')
    ap.add_argument('--out',type=Path)
    ap.add_argument('--raw',type=Path,default=root.parent/'LiangReflect-Raw')
    ap.add_argument('--workers',type=int,default=2)
    args=ap.parse_args()
    test(root)
    if args.task=='check':return
    if not 0<args.workers<=32:ap.error('invalid worker count')
    if args.task=='report':
        folder=args.out.resolve() if args.out else root
        compare(folder/'results',design)
        report(folder)
        print(folder/'results/report.html')
        return
    if not args.out or args.out.exists():ap.error('give a fresh --out folder for new runs')
    if args.task=='screen':design=json.loads((root/'design/screening.json').read_bytes())
    keys=args.names or list(design)
    if len(set(keys))!=len(keys) or not set(keys).issubset(design):ap.error('invalid or duplicate case')
    folder=args.out.resolve()
    out=folder/'results'
    out.mkdir(parents=True)
    for f in ('README.md','source/native/liang/REFLECTION.md','results/desktop.png','results/desktop-joint.png'):
        if (root/f).exists():
            (folder/f).parent.mkdir(exist_ok=True,parents=True)
            shutil.copyfile(root/f,folder/f)
    for f in (root/'results').iterdir():
        if f.name.startswith(('fig8ab.','fig9c10b.','fig14a.','fig6c_','fig11.','paper_traces.','W8L','Free8','Slow8','screening.','equilibrium.')):
            shutil.copyfile(f,out/f.name)
    if args.task in ('run','audit'):
        if args.task=='run':runset(root,folder,keys,args.workers)
        else:replay(root,args.raw,out,keys)
        if len(keys)==len(design):
            compare(out,design)
            report(folder)
    else:
        def go(k):
            run(root/'native/eon-multiscale.exe',folder/'jobs'/k,model(root/'cases',**design[k]))
        with concurrent.futures.ThreadPoolExecutor(args.workers) as pool:list(pool.map(go,keys))
        collect(root/'cases',folder/'jobs',out,{k:design[k] for k in keys})
    print(out)

