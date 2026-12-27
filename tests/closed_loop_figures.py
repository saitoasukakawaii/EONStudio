"""Plot the verified tables from closed_loop_summary.py. Needs Matplotlib and a Chinese font."""
import argparse
import csv
import json
from pathlib import Path

import matplotlib
matplotlib.use("Agg")
from matplotlib import font_manager as fonts
from matplotlib import pyplot as plt
from matplotlib.lines import Line2D
from matplotlib.ticker import MaxNLocator, PercentFormatter

INK = "#172f4a"
TEXT = "#455f78"
OFF = "#7485a2"
ON = "#007d73"
EACH = "#bf6235"
RULE = "#dce5ed"


def load(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return [{k: float(v) for k, v in row.items() if v} for row in csv.DictReader(stream)]


def series(data, key):
    return [r[key] for r in data if key in r]


def grid(title, description, lines):
    fig, ax = plt.subplots(3, 2, figsize=(12.7, 9.4))
    fig.subplots_adjust(left=.078, right=.965, bottom=.114, top=.77, hspace=.74, wspace=.24)
    fig.text(.044, .953, title, ha="left", va="center", weight="bold", size=19, color=INK)
    fig.text(.044, .9, description, color=TEXT, size=11, ha="left")
    fig.legend([Line2D([], [], lw=2.6, ls=s, color=c) for _, c, s in lines],
               [name for name, _, _ in lines], loc="center right", bbox_to_anchor=(.971, .949),
               ncol=len(lines), frameon=False, fontsize=10, columnspacing=1.6)
    fig.add_artist(Line2D([.044, .965], [.868]*2, lw=1., color=RULE))
    for a in ax.flat:
        a.tick_params(axis="both", color=RULE, labelcolor=TEXT, labelsize=9, length=3)
        for side in ("top", "right", "left"):
            a.spines[side].set_visible(False)
        a.spines["bottom"].set_color(RULE)
        a.grid(axis="y", color=RULE, lw=.7)
        a.yaxis.set_major_locator(MaxNLocator(5))
        a.margins(x=.008, y=.09)
    return fig, ax


def title(ax, name, delta, color=ON):
    ax.text(0, 1.135, name, color=INK, fontsize=11, fontweight="bold", transform=ax.transAxes)
    ax.text(1, 1.135, delta, color=color, fontsize=10, ha="right", transform=ax.transAxes)


def save(fig, name, note):
    fig.text(.044, .025, note, size=9, color=TEXT)
    fig.savefig(name, dpi=140, facecolor="white")
    plt.close(fig)


def base(path):
    off, on = [load(path/(tag+"-beats.csv")) for tag in ("Control", "Regulated")]
    waves = [load(path/(tag+"-last.csv")) for tag in ("Control", "Regulated")]
    lines = [("关闭", OFF, "--"), ("开启", ON, "-")]
    fig, axes = grid("四腔心脏与一维血管树的闭环响应",
                     "75 次/分  ·  每拍 0.8 s  ·  同一初始状态、血管网和求解设置  ·  左列为第 40 拍波形，右列为 40 个完整心拍的均值",
                     lines)
    for i, (key, measure, desc, unit) in enumerate([
            ("Root_pressure_mmhg", "Root_p_mmhg", "主动脉根部压力", "mmHg"),
            ("WK_q_ml_s", "WK_q_ml_s", "Windkessel 入口流量", "mL/s"),
            ("Tree_q_ml_s", "Tree_q_ml_s", "小血管树入口流量", "mL/s")]):
        a, b = axes[i]
        if i:
            mark = ("WK" if i == 1 else "Tree")+"_updates"
            for k, row in enumerate(on):
                if row[mark] > (on[k-1][mark] if k else 0):
                    b.axvline(k+1, color="#cfdbdf", lw=1., ls=":", zorder=1)
        for wave, beats, (_, color, style) in zip(waves, (off, on), lines):
            t = [r["phase_s"] for r in wave if key in r]
            a.plot(t, series(wave, key), lw=1.85, color=color, ls=style)
            b.plot(series(beats, "beat"), series(beats, measure), lw=1.85, color=color, ls=style)
            b.scatter([len(beats)], [beats[-1][measure]], s=23, color=color, zorder=5, linewidth=0)
        before, after = off[-1][measure], on[-1][measure]
        title(a, desc+"  ("+unit+")", f"均值  {before:.2f}  →  {after:.2f}")
        title(b, "逐拍均值", f"第 40 拍变化  {after-before:+.2f} {unit}")
        a.set_xticks([0, .2, .4, .6, .8])
        b.set_xticks([1, 8, 16, 24, 32, 40])
        b.set_xlim(.5, 40.8)
    axes[-1, 0].set_xlabel("拍内时间  (s)", color=TEXT)
    axes[-1, 1].set_xlabel("心拍序号", color=TEXT)
    save(fig, path/"heart-tree.png", "右列虚竖线表示该出口拍末更新阻抗，下一耦合步生效。流入末梢为正，保留反流。该算例使用演示参数，末拍仍处于调节过程。")


def slow(path):
    data = [load(path/(tag+"-beats.csv")) for tag in ("SlowControl", "SlowEveryBeat", "SlowAuto")]
    lines = [("关闭", OFF, "--"), ("每拍", EACH, "-"), ("自动", ON, "-")]
    fig, axes = grid("慢调节的更新间隔与偏差",
                     "两个出口的时间常数均为 300 s  ·  自动间隔 37 拍（29.6 s）  ·  总计 480 拍（384 s）  ·  同步长对照", lines)
    for a, (field, name, unit) in zip(axes.flat, [
            ("Root_p_mmhg", "主动脉根部平均压力", "mmHg"),
            ("cardiac_output_l_min", "净射血量折算的心输出量", "L/min"),
            ("WK_q_ml_s", "Windkessel 平均净流量", "mL/s"),
            ("Tree_q_ml_s", "小血管树平均净流量", "mL/s"),
            ("WK_rdc_ratio", "Windkessel 拍末阻力", "%"),
            ("Tree_rdc_ratio", "小血管树拍末阻力", "%")]):
        ratio = unit == "%"
        for j, (table, (_, color, style)) in enumerate(zip(data, lines)):
            a.plot(series(table, "beat"), series(table, field), lw=1.75 if j != 2 else 1.55,
                   color=color, ls=style, drawstyle="steps-post" if ratio else "default")
        a.set_xticks([1, 80, 160, 240, 320, 400, 480])
        if ratio:
            a.yaxis.set_major_formatter(PercentFormatter(xmax=1., decimals=1))
            title(a, name+" / 初始值", f"自动更新 {data[-1][-1][field.split('_')[0]+'_updates']:.0f} 次")
        else:
            delta = max(abs(a[field]-b[field]) for a, b in zip(data[1], data[2]))
            title(a, name+"  ("+unit+")", f"最大差 {delta:.3f}")
    for a in axes[2]:
        a.set_xlabel("心拍序号", color=TEXT)
    save(fig, path/"slow-interval.png", "最大差取自动与每拍更新两组在全部心拍上均值差的绝对值峰值。阻力为对应末梢床的直流等效值。算例结果随参数、初始状态及步长而变。")


def interaction(path):
    labels = ["固定负载", "仅 WK 响应", "仅小血管树响应", "两支响应"]
    tags = ["Control", "WKOnly", "TreeOnly", "Regulated"]
    values = [load(path/(name+"-beats.csv"))[-1] for name in tags]
    fig, axes = plt.subplots(2, 2, figsize=(12.7, 7.6))
    fig.subplots_adjust(left=.082, right=.964, top=.773, bottom=.15, wspace=.235, hspace=.54)
    fig.text(.044, .94, "单独改变一个出口时，另一支灌注也会改变", weight="bold", color=INK, size=19)
    fig.text(.044, .885, "第 40 拍  ·  四组使用相同的心腔、初始血量、血管几何与时间网格  ·  单支试验中，另一支的调节增益为 0",
             size=11, color=TEXT)
    fig.add_artist(Line2D([.044, .965], [.85, .85], lw=1., color=RULE))
    colors = [OFF, "#2460a1", "#ad6438", ON]
    for ax, name, field, unit in zip(axes.flat,
            ["主动脉根部平均压力", "主动脉瓣净量折算的心输出量", "Windkessel 平均净流量", "小血管树平均净流量"],
            ["Root_p_mmhg", "cardiac_output_l_min", "WK_q_ml_s", "Tree_q_ml_s"],
            ["mmHg", "L/min", "mL/s", "mL/s"]):
        data = series(values, field)
        diff = [v-data[0] for v in data]
        decimals = 3 if field == "cardiac_output_l_min" else 2
        ax.set_title(name+"  ("+unit+")", loc="left", color=INK, fontsize=12, weight="bold", pad=14)
        ax.set_xticks(range(4), labels, fontsize=9, color=TEXT)
        ax.tick_params(length=0, labelcolor=TEXT, pad=6)
        ax.yaxis.set_major_locator(MaxNLocator(5))
        ax.grid(axis="y", color=RULE, linewidth=.8)
        ax.axhline(data[0], color=OFF, lw=1.25, ls="--")
        for j, (v, c) in enumerate(zip(data, colors)):
            ax.plot([j, j], [data[0], v], color=c, lw=2.4)
            ax.scatter([j], [v], s=63, color=c, zorder=4, edgecolor="white", linewidth=.7)
            text = f"{v:.{decimals}f}"
            if j:
                text += f"\n({diff[j]:+.{decimals}f})"
            ax.annotate(text, (j, v), xytext=(0, 8 if v >= data[0] else -8),
                        textcoords="offset points", va="bottom" if v >= data[0] else "top",
                        ha="center", color=c, fontsize=10, weight="bold")
        span = max(data)-min(data)
        ax.set_ylim(min(data)-.39*span, max(data)+.39*span)
        ax.set_xlim(-.45, 3.45)
        for s in ax.spines.values():
            s.set_visible(False)
    fig.text(.044, .035, "虚线为固定负载组。括号内为各组减去固定负载组的差值。数值来自合成回路，用于区分局部阻抗变化和闭环的共同作用。", size=9, color=TEXT)
    fig.savefig(path/"single-bed.png", dpi=140, facecolor="white")
    plt.close(fig)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--font", default="Microsoft YaHei")
    args = parser.parse_args()
    fonts.findfont(args.font, fallback_to_default=False)
    plt.rcParams.update({"font.family": args.font, "axes.unicode_minus": False, "text.color": INK})
    result = json.loads((args.directory/"summary.json").read_bytes())
    base(args.directory)
    if "Interval" in result["contrasts"]:
        slow(args.directory)
    if "WKOnly" in result["contrasts"]:
        interaction(args.directory)
