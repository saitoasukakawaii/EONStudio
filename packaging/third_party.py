"""Collect available redistribution notices from the exact published dependencies.

An inventory is evidence for review, not redistribution approval. Keep unresolved
items visible even when the NuGet cache lacks a package (e.g. SDK runtime packs).
"""
import json
import os
from pathlib import Path
import re
import shutil
import xml.etree.ElementTree as ET


def supplemental_notice(name, version):
    # The pinned NuGet packages only carry metadata. Preserve the copyright
    # from each release alongside the MIT text in ScottPlot's local package.
    if (name,version) == ("Nodify","7.3.0"):
        return "Copyright (c) 2020 Miroiu Emanuel", "https://github.com/miroiu/nodify/blob/v7.3.0/LICENSE"
    if (name,version) == ("OpenTK.GLWpfControl","4.3.3"):
        return "Copyright (c) 2019 varon", "https://github.com/opentk/GLWpfControl/blob/4.3.3/LICENSE.md"
    if (name == "OpenTK" or name.startswith("OpenTK.")) and version == "4.9.4":
        return ("Copyright (c) 2006-2019 Stefanos Apostolopoulos for the Open Toolkit project.",
                "https://github.com/opentk/opentk/blob/4.9.4/LICENSE.md")
    return None


def collect(app, one, cache=None, gcc=None):
    app, one = Path(app), Path(one)
    cache = Path(cache or os.getenv("NUGET_PACKAGES") or Path.home()/".nuget/packages")
    out = app / "ThirdParty"
    out.mkdir(exist_ok=False)
    deps = json.loads((app/"EONStudio.deps.json").read_text(encoding="utf-8-sig"))
    rows = []
    for key, info in sorted(deps["libraries"].items()):
        if info.get("type") == "project":
            continue
        name, version = key.split("/")
        name = name.removeprefix("runtimepack.")
        if not all(re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9.+_-]*", s) for s in (name,version)):
            raise ValueError(f"Invalid dependency name {key}")
        # WebView2 exposes three additional runtime references in deps.json.
        if name.startswith("Microsoft.Web.WebView2."):
            name = "Microsoft.Web.WebView2"
        folder = cache / name.lower() / version
        dest = out / name / version
        spec = folder / (name.lower()+".nuspec")
        item = {"dependency":key, "package":name, "version":version, "files":[]}
        rows.append(item)
        if not spec.is_file():
            item["review"] = "Missing local package metadata"
            continue
        meta = ET.parse(spec).getroot().find("{*}metadata")
        for field in ("license","licenseUrl","copyright","projectUrl"):
            if meta.findtext("{*}"+field):
                item[field] = meta.findtext("{*}"+field)
        for parent in (folder, folder/"Notices"):
            if not parent.is_dir():
                continue
            for path in sorted(parent.iterdir()):
                if path.is_file() and path.stem.lower() in (
                        "license","copying","notice","notices","third-party-notices","thirdpartynotices"):
                    target = dest/path.relative_to(folder)
                    target.parent.mkdir(parents=True, exist_ok=True)
                    shutil.copyfile(path,target)
                    item["files"].append(target.relative_to(out).as_posix())
        mit = cache/"scottplot/5.1.59/Notices/LICENSE.txt"
        extra = supplemental_notice(name,version)
        if not item["files"] and extra and mit.is_file():
            credit, url = extra
            body = mit.read_text(encoding="utf-8-sig")
            if not body.startswith("MIT License") or "Permission is hereby granted" not in body:
                raise ValueError("Review MIT notice text")
            dest.mkdir(parents=True, exist_ok=True)
            target = dest/"LICENSE.txt"
            target.write_text("MIT License\n\n"+credit+"\n\n"+body[body.index("Permission is hereby granted"):],
                              encoding="utf-8")
            item.update(license="MIT", source=url, files=[target.relative_to(out).as_posix()])
        if name == "ScottPlot.WPF" and version == "5.1.59" and mit.is_file():
            item["files"].extend(["ScottPlot/5.1.59/Notices/LICENSE.txt","ScottPlot/5.1.59/Notices/NOTICES.txt"])
        if not item["files"]:
            item["review"] = "No bundled notice found, review license and credits"
    for item in rows:
        if any(not (out/path).is_file() for path in item["files"]):
            raise ValueError(f"Missing notice for {item['dependency']}")
    (out/"managed.json").write_text(json.dumps(rows, ensure_ascii=False, indent=2), encoding="utf-8")

    cmdline = (one/"include/cmdline.h").read_text(encoding="utf-8")
    (out/"cmdline.txt").write_text(cmdline.split("/*",1)[1].split("*/",1)[0].strip()+"\n", encoding="utf-8")
    if gcc:
        for src in ("COPYING.LIB","COPYING3","COPYING.RUNTIME"):
            shutil.copyfile(Path(gcc)/src, out/("GCC-"+src+".txt"))
    print(f"Collected notices for {sum(bool(r['files']) for r in rows)}/{len(rows)} managed entries")
