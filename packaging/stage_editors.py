"""Compose Studio with the pinned upstream GUI, failing on incompatible hook changes."""
from pathlib import Path
import shutil
import sys

BASE = Path(__file__).resolve().parents[1]


def replace(file, old, new):
    source = file.read_text(encoding='utf-8')
    if source.count(old) != 1:
        raise ValueError(f'Upstream editor changed in {file.name}: {old[:60]}')
    file.write_text(source.replace(old, new), encoding='utf-8')


def stage_profiles(opt, native):
    # Use the pinned EONOpt implementation without pulling in its CLI job runner.
    import ast
    shutil.copyfile(opt/'tools/profile_contours.py', native/'profile_contours.py')
    src = (opt/'tools/profile_regions.py').read_text(encoding='utf-8')
    joint, = [node for node in ast.parse(src).body if isinstance(node, ast.FunctionDef) and node.name == 'joint']
    (native/'studio_joint.py').write_text(
        'import itertools\ndef require(ok, message):\n    if not ok: raise ValueError(message)\n'
        + ast.get_source_segment(src, joint) + '\n', encoding='utf-8')


def velocity_hooks(server, lab):
    # P/Q-only requests keep their original CSV dialect. Velocity requests
    # also return the integral mean of the native Q/A for each port.
    replace(server, 'w["kind"] in ("pressure", "flow")', 'w["kind"] in ("pressure", "flow", "velocity")')
    replace(server, '    if (len(lines) != steps+1 or len(header) != 3+2*len(waves)',
            '''    stride = 3 if any(w["kind"] == "velocity" for w in waves.values()) else 2
    if (len(lines) != steps+1 or len(header) != 3+stride*len(waves)''')
    replace(server, 'range(3, len(header), 2)', 'range(3, len(header), stride)')
    replace(server, 'header[j:j+2] != [name+"_Pa", name+"_m3_s"]',
            'header[j:j+stride] != [name+"_Pa", name+"_m3_s", name+"_m_s"][:stride]')
    replace(server, 'j if wave["kind"] == "pressure" else j+1',
            'j + {"pressure": 0, "flow": 1, "velocity": 2}[wave["kind"]]')
    for name in ('download', 'showSummary'):
        replace(lab, 'function '+name+'(', 'export function '+name+'(')
    replace(lab,'pressure?"压力":"流量"', 'pressure?"压力":p.prescribed==="velocity"?"速度":"流量"')
    replace(lab,'pressure?" Pa":" m³/s"', 'pressure?" Pa":p.prescribed==="velocity"?" m/s":" m³/s"')


BROWSER_FIGURE_FILES = ('figure_editor.js','figure_formats.js','plot_scene.js','plot_window.js')


def remove_plot_service(server):
    replace(server, '''_plot_spec = importlib.util.spec_from_file_location("eon_plot_bridge", Path(__file__).with_name("plot_bridge.py"))
plot_bridge = importlib.util.module_from_spec(_plot_spec)
_plot_spec.loader.exec_module(plot_bridge)
''', '')
    replace(server, '''        if path == "/api/plot":
            return self.reply({"available": plot_bridge.executable(ROOT) is not None})
''', '')
    replace(server, '''            if self.path == "/api/plot":
                return self.reply(plot_bridge.render(ROOT, body))
''', '')


