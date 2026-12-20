"""Connect multiselection to the upstream canvas, its camera and bounded undo history."""


def hooks(gui, replace):
    static=gui/"static"
    m=static/"multiscale.js"
    replace(m,'const graphHistory=createGraphHistory();','''import {mountSelection} from "./canvas_selection.js";
import {trialSnapshot,restoreTrials} from "./tree_project.js";
let selection;
const graphHistory=createGraphHistory();''')
    replace(m,'    return {workspace:workspaceDocument(graph,layout),zero:workspace.options.zero};',
            '    return {workspace:workspaceDocument(graph,layout),zero:workspace.options.zero,trials:trialSnapshot(graph)};')
    replace(m,'restoreGraph(d,catalog)),zero:g.zero}', 'restoreGraph(d,catalog)),zero:g.zero,trials:g.trials}')
    replace(m,'graph=carryTrials(graph,step.graph.graph);layout=step.graph.layout;',
            '''graph=step.graph.graph;restoreTrials(graph,step.graph.trials);selection?.clear();layout=step.graph.layout;''')
    replace(m,'    graph=restored.graph;layout=restored.layout;', '    selection?.clear();graph=restored.graph;layout=restored.layout;')
    replace(m,'    selected=null;selectedEdge=edgeKey(e);','    selection?.clear();selected=null;selectedEdge=edgeKey(e);')
    replace(m,'    refreshMixedGroups();groupControls();wires();inspector();workspace.sync?.();',
            '    selection?.refresh(selected);refreshMixedGroups();groupControls();wires();inspector();workspace.sync?.();')
    replace(m,'            selected=n.id;selectedEdge=null;wires();document.querySelectorAll(".node").forEach(el=>el.classList.toggle("selected",el===e));inspector();',
            '''            if(!legacyReadOnly&&!selection.hit(n.id,ev))return;
            selected=n.id;selectedEdge=null;wires();selection.refresh(selected);inspector();''')
    replace(m,'const targets=g&&$("group-move").checked?graph.nodes.filter(v=>g.members.includes(v.id)):[n];',
            'const targets=selection.targets(n.id,g&&$("group-move").checked?graph.nodes.filter(v=>g.members.includes(v.id)):[n]);')
    replace(m,'targets.length>1?"移动分组 "+g.name:"移动 "+n.id',
            'targets.length>1?"移动 "+targets.length+" 个模块":"移动 "+n.id')
    replace(m,'            selectedLayoutGroup=target.id;selected=null;selectedEdge=null;first=null;groupControls();inspector();',
            '''            if(!selection.hit(g.owner,ev))return;
            selectedLayoutGroup=target.id;selected=g.members[0];selectedEdge=null;first=null;
            selection.refresh(selected);groupControls();inspector();
            if(ev.button!==0)return;''')
    replace(m,'positions=graph.nodes.filter(v=>target.members.includes(v.id)).map(',
            'positions=selection.targets(g.owner,graph.nodes.filter(v=>target.members.includes(v.id))).map(')
    replace(m,'    groupControls();updateHistoryButtons();return;', '''    if(selection.size()>1){selection.replace([n.id]);selection.paint();inspector();}
                    groupControls();updateHistoryButtons();return;''')
    replace(m,'''function inspector(){
    const n=lookup(selected);$("params").replaceChildren();''', 'function inspectModule(n){')
    replace(m,'    $("remove").disabled=!n||editingLocked();','''}
function inspector(){
    const n=lookup(selected);$("params").replaceChildren();
    const total=selection?.size()??0;
    if(total<=1)inspectModule(n);
    if(total>1){
        const title=document.createElement("strong"),tip=document.createElement("p");
        title.textContent="已选择 "+total+" 个模块";
        tip.textContent="拖动选区内任一模块一起移动。右键复制、剪切或删除，在空白处右键粘贴。";
        $("params").replaceChildren(title,tip);
    }
    $("remove").textContent=total>1?"删除所选 "+total+" 个模块":"删除所选模块";
    $("remove").disabled=!n||editingLocked();''')
    replace(m,'if(n.type==="Network1D"&&!legacyReadOnly){\n                selected=n.id;',
            'if(n.type==="Network1D"&&!legacyReadOnly){\n                selection.replace([n.id]);selection.paint();selected=n.id;')
    replace(m,'$("remove").onclick=()=>{if(!editingLocked()&&selected)removeModule(selected);};',
            '$("remove").onclick=()=>{if(!editingLocked()&&selected)selection.remove();};')
    replace(m,'    if(document.querySelector("dialog[open]")||editingLocked()||e.target?.closest?.("input,textarea,select,[contenteditable]"))return;',
            '    if(e.defaultPrevented||document.querySelector("dialog[open]")||editingLocked()||e.target?.closest?.("input,textarea,select,[contenteditable]"))return;')
    replace(m,'isDragging:()=>dragging,onChange:wires});','''isDragging:()=>dragging,onChange:wires});
selection=mountSelection({
    graph:()=>graph,layout:()=>layout,locked:editingLocked,status,point:canvasNavigation.point,
    rectangles:()=>nodeRectangles($("stage").getBoundingClientRect()),
    dragging(value){dragging=value;updateHistoryButtons();},
    pick(id){
        selected=id;selectedEdge=null;first=null;selectedLayoutGroup=null;
        for(const b of $("nodes").querySelectorAll(".port.active"))b.classList.remove("active");
        groupControls();wires();inspector();
    },
    commit(next,view,ids,label,trial){
        if(editingLocked())throw Error("当前工程正在运行或只读");
        restoreGraph(next,catalog);
        graphHistory.refreshCurrent(historyEntry());
        graph=next;layout=view;if(trial)drafts.set(graph,trial);
        treeSelection.clear();selectedLayoutGroup=null;selectedEdge=null;first=null;
        selection.replace(ids);selected=ids.values().next().value??null;
        invalidate(label);render();
    }
});''')
    # Preserve trial edits made since the last graph mutation, even if the
    # user's next operation cuts the module out of the current document.
    replace(static/"graph_history.js",'    return {reset,record,undo:', '''    function refreshCurrent(g){
        if(cursor<0)return;
        const item=snapshot(g,entries[cursor].label);
        bytes+=item.bytes-entries[cursor].bytes;entries[cursor]=item;
        while(cursor>0&&bytes>maxBytes){bytes-=entries.shift().bytes;cursor--;}
    }
    return {reset,record,refreshCurrent,undo:''')
    # Solver selection belongs to the same undo entry as geometry and trial drafts.
    replace(m,'zero:workspace.options.zero,trials:trialSnapshot(graph)', 'zero:workspace.options.zero,solver:workspace.options.solver,trials:trialSnapshot(graph)')
    replace(m,'zero:g.zero,trials:g.trials','zero:g.zero,solver:g.solver,trials:g.trials')
    replace(m,'workspace.options.zero=step.graph.zero;', 'workspace.options={zero:step.graph.zero,solver:step.graph.solver};')
    replace(m,'prior=JSON.stringify(workspace.options.zero);','prior=JSON.stringify(workspace.options.zero),priorTrials=JSON.stringify(trialSnapshot(graph));')
    replace(m,'        render();updateHistoryButtons();\n        status((direction===', '''        const draftChanged=priorTrials!==JSON.stringify(step.graph.trials);
        render();updateHistoryButtons();
        status((direction===''')
    replace(m,'；仅布局变化，保留原生结果。"', '；保留原生结果。"+(draftChanged?"已恢复独立试算条件。":"")')
    replace(m,'    update:(label)=>{invalidate(label);render();},inspect:inspector,', '''    checkpoint:label=>recordHistory(label),stopPlayback:stop,
    update:(label)=>{invalidate(label);render();},inspect:inspector,''')
    replace(m,'    const resetHistory=legacyReadOnly||readOnly;', '''    if(restored.fromEvidence)workspace.options={solver:"auto",zero:{}};
    const resetHistory=legacyReadOnly||readOnly;''')
    replace(m,'{graph:loaded.graph,layout:defaultLayout()}', '{graph:loaded.graph,layout:defaultLayout(),fromEvidence:true}')
    replace(m,'graph=JSON.parse(before);render();','graph=carryTrials(graph,JSON.parse(before));render();')
    # Set edited trials on the replacement graph before invalidate() records it.
    replace(m,'treeLab(n,graph.settings,catalog,post,(next,aliases,blood)=>{',
            'treeLab(n,graph.settings,catalog,post,(next,aliases,blood,trial)=>{')
    replace(m,'invalidate("编辑动脉树 "+n.id);', 'drafts.set(lookup(n.id),trial);invalidate("编辑动脉树 "+n.id);')
    replace(m,'},true,n,"model",canvasLinks(graph,n));','},true,n,"model",canvasLinks(graph,n),recordHistory);')
    replace(m,'apply:next=>{graph=carryTrials(graph,restoreGraph(next,catalog));first=null;', '''apply:(next,id,trial)=>{
        graph=carryTrials(graph,restoreGraph(next,catalog));first=null;
        drafts.set(id?lookup(id):graph,trial);''')
