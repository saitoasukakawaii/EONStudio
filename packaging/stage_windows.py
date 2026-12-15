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
    stage(Path("upstream-cardio0d"), engine)
    for relative in ("native/eon-plot.exe", "native/eon-transient.exe", "native/eon-multiscale.exe", "native/multiscale_graph.py",
                     "python/python.exe", "python/python313.zip", "python/LICENSE.txt"):
        if not (engine / relative).is_file():
            raise ValueError("Missing runtime file: " + relative)
    (engine / "python-source.txt").write_text(PYTHON_URL + "\nSHA256 " + PYTHON_SHA256 + "\n", encoding="ascii")
    hashes = {p.relative_to(engine).as_posix(): sha(p) for p in sorted(engine.rglob("*")) if p.is_file()}
    (engine / "files.json").write_text(json.dumps(hashes, indent=2), encoding="utf-8")
    shutil.copyfile(Path(__file__).with_name("START.txt"), app / "START.txt")
    with zipfile.ZipFile(archive, "x", compression=zipfile.ZIP_DEFLATED) as package:
        for path in sorted(app.rglob("*")):
            if path.is_file():
                package.write(path, path.relative_to(app).as_posix())
    print(f"Packaged {len(hashes)} engine files, ZIP SHA256 {sha(archive)}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("app", "native", "archive", "cache"):
        parser.add_argument("--"+name, type=Path, required=True)
    args = parser.parse_args()
    build(args.app, args.native, args.archive, args.cache)