def plot_hooks(static, desktop):
    plot = static/'research_plot.js'
    source = plot.read_text(encoding='utf-8')
    if desktop:
        # The Windows runtime only sends data to the WPF figure window.
        bridge = (BASE/'packaging/wpf_figure.js').read_text(encoding='utf-8')
        replace(plot, source[:source.index('const bindings=')], bridge+'\n')
    else:
        # Standalone browser tests run without a desktop process.
        replace(plot, source[source.index('async function project('):source.index('const bindings=')], '''import {popout} from "./popout.js";
export {range,ticks,colors};
export async function project(series,[a,b,c,d]){
    return {engine:"浏览器本地绘图",paths:series.map(s=>s.p.map(([x,y])=>[800*(x-a)/(b-a),400*(d-y)/(d-c)]))};
}
const settings=new WeakMap();
export function openFigure(spec){
    popout("figure",()=>({
        spec,settings:settings.get(spec),
        remember:value=>settings.set(spec,structuredClone(value))
    }));
}

''')
    replace(plot, 'function clear(){observer.disconnect();button.remove();bindings.delete(owner);}',
            '''const edit=()=>openFigure(spec);
    svg.style.cursor="zoom-in";
    svg.setAttribute("title","双击打开后处理绘图");
    svg.addEventListener("dblclick",edit);
    function clear(){svg.removeEventListener("dblclick",edit);observer.disconnect();button.remove();bindings.delete(owner);}''')
    replace(plot, 'button.textContent="科研绘图与导出"', 'button.textContent="双击图形 · 后处理与导出"')
    zero = static/'results.js'
    replace(zero, 'closure = null, paper = []) {', 'closure = null, paper = [], csv = null) {')
    replace(zero, 'series:traces},container.previousElementSibling',
            'series:traces,source:csv?{csv,xKey}:null},container.previousElementSibling')
    replace(zero, " : 'phase_s',keys);", " : 'phase_s',keys,null,[],csv);")
    replace(static/'multiscale.js','ylabel:y==="p"&&x==="v"?"压力 (mmHg)":y,',
            '''ylabel:target==="wave-pressure-plot"?"压力扰动 (mmHg)":target==="wave-intensity-plot"?
            title.split(" · ").at(-1):y==="p"&&x==="v"?"压力 (mmHg)":y,''')
    if desktop:
        return
    editor = static/'figure_editor.js'
    replace(editor,'if(!s.discrete)control(row,prefix+', '''control(row,prefix+" 显示",s,"visible","checkbox");
        control(row,prefix+" 数据点",s,"discrete","checkbox");
        control(row,prefix+" 点半径",s,"radius","number",1,12);
        control(row,prefix+''')
    replace(editor, 'control(options,"网格",draft', '''control(options,"画布底色",draft,"background","color");
    control(options,"坐标轴颜色",draft,"ink","color");
    control(options,"坐标轴线宽",draft,"width","number",.25,10);
    control(options,"图例位置",draft,"legend",["下方","左上","右上","隐藏"]);
    control(options,"图例列数",draft,"columns","number",1,4);
    control(options,"网格",draft''')
    replace(editor,'if(settings.hidden)return;', 'if(settings.hidden||e.target.tagName==="text")return;')
    replace(editor,'x-10:975-x));','x-10:975-x),m.color);')
    # Text in the legacy vector writers was always dark blue. Keep the color
    # of every run in the rasterized glyph mask for PDF, EPS and EMF as well.
    formats = static/'figure_formats.js'
    replace(formats,'{width,height,fill:"#ffffff"}','{width,height,fill:scene.background||"#ffffff"}')
    replace(formats,'ctx.fillStyle="white";ctx.fillRect','ctx.fillStyle=scene.background||"white";ctx.fillRect')
    replace(formats,'    for(const p of scene.paths){\n        out.push', '''    if(scene.background)out.push(rgb(scene.background)+(eps?" setrgbcolor":" rg"),
        "0 0 "+w+" "+h+(eps?" rectfill":" re f"));
    for(const p of scene.paths){
        out.push''')
    replace(formats,'    for(const p of scene.paths){\n        pen(p.color', '''    if(scene.background){
        const [r,g,b]=color(scene.background);
        record(39,[1,0,r+(g<<8)+(b<<16),0]);record(37,[1]);record(37,[0x80000008]);
        record(43,[0,0,w,h]);record(37,[0x80000000]);record(40,[1]);
    }
    for(const p of scene.paths){
        pen(p.color''')
    replace(formats, '''        let start=-1;
        for(let x=0;x<=c.width;x++){
            if(x<c.width && data[4*(y*c.width+x)+3]>100){
                if(start<0)start=x;
            }else if(start>=0){emit(start,y,x-start);start=-1;}
        }''', '''        let start=-1,previous=-1;
        for(let x=0;x<=c.width;x++){
            const i=4*(y*c.width+x);
            const value=x<c.width&&data[i+3]>100?(data[i]<<16)+(data[i+1]<<8)+data[i+2]:-1;
            if(previous===value)continue;
            if(previous>=0)emit(start,y,x-start,"#"+previous.toString(16).padStart(6,"0"));
            start=x;previous=value;
        }''')
    replace(formats, 'labelRuns(scene,(x,y,n)=>out.push([x,3*h-y-1,n,1].join(" ")+(eps?" rectfill":" re f")));',
            '''let textColor;
    labelRuns(scene,(x,y,n,color)=>{
        if(textColor!==color){out.push(rgb(color)+(eps?" setrgbcolor":" rg"));textColor=color;}
        out.push([x,3*h-y-1,n,1].join(" ")+(eps?" rectfill":" re f"));
    });''')
    replace(formats,'labelRuns(scene,(x,y,n)=>{segments.push(x,y,x+n,y);if(segments.length>=8192)flush();});',
            '''let textColor="#203045";
    labelRuns(scene,(x,y,n,color)=>{
        if(color!==textColor){flush();release();pen(color,1);textColor=color;}
        segments.push(x,y,x+n,y);if(segments.length>=8192)flush();
    });''')


