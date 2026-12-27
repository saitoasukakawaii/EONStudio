"""Exercise the exact ZIP in a new location without external development tools."""
import csv
import math
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile

from stage_windows import sha
from audit_modules import audit


def test(archive, evidence):
    evidence.mkdir()
    original = sha(archive)
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp) / "中文路径 Studio portable"
        with zipfile.ZipFile(archive) as package:
            package.extractall(root)
        env = {key: value for key, value in os.environ.items()
               if not key.upper().startswith(("PYTHON", "DOTNET", "MSYSTEM", "CONDA", "VIRTUAL_ENV"))}
        system = Path(os.environ["SystemRoot"])
        env["PATH"] = os.pathsep.join([str(system / "System32"), str(system)])
        forbidden=[p for p in root.rglob("*") if "webview2" in p.name.lower()
                   or p.suffix.lower() in (".html", ".js", ".css") or p.name=="serve.py"]
        if forbidden or "webview2" in (root/"EONStudio.deps.json").read_text(encoding="utf-8-sig").lower():
            raise ValueError(f"Unexpected browser assets in Windows package: {forbidden}")
        env["LOCALAPPDATA"]=tmp
        check_dir=Path(tmp)/"peripheral-outlets"
        regulation=subprocess.run([str(root/"EONStudio.exe"),"--regulation-check",str(check_dir)],
                                  env=env,cwd=tmp,timeout=300)
        if regulation.returncode or not (check_dir/"passed.txt").is_file():
            error=Path(tmp)/"smoke-error.txt"
            raise RuntimeError(error.read_text(encoding="utf-8-sig") if error.exists() else
                               f"Packaged outlet check failed ({regulation.returncode})")
        (evidence/"outlet-check.txt").write_bytes((check_dir/"checks.txt").read_bytes())
        loop=Path(tmp)/"heart-tree"
        result=subprocess.run([str(root/"EONStudio.exe"),"--closed-loop-check",str(loop)],
                              env=env,cwd=tmp,timeout=900)
        if result.returncode or not (loop/"passed.txt").is_file():
            error=Path(tmp)/"smoke-error.txt"
            raise RuntimeError(error.read_text(encoding="utf-8-sig") if error.exists() else
                               f"Packaged heart–tree check failed ({result.returncode})")
        (evidence/"closed-loop-check.txt").write_bytes((loop/"checks.txt").read_bytes())
        (evidence/"paired-beats.csv").write_bytes((loop/"逐拍对照.csv").read_bytes())
        host = subprocess.run([str(root / "EONStudio.exe"), "--native-check", str(Path(tmp)/"native-check")],
                              env={**env,"EON_UNIFIED_ONLY":"1"}, cwd=tmp,timeout=360)
        if host.returncode:
            error=Path(tmp)/"smoke-error.txt"
            if error.exists():
                print(error.read_text(encoding="utf-8"),file=sys.stderr)
            host.check_returncode()
        proc = subprocess.run([str(root / "EONStudio.exe"), "--smoke-bundle", str(evidence)],
                              cwd=tmp, env=env, timeout=1100)
        error = Path(tmp) / "smoke-error.txt"
        if error.exists():
            print(error.read_text(encoding="utf-8"), file=sys.stderr)
        proc.check_returncode()
        audit(root,Path(tmp)/"module-jobs",evidence,env)
        for job in ("native", "native-periodic", "fork"):
            log = (evidence / job / "run.log").read_text(encoding="utf-8-sig")
            for marker in ("随包工具文件校验通过", str(root / "engine/native/multiscale_graph.py"),
                           str(root / "engine/native/eon-multiscale.exe"), "eon_diag "):
                if marker not in log:
                    raise ValueError(f"{job} run log lacks {ascii(marker)}")
            if (evidence / job / "error.log").read_text(encoding="utf-8-sig").strip():
                raise ValueError(f"Unexpected solver error stream in {job}")
        fork = evidence / "fork"
        with (fork / "output/fields.csv").open(encoding="utf-8-sig") as f:
            fields = list(csv.DictReader(f))
        for vessel in ("root", "left", "right"):
            rows = [r for r in fields if r["vessel"] == vessel and r["time_s"] == fields[-1]["time_s"]]
            with (fork / (vessel + ".csv")).open(encoding="utf-8-sig") as f:
                exported = list(csv.DictReader(f))
            assert len(exported) == len(rows) == 10
            for sample, raw in zip(exported, rows):
                x, y = sample.keys()
                assert x == "x_mm" and f" {vessel} " in y and y.endswith("[mmHg]")
                assert float(sample[x]) == 1000 * float(raw["x_m"])
                assert math.isclose(float(sample[y])*133.322387415, float(raw["pressure_pa"]), rel_tol=1e-13)
        print("All 30 bifurcation cell coordinates and pressures match the native fields")
        index = root / "engine/files.json"
        for name, digest in json.loads(index.read_text()).items():
            if sha(root / "engine" / name) != digest:
                raise ValueError("Staged runtime changed: " + name)
        (evidence / "engine-files.json").write_bytes(index.read_bytes())
        if sha(archive) != original:
            raise ValueError("Portable package changed while testing")
        receipt = {"zip_sha256": original, "zip_bytes": archive.stat().st_size,
                   "app_sha256": sha(root / "EONStudio.exe"), "engine_index_sha256": sha(index),
                   "studio": os.getenv("STUDIO_HEAD"), "native_editor": host.returncode == 0, "relocated": True, "system_path_only": True}
        (evidence / "package.json").write_text(json.dumps(receipt, indent=2), encoding="utf-8")
        print(json.dumps(receipt))


if __name__ == "__main__":
    test(Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve())
