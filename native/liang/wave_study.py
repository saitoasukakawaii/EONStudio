"""Reproduce the SB experiment from the archive, keeping original outputs intact."""
import argparse,sys,shutil,json
from pathlib import Path
from sb_tests import test
from sb_batch import main as runset
from select_wave import collect
from sb_path import model
from bp import run
from wave_report import report
from wave_metrics import compare
import concurrent.futures
def main(root):
    design=json.loads((root/'design/main.json').read_bytes())
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument('task',choices=['check','run','report','screen'])
    ap.add_argument('names',nargs='*')
    ap.add_argument('--out',type=Path)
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
    for f in (root/'results').iterdir():
        if f.name.startswith(('fig8ab.','fig9c10b.','fig14a.','fig6c_','fig11.','paper_traces.','K8L','free4','ramp8')):
            shutil.copyfile(f,out/f.name)
    if args.task=='run':
        runset(root,folder,keys,args.workers)
        if len(keys)==len(design):
            compare(out,design)
            report(folder)
    else:
        def go(k):
            run(root/'native/eon-multiscale.exe',folder/'jobs'/k,model(root/'cases',**design[k]))
        with concurrent.futures.ThreadPoolExecutor(args.workers) as pool:list(pool.map(go,keys))
        collect(root/'cases',folder/'jobs',out,{k:design[k] for k in keys})
    print(out)