def study_hooks(engine, static):
    server = engine/'gui/server.py'
    replace(server,'def checked(cfg):','def checked(cfg, defaults=None):')
    replace(server,'        missing = allowed - optional - m.keys()', '''        if defaults is not None:
            defaults.append(sorted((allowed & optional) - m.keys()))
        missing = allowed - optional - m.keys()''')
    # Reuse the validation, concurrency gate and native solver. Study trials
    # never evict the user's waveform downloads or downsample the fit data.
    replace(server, 'def solve(self, cfg):', 'def solve(self, cfg, channels=None):')
    replace(server, '        ports = {m["name"]:m for m in cfg["modules"]}', '''        if channels is not None:
            stream = csv.reader(io.StringIO(raw.decode("utf-8")))
            header = next(stream)
            if not header or header[0] != "phase_s" or len(set(header)) != len(header):
                raise RuntimeError("求解器输出列无效")
            if not isinstance(channels, list) or not all(isinstance(c, str) for c in channels) or not set(channels) <= set(header):
                raise ValueError("未知观测通道")
            series = {name: [] for name in ["phase_s", *channels]}
            columns = [(header.index(name), values) for name, values in series.items()]
            for row in stream:
                if len(row) != len(header):
                    raise RuntimeError("原生采样列不完整")
                for index, values in columns:
                    values.append(float(row[index]))
            if len(series["phase_s"]) != steps:
                raise RuntimeError("原生采样点不完整")
            return dict(summary=summary, series=series, channels=header[1:])
        ports = {m["name"]:m for m in cfg["modules"]}''')
    replace(server, 'return self.reply(self.server.solve(checked(body.get("config"))))',
            '''defaults = [] if body.get("study_channels") == [] else None
                    result = self.server.solve(checked(body.get("config"), defaults), body.get("study_channels"))
                    if defaults is not None:
                        result["defaults"] = defaults
                    return self.reply(result)''')
    replace(server, '            if self.path == "/api/run":', '''            if self.path == "/api/studio/curves":
                path, keys = body.get("csv"), body.get("keys")
                if not isinstance(path, str) or not re.fullmatch(r"/api/results/[a-f0-9]{32}\\.csv", path):
                    raise ValueError("无效结果标识")
                with self.server.lock:
                    raw = self.server.results.get(path)
                if not raw:
                    raise ValueError("完整结果已过期，请重新运行模型")
                stream = csv.reader(io.StringIO(raw.decode("utf-8")))
                header = next(stream)
                if not isinstance(keys, list) or not 2 <= len(keys) <= 3 or not all(k in header for k in keys):
                    raise ValueError("无效绘图通道")
                ids = [header.index(k) for k in keys]
                return self.reply({"rows": [[float(row[j]) for j in ids] for row in stream]})
            if self.path == "/api/run":''')
    replace(static/'inspector.js','const fields = {','export const fields = {')
    replace(static/'results.js','const unit = key =>','export const unit = key =>')
    replace(static/'app.js','const fields = $(\'fields\');','''const fields = $('fields');
import {bindZeroStudy} from "./zero_bridge.js";
bindZeroStudy({
    read(){
        if(running)throw Error("请等待当前计算完成");
        if(feedbackNodes(graph).length)throw Error("反馈控制器需要瞬态求解，当前参数分析适用于周期 0D 模型。");
        return toConfig(graph);
    },
    apply(config){
        const next=clone(graph);
        next.settings.hr=config.hr;
        next.nodes.forEach(({data},i)=>{
            for(const [key,value] of Object.entries(config.modules[i]))
                if(Number.isFinite(value))data[key]=value;
        });
        toConfig(next);
        checkpoint();graph=next;refresh(selected);
    }
});''')
    # Keep existing event handlers and campaign state when the study controls
    # move between the editor document and their own native window.
    for name in ('study_canvas','parameter_study','multiscale','wave_analysis'):
        replace(static/(name+'.js'), 'const $=id=>document.getElementById(id)',
                'const $=id=>document.getElementById(id)??window.studioStudyElement?.(id)')
    replace(static/'multiscale.js','$("study-guide").onclick=()=>switchGuide(studyGuide);',
            'window.studioStudyGuide=studyGuide;')
    replace(static/'multiscale.html','<details id="wave-workbench" hidden><summary>前后向波分解与波强分析 · 1D 原生探针</summary>',
            '<div id="wave-dock" hidden><div id="wave-panels"><section id="wave-workbench" hidden><h2>前后向波分解与波强分析 · 1D 原生探针</h2>')
    replace(static/'multiscale.html','未收敛末拍仅供诊断。</p></details>',
            '未收敛末拍仅供诊断。</p></section></div></div>')
    replace(static/'multiscale.html','<details id="study-workbench" hidden><summary>参数敏感性 / 参数反演 · EONOpt</summary>',
            '<div id="study-dock" hidden><section id="study-workbench" hidden>')
    replace(static/'multiscale.html','</button></section></details><svg id="plot"',
            '</button></section></section></div><svg id="plot"')
    replace(static/'multiscale.html', '填入独立观测值和标准差。不会自动把求解结果当作实验数据。',
            '每通道可填单个时刻或一段波形。可加第 5 列 weight 作为通道权重（正数，同通道一致）。'
            '加权时按各通道点数取平均，等效标准差为 sigma_si × √(点数 / weight)。省略该列沿用逐点标准差。')
    study = static/'parameter_study.js'
    replace(study, 'if(lines.shift().trim()!=="channel,time_s,observed_si,sigma_si")',
            '''const header=lines.shift().trim(),weighted=header==="channel,time_s,observed_si,sigma_si,weight";
    const weights=new Map();
    if(!weighted&&header!=="channel,time_s,observed_si,sigma_si")''')
    replace(study,'if(cells.length!==4||','if(cells.length!==(weighted?5:4)||')
    replace(study,'s.samples.push([t,v,sigma]);','''if(weighted){
            const w=num(cells[4]);
            if(w<=0||(weights.has(s)&&weights.get(s)!==w))throw Error("同一通道的权重须为相同正数");
            weights.set(s,w);
        }
        s.samples.push([t,v,sigma]);''')
    replace(study,'if(series.some(s=>s.samples.length<2))throw Error("每通道至少两个观测");',
            '''if(series.some(s=>!s.samples.length))throw Error("每通道至少一个观测");
    for(const [s,w] of weights)for(const row of s.samples){
        row[2]*=Math.sqrt(s.samples.length/w);
        if(!Number.isFinite(row[2])||row[2]<=0)throw Error("标准差或权重超出范围");
    }''')
    replace(engine/'gui/parameter_study.py','2<=len(s["samples"])<=256',
            '(1 if mode=="inverse" else 2)<=len(s["samples"])<=256')


