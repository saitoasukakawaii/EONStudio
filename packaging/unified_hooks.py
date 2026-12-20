"""Mount the same modeling surface in new projects, preset URLs and reopened workspaces."""


def hooks(gui, replace):
    static = gui / "static"
    m = static / "multiscale.js"
    replace(m,'        annotateFields($("params"),n);','''        annotateFields($("params"),n);
        if(n.type==="C"){
            const note=document.createElement("p");
            note.textContent="左端 p 接支路或流量源。右端 ref 接地或压力边界，留空即零表压。线性时 V = V₀ + C (P − Pext − Pref)，参考端不输送血流。";
            $("params").prepend(note);
        }''')
    navigation=static/"canvas_navigation.js"
    replace(navigation,'workspace.addEventListener("wheel",e=>{if(!e.ctrlKey)return;e.preventDefault();const r=workspace.getBoundingClientRect();setZoom(zoom*Math.exp(-e.deltaY*.002),e.clientX-r.left,e.clientY-r.top);},{passive:false});','''workspace.addEventListener("wheel",e=>{
        if(!e.deltaY||e.shiftKey)return;
        e.preventDefault();
        const r=workspace.getBoundingClientRect();
        const d=e.deltaY*(e.deltaMode===1?16:e.deltaMode===2?workspace.clientHeight:1);
        setZoom(zoom*Math.exp(-Math.max(-300,Math.min(300,d))*.002),
            e.clientX-r.left-workspace.clientLeft,e.clientY-r.top-workspace.clientTop);
    },{passive:false});''')
    replace(navigation,'// Capture before node pointer handlers. Ordinary wheel scrolling is unchanged.',
            '// Middle drag or pan mode scrolls the viewport. Wheel zooms around the cursor.')
    replace(navigation,'    function setZoom(value,anchorX=', '    let originX=0,originY=0;\n    function setZoom(value,anchorX=')
    replace(navigation,'        const next=clampZoom(value),left=zoomScroll(workspace.scrollLeft,anchorX,zoom,next),top=zoomScroll(workspace.scrollTop,anchorY,zoom,next);',
            '''        const next=clampZoom(value),ratio=next/zoom;
        if(next===zoom)return;
        const left=(workspace.scrollLeft-originX+anchorX)*ratio-anchorX;
        const top=(workspace.scrollTop-originY+anchorY)*ratio-anchorY;
        originX=Math.max(0,-left);originY=Math.max(0,-top);
        shell.style.marginLeft=originX+"px";shell.style.marginTop=originY+"px";''')
    replace(navigation,'    $("canvas-reset").onclick=()=>setZoom(1);','''    $("canvas-reset").onclick=()=>{if(!isDragging()&&!gesture){setZoom(1);resetOrigin();}};
    function resetOrigin(){
        originX=originY=0;shell.style.marginLeft=shell.style.marginTop="0";
        workspace.scrollLeft=workspace.scrollTop=0;refresh();
    }''')
    replace(navigation,'workspace.scrollLeft=0;workspace.scrollTop=0;refresh();','resetOrigin();')
    replace(navigation,'workspace.scrollLeft,workspace.scrollTop,zoom);','workspace.scrollLeft-originX,workspace.scrollTop-originY,zoom);')
    replace(navigation,'workspace.scrollLeft=x*zoom-workspace.clientWidth/2;workspace.scrollTop=y*zoom-workspace.clientHeight/2;',
        'workspace.scrollLeft=originX+x*zoom-workspace.clientWidth/2;workspace.scrollTop=originY+y*zoom-workspace.clientHeight/2;')

    replace(m, "installBoundaries(catalog);", '''import {installZero,nativeCoupling,glyphFor,solverFields} from "./unified_model.js";
import {workspace,importDocument,studioFile,zeroPanel,insertHeart,portStyle} from "./unified.js";
installBoundaries(catalog);
installZero(catalog);''')
    replace(m,'const operationLocked=()=>!!job', 'const operationLocked=()=>workspace.running||!!job')
    replace(m,'function invalidate(label="编辑工程",record=true){if(job)return;',
            'function invalidate(label="编辑工程",record=true){if(job)return;workspace.changed?.();')
    replace(m,'refreshMixedGroups();groupControls();wires();inspector();','refreshMixedGroups();groupControls();wires();inspector();workspace.sync?.();')
    replace(m,'caseCampaign.refresh();\n}\nfunction refreshMixedGroups', 'caseCampaign.refresh();workspace.sync?.();\n}\nfunction refreshMixedGroups')
    replace(m,'    renderCouplingControls();\n}', '    renderCouplingControls();workspace.settings?.();\n}')
    replace(m,'    if(bc(n))modulePanel', '    const custom=zeroPanel(n,$("params"),graph,editingLocked,()=>{invalidate("修改 0D 参数");render();});\n    if(custom){}else if(bc(n))modulePanel')
    replace(m,'    if(n&&!bc(n)){','    if(n&&!bc(n)&&!custom){')
    replace(m,'    const spec=mixedFields(kind)[k];', '    const spec=(solverFields(kind,params))[k];')
    replace(m,'            btn.addEventListener("dragstart",','            portStyle(n,p,idx,btn,e,catalog);\n            btn.addEventListener("dragstart",')
    replace(m,'if(editingLocked()||!Object.hasOwn(catalog,t)||catalog[t].importOnly||graph.nodes.length>=256)return;',
            '''if(t==="Heart"&&!editingLocked()){
        try{
            graph=carryTrials(graph,restoreGraph(insertHeart(graph,x,y),catalog));
            selected=null;selectedEdge=null;invalidate("添加四腔心");render();
        }catch(e){status(e.message);}
        return;
    }
    if(editingLocked()||!Object.hasOwn(catalog,t)||catalog[t].importOnly||graph.nodes.length>=256)return;''')
    replace(m,'const paletteEntries=Object.entries({...catalog,','const paletteEntries=Object.entries({...catalog,Heart:{dimension:"0d"},')
    replace(m,'e.className="palette-item "+style(t);','e.className="palette-item "+(t==="Heart"?"zero":style(t));')
    replace(m,'e.prepend(moduleGlyph(bc({type:t})?', '''if(t==="Heart")e.textContent="四腔心";
    if(d.dimension==="0d"&&d.title)e.textContent=d.title;
    e.prepend(moduleGlyph(t==="Heart"?"Chamber":bc({type:t})?''')
    replace(m,'    const migrated=d.version===1;', '''    const input=importDocument(d);
    d=input.canvas;
    const migrated=d.version===1;''')
    replace(m,'asTree,catalog);applyRestoredWorkspace(restored,label);',
            'asTree,catalog);workspace.options=input.options;applyRestoredWorkspace(restored,label);')
    replace(m,'if((document.body.classList.contains("studio-pure-tree")||graph.nodes.some(n=>drafts.has(n))||drafts.has(graph))&&!legacyReadOnly){',
            'if(!legacyReadOnly){')
    replace(m,'downloadBlob(saveTreeWorkspace(workspaceDocument(graph,layout),graph),"application/json","network-1d.json");',
            'downloadBlob(studioFile(saveTreeWorkspace(workspaceDocument(graph,layout),graph)),"application/json","EONStudio.eon");')
    replace(m,'const r=await post("/api/multiscale/compile",{graph:coupledGraph(graph)});',
            'const r=await post("/api/multiscale/compile",{graph:nativeCoupling(graph)});')
    replace(m,'const d=await post("/api/multiscale/jobs",{graph:coupledGraph(graph)});',
            'const d=await post("/api/multiscale/jobs",{graph:nativeCoupling(graph)});')
    replace(m,'if(!handoff&&!homeError)await initStudy({loadCase,caseById,restore,fetchJson,status,',
            '''await initStudy({loadCase,caseById,restore,fetchJson,status,hasProject:!!(handoff||homeError),busy,
    update:(label)=>{invalidate(label);render();},inspect:inspector,canRun:()=>available,canCheck:()=>compilerAvailable,''')
    replace(m,'}else{restore(await fetchJson("multiscale-example.json"));if(homeError)',
            '''}else{restore(new URLSearchParams(location.search).get("study")==="unified"?
        {version:2,nodes:[],edges:[]}:await fetchJson("multiscale-example.json"));if(homeError)''')

    router=static/"home_router.js"
    replace(router,'    const suite=classifySuiteDocument(d);','''    if(["eon-studio-workspace","eon-1d-workspace"].includes(d.format)&&d.version===1)
        return {kind:"studio-workspace",target:"mixed",label:"统一建模工程",direct:true};
    if(d.version===1&&Array.isArray(d.graph?.nodes)&&Array.isArray(d.graph?.edges)&&!d.graph.feedback?.length)
        return {kind:"zero-project",target:"mixed",label:"0D 模块化工程",direct:true};
    const suite=classifySuiteDocument(d);''')
    replace(static/"workbench_onboarding.js","第一次使用 0D–1D 工作台？","第一次使用统一建模工作台？")
    replace(m,'$("new").onclick=()=>{if(!operationLocked()){restore({version:2,nodes:[],edges:[]},"新建工程");busy(false);}};',
            '''$("new").onclick=()=>{if(!operationLocked()){restore({version:2,nodes:[],edges:[]},"新建工程");busy(false);status("新建模型 · 请选择元件");}};''')
    replace(m,'restore(JSON.parse(await f.text()),"打开工程")',r'''restore(/\.ya?ml$/i.test(f.name)?
        (await post("/api/parse",{text:await f.text()})).config:JSON.parse(await f.text()),"打开工程")''')
    replace(static/"multiscale.html",'id="file" accept=".eon,.json"','id="file" accept=".eon,.json,.yaml,.yml"')
    replace(m,'graphHistory.record(workspaceDocument(graph,layout),label);',
            'graphHistory.record(historyEntry(),label);')
    replace(m,'graphHistory.reset(workspaceDocument(graph,layout),label);','graphHistory.reset(historyEntry(),label);')
    replace(m,'graphHistory.reset(workspaceDocument(graph,layout),"初始工程");','graphHistory.reset(historyEntry(),"初始工程");')
    replace(m,'function moveHistory(direction){','''function historyEntry(){
    return {workspace:workspaceDocument(graph,layout),zero:workspace.options.zero};
}
function moveHistory(direction){''')
    replace(m,'const before=physicalIdentity(graph),step=graphHistory[direction](g=>restoreWorkspace(g,d=>restoreGraph(d,catalog)));',
            '''const before=physicalIdentity(graph),prior=JSON.stringify(workspace.options.zero);
        const step=graphHistory[direction](g=>({...restoreWorkspace(g.workspace,d=>restoreGraph(d,catalog)),zero:g.zero}));''')
    replace(m,'const physicalChanged=before!==physicalIdentity(graph);','''workspace.options.zero=step.graph.zero;
        const physicalChanged=before!==physicalIdentity(graph)||prior!==JSON.stringify(workspace.options.zero);''')
    replace(m,'let guide=createWorkbenchOnboarding(new URLSearchParams(location.search).get("study")==="tree"?{','''const modelingGuide={
    key:"studio-modeling-guide",
    steps:[
        ["palette","添加元件","搜索或筛选模块，点击添加或拖入画布。不同类别可以直接组合。"],
        ["nodes","连接模型","依次点击两个圆形端口连线，双击血管树或边界条件编辑内部参数。"],
        ["params","设置参数","选中元件后在右栏修改。压力和流量可设定值或时变波形，速度仅用于 1D。"],
        ["solver-bar","选择求解器","默认按拓扑判断。手动切换会保留模型，遇到不兼容的元件时会提示原因。"],
        ["settings","设定工况","0D 设置心率和周期收敛，1D 打开边界与工况，耦合可设置同步步长。"],
        ["model-tools","运行和分析","运行当前模型后双击预览图进入后处理。模型工具可打开参数敏感性和反演窗口。"]
    ].map(([target,title,description])=>({target,title,description,fallback:"status",state:"统一建模工作台"}))
};
let guide=createWorkbenchOnboarding(new URLSearchParams(location.search).get("study")==="tree"?{''')
    replace(m,'    }:mixedGuide);','    }:modelingGuide);')
    replace(m,'$("onboarding-open").onclick=()=>switchGuide(mixedGuide);','$("onboarding-open").onclick=()=>switchGuide(modelingGuide);')
    replace(m,'invalidate("修改边界 "+n.id);render();},graph.settings);',
            'invalidate("修改边界 "+n.id);render();},graph.settings,document.body.dataset.solver==="zero");')
    replace(m,'moduleGlyph(bc(n)?"Pressure":n.type)','moduleGlyph(glyphFor(n.type))')
    replace(m,'moduleGlyph(t==="Heart"?"Chamber":bc({type:t})?"Pressure":Object.hasOwn(modules,t)?"Network1D":t)',
            'moduleGlyph(Object.hasOwn(modules,t)?"Network1D":glyphFor(t))')
    replace(m,'workspace.options=input.options;applyRestoredWorkspace(restored,label);',
            'workspace.options=input.options;applyRestoredWorkspace(restored,label);status(label+" · "+graph.nodes.length+" 个模块");')
    replace(m,'    if(custom){}else if(bc(n))modulePanel','    if(custom){/* 0D fields already rendered */}else if(bc(n))modulePanel')
