// Injected by the Windows host. No web messages, credentials or host objects.
(()=>{
    const selected=target=>{
        if(target?.type==="password")return "";
        if(target?.selectionStart!=null&&target.selectionEnd>target.selectionStart)
            return target.value.slice(target.selectionStart,target.selectionEnd).slice(0,12001);
        return window.getSelection()?.toString().slice(0,12001)??"";
    };
    window.studioSelected=()=>selected(document.activeElement);
    window.addEventListener("contextmenu",e=>{
        const target=e.composedPath()[0],el=target.closest?.("[data-node-id],.drawflow-node,.studio-tree .artery-grid tr,.studio-tree #load-body,.topo-stage [data-vessel]");
        const zero=el?.classList.contains("drawflow-node");
        const id=zero?el.id.slice(5):el?.dataset.nodeId;
        const n=zero?window.studioZeroNode?.(id):el?.studioNode?.();
        let text=selected(target);
        const key=crypto.randomUUID();
        const ctx={key,text,edit:el?.studioEdit,remove:el?.studioRemove};
        const group=window.studioBatchFor?.(target,e.clientX,e.clientY);
        if(group){
            Object.assign(ctx,group);
            if(group.count>1)delete ctx.edit;
        }else if(n&&id)ctx.remove=window.studioDeleteFor?.(el);
        if(!text.trim()&&n&&target.type!=="password"){
            const vessel=n.params?.config?.network?.find(v=>v.label===document.getElementById("tree-vessel")?.value)
                ??n.params?.config?.network?.[0];
            const values=vessel??n.params??n;
            const label=[id,n.name,n.type,vessel?.label].filter(Boolean).join(" · ");
            const inputs=window.studioInputs?.(n,values);
            ctx.text=label+"\n"+JSON.stringify(values)+(inputs?.length?"\n求解器参数（工程原单位） "+JSON.stringify(inputs):"");
            if(id&&window.studioParameter){
                const snapshot=JSON.stringify(n);
                ctx.label=label;
                ctx.apply=change=>window.studioParameter(id,vessel?.label,snapshot,change);
            }
        }
        ctx.text=ctx.text.slice(0,12001);
        window.studioContext=ctx;
        if(el||group)e.stopImmediatePropagation();
    },true);
})();
