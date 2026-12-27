"""Relocate the locally built Apple Silicon EONSim and its exact scientific runtime.

Intended for a personal build. Keep dependency notices, provenance, and SHA-256
receipts separate from user projects. Never change the installed libraries.
"""
from pathlib import Path
import os, sys, subprocess, shutil, tempfile, hashlib, json, re

here=Path(__file__).resolve().parent
root=here.parent.parent
brew=Path(os.environ.get("HOMEBREW_PREFIX","/opt/homebrew"))/"opt"
source=Path(os.environ.get("EON_SIM_EXECUTABLE",root/"build/sim/eonsim")).resolve(strict=True)
runtime=Path.cwd()/"runtime"
runtime.mkdir(exist_ok=True)
def output(*args):
    return subprocess.check_output(args,text=True,stderr=subprocess.PIPE)
def sha(path):
    with path.open("rb") as f:return hashlib.file_digest(f,"sha256").hexdigest()
def library_names(path):
    for line in output("otool","-arch","arm64","-L",path).splitlines()[1:]:
        name=line.strip().split(" (compatibility")[0]
        if name and not name.startswith(("/usr/lib/","/System/")):yield name
def rpaths(path):
    return re.findall(r"cmd LC_RPATH\s+cmdsize \d+\s+path (.+?) \(offset ",output("otool","-arch","arm64","-l",path))
def version(path):
    manifest=path/"INSTALL_RECEIPT.json"
    return json.loads(manifest.read_bytes())["source"]["versions"]["stable"] if manifest.is_file() else None

petsc=next(Path(name).parent for name in library_names(source) if Path(name).name.startswith("libpetsc"))
search=[petsc,brew/"gcc/lib/gcc/current",brew/"hdf5-mpi/lib",brew/"open-mpi/lib",brew/"openblas/lib"]
def resolve(name,origin):
    if name.startswith("@loader_path/"):return origin.parent/name[13:]
    if name.startswith("@rpath/"):
        for d in [origin.parent,*search]:
            p=d/name[7:]
            if p.is_file():return p
    path=Path(name)
    if not path.is_absolute() or not path.is_file():raise RuntimeError(f"{origin.name}: unresolved {name}")
    return path

def install(kit):
    records={}
    origins={}
    used=set()
    def copy(p,rel):
        if rel in origins:
            if origins[rel].resolve()!=p.resolve() and sha(p)!=records[rel]["upstream"]:
                raise RuntimeError("Soname collision: "+rel)
            return
        origins[rel]=p
        binary=kit/rel
        binary.parent.mkdir(exist_ok=True,parents=True)
        archs=output("lipo","-archs",p).strip().split()
        if "arm64" not in archs:raise RuntimeError("arm64 missing: "+str(p))
        if len(archs)>1:subprocess.run(["lipo",p,"-thin","arm64","-output",binary],check=True)
        else:shutil.copyfile(p,binary)
        binary.chmod(0o755)
        record=records[rel]=dict(upstream=sha(p))
        category=p.resolve().parts
        if "Cellar" in category:
            module=category[category.index("Cellar")+1]
            used.add(module);record["package"]=module
        changes=[]
        if p.suffix==".dylib":changes+=["-id","@rpath/"+binary.name]
        for dep in library_names(p):
            lib=resolve(dep,p)
            if lib.resolve()==p.resolve():continue
            dest="lib/"+lib.name
            copy(lib,dest)
            changes+=["-change",dep,"@loader_path/"+os.path.relpath(kit/dest,binary.parent)]
        for prefix in set(rpaths(p)):
            if not prefix.startswith(("@loader_path","@executable_path","/usr/lib/","/System/")):
                changes+=["-delete_rpath",prefix]
        if changes:
            result=subprocess.run(["install_name_tool",*changes,binary],capture_output=True,text=True)
            if result.returncode:raise RuntimeError(f"{rel}: {result.stderr}")
        subprocess.run(["codesign","--force","--sign","-",binary],check=True,capture_output=True)
        for name in library_names(binary):
            if not name.startswith(("@loader_path/","@rpath/")):raise ValueError(f"External path in {rel}: {name}")
        record["sha256"]=sha(binary)
    copy(source,"bin/eonsim")
    for package,cmd in [("open-mpi","mpirun"),("open-mpi","mpiexec"),("prrte","prte"),("prrte","prterun"),("prrte","prted")]:
        copy(brew/package/"bin"/cmd,"bin/"+cmd)
    for name in ("open-mpi","pmix","prrte"):
        share={"open-mpi":"openmpi","pmix":"pmix","prrte":"prte"}[name]
        src=brew/name/"share"/share
        shutil.copytree(src,kit/"share"/share)
        plugins=brew/name/"lib"/share
        for lib in plugins.glob("*.so"):copy(lib,"lib/"+share+"/"+lib.name)
    def notices(folder,label):
        for p in folder.iterdir():
            if p.is_file() and p.name.upper().startswith(("LICENSE","COPYING","NOTICE","COPYRIGHT")):
                dst=kit/"notices"/label
                dst.mkdir(parents=True,exist_ok=True)
                shutil.copy2(p,dst/p.name)
    for module in used:notices(brew/module,module)
    src=Path(os.environ.get("EON_PETSC_SOURCE",str(petsc.parent).removesuffix("-install")))
    if src.is_dir():
        notices(src,"petsc")
        for path in src.glob("arch-*/externalpackages/*"):
            if path.is_dir():notices(path,path.name)
    info={"name":"EONSim arm64","provenance":records,
          "brew":{name:version(brew/name) for name in sorted(used)}}
    (kit/"manifest.json").write_text(json.dumps(info,indent=2,sort_keys=True))
    print("Relocated",len(records),"Mach-O files,",round(sum((kit/name).stat().st_size for name in records)/1e6,1),"MB")
with tempfile.TemporaryDirectory(dir=Path.cwd(),prefix="solver-stage-") as temp:
    kit=Path(temp)/"solver"
    install(kit)
    dest=runtime/"solver"
    if dest.exists():
        if not (dest/"manifest.json").is_file() or dest.is_symlink():raise ValueError("Unexpected solver directory")
        dest.rename(kit.parent/"old")
    kit.replace(dest)
