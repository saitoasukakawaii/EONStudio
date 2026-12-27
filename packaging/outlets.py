"""Generate the 1D outlet catalog from the same pinned examples as eon-micro."""
from pathlib import Path
import yaml


def catalog(one):
    folder = Path(one)/"examples"
    # Native labels, SI units and domain constraints. The keys exposed to the
    # editor, analysis and validation are discovered from each bed's preset.
    fields = {
        "Pout": ("下游压力","Pa"), "Pa0": ("动脉初压","Pa"), "Pv0": ("静脉初压","Pa"),
        "R": ("阻力","Pa·s/m³"), "Rp": ("近端阻力","Pa·s/m³"), "Rv": ("静脉阻力","Pa·s/m³"),
        "Rd": ("远端阻力","Pa·s/m³"), "C": ("顺应性","m³/Pa"), "Ctotal": ("总顺应性","m³/Pa"),
        "I": ("惯性","Pa·s²/m³"), "wa": ("动脉权重","1"), "wv": ("静脉权重","1"),
        "gamma": ("压力反射系数","1"), "Z0": ("参考特征阻抗","Pa·s/m³"),
        "root": ("根半径","m"), "cutoff": ("截断半径","m"), "expo": ("分叉指数","1"),
        "asym": ("分支面积比","1"), "arterialEhR": ("动脉 Eh/r","Pa"), "venousEhR": ("静脉 Eh/r","Pa"),
        "lengthRatio": ("长径比 L/r","1"), "leafR": ("叶端阻力","Pa·s/m³"),
        "fa1": ("刚度系数 1","Pa"), "fa2": ("刚度系数 2","1/m"), "fa3": ("刚度系数 3","Pa"),
        "parallel": ("并联支路",""), "strictMinimum": ("两支均达阈值才分叉","")
    }
    def describe(kind,key,value):
        label,unit=fields.get(key,(key,""))
        logical=type(value) is bool
        domain="positive"
        if key in ("Pout","Pa0","Pv0","wa","wv","gamma","fa2"):domain="signed"
        if key=="leafR" or key=="I" and kind!="RCRL" or key=="Rp" and kind=="multiWK":domain="nonnegative"
        result=dict(type="boolean" if logical else "real",label=label,unit=unit,study=not logical,domain=domain)
        if key=="gamma":result.update(min=-1,max=1)
        if key=="asym":result.update(max=1)
        return result
    result={}
    def add(kind,title,values):
        sections=values.pop("sections",[])
        section={}
        for s in sections:
            s.setdefault("I",0.)
            if kind=="pairedMultiWK":s.setdefault("parallel",False)
            section.update({k:describe(kind,k,v) for k,v in s.items()})
        specs={k:describe(kind,k,v) for k,v in values.items()}
        if sections:values["sections"]=sections
        result[kind]=dict(title=title,paired=kind.startswith("paired"),defaults=values,fields=specs,section=section)
    add("constant","压力边界 · 定值",dict(Pout=10000.))
    add("R","纯阻力 R",dict(Pout=0.,R=1.e9))
    add("reflection","反射系数 Γ",dict(Pout=10000.,gamma=0.,Z0=1.e8))
    add("RC","二元 Windkessel · RC",dict(Pa0=10000.,Pout=0.,Rd=1.e9,C=1.e-9))
    add("RCR","三元 Windkessel · RCR",dict(Pa0=10000.,Pout=0.,Rp=1.e8,Rd=9.e8,C=1.e-9))
    add("RCRL","四元 Windkessel · RCRL",dict(Pa0=10000.,Pout=0.,Rp=1.e8,Rd=9.e8,C=1.e-9,I=1.e6))
    for kind,title in (("multiWK","多支路 Windkessel · multiWK"),("singleTree","单端小血管树"),
                       ("pairedMultiWK","动静脉双端 multiWK"),("pairedTree","动静脉配对小血管树")):
        demo=yaml.safe_load((folder/(kind+".yaml")).read_text(encoding="utf-8"))
        bed=demo["microcirculation"]["beds"][0]
        for k in ("type","artery","vein"):bed.pop(k,None)
        if kind.endswith("Tree"):bed.setdefault("strictMinimum",False)
        if kind=="singleTree":
            # StructuredTree.hpp Geometry defaults for the single-ended law.
            bed.update(lengthRatio=50.,leafR=0.,fa1=1.89e6,fa2=-1834.,fa3=3.53e5)
        add(kind,title,bed)
        # Preserve the exact fluid, mesh, time grid and pump from each pinned
        # example. The UI constructs an editable graph from these values.
        m=demo["microcirculation"]
        result[kind]["example"]=dict(network=demo["network"],blood=demo["blood"],
            solver=demo["solver"],dt=m["dt"],steps=m["steps"],drivers=m["drivers"])
    return result


