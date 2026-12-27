"""Measure the cost in actual impedance refreshes and the mean-signal errors.

Use the Regulated.json native manifest from the 40-beat cardiac example.
python -B closed_loop_intervals.py MANIFEST SOLVER WORK REPORT
Pass --study DIR to reuse SlowEveryBeat and SlowAuto from closed_loop_study.
Existing completed simulations in WORK are audited only if their inputs match.
"""
import argparse
import copy
import json
import shutil
from pathlib import Path

from closed_loop_study import run
from closed_loop_summary import PERIOD, audit, compare, matched, read, rows, write

BEATS = 480
TAU = 300.
AUTO = int(TAU / PERIOD / 10.)
INTERVALS = (1, 5, 10, 18, AUTO, 75)
MEASURES = {"Root_p_mmhg": "根部均压_mmHg", "WK_q_ml_s": "WK净流量_mL每秒",
            "Tree_q_ml_s": "树净流量_mL每秒", "cardiac_output_l_min": "心输出量_L每分"}


def check_schedule(job, src, n):
    expected = copy.deepcopy(src)
    expected["settings"].update(duration_s=BEATS*PERIOD, macro_dt_s=.004, max_0d_dt_s=.002, field_stride=2)
    for entry in expected["regulation"]:
        entry["parameters"].update(tau=TAU, updateCycles=0 if n == AUTO else n)
    assert read(job/"manifest.json") == expected and read(job/"output/complete.json")["status"] == "completed"
    seen = set()
    for row in rows(job, "regulation"):
        node, k = int(row[1]), int(row[2])
        assert 1 <= k <= BEATS and (node, k) not in seen
        assert float(row[3]) == PERIOD and float(row[4]) == TAU and int(row[5]) == n
        # For these two reference flows, neither bed hits the skip tolerance.
        assert int(row[14]) == int(k % n == 0) and int(row[15]) == k//n
        seen.add((node, k))
    assert len(seen) == BEATS*2


