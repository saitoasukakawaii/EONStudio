"""Stage only headless EON components and their arm64 runtime libraries."""
from pathlib import Path
import sys, sysconfig, hashlib, json, re, shutil, tempfile, subprocess

here=Path(__file__).resolve().parent
studio=here.parent
workspace=studio.parent
stage=Path.cwd()
runtime=stage/"runtime"
packages=stage/"suite-packages"
image=stage/"image-src"
mesh=stage/"mesh-src"
venv=Path(sysconfig.get_path("platlib"))

def sha(p):
    with p.open("rb") as f:return hashlib.file_digest(f,"sha256").hexdigest()

def sign(binary):
    subprocess.run(["codesign","--force","--sign","-",binary],check=True,capture_output=True)

def clean_search_paths(binary):
    # A wheel can link exclusively against Accelerate while retaining the
    # build machine's GCC search paths. otool -L omits these LC_RPATH commands.
    commands=subprocess.check_output(["otool","-arch","arm64","-l",binary],text=True)
    paths=set(re.findall(r"cmd LC_RPATH\s+cmdsize \d+\s+path (.+?) \(offset ",commands))
    external=sorted(p for p in paths if not p.startswith(("@loader_path","@executable_path","/usr/lib/","/System/")))
    if not external:
        return
    if re.search(r"cmd LC_LOAD\S*DYLIB\s+cmdsize \d+\s+name @rpath/",commands):
        raise ValueError(f"Relocate @rpath dependencies before removing external search paths in {binary.name}")
    changes=[arg for p in external for arg in ("-delete_rpath",p)]
    subprocess.run(["install_name_tool",*changes,binary],check=True,capture_output=True)

def clone_lib(src,target):
    ignore=shutil.ignore_patterns("__pycache__","test_files","dicomdirtests","*.dcm","*.dicom","*.pyc",
                                 "tests",".git","direct_url.json","RECORD","*.a","*.whl")
    def runtime_only(folder,files):
        excluded=ignore(folder,files)
        if Path(folder)==venv/"skimage/data":
            excluded.update(f for f in files if not f.endswith((".py",".pyi",".txt")))
        return excluded
    shutil.copytree(src,target,ignore=runtime_only)

def install():
    runtime.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=stage,prefix="suite-stage-") as tmp:
        staging=Path(tmp)
        folder=staging/"modules"
        lib=folder/"lib"
        lib.mkdir(parents=True)
        for source, names in [(venv,{"numpy":"numpy","meshio":"meshio","rich":"rich","markdown_it":"markdown_it_py",
                                      "mdurl":"mdurl","pygments":"pygments","scipy":"scipy","skimage":"scikit_image",
                                      "packaging":"packaging","lazy_loader":"lazy_loader","networkx":"networkx"}),(packages,{"SimpleITK":"simpleitk","pydicom":"pydicom"})]:
            for name,dist in names.items():
                clone_lib(source/name,lib/name)
                record,=source.glob(dist+"-*.dist-info")
                clone_lib(record,lib/record.name)
        extension,=(stage/"imaging").glob("_eonmed_native.*.so")
        shutil.copy2(extension,lib)
        for part in ("__init__.py","backend.py","core/__init__.py","core/image.py","io/__init__.py","io/volume.py","io/dicom.py",
                     "segmentation.py","reconstruction.py","vascular/dissection.py","vascular/__init__.py","vascular/paths.py","vascular/contours.py",
                     "slab.py","vascular/cpr.py","vascular/skeleton.py","vascular/multilabel.py","vascular/interfaces.py","vascular/tear_candidates.py"):
            out=lib/"eonmedimage"/part
            out.parent.mkdir(exist_ok=True,parents=True)
            shutil.copy2(image/"eonmedimage"/part,out)
        # The workspace pin contains the headless imaging primitives. Keep Studio's
        # orchestration in this repository, never mutate the upstream checkout.
        for part in sorted((here/"vascular").glob("*.py")):
            shutil.copy2(part,lib/"eonmedimage/vascular"/part.name)
        (lib/"eonmesh").mkdir()
        for path in sorted((mesh/"eonmesh").glob("*.py")):
            if path.stem not in {"gui","web","app","workbench"}:
                shutil.copy2(path,lib/"eonmesh"/path.name)
        for name in ("tube-cfd.json","tube-fsi.json"):
            shutil.copy2(mesh/"examples"/name,folder/name)
        for ext in ("msh","yaml"):
            shutil.copy2(workspace/"EONSim-new/cases/fluid"/("rotated_channel."+ext),folder)
        for binary in sorted(list(lib.rglob("*.so"))+list(lib.rglob("*.dylib"))):
            links=subprocess.check_output(["otool","-L",binary],text=True).splitlines()[1:]
            # LC_ID_DYLIB of a wheel's bundled library may include its original
            # build path. Check actual loader dependencies, not the install ID.
            if binary.suffix==".dylib":
                identifiers=subprocess.check_output(["otool","-D",binary],text=True).splitlines()[1:]
                links=[line for line in links if line.strip().split(" (compatibility")[0] not in identifiers]
            for dependency in links:
                name=dependency.strip().split(" (compatibility")[0]
                if not name.startswith(("/usr/lib/","/System/","@")):
                    raise ValueError(f"Non-portable dependency {binary.name}: {name}")
            clean_search_paths(binary)
            sign(binary)
        shutil.copy2(studio/"engine/SuiteWorker.py",staging)
        sdk=staging/"libeonmesh_sdk.dylib"
        shutil.copy2(stage/"mesh-sdk"/sdk.name,sdk)
        sign(sdk)
        sources={item["name"]:item for item in json.loads((workspace/"sources.json").read_bytes())["repositories"]
                 if item["name"] in {"EONMesh","EONMedImage","EONSim-new"}}
        sources["worker_sha256"]=sha(staging/"SuiteWorker.py")
        sources["mesh_sdk_sha256"]=sha(sdk)
        (folder/"sources.json").write_text(json.dumps(sources,indent=2))
        files={p.relative_to(folder).as_posix():sha(p) for p in sorted(folder.rglob("*")) if p.is_file()}
        (folder/"files.json").write_text(json.dumps(files,indent=2))
        if (runtime/"modules").exists():
            if not (runtime/"modules/files.json").is_file() or (runtime/"modules").is_symlink():
                raise ValueError("Unmanaged modules directory")
            (runtime/"modules").rename(staging/"previous")
        for part in ("SuiteWorker.py","libeonmesh_sdk.dylib","modules"):
            (staging/part).replace(runtime/part)
        print("Staged imaging and mesh engines,",len(files),"files")
if __name__=="__main__":install()
