"""Build a portable ZIP from a published WPF directory and a staged native engine."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import urllib.request
import zipfile
from stage_editors import stage

YAML_URL = "https://files.pythonhosted.org/packages/97/c9/39d5b874e8b28845e4ec2202b5da735d0199dbe5b8fb85f91398814a9a46/pyyaml-6.0.3-cp313-cp313-win_amd64.whl"
YAML_SHA256 = "79005a0d97d5ddabfeeea4cf676af11e647e41d81c9a7722a193022accdb6b7c"

PYTHON_URL = "https://www.python.org/ftp/python/3.13.12/python-3.13.12-embed-amd64.zip"
PYTHON_SHA256 = "76f238f606250c87c6beac75dccd35ee99070a13490555936abb6cb64ecce3d0"


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def build(app, native, archive, cache):
    if archive.exists() or not (app / "EONStudio.exe").is_file():
        raise ValueError("Expected a published app and a new destination ZIP")
    if not cache.exists():
        with urllib.request.urlopen(PYTHON_URL, timeout=180) as src, cache.open("xb") as dst:
            shutil.copyfileobj(src, dst)
    if sha(cache) != PYTHON_SHA256:
        raise ValueError("Embedded Python checksum mismatch")
    for line in (native / "SHA256SUMS").read_text(encoding="ascii").splitlines():
        digest, name = line.split("  ", 1)
        if Path(name).name != name or sha(native / name) != digest:
            raise ValueError("Native staging mismatch: " + name)
    engine = app / "engine"
    engine.mkdir()
    shutil.copytree(native, engine / "native")
    shutil.copytree("module-data", engine / "cases")
    with zipfile.ZipFile(cache) as python:
        python.extractall(engine / "python")
    wheel = cache.with_name("yaml.whl")
    if not wheel.exists():
        with urllib.request.urlopen(YAML_URL, timeout=120) as src, wheel.open("xb") as dst:
            shutil.copyfileobj(src, dst)
    if sha(wheel) != YAML_SHA256:
        raise ValueError("PyYAML wheel mismatch")
    with zipfile.ZipFile(wheel) as yaml:
        yaml.extractall(engine / "python")
    # Node and the parity tests need the full reference editor. archive_native
    # excludes all of its browser assets from both the ZIP and the runtime index.
    stage(Path("upstream-cardio0d"), engine)
    from mixed_boundaries import compiler
    graph=engine/"native/multiscale_graph.py"
    compiler(graph)
    if (sha(graph)+"  "+graph.name) not in graph.with_name("SHA256SUMS").read_text(encoding="ascii").splitlines():
        raise ValueError("Mixed compiler overlay and native receipt differ")
    import subprocess
    subprocess.run(["node",str(Path(__file__).with_name("native_trees.mjs")),str(engine)],check=True)
    subprocess.run([engine/"python/python.exe","-I","-B","-X","utf8",Path(__file__).with_name("native_models.py"),engine],check=True)
    shutil.copyfile(engine/"gui/static/multiscale-catalog.json",app/"catalog.json")
    obsolete = {"eon-plot.exe", "Matplot++.txt", "plot_bridge.py"}
    for file in app.rglob("*"):
        if file.name in obsolete or file.name.lower().startswith(("libgfortran", "libquadmath", "libfftw")):
            raise ValueError("Unexpected legacy runtime asset: " + str(file))
    for relative in ("native/eon-transient.exe", "native/eon-multiscale.exe", "native/multiscale_graph.py",
                     "python/python.exe", "python/python313.zip", "python/LICENSE.txt"):
        if not (engine / relative).is_file():
            raise ValueError("Missing runtime file: " + relative)
    (engine / "python-source.txt").write_text(PYTHON_URL + "\nSHA256 " + PYTHON_SHA256 + "\n", encoding="ascii")
    hashes = {p.relative_to(engine).as_posix(): sha(p) for p in sorted(engine.rglob("*")) if p.is_file()}
    (engine / "files.json").write_text(json.dumps(hashes, indent=2), encoding="utf-8")
    shutil.copyfile(Path(__file__).with_name("START.txt"), app / "START.txt")
    for name in ("native-wpf.zh-CN.md","native-integration.zh-CN.md","peripheral-regulation.zh-CN.md","closed-loop-regulation.zh-CN.md"):
        shutil.copyfile(Path(__file__).resolve().parents[1]/"docs"/name,app/name)
    (app/"validation").mkdir(exist_ok=True)
    shutil.copyfile(Path(__file__).resolve().parents[1]/"docs/validation/peripheral-regulation.md",
                    app/"validation/peripheral-regulation.md")
    shutil.copyfile(Path(__file__).resolve().parents[1]/"docs/validation/closed-loop-regulation.md",
                    app/"validation/closed-loop-regulation.md")
    (app/"examples").mkdir(exist_ok=True)
    shutil.copyfile(Path(__file__).resolve().parents[1]/"examples/regulated-heart.eon",app/"examples/regulated-heart.eon")
    (app/"Heart-Tree.cmd").write_bytes(b'@echo off\r\nstart "" "%~dp0EONCardio.exe" --native-joint heartRegulated\r\n')
    from third_party import collect
    collect(app, Path("upstream-cardio1d"))
    if (engine/"cases/loop_tree_cycle.json").is_file():
        (app/"Liang-Cuff.cmd").write_bytes(b'@echo off\r\nstart "" "%~dp0EONStudio.exe" --liang\r\n')
    if (engine/"cases/loop_tree_joint0_nl.json").is_file():
        for suffix,level in (('',b''),('-5',b'set "EON_LIANG_LEVEL=5"\r\n')):
            (app/('Liang-Joint'+suffix+'.cmd')).write_bytes(
                b'@echo off\r\nsetlocal\r\nset "EON_LIANG_CALIBRATED=5"\r\n'+level+
                b'start "" "%~dp0EONStudio.exe" --liang\r\n')
    if (engine/"cases/loop_tree_reflect0_nl.json").is_file():
        for suffix,level in (('',b''),('-5',b'set "EON_LIANG_LEVEL=5"\r\n')):
            (app/('Liang-Reflect'+suffix+'.cmd')).write_bytes(
                b'@echo off\r\nsetlocal\r\nset "EON_LIANG_CALIBRATED=4"\r\n'+level+
                b'start "" "%~dp0EONStudio.exe" --liang\r\n')
    if (engine/"cases/loop_tree_sb0_nl.json").is_file():
        for suffix,level in (('',b''),('-5',b'set "EON_LIANG_LEVEL=5"\r\n')):
            (app/('Liang-Wave'+suffix+'.cmd')).write_bytes(
                b'@echo off\r\nsetlocal\r\nset "EON_LIANG_CALIBRATED=3"\r\n'+level+
                b'start "" "%~dp0EONStudio.exe" --liang\r\n')
    # A second apphost uses the same managed assembly and bundled runtimes.
    shutil.copyfile(app / "EONStudio.exe", app / "EONStudio.Native.exe")
    archive_native(app,archive)


def desktop_file(relative):
    # Keep the reference front end in the CI staging tree for cross-editor tests.
    return relative != "serve.py" and Path(relative).suffix.lower() not in {".html",".js",".css"}


def archive_native(app, archive):
    engine=app/"engine"
    index=engine/"files.json"
    hashes={k:v for k,v in json.loads(index.read_bytes()).items() if desktop_file(k)}
    if "webview2" in (app/"EONStudio.deps.json").read_text(encoding="utf-8-sig").lower():
        raise ValueError("Browser dependency in Windows build")
    with zipfile.ZipFile(archive, "x", compression=zipfile.ZIP_DEFLATED) as package:
        for path in sorted(app.rglob("*")):
            if not path.is_file():
                continue
            if path.name in {"EONMedImage.exe","EONMesh.exe","EONSim.exe"} and not (app/"modules/files.json").is_file():
                continue
            if "webview2" in path.name.lower():
                raise ValueError(f"Unexpected browser dependency {path}")
            if path==index:
                package.writestr("engine/files.json",json.dumps(hashes,indent=2))
            elif desktop_file(path.relative_to(engine).as_posix() if path.is_relative_to(engine) else path.name):
                package.write(path,path.relative_to(app).as_posix())
    print(f"Packaged {len(hashes)} engine files, ZIP SHA256 {sha(archive)}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("app", "native", "archive", "cache"):
        parser.add_argument("--"+name, type=Path, required=True)
    args = parser.parse_args()
    build(args.app, args.native, args.archive, args.cache)
