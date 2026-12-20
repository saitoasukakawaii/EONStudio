"""Install Studio boundary nodes into the pinned canvas and 0D runtime adapters."""
def hooks(gui,replace):
    static=gui/"static"
    m=static/"multiscale.js"
    model=static/"multiscale_model.js"
    replace(m,'const catalog=await fetchJson("multiscale-catalog.json");','''import {installBoundaries,bc,modulePanel,editModule,checkConnection,canvasLinks,hasBoundaries,coupledGraph} from "./canvas_boundary.js";
import {carryTrials} from "./tree_project.js";
const catalog=await fetchJson("multiscale-catalog.json");
installBoundaries(catalog);''')
    replace(m,'const style=t=>Object.hasOwn(modules,t)?"one":','const style=t=>Object.hasOwn(modules,t)||bc({type:t})?"one":')
    replace(m,'graph.edges.push({a,b});selectedEdge', '''try{checkConnection(graph,a,b);}catch(error){status(error.message);first=null;return;}
    graph.edges.push({a,b});selectedEdge''')
    replace(m,'graph=step.graph.graph;layout=', 'graph=carryTrials(graph,step.graph.graph);layout=')
    replace(m,'graph=restoreGraph({...graph,nodes:[...graph.nodes,n]},catalog);',
            'graph=carryTrials(graph,restoreGraph({...graph,nodes:[...graph.nodes,n]},catalog));')
    replace(m,'params:{...catalog[t].defaults},x:Math.max','params:structuredClone(catalog[t].defaults),x:Math.max')
    replace(m,'e.studioNode=()=>n;e.append(moduleGlyph(n.type),b,s);','''e.studioNode=()=>n;e.append(moduleGlyph(bc(n)?"Pressure":n.type),b,s);
        if(bc(n)){
            s.textContent=bc(n).title;e.classList.add("boundary-module");e.tabIndex=0;
            e.title=n.id+" · "+bc(n).title+" · 双击编辑";
            e.ondblclick=ev=>{if(!ev.target.closest("button"))openBoundary(n);};
            e.onkeydown=ev=>{if(ev.key==="Enter"&&ev.target===e)openBoundary(n);};
        }''')
    replace(m,'function inspector(){','''function openBoundary(n){
    editModule(n,post,()=>!editingLocked()&&lookup(n.id)===n,()=>{invalidate("修改边界 "+n.id);render();},graph.settings);
}
function inspector(){''')
    replace(m,'    if(n?.type==="Network1D"){\n        renderNetworkEditor', '''    if(bc(n))modulePanel($("params"),n,()=>openBoundary(n));
    else if(n?.type==="Network1D"){
        renderNetworkEditor''')
    replace(m,'    if(n){\n        annotateFields', '    if(n&&!bc(n)){\n        annotateFields')
    replace(m,'return lookup(n.id);\n                        });', '''return lookup(n.id);
                        },true,n,"model",canvasLinks(graph,n));''')
    replace(m,'graph=restoreGraph(withBlood(replaceTree(graph,n,next,catalog,aliases),blood),catalog);',
            'graph=carryTrials(graph,restoreGraph(withBlood(replaceTree(graph,n,next,catalog,aliases),blood),catalog));')
    replace(m,'labelPort(n,p,btn,t);e.append(t);','''labelPort(n,p,btn,t);
                const ends=graph.edges.flatMap(({a,b})=>same(a,ep)?[b]:same(b,ep)?[a]:[]);
                if(ends.length){
                    btn.classList.add("connected");t.classList.add("connected");
                    const text=ends.map(z=>z.node+"."+z.port).join(", ");
                    btn.title+=" ↔ "+text;t.title=btn.title;t.textContent=p+" ↔ "+text;
                }
                e.append(t);''')
    replace(m,'??t;e.prepend(moduleGlyph(Object.hasOwn(modules,t)?"Network1D":t))','''??t;
    if(bc({type:t})){
        if(t==="BC_pressure") {
            const head=document.createElement("h3");head.textContent="1D 边界条件";head.className="bc-head";$("palette").append(head);
        }
        e.textContent=d.title;e.title="1D · "+d.title+" · 拖入并连接血管，双击修改";
    }
    e.prepend(moduleGlyph(bc({type:t})?"Pressure":Object.hasOwn(modules,t)?"Network1D":t))''')
    replace(m,'const r=await post("/api/multiscale/compile",{graph});',
            'const r=await post("/api/multiscale/compile",{graph:coupledGraph(graph)});')
    replace(m,'const d=await post("/api/multiscale/jobs",{graph});',
            'const d=await post("/api/multiscale/jobs",{graph:coupledGraph(graph)});')
    replace(model,'const physicalDefaults=', 'import {validateEdges} from "./canvas_boundary.js";\nconst physicalDefaults=')
    replace(model,'ids.add(n.id);const params=n.type==="Network1D"?', 'ids.add(n.id);const params=catalog[n.type].validate?catalog[n.type].validate(n.params):n.type==="Network1D"?')
    replace(model,'        if(n.type==="Network1D"){\n            require(object(params)', '''        if(catalog[n.type].validate){
            require(object(params),"无效边界条件");
        }else if(n.type==="Network1D"){
            require(object(params)''')
    replace(model,'    return {version:2,nodes,edges,settings};\n}\nexport function restoreGraph','    validateEdges({nodes,edges});\n    return {version:2,nodes,edges,settings};\n}\nexport function restoreGraph')
    replace(m,'if(document.body.classList.contains("studio-pure-tree")&&!legacyReadOnly){','if((document.body.classList.contains("studio-pure-tree")||graph.nodes.some(n=>drafts.has(n))||drafts.has(graph))&&!legacyReadOnly){')
    replace(m,'import {carryTrials}', 'import {drafts,carryTrials}')
    install_tree_defaults(m,replace)
    replace(m,'graph.nodes=graph.nodes.map(v=>v.id===n.id?updated:v);','if(drafts.has(n))drafts.set(updated,drafts.get(n));graph.nodes=graph.nodes.map(v=>v.id===n.id?updated:v);')
    replace(m,'apply:next=>{graph=restoreGraph(next,catalog);','apply:next=>{graph=carryTrials(graph,restoreGraph(next,catalog));')
    replace(m,'graph=restoreGraph({...graph,nodes:graph.nodes.map(v=>v===n?next:v)},catalog);','graph=carryTrials(graph,restoreGraph({...graph,nodes:graph.nodes.map(v=>v===n?next:v)},catalog));')
    replace(m,'graph=restoreGraph({...graph,edges,nodes:graph.nodes.map(v=>v===n?next:v)},catalog);','graph=carryTrials(graph,restoreGraph({...graph,edges,nodes:graph.nodes.map(v=>v===n?next:v)},catalog));')
    replace(m,'graph=restoreGraph(next,catalog);selected=n.id;', 'graph=carryTrials(graph,restoreGraph(next,catalog));selected=n.id;')
    replace(m,'for(const [t,d] of Object.entries({...catalog,...Object.fromEntries(Object.keys(modules).map(k=>[k,{dimension:"1d"}]))})){','''const paletteEntries=Object.entries({...catalog,...Object.fromEntries(Object.keys(modules).map(k=>[k,{dimension:"1d"}]))});
for(const [t,d] of paletteEntries.sort(([a],[b])=>Number(!!bc({type:a}))-Number(!!bc({type:b})))){''')
    zero_hooks(gui,replace)


