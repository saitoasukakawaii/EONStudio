"""Adapt one synchronized port cycle to EONWaveAnalysis. No caller-supplied files or commands."""
import csv
import os

TABLES = ("pulse", "events", "waves", "velocity_waves", "stations", "spectrum", "propagation",
          "transit", "sources", "windkessel3", "network", "reflections", "history", "valve")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def number(x, low=-1e18, high=1e18):
    require(type(x) in (int, float) and low <= x <= high, "波分析参数或采样值无效")
    return x


def index(x):
    require(type(x) is int and 1 <= x <= 100000, "节点编号无效")
    return "n" + str(x)


def write(path, header, rows):
    with path.open("w", newline="", encoding="ascii") as stream:
        writer = csv.writer(stream, lineterminator="\n")
        writer.writerow(header)
        writer.writerows(rows)


def results(directory, names):
    tables = {}
    total = 0
    for name in names:
        path = directory / (name + ".csv")
        if path.is_file():
            total += path.stat().st_size
            require(total <= 32*1024*1024, "分析结果过大，请减少测点或输出区间")
            tables[name] = path.read_text(encoding="ascii")
    return tables


def topology(body):
    nodes = body.get("stations")
    require(isinstance(nodes, list) and 1 <= len(nodes) <= 257, "请提供有根动脉树")
    tree, parents = {}, set()
    for row in nodes:
        require(isinstance(row, dict), "血管记录无效")
        key = index(row.get("node"))
        parent = index(row.get("parent")) if tree else ""
        require(key not in tree and (parent in tree if tree else row.get("parent") is None), "需单入口、无环且父节点在前")
        length = number(row.get("length"), 1e-8, 100) if tree else 0
        area = number(row.get("area"), 1e-14, 1)
        speed = number(row.get("speed"), 1e-4, 1e5)
        tree[key] = (parent, length, area, speed, "user" if row.get("manual") is True else "elastic")
        parents.add(parent)
    leaves = set(tree) - parents
    loads = {}
    data = body.get("loads", [])
    require(isinstance(data, list) and len(data) <= len(leaves), "末端负载数量无效")
    for row in data:
        require(isinstance(row, dict), "负载记录无效")
        key = index(row.get("node"))
        require(key in leaves and key not in loads and len(tree)>1, "负载必须对应唯一的末端节点")
        if row.get("kind") == "R":
            loads[key] = (number(row.get("R"), 1e-12),)
        else:
            require(row.get("kind") == "RCR", "仅支持纯阻力与 RCR 的网络响应")
            loads[key] = (number(row.get("Rp"), 0), number(row.get("Rd"), 1e-12), number(row.get("C"), 1e-25))
    return tree, loads, leaves


def tracking(root, body, tree, loads, leaves, rho, executable, execute):
    require(len(tree)>1 and loads.keys()==leaves, "路径追踪需单入口树与完整的 R 或 RCR 末端")
    source = next(iter(tree))
    probe = index(body.get("probe"))
    require(probe in tree and probe != source, "请选择测量血管")
    edges = []
    for key, (parent, length, area, speed, origin) in tree.items():
        if not parent:
            continue
        reflection = ""
        if key in loads:
            # A constant reflection is required by eon-track. The UI explicitly
            # selects the high-frequency RCR limit, never a fitted transient.
            r, z = loads[key][0], rho*speed/area
            reflection = (r-z)/(r+z)
        edges.append([key, parent, key, length, area, speed, origin, 0 if parent==source else "", reflection])
    first = [row[0] for row in edges if row[1]==source]
    require(len(first)==1, "追踪需要一个入口血管")
    write(root/"graph.csv", "id,from,to,length_m,area_m2,c_m_s,c_source,r_from,r_to".split(","), edges)
    cmd = [executable, "graph.csv", first[0], probe, str(number(body.get("fraction"), 0, 1)),
           str(number(body.get("horizon"), .001, 2)), "tracks", "--rho", str(rho),
           "--floor", str(number(body.get("floor"), 1e-5, 1)), "--limit", "30000", "--paths"]
    if body.get("via") is not None:
        via = index(body["via"])
        require(via in tree, "未找到途经节点")
        cmd += ["--via", via]
    execute(root, cmd)
    return {"tables": results(root/"tracks", ("impulse","paths"))}


