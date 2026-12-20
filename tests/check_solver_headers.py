"""Check GCC Makefile dependencies or Ninja's '-t deps' report for the 1D solver."""
from pathlib import Path
import re
import sys


def check(source):
    reports = [source] if source.is_file() else source.rglob("*.o.d")
    found = False
    for report in reports:
        data = report.read_bytes().replace(b"\\", b"/")
        if b"/eoncardio1d/JunctionRoot.hpp" in data:
            found = True
        match = re.search(rb"(?im)^.*(?:^|[/\s])eigen(?:3)?/.*$", data)
        if match:
            raise ValueError(f"Unexpected Eigen dependency in {report}: {match[0].strip()!r}")
    if not found:
        raise ValueError(f"Missing dependency evidence for the native 1D junction solver in {source}")
    print("Native JunctionRoot.hpp present, no Eigen headers found")


if __name__ == "__main__":
    check(Path(sys.argv[1]))
