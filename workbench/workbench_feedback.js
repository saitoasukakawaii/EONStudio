import {resultBudget} from "./result_reader.js";

const $=id=>document.getElementById(id);
const MiB=1024*1024,bytesPerRecord=112;
// Match the transient native sampler: initial state, every stride, final state.
// CSV size is illustrative only. Label length and printed precision vary.
export function forecast(graph){
    const {periodic,duration_s:t,macro_dt_s:dt,field_stride:stride}=graph.settings;
    if(periodic||!(t>0&&dt>0&&Number.isInteger(stride)&&stride>0))return null;
    let cells=0;
    for(const n of graph.nodes){
        if(n.type==="Network1D")for(const v of n.params.config.network)cells+=v.M;
        else if(n.type.endsWith("1D"))cells+=n.params.M;
    }
    if(!Number.isSafeInteger(cells)||!cells)return null;
    const windows=Math.ceil(t/dt),frames=1+Math.ceil(windows/stride),rows=frames*cells;
    if(!Number.isSafeInteger(rows))return null;
    const bytes=rows*bytesPerRecord;
    // Leave half the native budget for lumped channels and interface records.
    const target=Math.floor(resultBudget/2/(bytesPerRecord*cells))-1;
    const suggested=target>0?Math.ceil(windows/target):null;
    return {windows,frames,rows,bytes,suggested,spacing:t*Math.min(stride,windows)/windows};
}

const names={hr:"心率 (bpm)",rho:"血液密度",mu:"动力黏度",duration_s:"模拟时长 (s)",
    macro_dt_s:"宏步上限 (s)",max_0d_dt_s:"0D 步长上限 (s)",cfl:"CFL 数",initial_pressure_pa:"初始压力",
    integrator:"积分方法",field_stride:"场输出间隔（宏步）",phases:"每周期相位数",max_cycles:"最多周期数",
    consecutive:"连续达标周期",relative:"相对容差",pressure_abs_pa:"压力容差 (Pa)",flow_abs_m3_s:"流量容差 (m³/s)",
    area_abs_m2:"面积容差 (m²)",volume_abs_m3:"容积容差 (m³)"};
export function settingsFeedback(box,getGraph,locked){
    for(const input of box.querySelectorAll("[data-setting]")){
        const key=input.dataset.setting,label=input.closest("label");
        if(!names[key]||!label)continue;
        const unit=input.dataset.displayUnit;
        label.firstChild.textContent=names[key]+(unit?" ("+unit+")":"");
        label.title=[key,label.title].filter(Boolean).join(" · ");
    }
    const jump=$("output-warning");
    const field=box.querySelector('[data-setting="field_stride"]');
    if(!field)return;
    const note=document.createElement("section");
    note.id="output-estimate";
    note.innerHTML=`<strong>预计输出</strong><div role="status"></div><small></small><button type="button" hidden></button>`;
    const button=note.querySelector("button");
    box.prepend(note);
    function refresh(){
        const info=forecast(getGraph());
        note.hidden=!info;
        if(!info)return;
        const {windows,frames,rows,bytes,suggested,spacing}=info;
        note.querySelector("div").textContent=frames.toLocaleString("zh-CN")+" 帧 · "+rows.toLocaleString("zh-CN")+" 条血管场记录";
        const warning=bytes>=resultBudget/2||windows>100000;
        note.classList.toggle("warning",warning);
        jump.hidden=!warning;
        jump.onclick=()=>{note.scrollIntoView({block:"center"});field.focus({preventScroll:true});};
        const amount=bytes<MiB?Math.ceil(bytes/1024)+" KiB":(bytes/MiB).toFixed(1)+" MiB";
        note.querySelector("small").textContent="帧间隔约 "+Number((spacing*1000).toPrecision(5))+" ms，场文件约 "+amount+
            "。"+(windows>100000?"宏步超过 10 万，请缩短时长或调整宏步。":warning?"另有集总和接口数据，总上限 64 MiB。增大间隔会降低采样率。":"不含集总和接口文件。");
        note.title="按每条场记录约 112 字节估算，含首尾帧。间隔只影响采样，末段可能更短。";
        button.hidden=!(warning&&windows<=100000&&suggested>Number(field.value)&&suggested<=100000);
        button.disabled=!!locked();
        button.textContent="改为每 "+suggested+" 个宏步输出";
        button.onclick=()=>{
            if(locked()||!field.isConnected)return;
            field.value=suggested;
            field.dispatchEvent(new Event("change",{bubbles:true}));
        };
    }
    // Field handlers validate and commit first. Rebinding a new inspector releases this one.
    box.onchange=refresh;
    refresh();
}

