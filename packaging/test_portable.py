"""Exercise the exact ZIP in a new location without external development tools."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile

from stage_windows import sha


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
        proc = subprocess.run([str(root / "EONStudio.exe"), "--smoke-bundle", str(evidence)],
                              cwd=tmp, env=env, timeout=180)
        error = Path(tmp) / "smoke-error.txt"
        if error.exists():
            print(error.read_text(encoding="utf-8"), file=sys.stderr)
        proc.check_returncode()
        for job in ("native", "native-periodic"):
            log = (evidence / job / "run.log").read_text(encoding="utf-8-sig")
            for marker in ("随包工具文件校验通过", str(root / "engine/native/multiscale_graph.py"),
                           str(root / "engine/native/eon-multiscale.exe"), "eon_diag "):
                if marker not in log:
                    raise ValueError(f"{job} run log lacks {ascii(marker)}")
            if (evidence / job / "error.log").read_text(encoding="utf-8-sig").strip():
                raise ValueError(f"Unexpected solver error stream in {job}")
        index = root / "engine/files.json"
        for name, digest in json.loads(index.read_text()).items():
            if sha(root / "engine" / name) != digest:
                raise ValueError("Staged runtime changed: " + name)
        (evidence / "engine-files.json").write_bytes(index.read_bytes())
        if sha(archive) != original:
            raise ValueError("Portable package changed while testing")
        receipt = {"zip_sha256": original, "zip_bytes": archive.stat().st_size,
                   "app_sha256": sha(root / "EONStudio.exe"), "engine_index_sha256": sha(index),
                   "studio": os.getenv("STUDIO_HEAD"), "relocated": True, "system_path_only": True}
        (evidence / "package.json").write_text(json.dumps(receipt, indent=2), encoding="utf-8")
        print(json.dumps(receipt))


if __name__ == "__main__":
    test(Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve())
