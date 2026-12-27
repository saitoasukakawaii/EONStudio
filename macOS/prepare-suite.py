"""Use the validated macOS workspace pins. Ignore unrelated working-tree edits."""
from pathlib import Path
import hashlib, json, subprocess, sys, tempfile

workspace=Path(sys.argv[1]).resolve()
repos={entry["name"]:entry for entry in json.loads((workspace/"sources.json").read_bytes())["repositories"]}
for repo,folder in (("EONMedImage","image-src"),("EONMesh","mesh-src")):
    entry=repos[repo]
    key=hashlib.sha256(json.dumps(entry,sort_keys=True).encode()+Path(__file__).read_bytes()).hexdigest()
    dest=Path(folder)
    receipt=dest/".mac-suite-commit"
    if receipt.is_file() and receipt.read_text()==key:continue
    with tempfile.TemporaryDirectory(dir='.',prefix='suite-') as tmp:
        stage=Path(tmp).resolve()
        checkout=stage/"source"
        subprocess.run(["git","clone","-q","--local","--no-checkout",workspace/repo,checkout],check=True)
        subprocess.run(["git","checkout","-q","--detach",entry["revision"]],cwd=checkout,check=True)
        for part in entry["patches"]:
            patch=workspace/"patches"/part["file"]
            if hashlib.sha256(patch.read_bytes()).hexdigest()!=part["sha256"]:
                raise RuntimeError("Unrecognized workspace patch "+str(patch))
            subprocess.run(["git","apply","--whitespace=nowarn",patch],cwd=checkout,check=True)
        if dest.exists():
            if not receipt.is_file() or dest.is_symlink():raise RuntimeError(f"Unmanaged staging folder {dest}")
            dest.rename(stage/"old")
        checkout.rename(dest)
        receipt.write_text(key)
