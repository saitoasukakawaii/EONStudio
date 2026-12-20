def check_outlets(waves, vessels, duration, limit):
    """Check a complete port assignment before handing it to the native solver."""
    def need(ok,msg):
        if not ok: raise ValueError(msg)
    def fields(obj,specs):
        need(isinstance(obj,dict) and set(obj)==set(specs),"末端参数有缺项或未知项")
        for key,d in specs.items():
            value=obj[key]
            if d["type"]=="boolean":
                need(type(value) is bool,"无效开关 "+key)
            else:
                need(_valid_scalar(d,value) and d.get("min",value)<=value<=d.get("max",value),"无效末端参数 "+key)

    if limit is not None:
        need(type(limit) in (int,float) and math.isfinite(limit) and limit>0 and duration/limit<=500000,"请检查最大时间步长")
    outlets={v["tn"]:v for v in vessels if "outletType" in v}
    veins={v["sn"] for v in vessels if "inlet" in v and v.get("vesselType")=="vein"}
    adjacent={}
    def connect(a,b):
        adjacent.setdefault(a,set()).add(b)
        adjacent.setdefault(b,set()).add(a)
    for v in vessels:connect(v["sn"],v["tn"])
    reserved={}
    returns={}
    for w in waves:
        kind=w["kind"]
        if kind in ("pressure","flow","velocity"):continue
        n=w["node"]
        if kind=="return":
            need(set(w)=={"kind","node","artery"} and type(w["artery"]) is int,"静脉回流端格式无效")
            returns[n]=w["artery"]
            continue
        desc=_inputs["outlets"].get(kind)
        need(desc and n in outlets,"末端负载须选择血管出口")
        paired=desc["paired"]
        need(set(w)==({"node","kind","params","vein"} if paired else {"node","kind","params"}),"负载端口配置错误")
        if paired:
            v=w["vein"]
            need(outlets[n].get("vesselType")!="vein" and type(v) is int and v in veins and v not in reserved,
                 "双端模型须连接未占用的静脉入口")
            reserved[v]=n
            connect(n,v)
        need(isinstance(w["params"],dict),"缺少负载参数")
        p=dict(w["params"])
        if desc["section"]:
            sections=p.pop("sections",None)
            need(isinstance(sections,list) and 1<=len(sections)<=64,"每个 multiWK 需要 1 至 64 个支路")
            for s in sections:
                fields(s,desc["section"])
                need(not s.get("parallel") or s["I"]>0,"并联支路惯性必须为正")
        fields(p,desc["fields"])
        if kind.endswith("Tree"):
            need(p["cutoff"]<=p["root"],"截断半径不能超过根半径")
    need(returns==reserved,"动静脉端口配对不完整")
    seen=set()
    stack=[vessels[0]["sn"]]
    while stack:
        n=stack.pop()
        if n not in seen:
            seen.add(n)
            stack.extend(adjacent[n]-seen)
    need(len(seen)==len(adjacent),"存在孤立的血管，请检查连接或为动静脉配置双端微循环")