export function mountResults(stopPlayback){
    const footer=$("status").parentElement;
    const chart=$("plot"),joint=$("joint-profile"),plots=$("plot-controls"),periodic=$("periodic-controls");
    const note=footer.querySelector(":scope > p:last-child");
    const header=document.createElement("div");
    header.id="result-actions";
    header.innerHTML=`<button id="result-toggle" aria-controls="result-panel" aria-expanded="true">收起结果</button>
        <button id="result-expand" aria-pressed="false">放大</button>
        <button id="result-waves">波分析</button>
        <button id="result-more" aria-expanded="false" aria-controls="result-details">诊断与导出</button>`;
    const panel=document.createElement("section");
    panel.id="result-panel";panel.setAttribute("aria-label","耦合结果");
    const view=document.createElement("div");view.id="result-view";
    const controls=document.createElement("div");controls.id="result-channels";
    const details=document.createElement("div");details.id="result-details";
    const plotBox=document.createElement("div");plotBox.id="result-graph";
    // Preserve upstream controls, IDs, bound events and the native SVG editor.
    const grid=document.createElement("div");grid.id="field-options";
    grid.append(...["vessel","quantity","mode","cell","frame"].map(k=>$(k).closest("label")),$("play"));
    const hint=document.createElement("p");hint.id="field-hint";hint.setAttribute("role","status");
    grid.querySelector("#cell").setAttribute("aria-describedby",hint.id);
    controls.append(grid,hint,periodic);
    plotBox.append(chart,joint);
    view.append(controls,plotBox);
    details.append(plots,$("probe-workbench"),$("links"),$("coupling-audit"),$("native-monitor"),$("run-archive"));
    if(note)details.append(note);
    panel.append(view,details);
    footer.prepend(header);
    footer.append(panel);
    const toggle=$("result-toggle"),expand=$("result-expand"),more=$("result-more");
    function expanded(yes){
        footer.classList.toggle("large-results",yes);
        expand.textContent=yes?"还原":"放大";
        expand.setAttribute("aria-pressed",String(yes));
    }
    function visible(show){
        if(!show){expanded(false);stopPlayback();}
        panel.hidden=!show;
        toggle.textContent=show?"收起结果":"查看结果";
        toggle.setAttribute("aria-expanded",String(show));
        expand.hidden=!show;
        if(show)for(const graph of [chart,$("pressure-profile"),$("flow-profile")])
            if(graph.firstChild&&graph.getClientRects().length&&graph.needsRefresh)graph.refreshUnits?.();
    }
    function diagnostic(show){
        if(show&&panel.hidden)visible(true);
        if(show)stopPlayback();
        details.hidden=!show;
        more.setAttribute("aria-expanded",String(show));
        more.textContent=show?"返回预览":"诊断与导出";
        panel.scrollTop=show?details.offsetTop:0;
    }
    let lastMode;
    function update(){
        const mode=(!plots.hidden?"trace":!periodic.hidden?"periodic":"empty");
        if(lastMode===mode)return;
        lastMode=mode;
        const ready=!plots.hidden||!periodic.hidden;
        view.hidden=!ready;
        footer.classList.toggle("has-results",ready);
        header.hidden=!ready;
        grid.hidden=plots.hidden;
        hint.hidden=plots.hidden;
        if(ready){
            controls.scrollTop=0;
            visible(true);diagnostic(false);
        }else{
            expanded(false);panel.hidden=false;details.hidden=false;
            panel.scrollTop=0;
        }
    }
    toggle.onclick=()=>visible(panel.hidden);
    expand.onclick=()=>expanded(!footer.classList.contains("large-results"));
    for(const id of ["show-interface","exchange-plot","show-lumped","show-pv"]){
        $(id).addEventListener("click",()=>{if(!$(id).disabled&&chart.firstChild)diagnostic(false);});
    }
    more.onclick=()=>diagnostic(details.hidden);
    $("result-waves").onclick=()=>window.studioOpenWaveAnalysis?.();
    $("run-archive-open").addEventListener("click",()=>{
        if(!header.hidden)diagnostic(true);
        $("run-archive").scrollIntoView({block:"nearest"});
    });
    document.addEventListener("keydown",e=>{
        if(e.key==="Escape"&&!document.querySelector("dialog[open]")&&footer.classList.contains("large-results"))expanded(false);
    });
    // Validation text must stay in view even on a short laptop screen.
    new MutationObserver(()=>{if(hint.textContent)controls.scrollTop=controls.scrollHeight;})
        .observe(hint,{childList:true});
    const observer=new MutationObserver(update);
    for(const el of [plots,periodic])observer.observe(el,{attributes:true,attributeFilter:["hidden"]});
    update();
}