def research_hooks(engine, static):
    velocity_hooks(engine/'gui/server.py', static/'tree_lab.js')
    shutil.copyfile(BASE/'packaging/research.py', engine/'research.py')
    shutil.copyfile(BASE/'packaging/wave_bridge.py', engine/'wave_bridge.py')
    shutil.copyfile(BASE/'packaging/waves.py', engine/'waves.py')
    replace(engine/'gui/server.py','            if self.path == "/api/suite/medical-mesh":','''            if self.path == "/api/studio/waves":
                return self.reply(waves.library(body))
            if self.path == "/api/studio/research":
                if not self.server.slot.acquire(blocking=False):
                    return self.reply({"error":"本机有任务运行中，请稍后重试"},409)
                try:
                    return self.reply(research.run(body))
                finally:
                    self.server.slot.release()
            if self.path == "/api/suite/medical-mesh":''')
    replace(static/'workbench_onboarding.css', 'box-shadow:0 0 0 4px #d8eafaab',
            'box-sizing:border-box;box-shadow:0 0 0 2px #e0f4ff,0 0 0 150vmax rgba(5,20,38,.64)')
    replace(static/'workbench_onboarding.js','"已看完 6 步引导。','"已看完 "+labels.length+" 步引导。')
    for page in ('index', 'multiscale'):
        replace(static/(page+'.html'), '</head>', '<link rel="stylesheet" href="studio_tools.css">'
                '<script type="module" src="studio_tools.js"></script></head>')
        replace(static/(page+'.html'), '</header>', '<button type="button" id="model-tools">模型工具</button></header>')
    replace(static/'app.js', 'const fields = $(\'fields\');', '''const fields = $('fields');
window.studioZeroNode=id=>visualById(graph,Number(id))?.data;
window.studioDeleteFor=el=>{
    const id=Number(el.id.slice(5)),node=visualById(graph,id);
    if(!node||running||!el.matches(".drawflow-node"))return;
    return ()=>{
        if(!el.isConnected||running||visualById(graph,id)!==node||document.querySelector("dialog[open]"))return false;
        selected=id;edge=null;
        remove();
        toast("已删除模块及相关连接，可按 Ctrl+Z 撤销");
        return true;
    };
};
window.studioParameter=(id,vessel,snapshot,{parameter:k,before,after})=>{
    const node=byId(graph,Number(id));
    if(running||!node||isController(node)||JSON.stringify(node.data)!==snapshot||
       !Object.hasOwn(node.data,k)||node.data[k]!==before||!Number.isFinite(after))return false;
    const draft=clone(graph),next={...node.data,[k]:after};
    updateNode(draft,byId(draft,node.id),next);
    const existing=issues(graph);
    if(issues(draft).some(error=>!existing.includes(error)))return false;
    checkpoint();graph=draft;refresh(node.id);return true;
};''')
    file = static/'multiscale.js'
    replace(file, 'import {treeLab} from "./tree_lab.js";', '''import {treeLab} from "./tree_editor.js";
import {arterialTree,replaceTree,labelPort,modules,treeNote} from "./tree_model.js";
import {junctionNetwork,configureJunction} from "./junction.js";''')
    replace(static/'network_editor.js','(outs===1&&ins>=1&&ins<=3)||(outs===2&&ins===1)',
            'outs>=1&&ins>=1&&outs+ins<=4')
    replace(file,'treeLab(n,graph.settings,catalog,post,next=>{',
            'treeLab(n,graph.settings,catalog,post,(next,aliases)=>{')
    replace(file, 't.style.top=(34+idx*22)+"px";t.textContent=p;e.append(t);',
            't.style.top=(34+idx*22)+"px";labelPort(n,p,btn,t);e.append(t);')
    replace(file, 'function openVessel(n){', '''window.studioParameter=(id,vessel,snapshot,{parameter:k,before,after})=>{
    const n=lookup(id);
    if(editingLocked()||!n||JSON.stringify(n)!==snapshot||document.querySelector("dialog[open]"))return false;
    const next=structuredClone(n);
    const params=vessel?next.params.config.network.find(v=>v.label===vessel):next.params;
    if(!Object.hasOwn(params,k)||params[k]!==before||!Number.isFinite(after)||["sn","tn"].includes(k))return false;
    params[k]=after;
    try{
        if(vessel)inspectNetwork(next,graph.settings,catalog);
        else if(catalog[n.type].dimension==="1d")validateVesselParams(n.type,params,catalog);
        else if(!["P","Pd","P_pa","V0"].includes(k)&&after<=0)return false;
        graph=restoreGraph({...graph,nodes:graph.nodes.map(v=>v===n?next:v)},catalog);
    }catch{return false;}
    selected=id;first=null;selectedEdge=null;invalidate("应用参数 "+id+"."+k);render();return true;
};
function openVessel(n){''')
    replace(file,'import {renderNetworkEditor,','import {inspectNetwork,renderNetworkEditor,')
    replace(file, 'function add(t,x=40,y=40){', '''function add(t,x=40,y=40,junction){
    if(Object.hasOwn(modules,t)){
        if(editingLocked()||graph.nodes.length>=256)return;
        if(t==="CustomNM"&&!junction)return configureJunction(catalog,v=>add(t,x,y,v));
        if(t==="Branch")junction=junctionNetwork(catalog,1,2);
        if(t==="Merge")junction=junctionNetwork(catalog,2,1);
        let k=1;while(lookup(t+"_"+k))k++;
        const clamp=v=>Math.min(10000,Math.max(8,v));
        try{
            const n=arterialTree(t+"_"+k,clamp(x),clamp(y),graph.settings,catalog,t,junction);
            graph=restoreGraph({...graph,nodes:[...graph.nodes,n]},catalog);
            selected=n.id;first=null;selectedEdge=null;invalidate("添加 "+modules[t]);render();
            status("双击编辑连接、参数和边界波形。"+treeNote(n.id));
        }catch(e){status(e.message);}
        return;
    }''')
    replace(file, 'for(const [t,d] of Object.entries(catalog)){',
            'for(const [t,d] of Object.entries({...catalog,...Object.fromEntries(Object.keys(modules).map(k=>[k,{dimension:"1d"}]))})){')
    replace(file, 'const style=t=>', 'const style=t=>Object.hasOwn(modules,t)?"one":')
    replace(file, 'e.prepend(moduleGlyph(t))', 'e.prepend(moduleGlyph(Object.hasOwn(modules,t)?"Network1D":t))')
    replace(file, 's.textContent=n.type;', '''s.textContent=n.type==="Network1D"?n.params.config.network.length+" 段血管":n.type;
        e.studioNode=()=>n;''')
    replace(file,'$("remove").onclick=()=>{if(editingLocked()||!selected)return;const id=selected;',
            '''window.studioDeleteFor=el=>{
    const node=el.studioNode?.();
    if(!node||editingLocked())return;
    return ()=>{
        if(!el.isConnected||editingLocked()||lookup(node.id)!==node||document.querySelector("dialog[open]"))return false;
        removeModule(node.id);
        status("已删除 "+node.id+" 及相关连接，可按 Ctrl+Z 撤销");
        return true;
    };
};
$("remove").onclick=()=>{if(!editingLocked()&&selected)removeModule(selected);};
function removeModule(id){treeSelection.delete(id);''')
    replace(file, 'e.ondblclick=ev=>{if(!ev.target.closest("button"))openVessel(n);};',
            '''e.studioEdit=()=>openVessel(n);
            const details=()=>{if(n.type==="Network1D"&&!legacyReadOnly){
                selected=n.id;selectedEdge=null;inspector();$("tree-lab").click();
            }else openVessel(n);};
            e.ondblclick=ev=>{if(!ev.target.closest("button"))details();};''')
    replace(file, 'ev.preventDefault();openVessel(n);}};', 'ev.preventDefault();details();}};')
    replace(file,'graph=restoreGraph({...graph,nodes:graph.nodes.map(v=>v===n?next:v)},catalog);\n                            invalidate',
            'graph=restoreGraph(replaceTree(graph,n,next,catalog,aliases),catalog);first=null;\n                            invalidate')
    replace(file,'status("血管树已更新，请重新检查拓扑。");','status("血管树已更新，请重新检查拓扑。");return lookup(n.id);')
    replace(file,'const waveWorkbench=createWaveWorkbench', '''import {bindProbes} from "./lesion_probes.js";
const waveWorkbench=createWaveWorkbench''')
    replace(file,'waveWorkbench.invalidate();','waveWorkbench.invalidate();bindProbes(null);')
    for arg in ['periodic:periodicData','fields:fieldRows,lumped:lumpedRows']:
        call = 'probeWorkbench.configure({'+arg+',id:info.id});'
        replace(file,call,call+'\n    bindProbes(probeWorkbench.dataset());')


