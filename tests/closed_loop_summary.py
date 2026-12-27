"""Independent audit of the heart–tree comparison. Requires Python 3.10+.

Usage: python tests/closed_loop_summary.py WPF_EVIDENCE STUDY_DIR DESTINATION
The first folder comes from --closed-loop-check. The second is the output
of closed_loop_study.py. It is optional with --short.
"""
import argparse
import csv
import json
import math
from pathlib import Path

PA = 133.322387415
PERIOD = .8


def read(path):
    return json.loads(path.read_bytes())


def rows(folder, table):
    with (folder/"output"/(table+".csv")).open(encoding="ascii", newline="") as f:
        it = csv.reader(f)
        next(it)
        yield from it


def write(path, records):
    with path.open("w", newline="", encoding="utf-8-sig") as f:
        out = csv.DictWriter(f, fieldnames=records[0])
        out.writeheader()
        out.writerows(records)


def audit(folder, out, tag):
    doc = read(folder/"manifest.json")
    s = doc["settings"]
    assert s["hr"] == 75 and s["integrator"] == "backward_euler"
    n = round(s["duration_s"]/PERIOD)
    assert abs(n*PERIOD-s["duration_s"]) < 1.e-10
    dt, stride = s["macro_dt_s"], s["field_stride"]
    size = round(PERIOD/dt)
    assert abs(size*dt-PERIOD) < 1.e-12 and size % stride == 0
    samples = size//stride
    ds, js = doc["domains"], doc["junctions"]
    assert len(ds) == 6 and len(js) == 7
    zero = next(m for m in ds if m["dimension"] == "0d")
    mods = {m["name"]: m for m in zero["config"]["modules"]}
    assert [m["name"] for m in mods.values() if m["type"] == "Pressure" and m["name"] not in zero["ports"]] == []
    assert sum(m["type"] == "Chamber" for m in mods.values()) == 4
    assert sum(m["type"] == "Valve" for m in mods.values()) == 4
    assert mods["AV"]["to"] == "Root" and mods["RootLoss"]["from"] == "Root"
    assert {k for k, m in mods.items() if "Root" in (m.get("from"), m.get("to"))} == {"AV", "RootLoss"}
    assert not any(d.get("drives") for d in ds)
    root = mods["RootLoss"]["to"]
    port = next(p for j in js if j["name"] == root for p in j["ports"] if ds[p["model"]]["dimension"] == "1d")
    active = "regulation" in doc
    controls = doc["regulation" if active else "outlet_monitors"]
    keys = {str(r["node"]): r["name"] for r in controls}
    assert set(keys.values()) == {"WK", "Tree"}
    selected = {(str(port["model"]), str(port["port"])): "Root"}
    selected.update({(str(r["model"]), str(r["port"])): r["name"] for r in controls})
    labels = {js[int(k)-1]["name"]: v for k, v in keys.items()}
    info = [{"beat": i+1, "time_s": (i+1)*PERIOD} for i in range(n)]
    if active:
        for t, node, k, period, tau, interval, qa, ref, slope, shear, target, r, a, rdc, update, count, dc in rows(folder, "regulation"):
            b = info[int(k)-1]
            key = keys[node]
            assert abs(float(t)-b["time_s"]) < 1.e-10 and float(period) == PERIOD
            for suffix, data in (("mean_abs_ml_s", qa), ("radius", r), ("applied", a),
                                 ("rdc", rdc), ("rdc_ratio", float(rdc)/float(dc)), ("updates", count)):
                b[key+"_"+suffix] = float(data)*(1e6 if suffix == "mean_abs_ml_s" else 1.)
            assert int(update) == int(int(count) > (info[int(k)-2][key+"_updates"] if int(k)>1 else 0))
    for t, node, k, effective, p, q in rows(folder, "regulation_hemodynamics"):
        b = info[int(k)-1]
        key = keys[node]
        assert abs(float(t)-b["time_s"]) < 1.e-10
        assert abs(float(effective)-float(t)) < 1.e-9
        b[key+"_p_mmhg"] = float(p)/PA
        b[key+"_q_ml_s"] = float(q)*1e6
        if not active:
            b[key+"_updates"] = 0
            b[key+"_rdc_ratio"] = 1.

    # Use native endpoint states only for the 0D state variables. Window
    # exchange integrals, including retries, are the source of every net flow.
    lump = {}
    for t, model, name, quantity, value in rows(folder, "lumped"):
        if name not in ("Root", "Cava", "LV", "RV", "PulmA", "AV"):
            continue
        key = name+"_"+quantity.split("_")[0]
        arr = lump.setdefault(key, [])
        assert abs(float(t)-len(arr)*PERIOD/samples) < 1.e-9
        arr.append(float(value)/(PA if quantity == "pressure_pa" else 1.e-6))
    assert all(len(x) == n*samples+1 for x in lump.values())
    for i, b in enumerate(info):
        for obj in ("Root", "LV", "Cava", "PulmA", "RV", "AV"):
            q = obj == "AV"
            a = lump[obj+("_flow" if q else "_pressure")][i*samples:(i+1)*samples+1]
            b[obj+("_sampled_ml_s" if q else "_sampled_mmhg")] = (math.fsum(a)-.5*(a[0]+a[-1]))/samples
            if obj == "Root":
                b["Root_min_mmhg"], b["Root_max_mmhg"] = min(a), max(a)
        lv = lump["LV_volume"][i*samples:(i+1)*samples+1]
        b["LV_low_ml"], b["LV_high_ml"] = min(lv), max(lv)
    last = [{"phase_s": (k+1)*dt} for k in range(size)]
    qsum = {k: [0.]*n for k in selected.values()}
    for t0, t1, junction, d, p, amount in rows(folder, "exchanges"):
        label = selected.get((d, p))
        if not label:
            continue
        t0, t1 = float(t0), float(t1)
        beat = math.floor((t0+t1)*.5/PERIOD)
        assert t0 >= beat*PERIOD-1.e-9 and t1 <= (beat+1)*PERIOD+1.e-9
        v = float(amount)*1.e6
        qsum[label][beat] += v
        if beat == n-1:
            j = round((t1-beat*PERIOD)/dt)-1
            assert abs(t1-t0-dt) < 1.e-9 and 0 <= j < size
            last[j][label+"_q_ml_s"] = v/(t1-t0)
    for i, b in enumerate(info):
        for label in ("WK", "Tree"):
            assert abs(qsum[label][i]/PERIOD-b[label+"_q_ml_s"]) < 1.e-8
        b["Root_q_ml_s"] = qsum["Root"][i]/PERIOD
        # The aortic valve is the sole inflow to Root. Stroke volume equals
        # 1D inlet volume plus the root capacitor's volume change over a beat.
        root_v = lump["Root_volume"]
        b["AV_net_sv_ml"] = qsum["Root"][i]+(root_v[(i+1)*samples]-root_v[i*samples])
        b["cardiac_output_l_min"] = b["AV_net_sv_ml"]/PERIOD*.06
        b["WK_percent"] = 100*b["WK_q_ml_s"]/(b["WK_q_ml_s"]+b["Tree_q_ml_s"])
        b["LV_sv_error_ml"] = (b["LV_high_ml"]-b["LV_low_ml"])-b["AV_net_sv_ml"]
    assert abs(info[-1]["LV_sv_error_ml"]) < .01
    # Check the 0D solver's substep integrals against flux + storage, then
    # compare the coarser saved state grid separately. Endpoint samples of a
    # valve cannot be used as the scheme's flux quadrature.
    with (folder/"output/regulation_cardiac.csv").open(encoding="ascii", newline="") as f:
        measured = list(csv.DictReader(f))
    assert len(measured) == n
    for i, (b, measured_beat) in enumerate(zip(info, measured)):
        assert int(measured_beat["cycle"]) == i+1 and float(measured_beat["time_s"]) == b["time_s"]
        for name in ("Root", "LV", "RV", "Cava", "PulmA", "PulmV", "LA", "RA"):
            b[name+"_p_mmhg"] = float(measured_beat["d0_0d_"+name+"_p"])/PA
        for name in ("AV", "MV", "TV", "PV"):
            b[name+"_q_ml_s"] = float(measured_beat["d0_0d_"+name+"_q"])*1e6
        b["root_quadrature_error_mmhg"] = b["Root_sampled_mmhg"]-b["Root_p_mmhg"]
        b["AV_continuity_error_ml"] = b["AV_q_ml_s"]*PERIOD-b["AV_net_sv_ml"]
        b["LV_continuity_error_ml"] = (b["MV_q_ml_s"]-b["AV_q_ml_s"])*PERIOD - (
            lump["LV_volume"][(i+1)*samples]-lump["LV_volume"][i*samples])
        assert abs(b["AV_continuity_error_ml"]) < 2.e-7
        assert abs(b["LV_continuity_error_ml"]) < 2.e-7
        assert abs(b["root_quadrature_error_mmhg"]) < .02

    ptotal = {k: [0.]*n for k in labels.values()}
    peak_residual = rejected = 0
    previous = {j: 0. for j in labels}
    for t, junction, p, residual, iterations, retries in rows(folder, "interfaces"):
        peak_residual = max(peak_residual, abs(float(residual)))
        if junction == root:
            rejected += int(retries)
        if junction not in labels:
            continue
        label = labels[junction]
        t, p = float(t), float(p)/PA
        t0 = previous[junction]
        beat = math.floor((t0+t)*.5/PERIOD)
        ptotal[label][beat] += p*(t-t0)
        previous[junction] = t
        if beat == n-1:
            j = round((t-beat*PERIOD)/dt)-1
            last[j][label+"_p_mmhg"] = p
    for i, b in enumerate(info):
        for label in ("WK", "Tree"):
            assert abs(ptotal[label][i]/PERIOD-b[label+"_p_mmhg"]) < 1.e-8
    for j, b in enumerate(last):
        # No resampling of output states. Empty values mark unsampled states.
        for f in ("Root_pressure", "LV_pressure", "AV_flow", "LV_volume"):
            suffix = "_mmhg" if "pressure" in f else "_ml_s" if "flow" in f else "_ml"
            b[f+suffix] = "" if (j+1) % stride else lump[f][(n-1)*samples+(j+1)//stride]

    drift = external = peak = local = 0.
    windows = 0
    for start, end, domain, change, inward, other, residual in rows(folder, "ledger"):
        drift += float(change)
        external += abs(float(other))
        local = max(local, abs(float(residual)))
        if int(domain) == len(ds)-1:
            peak = max(peak, abs(drift))
            windows += 1
    assert windows == read(folder/"output/complete.json")["accepted_steps"]
    assert external == 0. and peak < 5.e-11 and peak_residual < 1.e-13 and local < 1.e-13
    write(out/(tag+"-beats.csv"), info)
    write(out/(tag+"-last.csv"), last)
    timing = folder/"timing.json"
    result = dict(beats=n, period_s=PERIOD, macro_dt_s=dt, stride=stride, windows=windows, rejected=rejected,
                  solver_s=read(timing)["seconds"] if timing.is_file() else None,
                  final_inventory_change_m3=drift, peak_inventory_change_m3=peak, absolute_external_m3=external,
                  max_local_residual_m3=local, max_interface_residual_m3=peak_residual,
                  max_AV_balance_ml=max(abs(b["AV_continuity_error_ml"]) for b in info),
                  max_LV_balance_ml=max(abs(b["LV_continuity_error_ml"]) for b in info),
                  max_pressure_quadrature_diff_mmhg=max(abs(b["root_quadrature_error_mmhg"]) for b in info),
                  last=info[-1])
    print(tag, "Root mmHg / Q WK and tree mL/s / SV mL / CO L/min / max drift m3",
          *(round(info[-1][key], 6) for key in ("Root_p_mmhg", "WK_q_ml_s", "Tree_q_ml_s",
                                             "AV_net_sv_ml", "cardiac_output_l_min")), f"{peak:.4g}", flush=True)
    return result, info


def compare(a, b):
    """b minus a, comparing prescribed equal horizons."""
    assert len(a) == len(b)
    result = {}
    for field in ("Root_p_mmhg", "WK_p_mmhg", "Tree_p_mmhg", "Root_q_ml_s", "WK_q_ml_s", "Tree_q_ml_s",
                  "cardiac_output_l_min", "AV_net_sv_ml", "WK_percent"):
        diff = [y[field]-x[field] for x, y in zip(a, b)]
        result[field] = dict(last=diff[-1], peak_abs=max(map(abs, diff)),
                             rms=math.sqrt(sum(d*d for d in diff)/len(diff)))
    return result


def matched(ref, test, a, b):
    """The controller is the only allowed difference in a study pair."""
    x, y = read(ref/"manifest.json"), read(test/"manifest.json")
    for doc in (x, y):
        doc.pop("regulation", None)
        doc.pop("outlet_monitors", None)
    assert x == y, (ref.name, test.name, "hydraulic or numerical settings differ")
    before = min((k for k, (left, right) in enumerate(zip(a, b), 1)
                  if any(row[f+"_updates"] for row in (left, right) for f in ("WK", "Tree"))), default=len(b))
    for left, right in zip(a[:before], b[:before]):
        for key in ("Root_p_mmhg", "WK_p_mmhg", "Tree_p_mmhg", "WK_q_ml_s", "Tree_q_ml_s", "AV_q_ml_s"):
            assert left[key] == right[key], (test.name, "change before first switch", key)
    return before


def check_export(path, control, regulated):
    """Check every complete beat in the Windows comparison, including sparse output."""
    assert len(control) == len(regulated)
    keys = {"Root · 压力": "Root_p_mmhg", "WK · 净流量": "WK_q_ml_s", "Tree · 净流量": "Tree_q_ml_s",
            "WK · 压力": "WK_p_mmhg", "Tree · 压力": "Tree_p_mmhg", "AV · 流量": "AV_q_ml_s"}
    seen = set()
    with path.open(encoding="utf-8-sig", newline="") as f:
        for row in csv.DictReader(f):
            key = keys.get(row["channel"])
            if not key:
                continue
            i = int(row["cycle"])-1
            assert 0 <= i < len(control) and (i, key) not in seen
            seen.add((i, key))
            assert abs(float(row["time_s"])-(i+1)*PERIOD) < 1.e-8
            method = {"AV_q_ml_s": "native_0d_flux", "Root_p_mmhg": "native_0d_trapezoid"}
            assert row["method"] == method.get(key, "accepted_1d_interface")
            flux = key.endswith("_q_ml_s")
            assert row["unit"] == ("mL/s" if flux else "mmHg")
            for table, side in [(control, "control"), (regulated, "regulated")]:
                expected = table[i][key]
                assert abs(expected-float(row[side+"_mean"])) < 1.e-8, (path.name, key, row)
                if flux:
                    assert abs(float(row[side+"_net_ml"])-expected*PERIOD) < 1.e-8
                    assert abs(float(row[side+"_l_min"])-expected*.06) < 1.e-8
                else:
                    assert not row[side+"_net_ml"] and not row[side+"_l_min"]
            assert abs(float(row["change"])-(regulated[i][key]-control[i][key])) < 1.e-8
    assert len(seen) == len(keys)*len(control)
    print(path.name, len(seen), "paired channel-beats verified")
    return len(seen)


def quick_tables(out, pairs, checks, table):
    labels = {"Control": "40 拍关闭", "Regulated": "40 拍开启", "WKOnly": "仅 WK 响应",
              "TreeOnly": "仅小血管树响应", "HalfOff": "时间步减半关闭", "HalfOn": "时间步减半开启",
              "MeshOff": "网格加密关闭", "MeshOn": "网格加密开启", "BothOff": "时空加密关闭",
              "BothOn": "时空加密开启", "LongOff": "160 拍关闭", "LongOn": "160 拍开启",
              "SlowControl": "480 拍关闭", "SlowAuto": "300 s 自动", "SlowEveryBeat": "300 s 每拍",
              "Late": "48 s 和 64 s 延长至 480 拍"}
    metrics = {"Root_p_mmhg": "根部平均压_mmHg", "WK_p_mmhg": "WK平均压_mmHg", "Tree_p_mmhg": "树平均压_mmHg",
               "WK_q_ml_s": "WK净流量_mL每秒", "Tree_q_ml_s": "树净流量_mL每秒", "WK_percent": "WK占比_百分数",
               "AV_net_sv_ml": "主动脉瓣净量_mL", "cardiac_output_l_min": "心输出量_L每分"}
    rows = []
    for tag, label in labels.items():
        if tag not in table:
            continue
        b = table[tag][-1]
        record = {"工况": label, "数据名": tag, "心拍": b["beat"], "时间_s": round(b["time_s"], 8)}
        record.update({title: b[key] for key, title in metrics.items()})
        record.update({"WK更新次数": int(b["WK_updates"]), "树更新次数": int(b["Tree_updates"])})
        rows.append(record)
    write(out/"末拍汇总.csv", rows)
    rows = []
    for tag, (left, right) in pairs.items():
        for key, unit in metrics.items():
            v = checks[tag][key]
            rows.append({"被减组": labels[right], "减去组": labels[left], "指标": unit,
                         "末拍差值": v["last"], "逐拍最大绝对差": v["peak_abs"], "逐拍均方根差": v["rms"]})
    write(out/"配对差值.csv", rows)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("evidence", type=Path)
    p.add_argument("study", type=Path)
    p.add_argument("destination", type=Path)
    p.add_argument("--short", action="store_true")
    p.add_argument("--mechanisms", action="store_true", help="include independent-bed tests and the six-time-constant run")
    args = p.parse_args()
    out = args.destination
    out.mkdir(exist_ok=True, parents=True)
    jobs = {"Control": args.evidence/"Control", "Regulated": args.evidence/"Regulated"}
    pairs = {"Base": ("Control", "Regulated")}
    if not args.short:
        for key in ["Half", "Mesh", "Both", "Long"]:
            pairs[key] = (key+"Off", key+"On")
        pairs.update(Slow=("SlowControl", "SlowAuto"), Interval=("SlowEveryBeat", "SlowAuto"))
        for prefix in ("SlowControl", "SlowAuto", "SlowEveryBeat", "HalfOff", "HalfOn", "MeshOff",
                       "MeshOn", "BothOff", "BothOn", "LongOff", "LongOn"):
            jobs[prefix] = args.study/prefix
        if args.mechanisms:
            for key in ("WKOnly", "TreeOnly", "Late"):
                jobs[key] = args.study/key
            pairs.update(WKOnly=("Control", "WKOnly"), TreeOnly=("Control", "TreeOnly"), Late=("SlowControl", "Late"))
    summary, table = {}, {}
    for tag, folder in jobs.items():
        summary[tag], table[tag] = audit(folder, out, tag)
    checks = {key: compare(table[off], table[on]) for key, (off, on) in pairs.items()}
    common = {key: matched(jobs[off], jobs[on], table[off], table[on]) for key, (off, on) in pairs.items()}
    assert common["Base"] == 6
    if "Slow" in common:
        assert common["Slow"] == 37 and common["Interval"] == 1
        assert all(table["SlowAuto"][-1][bed+"_updates"] == 12 and
                   table["SlowEveryBeat"][-1][bed+"_updates"] == 480 for bed in ("WK", "Tree"))
    for name, impact in checks.items():
        if name == "Interval":
            continue
        if name in ("WKOnly", "TreeOnly"):
            unchanged = "Tree" if name == "WKOnly" else "WK"
            assert all(b[unchanged+"_updates"] == 0 and b[unchanged+"_rdc_ratio"] == 1. for b in table[name])
            assert impact["Root_p_mmhg"]["last"] * (1 if name == "TreeOnly" else -1) > 0
            assert impact["WK_q_ml_s"]["last"] > 0 > impact["Tree_q_ml_s"]["last"]
            continue
        assert impact["Root_p_mmhg"]["last"] < 0
        assert impact["WK_q_ml_s"]["last"] > 0 > impact["Tree_q_ml_s"]["last"]
    # The two independent implementations must agree with the WPF export.
    verified = {"Base": check_export(args.evidence/"逐拍对照.csv", table["Control"], table["Regulated"])}
    slow_csv = args.evidence/"慢调节-逐拍对照.csv"
    if "Slow" in checks and (slow_csv.exists() or (args.evidence/"SlowAuto").exists()):
        verified["Slow"] = check_export(slow_csv, table["SlowControl"], table["SlowAuto"])
    quick_tables(out, pairs, checks, table)
    (out/"summary.json").write_text(json.dumps(dict(runs=summary, contrasts=checks, matched_initial_beats=common,
                                                  verified_export_rows=verified), allow_nan=False, indent=2),
                                    encoding="utf-8")
    print("Independent pressure, signed flow, valve continuity, storage ledger and WPF export checks passed")


if __name__ == "__main__":
    main()
