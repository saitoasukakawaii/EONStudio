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
    # Keep the original document router, tutorials and auxiliary tools accessible.
    for file in (BASE/'workbench').glob('*.*'):
        shutil.copyfile(file, static/file.name)
    for name in ('index','multiscale','transient'):
        file = static/(name+'.html')
        replace(file,'href="/home.html" target="_blank"','href="/studio.html" target="_blank"')
    replace(static/'app.js', '  let incoming=null,importError=null;', '''
  const preset=new URLSearchParams(location.search).get("case");
  if(preset && examples.includes(preset)){await example(preset,false);return;}
  let incoming=null,importError=null;''')
    file = static/'multiscale.js'
    replace(file,'function openVessel(n){','''import {initStudy,attachGeometry,annotateFields} from "./study.js";
function openVessel(n){''')
    replace(file,'            graph=restoreGraph({...graph,nodes:graph.nodes.map(v=>v===n?next:v)},catalog);\n            if(n.type==="Network1D")treeSelection.set(n.id,label);',
        '''            const edges=graph.edges.map(edge=>Object.fromEntries(Object.entries(edge).map(([end,p])=>[
                end,next.type==="Network1D"&&n.type!=="Network1D"&&p.node===n.id?
                {...p,port:p.port==="in"?"n1":"n2"}:p])));
            graph=restoreGraph({...graph,edges,nodes:graph.nodes.map(v=>v===n?next:v)},catalog);
            first=null;
            if(next.type==="Network1D")treeSelection.set(n.id,label);''')
    replace(file,'            e.ondblclick=ev=>', '''            e.oncontextmenu=ev=>{if(!ev.target.closest("button")){ev.preventDefault();openVessel(n);}};
            e.ondblclick=ev=>''')
    replace(file,'        $("params").prepend(modelReference(n.type,true));','''        annotateFields($("params"),n);
        $("params").prepend(modelReference(n.type,true));''')
    replace(file,'await caseCampaign.recover();\nbusy(false);','''await caseCampaign.recover();
busy(false);
if(!handoff&&!homeError)await initStudy({loadCase,caseById,restore,fetchJson,status,
    select:id=>{selected=id;render();},getGraph:()=>graph});''')
    file = static/'vessel_details.js'
    replace(file,'    select.onchange=', '''    if(!readOnly)attachGeometry(form,node,settings,catalog,()=>current,validate,commit,dialog);
    select.onchange=''')
    replace(file,'export function vesselDetails', 'import {attachGeometry} from "./study.js";\nexport function vesselDetails')
    replace(static/'multiscale.js','initStudy,attachGeometry,annotateFields','initStudy,annotateFields')


if __name__ == '__main__':
    stage(Path(sys.argv[1]), Path(sys.argv[2]))
