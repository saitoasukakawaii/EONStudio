"""Catch stale source pins before building a Windows payload."""
import json
from pathlib import Path
import re

import yaml


def check(root):
    pins = json.loads((root / "packaging/modules.json").read_bytes())
    workflow = yaml.safe_load((root / ".github/workflows/studio.yml").read_bytes())
    seen = set()
    for job, config in workflow["jobs"].items():
        for step in config["steps"]:
            options = step.get("with", {})
            repo = options.get("repository", "")
            if repo.startswith("saitoasukakawaii/EON"):
                name = repo.split("/")[1]
                if name not in pins or options.get("ref") != pins[name]:
                    raise ValueError(f"{job} checkout for {name} disagrees with modules.json")
                seen.add(name)
            for key, value in re.findall(r"--(cardio0d|cardio1d|coupling)-revision\s+(\S+)", step.get("run", "")):
                name = {"cardio0d": "EONCardio0D", "cardio1d": "EONCardio1D",
                        "coupling": "EONCardioCoupling"}[key]
                if value != pins[name]:
                    raise ValueError(f"Incorrect {name} revision in native build receipt")
    if seen != set(pins):
        raise ValueError(f"Missing workflow checkout for {set(pins) - seen}")
    for name in ("tree_data.js", "arteries55.js"):
        header = (root / "workbench" / name).read_text("utf8").splitlines()[0]
        if pins["EONCardio1D"] not in header:
            raise ValueError(f"Review the geometry and source revision in {name}")
    print(f"Checked {len(seen)} Studio module pins and both tree data revisions")


if __name__ == "__main__":
    check(Path(__file__).resolve().parents[1])