def supervise_tree(gui,replace):
    """Follow the lifetime of the requesting editor instead of a fixed wall clock."""
    server=gui/"server.py"
    native=gui/"native_process.py"
    replace(native,"console_limit=MAX_CONSOLE, gui_log=False):",
            "console_limit=MAX_CONSOLE, gui_log=False, cancelled=None):")
    replace(native,"    if timeout <= 0:",'''    if timeout is None and cancelled is None:
        raise ValueError("An unlimited native job needs a cancellation check")
    if timeout is not None and timeout <= 0:''')
    replace(native,"deadline = time.monotonic() + timeout",
            'deadline = float("inf") if timeout is None else time.monotonic() + timeout')
    replace(native,"                remaining = deadline - time.monotonic()",'''                if cancelled is not None and cancelled():
                    raise ConnectionAbortedError("已取消 1D 计算")
                remaining = deadline - time.monotonic()''')
    replace(server,"def tree_wave(jobs, body):",'''def tree_wave(jobs, body, cancelled=None):''')
    replace(server,"cwd=root, timeout=60, output_limit=12*1024*1024",
            "cwd=root, timeout=None if cancelled else 600, cancelled=cancelled, output_limit=12*1024*1024")
    replace(server,'stride = 3 if any(w["kind"] == "velocity" for w in waves.values()) else 2',
            'stride = 3 if any(w["kind"] not in ("pressure", "flow") for w in waves.values()) else 2')
    replace(server,"                return self.reply(tree_wave(self.server.mixed_jobs, body))",'''                import select
                import socket
                # HTTP/1.0, one request per connection. AbortController or closing the
                # editor closes the socket. run_bounded reaps the CLI before release.
                def disconnected():
                    try:
                        return bool(select.select([self.connection], [], [], 0)[0]) and not self.connection.recv(1, socket.MSG_PEEK)
                    except OSError:
                        return True
                try:
                    result = tree_wave(self.server.mixed_jobs, body, disconnected)
                    if not disconnected():
                        return self.reply(result)
                except ConnectionAbortedError:
                    if not disconnected():
                        raise
                return''')
    replace(gui/"static/multiscale.js",'const post=(url,body)=>fetchJson(url,{method:"POST",',
            'const post=(url,body,signal)=>fetchJson(url,{signal,method:"POST",')

def regulation_hooks(f,replace):
    """Extend only the native outlet route. Keep the adaptive wave solver's limits."""
    replace(f,'0 < duration <= 60 and type(steps) is int and 1 <= steps <= 10000',
            '0 < duration <= 1800 and type(steps) is int and 1 <= steps <= 10000')
    replace(f,'        check(set(w)=={"node","kind","samples"})',
            '        check(set(w)-{"repeat"}=={"node","kind","samples"} and type(w.get("repeat",False)) is bool)')
    replace(f,'        check(samples[0][0] == 0 and last >= duration, "边界数据须覆盖整个时段")',
            '''        if w.get("repeat"):
            check(samples[0][0]==0 and last>0 and duration/last<=1000000 and
                  abs(samples[0][1]-samples[-1][1])<=1.e-10*max(1.e-12,max(abs(y) for _,y in samples)),
                  "请检查周期波形的时长和首末值")
        else:
            check(samples[0][0] == 0 and last >= duration, "边界数据须覆盖整个时段")''')
    replace(f,'    check_outlets(waves,vessels,duration,body.get("maxDt"))',
            '    check_outlets(waves,vessels,duration,body.get("maxDt"),solver["Period"])')
    replace(f,'    check(loaded or "maxDt" not in body,"纯波形使用自适应步长")',
            '''    check(loaded or duration<=60 and all("repeat" not in w for w in waves),
          "纯波形计算时长上限 60 s，长时计算请使用出口负载")
    check(loaded or "maxDt" not in body,"纯波形使用自适应步长")''')
    replace(f,'zip(rows, boundary_means(wave["samples"]))',
            'zip(rows, periodic_means(wave["samples"], rows) if wave.get("repeat") else boundary_means(wave["samples"]))')
    replace(f,'                result["tree_history"] = audit.read_text(encoding="ascii")\n            return result',
            '''                result["tree_history"] = audit.read_text(encoding="ascii")
            check_regulation(root/"regulation.csv", waves, solver["Period"], duration, result)
            return result''')

