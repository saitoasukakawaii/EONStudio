"""Portable runner. The numerical engines use relative paths in a private job."""
import argparse
import json
import math
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time

def run(root, args):
    native=root/"native"
    cases=root/"cases"
    exe=lambda name: str(native/(name+".exe" if sys.platform=="win32" else name))
    with tempfile.TemporaryDirectory(prefix="liang-") as work:
        folder=Path(work)
        def call(cmd,log):
            with (folder/log).open("wb") as f:
                proc=subprocess.run(cmd,cwd=work,stdin=subprocess.DEVNULL,stdout=f,stderr=subprocess.STDOUT)
            if proc.returncode:
                raise RuntimeError((folder/log).read_bytes()[-2200:].decode("utf8","replace"))
        if (args.case in ("reflection","arm","lumped","contact","segmented") and not args.level
                and args.hold is None and args.cells is None and args.contact is None):
            call([sys.executable,"-X","utf8","-I","-B",str(native/"lab.py"),"liang-"+args.case,str(args.peak)],"solver.log")
            print(json.loads((folder/"charts.json").read_bytes())["Summary"])
        else:
            lumped=args.case in ("lumped","segmented")
            name="liang_"+("liang" if args.case=="arm" else args.case)+".yaml"
            cfg=json.loads((cases/name).read_bytes())
            if args.case!="reference":
                proto=cfg["modules"][0] if lumped else cfg["Cuff"]
                segment=cfg["modules"][4] if lumped else cfg["network"][1]
                if args.case=="segmented":
                    sys.path.insert(0,str(root/"source/native/liang"))
                    from cases import segmented
                    segment.update(segmented(args.level,cells=args.cells or 7)["modules"][4])
                if args.contact:
                    segment.update(contact_ratio=args.contact[0],open_ratio=args.contact[1])
                if args.level!=segment["liang_level"]:
                    segment["liang_level"]=args.level
                    if lumped:
                        # R is referenced to the filled vessel, which varies with level.
                        sys.path.insert(0,str(root/"source/native/liang"))
                        from cases import lumped as generate
                        segment["R"]=generate(args.level)["modules"][4]["R"]
                proto["peak_mmhg"]=args.peak
                if args.hold is not None:
                    proto["hold_s"]=args.hold
                if args.case=="slow":
                    proto["deflate_s"]=args.peak/2.5
                cycles=math.ceil(1+sum(proto[k+"_s"] for k in ("start","inflate","hold","deflate")))
                if lumped:cfg["max_cycles"]=cycles+4
                else:cfg["solver"]["cycles"]=cycles
            (folder/name).write_text(json.dumps(cfg,indent=2),encoding="utf8")
            if lumped:
                call([exe("eon-cardio0d"),name,"--out","results"],"solver.log")
            else:
                shutil.copyfile(cases/"liang_pressure.txt",folder/"liang_pressure.txt")
                call([exe("HREATS-TFBLAB"),"-i",name],"solver.log")
            if args.case=="slow":
                call([sys.executable,"-I","-B",str(native/"oscillations.py"),
                      "results_slow/cuff.csv","oscillations.csv"],"filter.log")
        out=root/"runs"/(args.case+"-"+time.strftime("%Y%m%d-%H%M%S")+"-"+str(time.time_ns()%1000000))
        shutil.copytree(folder,out)
        print(out)

if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("case",choices=["reflection","arm","lumped","matched","reference","slow","wk3","segmented","contact"])
    p.add_argument("--cells",type=int,choices=range(3,64,2),help="segmented only")
    p.add_argument("--contact",type=float,nargs=2,metavar=("CLOSED","OPEN"),help="contact only")
    p.add_argument("--peak",type=float,default=160.,help="nominal mmHg for inflation")
    p.add_argument("--level",type=int,default=0,choices=range(6))
    p.add_argument("--hold",type=float,help="hold duration [s]")
    a=p.parse_args()
    if a.cells is not None and a.case!="segmented":
        p.error("--cells requires segmented")
    if a.contact and (a.case!="contact" or not 0<a.contact[0]<a.contact[1]<1):
        p.error("--contact requires contact and 0 < CLOSED < OPEN < 1")
    if not 50<=a.peak<=180 or a.hold is not None and not (0<=a.hold<=300):
        p.error("Expected 50..180 mmHg and 0..300 s")
    if a.case in ("reflection","reference") and (a.level or a.hold is not None or a.peak!=160):
        p.error("No cuff parameters for this control")
    if a.case=="matched" and a.level:
        p.error("Regenerate matched() parameters to change the level")
    run(Path(__file__).resolve().parent,a)
