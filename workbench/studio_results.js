import {openFigure} from "./research_plot.js";

export function add(root,tag,text){
    const e=document.createElement(tag);
    if(text!=null)e.textContent=text;
    root.append(e);
    return e;
}
export function download(name,text){
    const a=document.createElement("a");
    a.download=name;a.href=URL.createObjectURL(new Blob([text],{type:"text/plain;charset=utf-8"}));
    a.click();setTimeout(()=>URL.revokeObjectURL(a.href),30000);
}
export async function run(body){
    const response=await fetch("/api/studio/research",{method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify(body)});
    const data=await response.json();
    if(!response.ok)throw Error(data.error||"分析失败");
    return data;
}
function graphs(result){
    const specs=result.Plots.map(plot=>({
        title:plot.Name,xlabel:plot.XLabel,ylabel:plot.YLabel,
        series:[plot.Y,plot.Z].filter(Boolean).map((y,i)=>({
            name:plot.Legend.split("/")[i].trim(),p:y.map((v,j)=>[plot.X[j],v])
        }))
    }));
    if(result.Region?.paths.length){
        specs.unshift({title:"RC 联合等值线",xlabel:"R (mmHg·s/mL)",ylabel:"C (mL/mmHg)",
            series:result.Region.paths.map((p,i)=>({name:(p.closed?"闭合":"开放")+"边界 "+(i+1),p:p.vertices}))});
    }
    const csv=name=>result.Files[name].trim().split(/\r?\n/).slice(1).map(line=>line.split(",").map(v=>v===""?null:Number(v)));
    if(result.Files["model.csv"]){
        const model=csv("model.csv");
        for(const [title,unit,offset] of [["三点压力","Pressure (Pa)",1],["三点流量","Flow (m³/s)",4]]){
            if(model[0].length<=offset)continue;
            const series=[];
            for(const file of ["model.csv","reference.csv"]){
                if(!result.Files[file])continue;
                const rows=csv(file);
                ["近端","中段","远端"].forEach((name,i)=>series.push({
                    name:name+(file==="reference.csv"?" · 参考":""),p:rows.map(r=>[r[0],r[offset+i]])}));
            }
            specs.push({title,xlabel:"Time (s)",ylabel:unit,series});
        }
    }
    if(result.Files["flux.csv"]){
        const rows=csv("flux.csv");
        specs.push({title:"机械功率通量",xlabel:"Time (s)",ylabel:"Power (W)",series:["近端","远端","差值"].map(
            (name,i)=>({name,p:rows.map(r=>[r[0],r[i+1]])}))});
    }
    if(result.Files["stenosis.csv"]){
        const rows=csv("stenosis.csv");
        specs.unshift({title:"狭窄压降与输入压差",xlabel:"Time (s)",ylabel:"Pressure drop (Pa)",
            series:["黏性项","分离项","准稳态总压降","输入压差"].map((name,i)=>({name,p:rows.map(r=>[r[0],r[i+2]])}))});
        specs.push({title:"准稳态耗散功率",xlabel:"Time (s)",ylabel:"Power (W)",
            series:[{name:"耗散",p:rows.map(r=>[r[0],r[6]])}]});
    }
    if(result.Files["scattering.csv"]){
        const rows=csv("scattering.csv");
        for(const [title,i] of [["带载散射幅值",1],["对称假设下的散射幅值",5]]){
            const series=["|R|","|T|"].map((name,j)=>{
                const k=i+2*j;
                return {name,discrete:true,p:rows.filter(r=>r[k]!=null&&r[k+1]!=null).map(r=>[r[0],Math.hypot(r[k],r[k+1])])};
            }).filter(s=>s.p.length);
            if(series.length)specs.push({title,series,xlabel:"Frequency (Hz)",ylabel:"Magnitude"});
        }
    }
    return specs;
}
export function preview(canvas,legend,spec){
    canvas.title="双击打开后处理绘图";
    canvas.style.cursor="zoom-in";
    canvas.ondblclick=()=>openFigure(spec);
    const g=canvas.getContext("2d"),colors=["#006d72","#bd521d","#3266ba","#764392","#907220","#942e54"];
    g.clearRect(0,0,900,400);
    let xmin=Infinity,xmax=-Infinity,ymin=Infinity,ymax=-Infinity;
    for(const s of spec.series)for(const [x,y] of s.p){
        xmin=Math.min(xmin,x);xmax=Math.max(xmax,x);ymin=Math.min(ymin,y);ymax=Math.max(ymax,y);
    }
    if(xmax===xmin){xmax+=.5;xmin-=.5;}
    if(ymax===ymin){ymax+=.5;ymin-=.5;}
    g.font='18px "Segoe UI",sans-serif';g.fillStyle="#3c5369";g.fillText(spec.ylabel,8,24);
    g.textAlign="center";g.fillText(spec.xlabel,480,394);
    for(let i=0;i<=4;i++){
        g.strokeStyle="#d8e5eb";g.lineWidth=1;g.beginPath();g.moveTo(115,330-70*i);g.lineTo(845,330-70*i);g.stroke();
        g.textAlign="right";g.fillText(+(ymin+(ymax-ymin)*i/4).toPrecision(5),105,336-70*i);
        g.textAlign="center";g.fillText(+(xmin+(xmax-xmin)*i/4).toPrecision(5),115+i*182.5,360);
    }
    legend.replaceChildren();
    spec.series.forEach(({p,name,discrete},i)=>{
        g.strokeStyle=g.fillStyle=colors[i%colors.length];g.lineWidth=2.6;g.beginPath();
        add(legend,"span"," ● "+name+"　").style.color=g.fillStyle;
        for(const [x,y] of p){
            const u=115+730*(x-xmin)/(xmax-xmin),v=330-280*(y-ymin)/(ymax-ymin);
            if(discrete||p.length===1)g.fillRect(u-3,v-3,6,6);else g.lineTo(u,v);
        }
        g.stroke();
    });
}
export function display(root,result){
    add(root,"h3",result.Summary);
    const region=result.Region;
    if(region){
        const clipped=region.components.some(g=>g.touches_grid_edge);
        add(root,"p","EONOpt · "+region.rounds.length+" 轮加密，新增 "+region.added_points.length+" 点。"+
            "终止原因 "+({round_limit:'达到轮数上限',point_limit:'达到点数上限',width_reached:'达到目标宽度',precision_limit:'达到数值精度限制',no_resolved_crossing:'无有效交点'}[region.stop_reason]||region.stop_reason)+"，歧义网格 "+region.ambiguous_cells.length+" 个。"+
            (clipped?"等值区接触搜索边界，请扩大范围或检查参数上限。":"")+
            (!region.paths.length?"当前网格内未找到等值线。":""));
    }
    const specs=graphs(result);
    if(specs.length){
        const choice=add(root,"select");choice.setAttribute("aria-label","结果曲线");
        specs.forEach((spec,i)=>choice.add(new Option(spec.title,i)));
        const launch=add(root,"button","科研绘图与导出");launch.type="button";
        const canvas=add(root,"canvas");canvas.width=900;canvas.height=400;canvas.style.width="100%";
        const key=add(root,"p");
        choice.onchange=()=>preview(canvas,key,specs[choice.value]);choice.onchange();
        launch.onclick=()=>openFigure(specs[choice.value]);
    }
    if(result.Files["errors.csv"]){
        add(root,"h3","与参考波形的相对误差 (%)");
        const table=add(root,"table");
        const head=table.createTHead().insertRow(),body=table.createTBody();
        for(const label of ["通道","均方根","最大绝对值","收缩期","舒张期"])add(head,"th",label);
        const labels=["近端压力","中段压力","远端压力","近端流量","中段流量","远端流量"];
        result.Files["errors.csv"].trim().split(/\r?\n/).slice(1).forEach((line,i)=>{
            const row=body.insertRow();row.insertCell().textContent=labels[i];
            for(const n of line.split(",").slice(1))row.insertCell().textContent=n===""?"—":+(Number(n)*100).toPrecision(4);
        });
        add(root,"p","压力按各时刻参考压力归一化，流量按峰值参考流量归一化。极值误差保留正负号。");
    }
    if(result.Files["scattering.csv"])add(root,"p","频谱只绘制有效频点，空值不补零。带载反射包含远端回波。");
    add(root,"h3","原始数据与设置");
    for(const [name,content] of Object.entries(result.Files)){
        const b=add(root,"button",name);b.type="button";b.onclick=()=>download(name,content);
    }
}
