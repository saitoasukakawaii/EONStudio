import {waveSuite} from "./wave_suite.js";
import {popout} from "./popout.js";
import {quickPlot} from "./quick_plot.js";
import {download} from "./tree_lab.js";
import {analyzeLocalWaves} from "./wave_analysis.js";

// Unlike cell probes, these are synchronous, axial means on output intervals.
// A P/Q-only run has no U channel. Label the fixed reference-area estimate.
export function openTreeWaves(id,body,columns,rows,ports,active){
    popout("tree-waves",()=>({id,body,columns,rows,ports,active}));
}

export function renderTreeWaves({id,body,columns,rows,ports,active}){
    const doc=document,$=key=>doc.getElementById(key);
    doc.title="波分析 · "+id;
    doc.body.innerHTML='<div class="study-title"><h1>1D 波分析</h1><button id="dismiss">关闭</button></div>'+
        '<div class="line"><label>测点 <select id="wave-port"></select></label>'+
        '<label>时段 <select id="wave-cycle"><option value="all">全部区间</option></select></label>'+
        '<label>局部波速 (m/s) <input type="number" step="any" min="0" id="wave-speed"></label>'+
        '<button id="wave-run">更新分析</button><button id="wave-export" disabled>导出 JSON</button></div>'+
        '<p id="wave-basis"></p><p role="status" id="wave-note"></p><section id="wave-figures"></section>';
    $("dismiss").onclick=()=>window.close();
    const port=$("wave-port"),speed=$("wave-speed"),period=body.config.solver.Period;
    const cycle=$("wave-cycle"),output=$("wave-figures"),save=$("wave-export"),note=$("wave-note");
    for(const p of ports)port.add(new Option(p.name+" · "+p.label+(p.end==="in"?" 入口":" 出口"),p.key));
    if(ports.some(p=>p.key===active))port.value=active;
    const count=Math.floor(body.duration/period+1e-9);
    if(count<=body.steps/3){
        for(let i=1;i<=count;i++)cycle.add(new Option("第 "+i+" 周期",i));
        if(count>0)cycle.value=String(count);
    }
    let input,estimate,velocitySource;
    function clear(){
        save.disabled=true;save.onclick=null;output.replaceChildren();note.textContent="";
    }
    function update(){
        clear();
        try{
            const n=Number(cycle.value);
            const samples=n?input.samples.filter(s=>s.t>=(n-1)*period&&s.t<n*period):input.samples;
            if(samples.length<3)throw Error("当前时段少于 3 个区间，请增加输出区间数。");
            const waveSpeed=speed.valueAsNumber;
            if(!(waveSpeed>0))throw Error("请填写该端口的局部波速。");
            const source=waveSpeed===estimate?"弹性壁在参考截面处的估计值":"用户输入";
            const r=analyzeLocalWaves({...input,samples},{waveSpeed,source,start:samples[0].t,end:samples.at(-1).t});
            r.time_convention="port_interval_means_at_midpoints";
            r.velocity_source=velocitySource;
            r.area_convention="reference_area_not_instantaneous";
            r.port=port.value;
            const title=port.selectedOptions[0].textContent+" · "+cycle.selectedOptions[0].textContent;
            const plot=(ylabel,rows,fields)=>({title,xlabel:"时间 (s)",ylabel,
                series:fields.map(([name,key])=>({name,p:rows.map(row=>[row.t,row[key]])}))});
            const p=plot("压力扰动 (Pa)",r.samples,[["总波","pressure_change_pa"],["前向波","forward_pressure_change_pa"],["后向波","backward_pressure_change_pa"]]);
            const w=plot("波强 dP·dU (W/m²)",r.intervals,[["净波强","intensity_net_w_m2"],["前向","intensity_forward_w_m2"],["后向","intensity_backward_w_m2"]]);
            const u=plot("速度扰动 (m/s)",r.samples,[["总波","velocity_change_m_s"],["前向波","forward_velocity_change_m_s"],["后向波","backward_velocity_change_m_s"]]);
            const rate=plot("归一化波强 (W/m²/s²)",r.intervals,[["净波强","rate_net_w_m2_s2"],["前向","rate_forward_w_m2_s2"],["后向","rate_backward_w_m2_s2"]]);
            quickPlot(output,p,w,u,rate);
            note.textContent=source+" · "+samples.length+" 个区间 · 以所选时段首样本为基准。双击曲线打开绘图编辑器。";
            save.disabled=false;
            save.onclick=()=>download(JSON.stringify(r),id+"-port-waves.json");
        }catch(e){note.textContent=e.message;}
    }
    port.onchange=()=>{
        const p=ports.find(x=>x.key===port.value),node=Number(p.name.slice(1));
        const inlet=p.end==="in",v=body.config.network.find(v=>v[inlet?"sn":"tn"]===node);
        const {rho,sigma}=body.config.blood,R=v.R0??(inlet?v.Rp:v.Rd),area=Math.PI*R**2;
        const P=columns.indexOf(p.name+"_Pa"),Q=columns.indexOf(p.name+"_m3_s"),U=columns.indexOf(p.name+"_m_s");
        if(P<0||Q<0||!(area>0)){clear();note.textContent="缺少该端口的压力、流量或参考半径。";return;}
        estimate=p.vein?NaN:Math.sqrt(v.E*v.h0/(2*rho*(1-sigma**2)*R));
        speed.value=Number.isFinite(estimate)?String(estimate):"";
        velocitySource=U>=0?"原生轴向速度 Q/A 的区间均值":"按区间平均流量与参考截面积 Q/A₀ 估算速度";
        $("wave-basis").textContent=velocitySource+"。局部恒定波速近似，未核验周期收敛。";
        input={mode:"1d-port",rho_kg_m3:rho,vessel:p.label,x_m:inlet?0:v.L,
            samples:rows.map(row=>({t:(row[0]+row[1])/2,pressure_pa:row[P],flow_m3_s:row[Q],
                velocity_m_s:U>=0?row[U]:row[Q]/area,area_m2:area}))};
        update();
    };
    speed.oninput=clear;speed.onchange=update;cycle.onchange=update;
    $("wave-run").onclick=update;
    port.onchange();
    waveSuite({id,body,columns,rows,ports});
}
