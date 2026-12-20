"""Build-host C++20 reflection of the pinned solver inputs, independent of the target ABI."""
import ast
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
NUMBER = r"[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[Ee][-+]?\d+)?"
KEY = r"[A-Za-z][A-Za-z0-9_]{0,63}"


def source_text(path):
    return Path(path).read_text(encoding="utf-8")


def parser(zero, tmp):
    source = source_text(zero / "src/config.cpp")
    body = source[source.index("void expand(Config&"):]
    body = body[:body.index("\n}")+2]
    # Cuff and CuffSegment belong to the separate, shared protocol runner.
    # Its JSON flags and state are not ordinary canvas module inputs.
    start = body.index('    if (type == "Cuff")')
    stop = body.index('    if (type == "CoronaryLayer")', start)
    body = body[:start] + '    const auto name = m.text("name");\n' + body[stop:]
    # Avoid GCC 12's constexpr std::string prvalue conditional lifetime bug.
    body = body.replace('n.name = rc || rcl ? m.text("from") : name;',
                        'if(rc || rcl)n.name=m.text("from");else n.name=name;')
    body = body.replace("add_coronary_layer(cfg,", "record_layer(cfg,")
    (tmp/"expand.inc").write_text("constexpr "+body, encoding="utf-8")
    types = sorted(set(re.findall(r'\btype\s*==\s*"('+KEY+')"', body)))
    activations = sorted(set(re.findall(r'\bactivation\s*==\s*"('+KEY+')"', body)))
    if not types or not activations:
        raise ValueError("The solver module parser changed")
    # Reflect unconditional numeric top-level inputs from Config. Conditional
    # time integrator options and integer counters are not fitted.
    globals_ = re.findall(r'^\s*cfg\.('+KEY+r')\s*=\s*top\.(number|optional)\("('+KEY+r')"\);',source,re.M)
    lines = [f'global<&Config::{member}>("{name}",{str(method=="optional").lower()});'
             for member,method,name in globals_]
    return lines + [f'emit("{kind}","{act}",describe("{kind}","{act}"));'
            for kind in types for act in (activations if kind == "Chamber" else [""])]


def vessel_inputs(one, catalog, tmp):
    """Project scalar YAML reads in the external elastic vessel constructor to
    typed C++ fields. Boundary models and different constitutive branches have
    their own state. Never collect file names, IDs, arrays or history fields.
    """
    src = source_text(one/"Artery.cpp")
    text = src[src.index("VesselMesh Artery::readMesh"):src.index("void Artery::openAdios")]
    text = re.sub(r"//[^\n]*|/\*.*?\*/", "", text, flags=re.S)
    # Existing per-shape initial values come from the solver's graph compiler.
    # Newly introduced scalar reads need no corresponding catalog change.
    init = {k:v for d,_,fields in catalog.values() if d=="1d" for k,v in fields.items()}
    for key in init:
        if not re.search(r'(?:node\s*\[\s*"'+key+r'"\s*\]|configValue\(\s*node\s*,\s*"'+key+'")', text):
            raise ValueError("Vessel parameter removed upstream: "+key)
    reads = [
        r'node\s*\[\s*"('+KEY+r')"\s*\]\s*\.as<double>\(\s*('+NUMBER+r')\s*\)',
        r'node\s*\[\s*"('+KEY+r')"\s*\]\s*\?\s*node\s*\[\s*"\1"\s*\]\s*\.as<double>\(\s*\)\s*:\s*('+NUMBER+r')',
        r'configValue\(\s*node\s*,\s*"('+KEY+r')"\s*,\s*('+NUMBER+r')\s*[,)]',
    ]
    for pattern in reads:
        for m in re.finditer(pattern, text):
            name, val = m.groups()
            # The top level is the common vessel input path. In particular,
            # stiffness-law alternatives and dx (alternative to M) are nested.
            before = text[:m.start()]
            if before.count("{")-before.count("}") == 1:
                init.setdefault(name,float(val))
    blood = re.findall(r'bloodMaterial\["('+KEY+r')"\]\s*\?\s*bloodMaterial\["\1"\]\.as<double>\(\)\s*:\s*('+NUMBER+r')',text)
    # Poisson ratio is fixed at 0.5 in the coupled interface.
    blood_lines = [f'blood("{k}",{v});' for k,v in blood if k!="sigma"]
    # Record required reads separately so a missing preset causes a build error.
    required = set()
    for m in re.finditer(r'=\s*node\s*\[\s*"('+KEY+r')"\s*\]\s*\.as<double>\(\s*\)\s*;',text):
        before = text[:m.start()]
        if before.count("{")-before.count("}") == 1 and m[1] not in init:
            init[m[1]] = 0.
            required.add(m[1])
    if not init:
        raise ValueError("No native vessel inputs")
    members = []
    for k,v in init.items():
        if not re.fullmatch(KEY,k):
            raise ValueError("Unsupported C++ identifier "+k)
        members.append(f'    {"int" if isinstance(v,int) else "double"} {k} = {v};')
    (tmp/"vessel_inputs.inc").write_text(
        "#include <tuple>\nstruct VesselInputs {\n"+"\n".join(members)+"\n};\n",encoding="ascii")
    return blood_lines + [f'{{ constexpr auto v=scalar<&VesselInputs::{key}>(); '
            r'std::cout<<"1d\t\t"<<std::get<0>(v)<<"\t"<<(std::get<1>(v)?"integer":"real")<<"\t"'
            + (';' if key in required else '<<std::get<2>(v);')+r"std::cout<<'\n';}" for key in init]


