"""Stage the optional WPF imaging, meshing and FEM workspaces beside a Studio build."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess


def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def stage(app, med, mesh, sim, packages, solver):
    if not (app/"engine/python/python313.dll").is_file():
        raise ValueError("Stage the win-x64 Python 3.13 Studio runtime first")
    for name in ("EONStudio.exe","EONStudio.dll","SuiteWorker.py","engine/files.json"):
        if not (app/name).is_file():
            raise ValueError("Missing desktop file "+name)
    for exe in ("EONCardio","EONMedImage","EONMesh","EONSim"):
        shutil.copyfile(app/"EONStudio.exe",app/(exe+".exe"))
    dest=app/"modules"
    dest.mkdir()
    lib=dest/"lib"
    lib.mkdir()
    ignore=shutil.ignore_patterns("__pycache__", "test_files", "dicomdirtests", "*.dcm", "*.dicom", "*.pyc", "tests", ".git", "direct_url.json")
    def runtime_only(folder,names):
        excluded=ignore(folder,names)
        # Retain the morphology lookup tables, but not the optional example images.
        if Path(folder)==packages/"skimage/data":
            excluded.update(n for n in names if not n.endswith((".py",".pyi",".txt")))
        return excluded
    for name in ("numpy","numpy.libs","meshio","rich","markdown_it","mdurl","pygments","SimpleITK","pydicom",
                 "scipy","scipy.libs","skimage","packaging","lazy_loader","networkx","imageio","tifffile","PIL"):
        shutil.copytree(packages/name,lib/name,ignore=runtime_only)
    for name in ("numpy","meshio","rich","markdown_it_py","mdurl","pygments","simpleitk","pydicom",
                 "scipy","scikit_image","packaging","lazy_loader","networkx","imageio","tifffile","pillow"):
        info,=packages.glob(name+"-*.dist-info")
        shutil.copytree(info,lib/info.name,ignore=ignore)
    binary,=packages.glob("_eonmed_native.cp313-win_amd64.pyd")
    shutil.copyfile(binary,lib/binary.name)
    for part in ("__init__.py","backend.py","core/__init__.py","core/image.py","io/__init__.py","io/volume.py","io/dicom.py",
                 "segmentation.py","vascular/__init__.py","vascular/paths.py","vascular/contours.py",
                 "vascular/skeleton.py","vascular/cta.py","vascular/cta_mesh.py","vascular/cta_network.py",
                 "vascular/multilabel.py","vascular/interfaces.py","vascular/tear_candidates.py",
                 "vascular/axial.py","vascular/axial_fsi.py","vascular/aorta.py","vascular/aorta_mesh.py",
                 "vascular/continuity.py","vascular/mural.py","vascular/branch_fsi.py","vascular/clot_mesh.py",
                 "vascular/organ_targets.py","vascular/visceral.py","vascular/junctions.py",
                 "vascular/territory.py","vascular/lineage.py","vascular/crossings.py","vascular/aperture.py",
                 "vascular/contact_audit.py"):
        target=lib/"eonmedimage"/part
        target.parent.mkdir(exist_ok=True,parents=True)
        shutil.copyfile(med/"eonmedimage"/part,target)
    # Only import headless code. Do not redistribute the reference web interface.
    tree=lib/"eonmesh"
    tree.mkdir()
    for path in (mesh/"eonmesh").glob("*.py"):
        if path.stem not in {"gui","web","app","workbench"}:
            shutil.copyfile(path,tree/path.name)
    for name in ("tube-cfd.json","tube-fsi.json"):
        shutil.copyfile(mesh/"examples"/name,dest/name)
    shutil.copyfile(sim/"cases/fluid/rotated_channel.msh",dest/"rotated_channel.msh")
    shutil.copyfile(sim/"cases/fluid/rotated_channel.yaml",dest/"rotated_channel.yaml")
    if solver:
        shutil.copy2(solver,dest/("eonsim.exe" if solver.suffix.lower()==".exe" else "eonsim"))
    versions={}
    for folder in (med,mesh,sim):
        versions[folder.name]=subprocess.check_output(
            ["git","-c","safe.directory="+folder.as_posix(),"-C",str(folder),"rev-parse","HEAD"],text=True).strip()
    versions["worker_sha256"]=digest(app/"SuiteWorker.py")
    versions["solver_sha256"]=digest(solver) if solver else None
    shutil.copyfile(Path(__file__).resolve().parents[1]/"docs/workspaces.zh-CN.md",app/"workspaces.zh-CN.md")
    shutil.copyfile(med/"docs/cta-workflow.zh-CN.md",app/"cta-workflow.zh-CN.md")
    (dest/"sources.json").write_text(json.dumps(versions,indent=2),encoding="utf8")
    hashes={path.relative_to(dest).as_posix():digest(path) for path in sorted(dest.rglob("*")) if path.is_file()}
    (dest/"files.json").write_text(json.dumps(hashes,indent=2),encoding="utf8")
    print(len(hashes),"workspace assets",versions)


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    for flag in ("app","med","mesh","sim","packages","solver"):
        parser.add_argument("--"+flag,required=flag!="solver",type=lambda s:Path(s).resolve(strict=True))
    parser.add_argument("--archive",type=Path)
    args=vars(parser.parse_args())
    archive=args.pop("archive")
    stage(**args)
    if archive:
        from stage_windows import archive_native
        archive_native(args["app"],archive)
