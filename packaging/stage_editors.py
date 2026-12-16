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


def research_hooks(engine, static):
    velocity_hooks(engine/'gui/server.py', static/'tree_lab.js')
    shutil.copyfile(BASE/'packaging/research.py', engine/'research.py')
    replace(engine/'gui/server.py','            if self.path == "/api/plot":','''            if self.path == "/api/studio/research":
                if not self.server.slot.acquire(blocking=False):
                    return self.reply({"error":"本机有任务运行中，请稍后重试"},409)
                try:
                    return self.reply(research.run(body))
                finally:
                    self.server.slot.release()
            if self.path == "/api/plot":''')
    replace(static/'workbench_onboarding.css', 'box-shadow:0 0 0 4px #d8eafaab',
            'box-sizing:border-box;box-shadow:0 0 0 2px #e0f4ff,0 0 0 150vmax rgba(5,20,38,.64)')
    replace(static/'workbench_onboarding.js','"已看完 6 步引导。','"已看完 "+labels.length+" 步引导。')
    for page in ('index', 'multiscale'):
        replace(static/(page+'.html'), '</head>', '<link rel="stylesheet" href="studio_tools.css">'
                '<script type="module" src="studio_tools.js"></script></head>')
        replace(static/(page+'.html'), '</header>', '<button type="button" id="model-tools">模型工具</button></header>')
    replace(static/'app.js', 'const fields = $(\'fields\');', '''const fields = $('fields');
window.studioZeroNode=id=>visualById(graph,Number(id))?.data;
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
import {arterialTree,replaceTree,labelPort} from "./tree_model.js";''')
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
    replace(file, 'function add(t,x=40,y=40){', '''function add(t,x=40,y=40){
    if(t==="Tree55"){
        if(editingLocked()||graph.nodes.length>=256)return;
        let k=1;while(lookup("Tree55_"+k))k++;
        const clamp=v=>Math.min(10000,Math.max(8,v));
        try{
            const n=arterialTree("Tree55_"+k,clamp(x),clamp(y),graph.settings,catalog);
            graph=restoreGraph({...graph,nodes:[...graph.nodes,n]},catalog);
            selected=n.id;first=null;selectedEdge=null;invalidate("添加 55 段动脉树");render();
            status("双击动脉树编辑连接、血管和边界波形。右键可修改局部几何。");
        }catch(e){status(e.message);}
        return;
    }''')
    replace(file, 'for(const [t,d] of Object.entries(catalog)){',
            'for(const [t,d] of Object.entries({...catalog,Tree55:{dimension:"1d"}})){')
    replace(file, 'const style=t=>', 'const style=t=>t==="Tree55"?"one":')
    replace(file, 'e.prepend(moduleGlyph(t))', 'e.prepend(moduleGlyph(t==="Tree55"?"Network1D":t))')
    replace(file, 's.textContent=n.type;', '''s.textContent=n.type==="Network1D"?n.params.config.network.length+" 段血管":n.type;
        e.studioNode=()=>n;''')
    replace(file, 'e.ondblclick=ev=>{if(!ev.target.closest("button"))openVessel(n);};',
            '''e.studioEdit=()=>openVessel(n);
            const details=()=>{if(n.type==="Network1D"&&!legacyReadOnly){
                selected=n.id;selectedEdge=null;inspector();$("tree-lab").click();
            }else openVessel(n);};
            e.ondblclick=ev=>{if(!ev.target.closest("button"))details();};''')
    replace(file, 'ev.preventDefault();openVessel(n);}};', 'ev.preventDefault();details();}};')
    replace(file,'graph=restoreGraph({...graph,nodes:graph.nodes.map(v=>v===n?next:v)},catalog);\n                            invalidate',
            'graph=restoreGraph(replaceTree(graph,n,next,catalog),catalog);first=null;\n                            invalidate')
    replace(file,'status("血管树已更新，请重新检查拓扑。");','status("血管树已更新，请重新检查拓扑。");return lookup(n.id);')
    replace(file,'const waveWorkbench=createWaveWorkbench', '''import {bindProbes} from "./lesion_probes.js";
const waveWorkbench=createWaveWorkbench''')
    replace(file,'waveWorkbench.invalidate();','waveWorkbench.invalidate();bindProbes(null);')
    for arg in ['periodic:periodicData','fields:fieldRows,lumped:lumpedRows']:
        call = 'probeWorkbench.configure({'+arg+',id:info.id});'
        replace(file,call,call+'\n    bindProbes(probeWorkbench.dataset());')


def stage(source, engine):
    gui = engine/'gui'
    static = gui/'static'
    shutil.copytree(source/'gui/static', static)
    for mod in 'server plot_bridge transient_bridge native_process multiscale_bridge parameter_study suite_inverse suite_medical'.split():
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
    research_hooks(engine, static)
    # Keep the original document router, tutorials and auxiliary tools accessible.
    for file in (BASE/'workbench').glob('*.*'):
        if (static/file.name).exists():
            raise ValueError("Conflicting editor asset "+file.name)
        shutil.copyfile(file, static/file.name)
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
    e.textContent=({Tree55:"55 段动脉树",Junction:"连接节点",Pressure:"定压边界",C:"顺应性 C",Chamber:"时变弹性心腔",R:"阻力 R",
        RL:"阻力惯性 RL",Valve:"单向瓣",RCR:"外周阻抗 RCR",Vessel1D:"等径动脉",TaperedVessel1D:"变径动脉",Vein1D:"静脉"})[t]??t;''')
    replace(file,'let guide=createWorkbenchOnboarding(mixedGuide);','''let guide=createWorkbenchOnboarding(new URLSearchParams(location.search).get("study")==="tree"?{
        key:"studio-tree-guide",steps:[
          ["palette","添加血管","新建空白画布，拖入 55 段动脉树、等径动脉、变径动脉或静脉。"],
          ["nodes","连接外端口","双击树模块编辑起止节点和血管参数。外端口可连接其他模块或指定压力、流量、速度。"],
          ["params","编辑几何","打开血管详细参数，修改半径、网格和局部几何。"],
          ["solve-tree","设置波形并试算","为每个外端口输入覆盖整个试算时长的波形。结果中可打开科研绘图。"]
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


if __name__ == '__main__':
    stage(Path(sys.argv[1]), Path(sys.argv[2]))