def analyze(root, body, native, execute):
    tree, loads, leaves = topology(body)
    rho = number(body.get("rho"), 1, 10000)
    ext = ".exe" if os.name=="nt" else ""
    if body["kind"]=="wave-track":
        return tracking(root, body, tree, loads, leaves, rho, native/("eon-track"+ext), execute)
    t = body.get("time")
    period = number(body.get("period"), 1e-6, 60)
    require(isinstance(t,list) and 16 <= len(t) <= 4096, "请选择含 16 至 4096 个采样区间的完整周期")
    step = period/len(t)
    require(all(abs(number(value)-i*step)<=step*1e-6 for i,value in enumerate(t)),
            "周期与输出网格不匹配，请将总输出区间设为周期数的整数倍")
    channels = body.get("channels")
    require(isinstance(channels,list) and 1 <= len(channels) <= 64 and len(channels)*len(t)<=24000,
            "请选择更少的测点或输出区间")
    header, columns, used = ["t"], [t], set()
    for item in channels:
        require(isinstance(item,dict), "测点无效")
        key = index(item.get("node"))
        require(key in tree and key not in used, "测点重复或与拓扑不匹配")
        used.add(key)
        for k in ("p","q"):
            data = item.get(k)
            require(isinstance(data,list) and len(data)==len(t), "压力和流量需逐点同步")
            header.append(key+"_mid_"+k)
            columns.append([number(v) for v in data])
    require(next(iter(tree)) in used,"缺少入口同步信号")
    write(root/"signals.csv",header,zip(*columns))
    write(root/"tree.csv","id,parent,length_m,area_m2,c_m_s,c_source,load_pa_s_m3".split(","),
          ([key,*row,loads[key][0] if len(loads.get(key,()))==1 else ""] for key,row in tree.items()))
    bins = body.get("bins")
    require(type(bins) is int and 1<=bins<=128,"谐波上限应在 1 至 128 之间")
    cmd = [native/("eon-wave"+ext),"tree.csv","signals.csv","analysis","--rho",str(rho),
           "--bins",str(min(bins,(len(t)-1)//2)),"--beat","--w3",
           "--events",str(number(body.get("events"),1e-6,1))]
    if body.get("smooth") is True:
        cmd.append("--smooth")
    if body.get("shoulder") is not None:
        cmd += ["--shoulder-ms",str(number(body["shoulder"],.01,1000))]
    if body.get("timing") is not None:
        cmd += ["--timing-bound",str(number(body["timing"],0,10))]
    if body.get("valve") is not None:
        cmd += ["--valve",str(number(body["valve"]))]
    if body.get("tau") is not None:
        cmd += ["--history",str(number(body["tau"],1e-9,1e5)),str(number(body.get("pout")))]
    if body.get("rcR") is not None:
        cmd += ["--rc",str(number(body["rcR"],1e-12)),str(number(body.get("rcC"),1e-25)),
                str(number(body.get("rcInf"))),str(number(body.get("rcInitial")))]
    if body.get("distance") is not None:
        up, down = index(body.get("up")), index(body.get("down"))
        require(up in used and down in used and up!=down, "自定义路径需要两个不同的测点")
        cmd += ["--pair",up,down,str(number(body["distance"],1e-8,100))]
    if len(tree)>1 and leaves==loads.keys():
        cmd.append("--network")
        for key,load in loads.items():
            if len(load)==3:
                cmd += ["--rcr",key,*map(str,load)]
    execute(root,cmd)
    return {"tables":results(root/"analysis",TABLES)}