def hooks(gui,replace,block):
    f=gui/"server.py"
    replace(f,"def tree_wave(jobs, body):",Path(__file__).with_name("check_outlets.py").read_text(encoding="utf-8")+"\n\ndef tree_wave(jobs, body):")
    replace(f,'check(set(body) == {"duration", "steps", "config", "waves"})',
            'check(set(body)-{"maxDt"} == {"duration", "steps", "config", "waves"})')
    block(f,'        check(isinstance(w, dict) and set(w) == {"node", "kind", "samples"}', '        samples = w["samples"]','''        check(isinstance(w,dict) and type(w.get("node")) is int and w["node"] in terminals
              and isinstance(w.get("kind"),str),"重复或无效的端口")
        terminals.remove(w["node"])
        if w["kind"] not in ("pressure","flow","velocity"):continue
        check(set(w)=={"node","kind","samples"})
''')
    replace(f,'    if not jobs.available:\n        raise ValueError("需要含波形功能的原生多尺度运行时")','''    check_outlets(waves,vessels,duration,body.get("maxDt"))
    loaded=any(w["kind"] not in ("pressure","flow","velocity") for w in waves)
    check(loaded or "maxDt" not in body,"纯波形使用自适应步长")
    if "maxDt" in body:check(body["maxDt"] is not None)
    if not jobs.available:
        raise ValueError("需要含波形功能的原生多尺度运行时")''')
    replace(f,'[str(jobs.runner), "--tree-wave"], cwd=root',
            '([str(Path(jobs.runner).with_name("eon-outlets"+Path(jobs.runner).suffix))] if loaded else [str(jobs.runner), "--tree-wave"]), cwd=root')
    block(f,'        imposed = j + {"pressure"', '        volume = math.fsum','''        error = None
        if wave["kind"]=="constant":
            error=max(abs(row[j]-wave["params"]["Pout"]) for row in rows)
        elif "samples" in wave:
            imposed = j + {"pressure": 0, "flow": 1, "velocity": 2}[wave["kind"]]
            error = max(abs(row[imposed]-expected) for row, expected in
                        zip(rows, boundary_means(wave["samples"])))
''')
    replace(f,'(error, volume, pressure, flow)','(error or 0., volume, pressure, flow)')
    replace(f,'            return {"csv": raw, "summary": tree_wave_summary(raw, body)}',"""            result = {"csv": raw, "summary": tree_wave_summary(raw, body)}
            if any(w["kind"]=="singleTree" for w in waves):
                audit = root/"tree-history.csv"
                if not audit.is_file() or audit.stat().st_size>65536:
                    raise ValueError("缺少单端树卷积记录，请核对求解器版本")
                result["tree_history"] = audit.read_text(encoding="ascii")
            return result""")
    supervise_tree(gui,replace)
    regulation_hooks(f,replace)
    mixed=gui/"static/multiscale.js"
    replace(mixed,'import {treeLab} from "./tree_editor.js";',
        """import {treeLab} from "./tree_editor.js";
import {loadTreeWorkspace,saveTreeWorkspace} from "./tree_project.js";
import {asTree} from "./study.js";""")
    replace(mixed,'const restored=restoreWorkspace(d,g=>restoreGraph(g,catalog));applyRestoredWorkspace(restored,label);',
        'const restored=loadTreeWorkspace(d,doc=>restoreWorkspace(doc,g=>restoreGraph(g,catalog)),asTree,catalog);applyRestoredWorkspace(restored,label);')
    replace(mixed,'$("save-workspace").onclick=()=>{if(!operationLocked())saveDocument(',
        """$("save-workspace").onclick=()=>{
    if(operationLocked())return;
    if(document.body.classList.contains("studio-pure-tree")&&!legacyReadOnly){
        try{downloadBlob(saveTreeWorkspace(workspaceDocument(graph,layout),graph),"application/json","network-1d.json");}
        catch(e){status(e.message);}
        return;
    }
    saveDocument(""")
    lab=gui/"static/tree_lab.js"
    replace(lab,'pressure?"压力":p.prescribed==="velocity"?"速度":"流量"',
            'pressure?"压力":p.prescribed==="velocity"?"速度":p.prescribed==="flow"?"流量":p.prescribed==="return"?"静脉回流":p.prescribed==="constant"?"压力边界 · 定值":p.prescribed')
    replace(lab,'p.max_abs_imposed_mean_error_si.toExponential(3)', 'p.max_abs_imposed_mean_error_si===null?"动态负载":p.max_abs_imposed_mean_error_si.toExponential(3)')
    replace(lab,'pressure?" Pa":p.prescribed===','pressure||p.prescribed==="constant"?" Pa":p.prescribed===')
    replace(lab,'["端口","给定量","平均压力 (Pa)"','["端口","边界条件","平均压力 (Pa)"')
