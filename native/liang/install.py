"""Apply the reviewed source overlay to all three pinned Studio dependencies."""
import argparse, hashlib, json, subprocess, tempfile
from pathlib import Path

HERE=Path(__file__).resolve().parent
MODULES=["EONCardio0D","EONCardio1D","EONCardioCoupling"]

def digest():
    paths=[HERE/(module+suffix) for module in MODULES for suffix in (".patch",".upgrade.patch")]
    paths.extend(HERE/(m+s) for m in MODULES[1:] for s in (".mixed.patch",".spatial.patch"))
    paths.append(HERE/"EONCardio0D.edge.patch")
    paths.extend(HERE/(m+".calibration.patch") for m in MODULES)
    paths.extend(HERE/(m+".nonlinear.patch") for m in MODULES)
    paths.extend([HERE/"EONCardio1D.paths.patch",HERE/"sb_defaults.json"])
    paths.extend(HERE/(m+".transfer.patch") for m in MODULES[1:])
    paths.extend([HERE/"joint_defaults.json",HERE/"reflect_defaults.json",HERE/"reflection.py"])
    paths.append(HERE/"cal_defaults.json")
    paths.append(HERE/"nonlinear_defaults.json")
    paths.extend([HERE/"liang.hpp",HERE/"cases.py",HERE/"oscillations.py",HERE/"loop_cases.py",HERE/"cuff_grid.py"])
    return {p.name:hashlib.sha256(p.read_bytes()).hexdigest() for p in paths}

def plan(name,path):
    """Rehearse on copies. Newer layers change contexts used by older patches."""
    base=HERE/(name+".patch")
    layers=[base]
    if name!=MODULES[0]:
        layers.extend(HERE/(name+s) for s in (".mixed.patch",".spatial.patch"))
    layers.append(HERE/(name+".calibration.patch"))
    layers.append(HERE/(name+".nonlinear.patch"))
    if name==MODULES[1]:layers.append(HERE/"EONCardio1D.paths.patch")
    if name in MODULES[1:]:layers.append(HERE/(name+".transfer.patch"))
    upgrades=[HERE/(name+".upgrade.patch")]
    if name==MODULES[0]:upgrades.append(HERE/"EONCardio0D.edge.patch")
    files={line[6:] for patch in layers+upgrades for line in patch.read_text("utf8").splitlines()
           if line.startswith("+++ b/") or line.startswith("--- a/")}
    with tempfile.TemporaryDirectory(prefix="eon-liang-") as scratch:
        for f in files:
            if (path/f).is_file():
                tmp=Path(scratch)/f
                tmp.parent.mkdir(parents=True,exist_ok=True)
                tmp.write_bytes((path/f).read_bytes())
        def apply(p,reverse=False):
            cmd=["git","apply","--no-index","--ignore-space-change"]+(["--reverse"] if reverse else [])+[str(p)]
            return subprocess.run(cmd,cwd=scratch,capture_output=True).returncode==0
        # Undo the installed suffix in the temporary copy only. The user
        # checkout is touched once, forward only, after all modules pass.
        for i in range(len(layers)-1,-1,-1):
            if apply(layers[i],True):
                if not all(apply(p,True) for p in reversed(layers[:i])):
                    raise ValueError("Inconsistent prior layers in "+name)
                pending=layers[i+1:]
                test=layers
                break
        else:
            first=next((p for p in [base,*upgrades] if apply(p)),None)
            if first is None:raise ValueError("Conflicting local changes in "+name)
            pending=[first,*layers[1:]]
            test=layers[1:]
        if not all(apply(p) for p in test) or not all(apply(p,True) for p in reversed(layers)):
            raise ValueError("Cannot validate complete overlay in "+name)
        return pending

def install(dirs):
    pins=json.loads((HERE.parent.parent/"packaging"/"modules.json").read_text())
    pending=[]
    for name,folder in zip(MODULES,dirs):
        path=Path(folder).resolve()
        git=["git","-C",str(path)]
        if subprocess.check_output(git+["rev-parse","HEAD"],text=True).strip()!=pins[name]:
            raise ValueError("Wrong base revision for "+name)
        pending.extend((git,p) for p in plan(name,path))
        if name!=MODULES[-1]:
            target=path/"include/eon/liang.hpp"
            if target.exists() and target.read_text()!= (HERE/"liang.hpp").read_text():
                raise ValueError("Conflicting wall header in "+name)
    for git,patch in pending:
        subprocess.run(git+["apply","--ignore-space-change",str(patch)],check=True)
    for d in dirs[:2]:
        target=Path(d)/"include/eon/liang.hpp"
        if not target.exists():target.write_bytes((HERE/"liang.hpp").read_bytes())
    print(json.dumps(digest(),sort_keys=True))

if __name__=="__main__":
    a=argparse.ArgumentParser()
    a.add_argument("roots",nargs=3,metavar="directory",help="0D, 1D, Coupling checkouts in that order")
    install(a.parse_args().roots)