def compiler_catalog(path):
    tree = ast.parse(source_text(path))
    assignment, = [s for s in tree.body if isinstance(s,ast.Assign)
                   and isinstance(s.targets[0],ast.Name) and s.targets[0].id=="CATALOG"]
    return ast.literal_eval(assignment.value)


def compile_inputs(zero, one, catalog, out):
    compiler = os.environ.get("EON_REFLECT_CXX") or shutil.which("g++")
    if not compiler:
        raise RuntimeError("Set EON_REFLECT_CXX to a GCC 12+ host C++ compiler")
    with tempfile.TemporaryDirectory(dir=out) as folder:
        tmp = Path(folder).resolve()
        lines = parser(zero,tmp)+vessel_inputs(one,catalog,tmp)
        (tmp/"instantiate.inc").write_text("\n".join(lines),encoding="ascii")
        exe = tmp/("reflect.exe" if os.name=="nt" else "reflect")
        cmd = [compiler,"-std=c++20","-O0","-I",str((zero/"include").resolve()),"-I",str(tmp),
               str(ROOT/"native/reflect_inputs.cpp"),"-o",str(exe)]
        if os.name=="nt":
            cmd.append("-static")
        subprocess.run(cmd,check=True)
        return subprocess.check_output([str(exe)],text=True).splitlines()


def constraints(kind,key):
    if kind=="@blood" or (kind=="@global" and key=="hr"):
        return "positive"
    # Numeric domains, not a discovery filter. Unknown real inputs are signed.
    if kind.endswith("1D"):
        if key in ("L","E","R0","Rp","Rd","h0","Pinit","gamma_profile"):
            return "positive"
        if key.startswith("R_"):
            return "nonnegative"
    elif key in ("C","Ep","Rp","Rd","rise","fall","CQ","Kp","mass","area","tau1","tau2",
                 "m1","m2","kappa","Phi","Vpc0","length","rho","Kvo","Kvc","R0","C1","C2",
                 "V1","V2","R1","Rm","R2","max_deg","ref_deg") or (
                 key=="L" and kind!="Valve") or (key=="R" and kind in ("R","RC")):
        return "positive"
    elif key in ("K","beta","S","Slope","Ea","L","R","Vinit","Pactive","zeta0","min_deg"):
        return "nonnegative"
    elif key in ("Amax","Amin","Kb","Ke","Kf","Kpc","Ks","Ksta","Kstv","Kv","Vextra","alpha",
                 "depth","muAV","start") or (key=="Qinit" and kind=="Valve"):
        return "nonnegative"
    return "signed"