def plot(out, errors):
    import matplotlib
    matplotlib.use("Agg")
    from matplotlib import pyplot as plt
    from matplotlib.lines import Line2D
    from matplotlib.patches import Patch
    from matplotlib.ticker import MaxNLocator

    ink, text, rule = "#162f4b", "#46627d", "#dce5ed"
    peak, rms = "#9eafc7", "#007d73"
    plt.rcParams.update({"font.family": "Microsoft YaHei", "axes.unicode_minus": False, "text.color": ink})
    fig, axes = plt.subplots(2, 2, figsize=(13.4, 8.4))
    fig.subplots_adjust(left=.076, right=.964, bottom=.128, top=.765, hspace=.68, wspace=.19)
    fig.text(.042, .941, "阻抗更新间隔对逐拍均值的影响", size=19, weight="bold")
    fig.legend([Patch(color=peak), Patch(color=rms)], ["最大绝对差", "均方根差"],
               frameon=False, ncol=2, loc="center right", bbox_to_anchor=(.976, .95), fontsize=11)
    fig.text(.042, .879, "四腔心脏闭环   ·   每拍 0.8 s   ·   两支 τ 均为 300 s   ·   以每拍更新为参照，比较全部 480 拍",
             size=11, color=text)
    fig.add_artist(Line2D([.042, .965], [.848]*2, lw=1., color=rule))
    titles = ["主动脉根部平均压（mmHg）", "Windkessel 净流量（mL/s）",
              "小血管树净流量（mL/s）", "心输出量（L/min）"]
    for ax, key, title in zip(axes.flat, MEASURES, titles):
        values = [errors[n][key] for n in INTERVALS]
        top = max(v["peak_abs"] for v in values)
        ax.set_title(title, loc="left", pad=12, size=12.4, color=ink, weight="bold")
        ax.set_axisbelow(True)
        ax.grid(axis="y", color=rule, lw=.75)
        ax.spines[:].set_visible(False)
        ax.yaxis.set_major_locator(MaxNLocator(nbins=4, min_n_ticks=3))
        ax.tick_params(length=0, pad=6, labelsize=9.5, colors=text)
        labels = [str(n)+" 拍" if n != AUTO else "37 拍·自动" for n in INTERVALS]
        ax.set_xticks(range(len(values)), labels)
        ax.set_ylim(0, top*1.28)
        ax.set_xlim(-.54, len(values)-.47)
        for i, (n, v) in enumerate(zip(INTERVALS, values)):
            if n == AUTO:
                ax.axvspan(i-.45, i+.45, color="#eef7f5", zorder=-1)
            ax.bar(i-.16, v["peak_abs"], width=.31, color=peak)
            ax.bar(i+.16, v["rms"], width=.31, color=rms)
            value = v["peak_abs"]
            ax.text(i-.16, value+top*.04, f"{value:.4f}" if key == "cardiac_output_l_min" else f"{value:.3f}",
                    color=ink, size=9.5, ha="center", va="bottom")
    fig.text(.042, .044, "横轴为两次检查之间的心拍数，柱顶数字为最大绝对差。τ、心率、参考流量及阈值改变时，应重新评估间隔。",
             color=text, size=10.5)
    fig.savefig(out/"更新间隔.png", dpi=145, facecolor="white")
    plt.close(fig)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("manifest", type=Path)
    p.add_argument("solver", type=Path)
    p.add_argument("work", type=Path)
    p.add_argument("report", type=Path)
    p.add_argument("--study", type=Path)
    p.add_argument("--plot", action="store_true", help="write a chart using Matplotlib and Microsoft YaHei")
    args = p.parse_args()
    src, work, out = read(args.manifest), args.work.resolve(), args.report
    assert src["settings"]["hr"] == 75 and {s["name"] for s in src["regulation"]} == {"WK", "Tree"}
    work.mkdir(parents=True, exist_ok=True)
    out.mkdir(parents=True, exist_ok=True)
    (out/"manifests").mkdir(exist_ok=True)
    study = {1: "SlowEveryBeat", AUTO: "SlowAuto"}
    data, summary, errors = {}, {}, {}
    records, traces = [], []
    for n in INTERVALS:
        name = f"N{n}"
        job = work/name
        if n in study and args.study:
            job = args.study/study[n]
        elif not job.exists():
            run(args.solver.resolve(), work, src, name, BEATS, .004, 6, "on", TAU, 0 if n == AUTO else n)
        check_schedule(job, src, n)
        shutil.copyfile(job/"manifest.json", out/"manifests"/(name+".json"))
        summary[n], data[n] = audit(job, out, name)
        if n == 1:
            reference = job
        assert matched(reference, job, data[1], data[n]) == 1
        errors[n] = compare(data[1], data[n])
        final = data[n][-1]
        total = int(final["WK_updates"]+final["Tree_updates"])
        row = {"间隔_拍": n, "工作台输入值": 0 if n == AUTO else n, "检查间隔_s": round(n*PERIOD, 6),
               "两支阻抗更新合计": total, "相对每拍减少_百分数": 100*(1-total/(2*BEATS))}
        for field, label in MEASURES.items():
            metrics = errors[n][field]
            row[f"{label}_末拍"] = final[field]
            for key, title in [("last", "末拍差"), ("peak_abs", "最大绝对差"), ("rms", "均方根差")]:
                row[f"{label}_{title}"] = metrics[key]
        records.append(row)
        for a, b in zip(data[1], data[n]):
            delta = {"间隔_拍": n, "心拍": b["beat"], "时间_s": round(b["time_s"], 8)}
            delta.update({k: b[field]-a[field] for field, k in MEASURES.items()})
            traces.append(delta)
    write(out/"间隔对照.csv", records)
    write(out/"逐拍差值.csv", traces)
    (out/"intervals.json").write_text(json.dumps({"runs": summary, "vs_each_beat": errors},
                                                indent=2, allow_nan=False), encoding="utf-8")
    if args.plot:
        plot(out, errors)
    print(len(records), "schedules and", len(traces), "paired beats verified")


if __name__ == "__main__":
    main()
