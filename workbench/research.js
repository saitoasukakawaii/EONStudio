import {add,display,run} from "./studio_results.js";
import {header,waveInputs,settings} from "./lesion_probes.js";

const $=id=>document.getElementById(id);
const mode=new URLSearchParams(location.search).get("mode")||"zero";
const cuff=mode==="zero"||mode==="one";
const title={zero:"袖带加压",one:"袖带加压",micro:"配对微循环",fit:"RC 联合反演",wave:"病变三点波分析"}[mode];
$("title").textContent=title;document.title=title+" · EON Studio";
document.querySelector('#labs a[href="?mode='+(cuff?"zero":mode)+'"]')?.setAttribute("aria-current","page");

const fields=$("inputs"),out=$("results"),status=$("status");
function choice(text,name,options){
    const el=add(add(fields,"label",text),"select");el.name=name;
    for(const [k,v] of Object.entries(options))el.add(new Option(v,k));
    return el;
}
function numeric(text,name,value,min,max){
    const label=add(fields,"label",text);label.className="half";
    const input=add(label,"input");input.name=name;input.type="number";input.step="any";
    input.required=true;input.value=value;input.min=min;input.max=max;
    return input;
}
function file(text,id){
    const el=add(add(fields,"label",text),"input");el.type="file";el.accept=".csv";el.id=id;
}
async function read(id){
    const f=$(id)?.files[0];
    if(!f)return null;
    if(f.size>950000)throw Error("CSV 文件过大，单次请求需小于 1 MiB");
    return await f.text();
}
let demo=false;
if(cuff){
    const dim=choice("模型","dim",{zero:"0D · 受压腔室",one:"1D · 分段血管",pair:"同一时程 · 0D 和 1D 分别运行"});
    dim.value=mode;
    const site=choice("袖带位置","site",{arm:"上臂 · 肱动脉",wrist:"腕部 · 桡、尺动脉"});
    const line=add(fields,"pre");
    numeric("指令峰值 (mmHg)","peak",150,50,180);
    const air=numeric("参考气量 (mL)","air_ml",180,10,500);
    numeric("开始时刻 (s)","start_s",1,0,8);numeric("充气时长 (s)","inflate_s",2,.1,8);
    numeric("平台时长 (s)","hold_s",1,0,8);numeric("放气时长 (s)","deflate_s",3,.1,8);
    const segments=["肱动脉","桡动脉","尺动脉"].map((s,i)=>numeric(s+"传压系数",["brachial","radial","ulnar"][i],i===2?.85:1,.01,1));
    site.onchange=()=>{
        const arm=site.value==="arm";
        air.value=arm?180:70;
        line.textContent=arm?"上游 → 受压肱动脉 → 下游":"桡动脉与尺动脉并联，共用一个气囊";
        segments.forEach((e,i)=>{e.disabled=e.parentNode.hidden=(i===0)!==arm;});
    };site.onchange();
    add(fields,"p","Pₜₘ = P内 − P外。传压系数控制袖带作用于各段的最大比例。实验共 8 s，含开始延迟。两种模板边界及几何不同，结果用于对照，不能视为等价模型验证。");
}else if(mode==="fit"){
    choice("输入来源","source",{demo:"合成示例 · R = 1.2，C = 1.8",csv:"导入观测 CSV"}).onchange=e=>{
        $("model").parentNode.hidden=e.target.value==="demo";
    };
    file("观测数据","model");$("model").parentNode.hidden=true;
    add(fields,"pre","time_s,pressure_mmhg,flow_ml_s\n5–2000 点，时间严格递增");
    add(fields,"p","C dP/dt = Q − P/R。以首个观测压力为初值，流量分段保持常值。阻力 R ∈ [0.2, 3] mmHg·s/mL，顺应性 C ∈ [0.3, 5] mL/mmHg。");
    numeric("压力标准差 σ (mmHg)","sigma",2,.0001,1000);
    numeric("Δχ² 等值线阈值","cutoff",5.99,.001,1000);
    numeric("中心两侧范围 (%)","span",5,.1,90);
    add(fields,"p","以最优解为中心，按给定独立等方差噪声计算加权残差平方和增量。最多加密 3 轮、增加 1400 点。等值线仅作局部诊断。");
}else if(mode==="micro"){
    add(fields,"pre","动脉树 → 微循环床 → 静脉树");
    add(fields,"p","运行 1D 配对小血管树模板，检查动静脉端压力、流入与回流、血量和单步守恒残差。采用随包 pairedTree.yaml，静脉回流以返回为正。");
}else if(mode==="wave"){
    file("单周期 CSV · s、Pa、m³/s","model");
    file("参考周期 CSV（可选，同网格）","reference");
    add(fields,"pre",header+"\n仅压力可省略末三列。单周期 5–4096 点，均匀采样，剔除重复末端。");
    const sample=add(fields,"button","使用合成波形");sample.type="button";
    sample.onclick=()=>{
        demo=!demo;$("model").value="";$("model").disabled=demo;
        sample.textContent=demo?"合成波形已选 · 切回导入":"使用合成波形";
        fields.dispatchEvent(new Event("input",{bubbles:true}));
    };
    waveInputs(fields);
}
function waveform(){
    return [header,...Array.from({length:128},(_,i)=>{
        const u=Math.cos(Math.PI*i/64),q=1e-5+u*1e-6;
        return [i/128,10000+500*u,9500+400*u,9000+200*u,q,q,q].join(",");
    })].join("\n");
}
fields.oninput=()=>{out.replaceChildren();status.className="";status.textContent="输入已更新，请运行分析。";};
$("study").onsubmit=async e=>{
    e.preventDefault();out.replaceChildren();status.className="";status.textContent="正在调用本机原生程序…";
    const body=settings(fields);
    fields.disabled=$("submit").disabled=true;
    try{
        if(mode==="wave"||body.source==="csv"){
            body.model=demo?waveform():await read("model");
            if(!body.model)throw Error("请先选择 CSV 数据");
            if(mode==="wave"){body.reference=await read("reference");body.source=demo?"demo":"csv";}
        }
        const kinds=cuff?(body.dim==="pair"?["zero","one"]:[body.dim]).map(d=>d+"-"+body.site):[mode];
        const curves=[];
        for(const kind of kinds){
            const result=await run({...body,kind});
            const name=kind.startsWith("zero")?"0D":"1D";
            if(cuff){
                result.Summary=name+" · "+result.Summary;
                const {X,Y}=result.Plots[0];
                curves.push({name,p:X.map((x,i)=>[x,Y[i]])});
            }
            display(out,result);
        }
        if(curves.length===2){
            const b=add(out,"button","叠加 0D 与 1D 实际袖带压力");b.type="button";out.prepend(b);
            b.onclick=async()=>{const {openFigure}=await import("./research_plot.js");
                openFigure({title:"袖带压力对比",xlabel:"Time (s)",ylabel:"Pressure (mmHg)",series:curves});};
        }
        status.textContent=(demo?"合成波形 · ":"")+"分析完成";
    }catch(error){
        status.className="error";status.textContent=(out.childElementCount?"已保留前一项结果。":"")+error.message;
    }finally{fields.disabled=$("submit").disabled=false;}
};