def generate(zero,one,compiler,out):
    zero,one,compiler,out=map(Path,(zero,one,compiler,out))
    out.mkdir(parents=True,exist_ok=True)
    import outlets
    catalog=compiler_catalog(compiler)
    models={}
    for row in compile_inputs(zero,one,catalog,out):
        kind,act,key,typ,value=row.split("\t")
        if not re.fullmatch(KEY,key) or key in ("constructor","prototype"):
            raise ValueError("Invalid reflected key "+key)
        desc={"type":typ,"optional":bool(value)}
        if value:
            desc["default"]=int(value) if typ=="integer" else float(value)
        if kind=="@global" and key=="hr":desc["optional"]=False
        if kind!="1d" and constraints(kind,key)=="positive" and desc.get("default")==0:
            desc={"type":typ,"optional":False}
        desc["domain"]=constraints(kind,key)
        desc["study"]=typ=="real"
        models.setdefault(kind+("/"+act if act else ""),{})[key]=desc
    vessel=models.pop("1d")
    globals_=models.pop("@global")
    blood=models.pop("@blood")
    units={"Pext":"Pa","gamma_profile":"1","R_proximal":"Pa·s/m³","R_distal":"Pa·s/m³",
           "R0":"m","Rp":"m","Rd":"m","h0":"m","L":"m","E":"Pa","Pd":"Pa","Pinit":"Pa",
           "hr":"bpm","rho":"kg/m³","mu":"Pa·s"}
    labels={"R_proximal":"近端阻力","R_distal":"远端阻力","Pext":"外压","gamma_profile":"速度剖面指数",
            "rho":"血液密度","mu":"动力黏度","hr":"心率"}
    for k,d in {**vessel,**globals_,**blood}.items():
        if k in labels:d["label"]=labels[k]
        if k in units:d["unit"]=units[k]
    if globals_.keys() & blood.keys():
        raise ValueError("Ambiguous shared physical input names")
    shared={**globals_,**blood}
    shape_fields=set().union(*(set(f) for d,_,f in catalog.values() if d=="1d"))
    mixed={}
    for name,(dim,ports,defaults) in catalog.items():
        if dim=="1d":
            fields={k:{**p,"domain":constraints(name,k)} for k,p in vessel.items()
                    if k not in shape_fields or k in defaults}
        elif dim=="0d":
            kind=name+("/"+defaults["activation"] if "activation" in defaults else "")
            fields={k:dict(p) for k,p in models[kind].items() if p["type"]!="text"}
        else:
            fields={k:{"type":"real","study":False,"domain":"signed"} for k in defaults}
        for key,value in defaults.items():
            if key=="activation":
                continue
            if key not in fields:
                raise ValueError(f"Unknown native preset {name}.{key}")
            fields[key].update(default=value,optional=False)
        mixed[name]={"dimension":dim,"ports":ports,"defaults":dict(defaults),"fields":fields}
        for k,p in fields.items():
            if "default" not in p:
                raise ValueError(f"Required {name}.{k} needs a default in the solver reader or graph preset")
            if k not in defaults:
                mixed[name]["defaults"][k]=p["default"]
    mixed["Network1D"]={"dimension":"1d","ports":[],"defaults":{},"importOnly":True,"globalFields":shared}
    files=[zero/"src/config.cpp",zero/"include/eoncardio0d/core.hpp",zero/"src/config_document.cpp",one/"Artery.cpp",compiler]
    result={"version":1,"sources":{f.name:hashlib.sha256(f.read_bytes()).hexdigest() for f in files},
            "outlets":outlets.catalog(one),"zero":models,"mixed":mixed,"global":globals_,"blood":blood,"shared":shared}
    (out/"parameters.json").write_text(json.dumps(result,ensure_ascii=False,indent=2,allow_nan=False),encoding="utf-8")
    return result


if __name__=="__main__":
    import sys
    generate(*sys.argv[1:])