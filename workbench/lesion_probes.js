import {compareProbes} from "./probe_workbench.js";
import {add,download,run,display} from "./studio_results.js";

export const header="t,prox_p,mid_p,dist_p,prox_q,mid_q,dist_q";
export function waveInputs(root){
    root.insertAdjacentHTML("beforeend",`
    <label class="half">两端参考面积 (mm²)<input name="area" type="number" value="20" min=".001" step="any" required></label>
    <label class="half">密度 (kg/m³)<input name="rho" type="number" value="1060" min="500" max="2000" required></label>
    <label><input type="checkbox" name="spectrum" checked> 分解带载反射与透射频谱</label>
    <label class="half">共同波速 (m/s)<input name="speed" type="number" step="any" value="5" required></label>
    <label class="half">谐波数<input name="bins" type="number" min="1" max="128" value="8" required></label>
    <label class="half">相对幅值阈值<input name="floor" type="number" step="any" value="0.0001" required></label>
    <label class="half">计时误差上限 (ms)<input name="timing" type="number" step="any" min="0" value="0" required></label>
    <label><input type="checkbox" name="symmetric"> 假设系统线性、互易且镜像对称，估计对称散射</label>
    <p>仅在两端面积相同且固定时估算机械功率。平均功率差只有在无分支、周期稳定且平均流量平衡时才能解释为耗散。频谱需共同波速。请核实预填假设。</p>`);
}
export function settings(root){
    return Object.fromEntries([...root.querySelectorAll("input[name],select[name]")].filter(e=>!e.disabled)
        .map(e=>[e.name,e.type==="checkbox"?e.checked:e.type==="number"?e.valueAsNumber:e.value]));
}
export function bindProbes(data){
    const get=id=>document.getElementById(id)??window.studioStudyElement?.(id);
    get("lesion-workbench")?.remove();
    if(!data)return;
    const points=[];
    for(const g of data.groups.values())if(g.source==="1d")for(const loc of g.locations.values()){
        if(loc.channels.has("pressure_pa")&&loc.channels.has("flow_m3_s"))
            points.push({group:g.id,cell:loc.cell,name:g.name+" · 域 "+g.domain+" / "+loc.cell+" ("+loc.x+" m)"});
    }
    if(points.length<3)return;
    const panel=document.createElement("details");panel.id="lesion-workbench";
    get("wave-workbench").before(panel);
    add(panel,"summary","病变三点波分析 · 原生 1D 探针");
    if(data.converged===false){add(panel,"p","周期未收敛，仅可诊断，暂不进行三点分析。");return;}
    add(panel,"p","按血流方向选择同一路径上三个不同测点。只取一个均匀采样的完整周期，右端点不计入。不插值、不平移。");
    const form=add(panel,"form"),fields=add(form,"fieldset");fields.className="probe-toolbar";
    const selects=["近端","病变中段","远端"].map(label=>{
        const sel=add(add(fields,"label",label),"select");
        sel.add(new Option("选择位置",""));sel.required=true;
        points.forEach((p,i)=>sel.add(new Option(p.name,i)));
        return sel;
    });
    const bounds=["开始 (s)","结束 (s)"].map(name=>{
        const e=add(add(fields,"label",name),"input");e.type="number";e.step="any";e.required=true;return e;
    });
    waveInputs(fields);
    const save=add(fields,"button","导出三点 CSV");save.type="button";
    add(fields,"button","分析所选周期");
    const msg=add(panel,"p"),out=add(panel,"div");
    function extract(){
        const probes=selects.map(s=>points[s.value]);
        const p=compareProbes(data,probes,"pressure_pa").series,q=compareProbes(data,probes,"flow_m3_s").series;
        const [start,end]=bounds.map(e=>e.valueAsNumber);
        const rows=p[0].rows;
        if(!(end>start&&start>=rows[0].t&&end<=rows.at(-1).t+(rows[1].t-rows[0].t)*1.000001))
            throw Error("请检查所选周期与记录时间范围。");
        const lines=[header];
        rows.forEach(({t},i)=>{
            if(t<start||t>=end)return;
            const values=[...p,...q].map(s=>{
                if(s.rows.length!==rows.length||s.rows[i]?.t!==t)throw Error("压力与流量时间网格不一致");
                return s.rows[i].value_si;
            });
            lines.push([t,...values].join(","));
        });
        if(lines.length<6||lines.length>4097)throw Error("所选周期需 5–4096 个采样点。");
        return lines.join("\n");
    }
    form.oninput=()=>{out.replaceChildren();msg.textContent="";};
    save.onclick=()=>{if(form.reportValidity())try{download("probes.csv",extract());}catch(e){msg.textContent=e.message;}};
    form.onsubmit=async e=>{
        e.preventDefault();out.replaceChildren();
        try{
            const body={kind:"wave",model:extract(),...settings(fields),job:String(data.id),
                probes:JSON.stringify(selects.map(s=>points[s.value].name)),start:bounds[0].valueAsNumber,end:bounds[1].valueAsNumber};
            fields.disabled=true;msg.textContent="正在分析…";
            const result=await run(body);
            if(panel.isConnected){display(out,result);msg.textContent="分析完成";}
        }catch(e){msg.textContent=e.message;}finally{fields.disabled=false;}
    };
}
