"""Full-network JCJ58 Y/Z comparison. Run on Windows with a fresh output path."""
import argparse
import csv
import ctypes as ct
from ctypes import wintypes
import json
import math
from pathlib import Path
import subprocess
import time


def timed(exe, folder):
    class Counters(ct.Structure):
        _fields_ = [('cb', wintypes.DWORD), ('faults', wintypes.DWORD)] + [
            (key, ct.c_size_t) for key in ('peak', 'rss', 'pp', 'p', 'np', 'n', 'page', 'peak_page')]
    get = ct.WinDLL('psapi', use_last_error=True).GetProcessMemoryInfo
    get.argtypes = [wintypes.HANDLE, ct.POINTER(Counters), wintypes.DWORD]
    info = Counters()
    size = info.cb = ct.sizeof(info)
    peak = 0
    start = time.perf_counter()
    with (folder/'solver.log').open('wb') as log, subprocess.Popen(
            [exe], cwd=folder, stdout=log, stderr=subprocess.STDOUT) as proc:
        while True:
            if get(int(proc._handle), ct.byref(info), size):
                peak = max(peak, info.peak)
            elif proc.poll() is None:
                raise ct.WinError(ct.get_last_error())
            try:
                proc.wait(.05)
                break
            except subprocess.TimeoutExpired:
                pass
        if proc.returncode or not peak:
            raise RuntimeError(f'Solver or memory measurement failed in {folder}')
    return dict(seconds=time.perf_counter()-start, peak_working_set_MiB=peak/2**20)


def read(folder):
    with (folder/'ports.csv').open() as f:
        rows = [{k: float(v) for k, v in row.items()} for row in csv.DictReader(f)]
    if len(rows)!=2400 or len(rows[0])!=90 or any(
            abs(r['start_s']-i/200)>1.e-10 or abs(r['end_s']-(i+1)/200)>1.e-10
            or not all(map(math.isfinite,r.values())) for i,r in enumerate(rows)):
        raise ValueError(f'Invalid output grid in {folder}')
    return rows


def compare(a,b):
    result = {}
    if a[0].keys()!=b[0].keys():
        raise ValueError('Changed ports')
    for unit, scale, label in [('Pa',1/133.322387415,'mmHg'),('m3_s',1e6,'ml_s'),('m_s',1.,'m_s')]:
        keys = [key for key in a[0] if key.endswith('_'+unit)]
        maximum, key = max((max(abs(x[k]-y[k]) for x,y in zip(a,b))*scale,k) for k in keys)
        rel = max(math.sqrt(math.fsum((x[k]-y[k])**2 for x,y in zip(a,b)) /
                            math.fsum(x[k]**2 for x in a)) for k in keys)
        result[label] = dict(max_abs=maximum, port=key, worst_relative_l2=rel)
    return result


def run(exe,source,root,tolerances):
    body = json.loads(source.read_bytes())
    beds = [w['params'] for w in body['waves'] if w['kind']=='singleTree']
    if (len(beds)!=28 or len(body['config']['network'])!=58 or body['steps']!=2400
            or body['duration']!=12 or body['config']['solver']['Period']!=1):
        raise ValueError('Expected JCJ58 12-beat reference')
    root.mkdir(parents=True,exist_ok=False)
    reference = None
    summary = {}
    failed = []
    for tol in [0.,*tolerances]:
        for mode in ['admittance','impedance']:
            name = f'{mode}-{tol:g}'
            folder = root/name
            folder.mkdir()
            for p in beds:
                p.update(convolution=mode,tailTolerance=tol)
            (folder/'waves.json').write_text(json.dumps(body),encoding='utf-8')
            stats = timed(exe,folder)
            rows = read(folder)
            with (folder/'tree-history.csv').open() as f:
                audit = list(csv.DictReader(f))
            if len(audit)!=28 or any(r['convolution']!=mode or not 0<=float(r['tail_dc_ratio'])<=tol*(1+1e-12)
                    or (tol==0 and int(r['retained_lags'])+1!=int(r['steps'])) for r in audit):
                raise ValueError('Invalid convolution audit in '+name)
            lags = [int(r['retained_lags']) for r in audit]
            if reference is None:
                reference = rows
            stats.update(lags=[min(lags),max(lags)],steps=int(audit[0]['steps']),
                residual_m3=max(abs(r['volume_residual_m3']) for r in rows),
                last_mean_mmhg=math.fsum(r['n1_Pa'] for r in rows[-200:])/200/133.322387415,
                all_beats=compare(reference,rows),last_beat=compare(reference[-200:],rows[-200:]),
                periodic=compare(rows[-400:-200],rows[-200:]))
            if not tol and any(x['worst_relative_l2']>1e-7 for x in stats['all_beats'].values()):
                failed.append(name)
            summary[name]=stats
            (root/'summary.json').write_text(json.dumps(summary,indent=2),encoding='utf-8')
            print(name,stats['seconds'],stats['peak_working_set_MiB'],stats['lags'],stats['all_beats'],flush=True)
    if failed:
        raise RuntimeError('Full history mismatch '+str(failed))


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    for arg in ['exe','source','root']:
        parser.add_argument(arg,type=Path)
    parser.add_argument('--tolerances',type=float,nargs='*',default=[1e-4])
    args=parser.parse_args()
    run(args.exe.resolve(),args.source,args.root,args.tolerances)
