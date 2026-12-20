import {plotView} from "./unit_system.js";
import {add,preview} from "./studio_results.js";

export function quickPlot(out,...specs){
    const box=add(out,"div");box.className="quick-plot";
    const list=add(box,"select");list.setAttribute("aria-label","预览物理量");
    const channel=add(box,"select");channel.setAttribute("aria-label","预览曲线");
    specs.forEach((spec,i)=>list.add(new Option(spec.title+" · "+spec.ylabel,i)));
    const open=add(box,"button","双击图形或点此进入后处理");
    open.type="button";
    const canvas=add(box,"canvas"),legend=add(box,"div");
    canvas.width=900;canvas.height=400;canvas.style.cssText="display:block;width:100%;max-width:760px";
    list.onchange=()=>{
        const spec=plotView(specs[list.value]);
        channel.replaceChildren(new Option("全部曲线","all"));
        spec.series.forEach((s,i)=>channel.add(new Option(s.name,i)));
        if(spec.series.length>8)channel.value="0";
        channel.onchange=()=>preview(canvas,legend,channel.value==="all"?spec:{...spec,series:[spec.series[channel.value]]});
        channel.onchange();
    };
    box.refreshUnits=()=>{
        specs.forEach((s,i)=>list.options[i].textContent=s.title+" · "+plotView({...s,series:[]}).ylabel);
        const old=channel.value;list.onchange();
        if(old){channel.value=old;channel.onchange();}
    };
    open.onclick=()=>canvas.ondblclick();
    box.refreshUnits();
}