def junction_compiler(native):
    # CoupledNetwork supports 2→2 and 3→1. Keep both compiler validation
    # paths in sync with the staged network editor and the native checks.
    import hashlib
    compiler = native/'multiscale_graph.py'
    if not compiler.exists():
        return
    before = hashlib.sha256(compiler.read_bytes()).hexdigest()
    for reason in ('branch topology', '1D junction degree'):
        suffix = ',"unsupported native '+reason+'")'
        replace(compiler, '(outs==1 and 1<=ins<=3) or (outs==2 and ins==1)'+suffix,
                'outs>=1 and ins>=1 and outs+ins<=4'+suffix)
    if (native/'SHA256SUMS').exists():
        replace(native/'SHA256SUMS', before+'  '+compiler.name,
                hashlib.sha256(compiler.read_bytes()).hexdigest()+'  '+compiler.name)


def stage(source, engine, one=None, compiler=None, *, desktop=False):
    from parameter_hooks import bind
    source=Path(source).resolve()
    engine=Path(engine).resolve()
    parent=source.parent
    if one is None:
        one=next((p for p in (parent/'upstream-cardio1d',parent/'one',parent/'EONCardio1D') if (p/'Artery.cpp').is_file()),None)
    if compiler is None:
        compiler=next((p for p in (engine/'native/multiscale_graph.py',parent/'coupling/tools/multiscale_graph.py',
                                   parent/'upstream/tools/multiscale_graph.py',parent/'EONCardioCoupling/tools/multiscale_graph.py') if p.is_file()),None)
    if one is None or compiler is None:
        raise ValueError("Compile-time reflection requires Cardio1D and the solver graph compiler")
    junction_compiler(engine/'native')
    gui = engine/'gui'
    static = gui/'static'
    shutil.copytree(source/'gui/static', static, ignore=shutil.ignore_patterns(*BROWSER_FIGURE_FILES) if desktop else None)
    for mod in 'server transient_bridge native_process multiscale_bridge parameter_study suite_inverse suite_medical'.split():
        shutil.copyfile(source/'gui'/(mod+'.py'), gui/(mod+'.py'))
    examples = engine/'examples'
    (examples/'verified/vascular').mkdir(parents=True)
    for pattern in ['*.yaml', 'verified/*.yaml', 'verified/vascular/*.yaml', 'verified/README.md']:
        for path in (source/'examples').glob(pattern):
            shutil.copyfile(path, examples/path.relative_to(source/'examples'))
    for path in (source/'validation/lechuga/cases').glob('ph*.yaml'):
        shutil.copyfile(path, examples/path.name)
    (examples/'reference').mkdir()
    shutil.copyfile(source/'validation/replay/sharma-sinus/fig2a.csv', examples/'reference/fig2a.csv')
    shutil.copyfile(source/'experimental/transient-api/cases/cvsim21.json', examples/'cvsim21-transient.json')
    shutil.copyfile(BASE/'packaging/serve.py', engine/'serve.py')
    remove_plot_service(gui/'server.py')
    research_hooks(engine, static)
    study_hooks(engine, static)
    plot_hooks(static, desktop)
    # Keep the original document router, tutorials and auxiliary tools accessible.
    for file in (BASE/'workbench').glob('*.*'):
        if desktop and file.name in BROWSER_FIGURE_FILES:
            continue
        if (static/file.name).exists():
            raise ValueError("Conflicting editor asset "+file.name)
        shutil.copyfile(file, static/file.name)
    if desktop:
        replace(static/'studio_window.js', '''    if(kind==="figure"){
        const {editFigure}=await import("./plot_window.js");
        await editFigure(payload);
    }else if(kind==="tree-waves"){''', '    if(kind==="tree-waves"){')
    for name in ('index','multiscale','transient'):
        file = static/(name+'.html')
        replace(file,'href="/home.html" target="_blank"','href="/studio.html" target="_blank"')
    replace(static/'app.js', '  let incoming=null,importError=null;', '''
  const preset=new URLSearchParams(location.search).get("case");
  if(preset && examples.includes(preset)){await example(preset,false);return;}
  let incoming=null,importError=null;''')
    replace(static/'inspector.js','import {modelReference}', 'import {parameterNotes} from "./parameters.js";\nimport {modelReference}')
    replace(static/'inspector.js','  el.replaceChildren(panel);','  parameterNotes(panel);\n  el.replaceChildren(panel);')
    file = static/'multiscale.js'
    replace(file,'e.textContent=(d.dimension==="1d"?"1D · ":"")+t;', '''e.dataset.type=t;e.title=t;
    e.textContent=({...modules,Junction:"连接节点",Pressure:"0D 参考压力",C:"顺应性 C",Chamber:"时变弹性心腔",R:"阻力 R",
        RL:"阻力惯性 RL",Valve:"单向瓣",RCR:"外周阻抗 RCR",Vessel1D:"等径动脉",TaperedVessel1D:"变径动脉",Vein1D:"静脉"})[t]??t;''')
    replace(file,'let guide=createWorkbenchOnboarding(mixedGuide);','''let guide=createWorkbenchOnboarding(new URLSearchParams(location.search).get("study")==="tree"?{
        key:"studio-tree-guide",steps:[
          ["palette","添加血管","新建空白画布，拖入 55 段动脉树、等径动脉、变径动脉或静脉。"],
          ["nodes","连接外端口","双击树模块编辑起止节点和血管参数。外端口可连接其他模块或指定压力、流量、速度。"],
          ["params","编辑几何","打开血管详细参数，修改半径、网格和局部几何。"],
          ["solve-tree","设置波形并试算","入口可设波形，出口可选 Windkessel 或小血管树。双端负载需要静脉入口。"]
        ].map(([target,title,description])=>({target,title,description,fallback:"status",state:"独立 1D 试算"}))
    }:mixedGuide);''')

    replace(file,'function openVessel(n){','''import {initStudy,annotateFields} from "./study.js";
function openVessel(n){''')
    replace(file,'            graph=restoreGraph({...graph,nodes:graph.nodes.map(v=>v===n?next:v)},catalog);\n            if(n.type==="Network1D")treeSelection.set(n.id,label);',
        '''            const edges=graph.edges.map(edge=>Object.fromEntries(Object.entries(edge).map(([end,p])=>[
                end,next.type==="Network1D"&&n.type!=="Network1D"&&p.node===n.id?
                {...p,port:p.port==="in"?"n1":"n2"}:p])));
            graph=restoreGraph({...graph,edges,nodes:graph.nodes.map(v=>v===n?next:v)},catalog);
            first=null;
            if(next.type==="Network1D")treeSelection.set(n.id,label);''')
    replace(file,'            if(legacyReadOnly)return;\n            const a=ev.clientX',
            '            if(legacyReadOnly||ev.button!==0)return;\n            const a=ev.clientX')
    replace(file,'            e.ondblclick=ev=>', '''            e.oncontextmenu=ev=>{if(!ev.target.closest("button")){ev.preventDefault();openVessel(n);}};
            e.ondblclick=ev=>''')
    replace(file,'        $("params").prepend(modelReference(n.type,true));','''        annotateFields($("params"),n);
        $("params").prepend(modelReference(n.type,true));''')
    replace(file,'await caseCampaign.recover();\nbusy(false);','''await caseCampaign.recover();
busy(false);
if(!handoff&&!homeError)await initStudy({loadCase,caseById,restore,fetchJson,status,
    select:id=>{selected=id;render();},getGraph:()=>graph,catalog,post,locked:editingLocked,
    apply:next=>{graph=restoreGraph(next,catalog);first=null;invalidate("编辑独立血管网络");render();}});
graphHistory.reset(workspaceDocument(graph,layout),"初始工程");updateHistoryButtons();''')
    file = static/'vessel_details.js'
    replace(file,'    select.onchange=', '''    if(!readOnly)attachGeometry(form,node,settings,catalog,()=>current,validate,commit,dialog);
    select.onchange=''')
    replace(file,'export function vesselDetails', 'import {attachGeometry} from "./study.js";\nexport function vesselDetails')
    bind(engine,source,one,compiler)


if __name__ == '__main__':
    stage(*map(Path,sys.argv[1:]))
