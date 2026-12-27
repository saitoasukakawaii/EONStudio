"""Exercise files written outside the Mac editor through the shipped worker."""
from concurrent.futures import ThreadPoolExecutor
import json
import math
import os
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

runtime = Path(sys.argv[1]).resolve(strict=True)
studio = Path(__file__).resolve().parents[2]
engine = runtime / "engine"
models = json.loads((engine / "native-models.json").read_bytes())["examples"]
host = runtime / "dotnet/dotnet"
env = dict(PATH="/usr/bin:/bin:/usr/sbin:/sbin", LANG="en_US.UTF-8",
           HOME=os.environ["HOME"], TMPDIR=os.environ.get("TMPDIR", "/tmp"),
           DOTNET_ROOT=str(host.parent), DOTNET_EnableDiagnostics="0",
           DOTNET_CLI_TELEMETRY_OPTOUT="1", OPENBLAS_NUM_THREADS="1",
           VECLIB_MAXIMUM_THREADS="1", OMP_NUM_THREADS="1")


def call(action, *, reject=False, **fields):
    body = json.dumps(dict(action=action, root=str(root), **fields), ensure_ascii=False)
    proc = subprocess.run([host, runtime / "Cardio.dll"], input=body + "\n", env=env, cwd=root,
                          capture_output=True, encoding="utf-8", timeout=300)
    message = json.loads(proc.stdout.splitlines()[-1])
    if reject:
        assert proc.returncode and message["failure"], (action, "invalid document accepted")
        return message["failure"]
    if proc.returncode:
        raise ValueError(str((action, fields.get("path"), message["failure"])))
    return message["result"]


def round_trip(state, name):
    path = root / (name + " 保存.eon")
    call("save", path=str(path), state=state)
    assert call("open", path=str(path))["state"] == state, name
    return json.loads(path.read_bytes())


def original_model(path):
    key = path.stem
    from_yaml = call("import", path=str(path))["state"]
    as_json = root / (key + " 输入.json")
    as_json.write_text(json.dumps(models[key], ensure_ascii=False), encoding="utf-8")
    from_json = call("import", path=str(as_json))["state"]
    assert from_json == from_yaml, (key, "YAML and JSON changed the model")
    preset = call("example", example="zero/" + key)["state"]
    assert from_json == preset, (key, "input differs from the compiled 0D preset")
    round_trip(from_yaml, key)
    return key


with TemporaryDirectory(prefix="Studio 跨平台 ") as temp:
    root = Path(temp)
    for name in ("pulse", "fork"):
        source = studio / "examples" / (name + ".eon")
        raw = json.loads(source.read_bytes())
        state = call("open", path=str(source))["state"]
        assert raw["version"] == 2 and state["canvas"]["edges"] == raw["edges"]
        assert [n["id"] for n in state["canvas"]["nodes"]] == [n["id"] for n in raw["nodes"]]
        round_trip(state, name)
        call("validate", state=state)
        output = call("run", state=state, title="兼容性 " + name)
        assert output["traces"] and all(math.isfinite(t["mean"]) for t in output["traces"])
        assert call("replay", folder=output["folder"])["workspace"]["state"] == state
        print("PASS v2", source.name, len(output["traces"]), "channels", flush=True)

    tree = call("example", example="ADAN77")["state"]
    legacy_direct = round_trip(tree, "自动判别")
    wrapped = round_trip(dict(tree, solver="tree"), "手动求解器")
    assert wrapped["format"] == "eon-studio-workspace" and wrapped["canvas"] == legacy_direct
    old = root / "旧版 1D.json"
    old.write_text(json.dumps(wrapped["canvas"]), encoding="utf-8")
    read = call("open", path=str(old))["state"]
    assert read["canvas"] == tree["canvas"]
    legacy = wrapped["canvas"]
    assert legacy["format"] == "eon-1d-workspace"
    legacy["workspace"] = dict(format="eon-multiscale-workspace", schema_version=1,
                               graph=legacy["workspace"], layout=dict(groups=[], routing="orthogonal"))
    old.write_text(json.dumps(legacy), encoding="utf-8")
    assert call("open", path=str(old))["state"]["canvas"] == tree["canvas"]
    legacy["trials"].append(legacy["trials"][0])
    old.write_text(json.dumps(legacy), encoding="utf-8")
    call("open", reject=True, path=str(old))
    print("PASS ADAN77 legacy wrappers, trial identity and duplicate rejection", flush=True)

    paths = sorted((engine / "examples").rglob("*.yaml"))
    assert len(paths) == 24
    with ThreadPoolExecutor(max_workers=4) as pool:
        names = list(pool.map(original_model, paths))
    print("PASS", len(names), "original 0D YAML files agree with JSON, shipped presets and project round trips", flush=True)

    # Keep the published fixed 11-cycle examples intact. Re-run identical copies
    # with a higher cap to distinguish completion from a passing convergence test.
    evidence = Path(sys.argv[2]) if len(sys.argv) > 2 else root / "convergence"
    evidence.mkdir(parents=True, exist_ok=False)
    records = {}
    for name in ("ks_simple", "ks_full"):
        original = call("example", example="zero/" + name)["state"]
        assert original["zero"]["min_cycles"] == original["zero"]["max_cycles"] == 11
        alternative = dict(original, zero=dict(original["zero"], max_cycles=80))
        for cap, state in ((11, original), (80, alternative)):
            path = evidence / f"{name}-{cap}.eon"
            call("save", path=str(path), state=state)
            assert call("open", path=str(path))["state"] == state
            run = call("run", state=state, title=path.stem)
            data = run["zeroCycle"]
            assert data["converged"] == (cap == 80)
            assert data["max_cycles"] == cap and data["min_cycles"] == 11
            assert data["tol"] == 1e-3 and data["steps_per_cycle"] == 10000
            assert data["cycles"] == 11 if cap == 11 else 11 < data["cycles"] <= cap
            assert data["converged"] == (data["beat_error"] < data["tol"])
            assert data["converged"] == (data["stable_cycles"] >= data["required_stable_cycles"])
            assert math.isfinite(data["volume_max_drift_ml"])
            raw = json.loads((Path(run["folder"]) / "summary.json").read_bytes())
            for field in ("beat_error", "cycles", "beat_error_channel", "converged", "dt_s", "volume_max_drift_ml"):
                assert raw[field] == data[field], field
            assert call("replay", folder=run["folder"])["output"]["zeroCycle"] == data
            records[path.stem] = data
            print("PASS", path.stem, "cycles", data["cycles"], "converged", data["converged"],
                  data["beat_error_channel"], "error", data["beat_error"], "tolerance", data["tol"], flush=True)
        assert call("example", example="zero/" + name)["state"] == original
    (evidence / "cycles.json").write_text(json.dumps(records, indent=2) + "\n", encoding="utf-8")
