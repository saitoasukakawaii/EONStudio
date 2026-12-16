import {add,display,run} from "./studio_results.js";
import {header,waveInputs,settings} from "./lesion_probes.js";

export function mountResearch(root,mode){
const $=id=>root.getElementById(id);
const cuff=mode==="zero"||mode==="one";
const title={branch:"袖带与下游分叉响应","heart-loss":"心脏与狭窄闭环 · 55 段动脉",zero:"袖带加压",one:"袖带加压",micro:"配对微循环",fit:"RC 联合反演",periodic:"病变与正常管段对照 · 1D–0D RCR",wave:"病变三点波分析"}[mode];
$("title").textContent=title;
if(root===document)document.title=title+" · EON Studio";
root.querySelector('#labs a[href="?mode='+(cuff?"zero":mode)+'"]')?.setAttribute("aria-current","page");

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
function lossInputs(){
    add(fields,"p","ΔP = aQ + bQ|Q|。狭窄程度按面积减少量计算，直径减半对应面积损失 75%。Kt 是分离损失系数。");
    numeric("等效长度 (mm)","lossLength",48,.1,177);
    numeric("面积损失 (%)","lossPercent",75,0,99);
    numeric("黏度 (mPa·s)","viscosity",4,.1,20);
    numeric("分离损失系数 Kt","kt",1.52,0,10);
}
let demo=false;
if(cuff){
    const models={zero:"0D · 受压腔室",one:"1D · 分段血管本构",pair:"同一时程 · 0D 和 1D 分别运行"};
    const dim=choice("模型","dim",root===document?models:{[mode]:models[mode],pair:models.pair});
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
    add(fields,"p","1D 同时输出受压段监测和节点黎曼求解记录。窗内径向速度峰值描述截面运动，不是声音信号。");
}else if(mode==="branch"){
    add(fields,"pre","上游 → 袖带段 → 出口 3 → 直管 100 mm → 分叉 4 → 桡、尺动脉");
    add(fields,"p","分别运行正常传压和零传压的 4 s 合成实验。第 1 秒开始充气，0.25 s 内升至 180 mmHg。对照总压仅在共同时间范围内线性插值。");
    numeric("总压差阈值 (Pa)","threshold",10,.001,100000);
    add(fields,"p","统计 1–1.25 s 内绝对总压差首次达到阈值的时间。曲线为加压组，原始文件含两组记录。响应时差依赖阈值、网格与采样，不能据此判定激波传播或柯氏音。");
}else if(mode==="heart-loss"){
    add(fields,"pre","0D 心脏 ⇄ 55 段动脉 · 第 5 段入口狭窄 ⇄ 末端负载");
    add(fields,"p","心脏与血管共同决定流量，狭窄压降实时反馈到节点。计算 20 拍，显示末拍。局部小扰动反射、透射系数不含网络回波。");
    numeric("末端总阻力倍数","scale",1,1,1.5);
    lossInputs();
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
}else if(mode==="periodic"){
    const preset=choice("对照模板","preset",{cca:"颈动脉尺度 · 狭窄",aaa:"腹主动脉尺度 · 动脉瘤"});
    const shape=add(fields,"canvas");shape.width=720;shape.height=144;shape.style.width="100%";
    const note=add(fields,"p");
    const ratio=numeric("中心 / 正常面积 (%)","ratio",25,10,600);
    const length=numeric("病变长度 (mm)","length",48,5,300);
    const rp=numeric("Rp (mmHg·s/mL)","rp",1.8658,.001,100);
    const rd=numeric("Rd (mmHg·s/mL)","rd",14.0239,.001,200);
    const compliance=numeric("C (mL/mmHg)","compliance",.0234,.0001,10);
    const mean=numeric("合成平均流量 (mL/s)","mean",6,.01,1000);
    const period=numeric("合成周期 (s)","period",1.1,.25,3);
    file("自定义入口 CSV（可选，t,q_m3_s）","inlet");
    $("inlet").onchange=()=>{mean.disabled=period.disabled=!!$("inlet").files.length;};
    add(fields,"p","Rp 为近端阻力，Rd 为远端阻力，C 为顺应性。默认入口为合成脉冲，导入时需等间隔单周期，最多 1024 点。直管对照与病变模型使用相同入口、长度和 RCR 负载。");
    add(fields,"p","线性频域模型。病变按正弦平方平滑变径，分为 41 段，假设壁厚与弹性模量之积不变。未引入非线性狭窄附加压损。");
    waveInputs(fields);
    const input=k=>fields.querySelector('[name="'+k+'"]');
    input("bins").value=20;input("bins").max=64;input("floor").value=.000001;
    input("area").min=1;input("area").max=5000;input("speed").min=.5;input("speed").max=50;
    function draw(){
        const g=shape.getContext("2d"),r=Math.sqrt(ratio.value/100);
        g.clearRect(0,0,720,144);
        if(!ratio.validity.valid||!length.validity.valid){note.textContent="请检查中心面积比和病变长度。";return;}
        note.textContent=(r===1?"正常直管":r<1?"面积狭窄 "+(100-ratio.value).toFixed(1)+"%":"动脉瘤 · 中心直径为正常的 "+r.toFixed(2)+" 倍")+"。虚线为直管参照，圆点为测点。";
        const a=10/(20+Number(length.value))*700;
        g.beginPath();g.strokeStyle="#006f74";g.fillStyle="#d5f1eb";g.lineWidth=3;
        for(const sign of [-1,1])for(let i=0;i<=700;i++){
            const x=sign<0?i:700-i;
            const y=x<a||x>700-a?1:1+(r-1)*Math.sin(Math.PI*(x-a)/(700-2*a))**2;
            g.lineTo(x+10,72+sign*26*y);
        }
        g.closePath();g.fill();g.stroke();
        g.setLineDash([8,6]);g.strokeStyle="#738597";g.lineWidth=1.5;
        for(const y of [46,98]){g.beginPath();g.moveTo(10,y);g.lineTo(710,y);g.stroke();}
        g.setLineDash([]);g.fillStyle="#b44720";
        for(const x of [10+a/2,360,710-a/2]){g.beginPath();g.arc(x,72,5,0,2*Math.PI);g.fill();}
    }
    ratio.oninput=length.oninput=draw;
    preset.onchange=()=>{
        const arm=preset.value==="cca";
        ratio.value=arm?25:400;length.value=arm?48:80;mean.value=arm?6:100;
        rp.value=arm?1.8658:.0881;rd.value=arm?14.0239:.8376;compliance.value=arm ? .0234 : 1.355;
        input("area").value=Math.PI*(arm?9:144);
        input("speed").value=rp.value*133.322387415*input("area").value/1060;
        input("rho").value=1060;draw();
    };preset.onchange();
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
    const label=add(fields,"label");
    const toggle=add(label,"input");toggle.type="checkbox";toggle.name="loss";
    label.append(" 按已知近端流量回放狭窄压降");
    const top=fields.children.length;
    add(fields,"p","仅用于含流量的狭窄工况。比较准稳态公式与输入压差，不改变波形。若需反向影响流量，请选择心脏与狭窄闭环。");
    lossInputs();
    toggle.onchange=()=>{
        for(const row of [...fields.children].slice(top)){
            row.hidden=!toggle.checked;
            for(const input of row.querySelectorAll("input"))input.disabled=!toggle.checked;
        }
    };toggle.onchange();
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
        if(mode==="periodic"){
            body.inlet=await read("inlet");
            if(body.inlet==="")throw Error("自定义入口文件为空");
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
    }finally{
        fields.disabled=$("submit").disabled=false;
        if(status.getBoundingClientRect().top<0||status.getBoundingClientRect().bottom>innerHeight)
            $("output").scrollIntoView({block:"start"});
    }
};

}
if(location.pathname.endsWith("/research.html"))mountResearch(document,new URLSearchParams(location.search).get("mode")||"zero");
