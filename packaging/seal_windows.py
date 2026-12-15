"""Deliver the tested internal ZIP to the public certificate supplied by the same-repository PR."""
import base64
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from stage_windows import sha


def seal(archive, receipt, openssl):
    body = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))["pull_request"]["body"] or ""
    match = re.search(r"<!-- studio-delivery-v1 ([A-Za-z0-9+/=]+) -->", body)
    if not match:
        print("No internal delivery requested")
        return
    expected = json.loads(receipt.read_text(encoding="utf-8"))
    if sha(archive) != expected["zip_sha256"] or archive.stat().st_size != expected["zip_bytes"]:
        raise ValueError("Package identity mismatch")
    cert = Path("recipient.pem")
    cert.write_bytes(base64.b64decode(match[1], validate=True))
    subprocess.run([openssl, "x509", "-in", str(cert), "-noout", "-fingerprint", "-sha256"], check=True)
    sealed = Path("portable.cms")
    subprocess.run([openssl, "cms", "-encrypt", "-binary", "-aes-256-cbc", "-outform", "DER",
                    "-in", str(archive), "-out", str(sealed), str(cert)], check=True)
    # Keep each transfer below the individual artifact download budget.
    size = (sealed.stat().st_size + 2) // 3
    with sealed.open("rb") as src:
        for part in (1, 2, 3):
            Path(f"portable.cms.{part}").write_bytes(src.read(size))
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as stream:
        stream.write("sealed=true\n")


if __name__ == "__main__":
    seal(Path(sys.argv[1]), Path(sys.argv[2]), sys.argv[3])
