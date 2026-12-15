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


def research_hooks(engine, static):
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
    for page, links in [('index',[('zero','0D 袖带'),('fit','RC 反演')]),
                        ('multiscale',[('one','1D 袖带'),('fit','RC 反演'),('wave','三点波分析')])]:
        anchor = ''.join(f'<a target="_blank" rel="noopener" href="/research.html?mode={key}">{title}</a>' for key,title in links)
        replace(static/(page+'.html'), '</header>', anchor+'</header>')
    file = static/'multiscale.js'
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
    e.textContent=({Junction:"连接节点",Pressure:"定压边界",C:"顺应性 C",Chamber:"时变弹性心腔",R:"阻力 R",
        RL:"阻力惯性 RL",Valve:"单向瓣",RCR:"外周阻抗 RCR",Vessel1D:"等径动脉",TaperedVessel1D:"变径动脉",Vein1D:"静脉"})[t]??t;''')
    replace(file,'let guide=createWorkbenchOnboarding(mixedGuide);','''let guide=createWorkbenchOnboarding(new URLSearchParams(location.search).get("study")==="tree"?{
        key:"studio-tree-guide",steps:[
          ["palette","添加血管","拖入等径动脉、变径动脉或静脉。可先新建空白画布。"],
          ["nodes","连接外端口","从上一段出口拖到下一段入口。未连接的端口用于给定压力或流量。"],
          ["params","编辑几何","双击或右键血管，查看管壁公式，修改半径、网格和局部几何。"],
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
    apply:next=>{graph=restoreGraph(next,catalog);invalidate("编辑独立血管网络");render();}});
graphHistory.reset(workspaceDocument(graph,layout),"初始工程");updateHistoryButtons();''')
    file = static/'vessel_details.js'
    replace(file,'    select.onchange=', '''    if(!readOnly)attachGeometry(form,node,settings,catalog,()=>current,validate,commit,dialog);
    select.onchange=''')
    replace(file,'export function vesselDetails', 'import {attachGeometry} from "./study.js";\nexport function vesselDetails')


if __name__ == '__main__':
    stage(Path(sys.argv[1]), Path(sys.argv[2]))