def zero_hooks(gui,replace):
    static=gui/"static"
    replace(static/"icons.js","Junction:'分叉节点', Pressure:'定压边界'","Junction:'分叉节点', Pressure:'压力边界'")
    replace(static/"inspector.js","定压边界可供血或排血","压力边界可供血或排血")
    replace(static/"model.js","const descriptors=zeroFields(m),required=[],optional=[],fields=['type','name'];",
            """const descriptors=zeroFields(m),required=[],optional=[],fields=['type','name'];
  if(t==='Pressure'||t==='Junction')fields.push('studioBoundary');""")
    replace(static/"app.js","function palette() {", """import {zeroBoundary} from './boundary_editor.js';
function palette() {""")
    replace(static/"app.js","      label.className='display-alias';", """      zeroBoundary(fields,active.data,graph.settings.hr,next=>{
          if(running||!graph.nodes.includes(active))throw Error("工程已变化，请重新选择模块");
          checkpoint();updateNode(graph,active,next);refresh(active.id);
      });
      label.className='display-alias';""")
    replace(static/"icons.js","    if (m.name==='RA') return '右房定压';","    if (m.name==='RA') return '右房压力边界';")
    replace(static/"icons.js","    if (m.name==='LA') return '左房定压';","    if (m.name==='LA') return '左房压力边界';")
    replace(static/"model.js","定压边界、心腔","压力边界、心腔")
    replace(static/"model.js","RCL 或定压边界","RCL 或压力边界")
    replace(static/'model_reference.js','P(t) = P","给定压力边界，流量由相连支路决定。P 用 mmHg 表示。','P(t) = P₀ 或 P(t) = f(t)","给定压力可为定值或时变波形，单位 mmHg。流量由相连支路决定。')
    replace(static/'model_reference.js','正 Qsource 表示从外部注入。','正 Qsource 表示从外部注入。0D 可设定值或时变流量，单位 mL/s。')
    app=static/"app.js"
    replace(app,'    for (const type of types) {',"""    for (const type of types.flatMap(t=>t==="Junction"?["Junction","Flow"]:t)) {
      const caption=type==="Flow"?"流量边界":labels[type];""")
    replace(app,'(type+group+labels[type])','(type+group+caption)')
    replace(app,'${labels[type]} · ${type}，拖放或点击添加','${caption} · ${type}，拖放或点击添加')
    replace(app,'${badge(type)}${labels[type]}',"""${badge(type==="Flow"?"Junction":type)}${caption}""")
    replace(app,'function add(type,point,original=null) {','''function add(type,point,original=null) {
  const flow=type==="Flow";
  if(flow)type="Junction";''')
    replace(app,'addModule(copy,type,pos,original);','''addModule(copy,type,pos,original);
    if(flow){
        const n=visualById(copy,id);
        n.data.Qsource=0;n.displayName="流量边界";
    }''')
    server=gui/"server.py"
    replace(server,'        check_fields(m, allowed, f"模块 {i+1}")','''        channels={"studioBoundary":{"Pressure":"pressure","Junction":"flow"},
                  "studioReference":{"C":"reference"},"studioInjection":{"C":"injection"}}
        for field,targets in channels.items():
            if field not in m:continue
            w=m[field]
            if key not in targets or not isinstance(w,dict) or w.get("kind")!=targets[key]:
                raise ValueError("该 0D 模块不支持此边界通道")
            pts=w.get("samples")
            if not isinstance(pts,list) or not 2<=len(pts)<=20001:
                raise ValueError("波形采样数无效")
            previous=-1
            for pt in pts:
                if not isinstance(pt,list) or len(pt)!=2 or not all(type(x) in (int,float) and math.isfinite(x) for x in pt) or pt[0]<=previous:
                    raise ValueError("波形采样无效")
                previous=pt[0]
            if pts[0][0]!=0 or abs(previous*cfg["hr"]/60-1)>1e-8 or abs(pts[0][1]-pts[-1][1])>1e-8*max(1,abs(pts[0][1])):
                raise ValueError("0D 波形应覆盖一个心动周期并首尾相接，请核对当前心率")
        check_fields({k:v for k,v in m.items() if k not in channels}, allowed, f"模块 {i+1}")''')
    replace(server,'            path.write_text(as_yaml(cfg), encoding="utf-8")','''            local=dict(cfg,modules=[dict(m) for m in cfg["modules"]])
            drivers=[]
            for m in local["modules"]:
                for field in ("studioBoundary","studioReference","studioInjection"):
                    if field not in m:continue
                    w=m.pop(field)
                    drivers.append(dict(name=m["name"],kind=w["kind"],samples=w["samples"]))
            args=[]
            if drivers:
                (Path(folder)/"boundaries.json").write_text(json.dumps(drivers,allow_nan=False),encoding="utf-8")
                args=["--studio-boundaries","boundaries.json"]
            path.write_text(as_yaml(local), encoding="utf-8")''')
    replace(server,'[str(self.exe), str(path), "--out", folder], cwd=folder,',
            '[str(self.exe), str(path), "--out", folder, *args], cwd=folder,')


def install_tree_defaults(m,replace):
    replace(m,'import {drafts,carryTrials} from "./tree_project.js";',
            'import {drafts,carryTrials,addTree} from "./tree_project.js";')
    replace(m,'graph=carryTrials(graph,restoreGraph({...graph,nodes:[...graph.nodes,n]},catalog));',
            'graph=addTree(graph,n,doc=>restoreGraph(doc,catalog));')
