// Each multiplier converts ONE unit to SI. A display choice never changes the model.
export const mmHgPa=133.322387415;
const H=mmHgPa;
const groups=[
    ["压力","pressure",{Pa:1,"dyn/cm²":.1,mmHg:H,kPa:1000}],
    ["流量","flow",{"m³/s":1,"cm³/s":1e-6,"mL/s":1e-6,"L/min":1e-3/60}],
    ["速度","velocity",{"m/s":1,"cm/s":.01}],
    ["长度","length",{m:1,cm:.01,mm:.001}],
    ["面积","area",{"m²":1,"cm²":1e-4,"mm²":1e-6}],
    ["容积","volume",{"m³":1,"cm³":1e-6,mL:1e-6,L:.001}],
    ["密度","density",{"kg/m³":1,"g/cm³":1000}],
    ["动力黏度","viscosity",{"Pa·s":1,"g/(cm·s)":.1,P:.1,cP:.001}],
    ["阻力","resistance",{"Pa·s/m³":1,"dyn·s/cm⁵":1e5,"mmHg·s/mL":H*1e6}],
    ["顺应性","compliance",{"m³/Pa":1,"cm⁵/dyn":1e-5,"mL/mmHg":1e-6/H}],
    ["惯性","inertance",{"Pa·s²/m³":1,"dyn·s²/cm⁵":1e5,"mmHg·s²/mL":H*1e6}],
    ["弹性","elastance",{"Pa/m³":1,"dyn/cm⁵":1e5,"mmHg/mL":H*1e6}],
    ["二次损失","quadratic",{"Pa·s²/m⁶":1,"dyn·s²/cm⁸":1e11,"mmHg·s²/mL²":H*1e12}],
    ["压力倒数","inverse",{"1/Pa":1,"cm²/dyn":10,"1/mmHg":1/H}],
    ["长度倒数","wavenumber",{"1/m":1,"1/cm":100}],
    ["流量倒数","inverseFlow",{"s/m³":1,"s/cm³":1e6,"s/mL":1e6}],
    ["质量","mass",{kg:1,g:.001}],
    ["刚度","stiffness",{"N/m":1,"dyn/cm":.001}],
    ["阻尼","damping",{"N·s/m":1,"dyn·s/cm":.001}]
];
const table=new Map(),waveKinds=new Set(["pressure","flow","velocity"]);
for(const [,kind,scales] of groups){
    const [si,cgs]=Object.keys(scales);
    for(const [key,scale] of Object.entries(scales))table.set(key,{kind,scale,si,cgs});
}
export const units=Object.fromEntries([...table].filter(([,s])=>waveKinds.has(s.kind)).map(([u,s])=>[u,[s.kind,s.scale]]));
let system="original",pressure="";
const tidy=v=>Number(v.toPrecision(15));
export function convert(value,from,to){
    const a=table.get(from),b=table.get(to);
    if(!a||a.kind!==b?.kind)throw Error("请选择同一物理量的单位");
    const result=value*(a.scale/b.scale);
    if(!Number.isFinite(result)||result===0&&value!==0)throw Error("数值超出换算范围");
    return a.scale===b.scale?value:tidy(result);
}
export function unitView(source){
    const meta=table.get(source);
    const unit=(meta?.kind==="pressure"&&pressure)||meta?.[system]||source;
    const same=source===unit;
    return {unit,same,to:v=>same||!Number.isFinite(v)?v:convert(v,source,unit),
        from:v=>same||!Number.isFinite(v)?v:convert(v,unit,source)};
}
export function unitLabel(label,source){
    const view=unitView(source);
    return view.same?label:label.replace(/\s*\([^()]*\)$/,"")+" ("+view.unit+")";
}
export function setNumber(input,value,source){
    const view=unitView(source);
    input.defaultValue=input.value=view.to(value);
    input.nativeValue=()=>input.value===input.defaultValue?value:view.from(input.valueAsNumber);
    return view;
}
export function plotView(spec){
    function axis(label){
        const u=label?.match(/\(([^()]+)\)\s*$/)?.[1]??label;
        const view=unitView(u);
        return {...view,label:view.same?label:label===u?view.unit:unitLabel(label,u)};
    }
    const x=axis(spec.xlabel),y=axis(spec.ylabel);
    if(x.same&&y.same)return spec;
    return {...spec,xlabel:x.label,ylabel:y.label,series:spec.series.map(s=>({...s,p:s.p.map(([a,b])=>[x.to(a),y.to(b)])}))};
}
export function mountUnits(bar,inspect){
    const button=document.createElement("button"),dlg=document.createElement("dialog");
    button.id="units-open";button.type="button";bar.append(button);
    dlg.id="units-dialog";
    dlg.innerHTML=`<h3>显示单位与换算</h3>
        <label>工作台单位制 <select id="unit-system"><option value="original">原单位</option><option value="si">SI · 国际单位制</option><option value="cgs">CGS · 厘米、克、秒</option></select></label>
        <label>压力显示 <select id="unit-pressure"><option value="">随单位制</option><option>mmHg</option><option>Pa</option><option>dyn/cm²</option></select></label>
        <p>压力单独设置，阻力、顺应性等复合单位随单位制。求解器和原始文件保留原单位。</p>
        <hr><h4>数值换算</h4>
        <label>物理量 <select id="unit-kind"></select></label>
        <label><input id="unit-value" aria-label="换算数值" type="number" step="any" value="1"><select id="unit-from" aria-label="原单位"></select></label>
        <label><output id="unit-result" aria-live="polite"></output><select id="unit-to" aria-label="目标单位"></select></label>
        <p>1 mmHg = ${H} Pa = ${convert(1,"mmHg","dyn/cm²")} dyn/cm²</p>
        <div class="unit-actions"><button id="unit-cancel">关闭</button> <button id="unit-apply">应用显示单位</button></div>`;
    document.body.append(dlg);
    const get=id=>dlg.querySelector("#unit-"+id);
    const mode=get("system"),p=get("pressure"),kind=get("kind"),value=get("value"),from=get("from"),to=get("to");
    function caption(){button.textContent="单位换算 · "+(system==="original"?"原单位":system.toUpperCase())+(pressure?" / "+pressure:"");}
    function calculate(){
        try{get("result").value=value.value?convert(value.valueAsNumber,from.value,to.value):"—";}
        catch(e){get("result").value=e.message;}
    }
    groups.forEach(([name,key])=>kind.add(new Option(name,key)));
    kind.onchange=()=>{
        const names=Object.keys(groups[kind.selectedIndex][2]);
        for(const el of [from,to])el.replaceChildren(...names.map(n=>new Option(n,n)));
        if(kind.value==="pressure")from.value="mmHg";else to.selectedIndex=1;
        calculate();
    };
    kind.onchange();caption();
    value.oninput=from.onchange=to.onchange=calculate;
    button.onclick=()=>{mode.value=system;p.value=pressure;dlg.showModal();};
    get("cancel").onclick=()=>dlg.close();
    get("apply").onclick=()=>{
        dlg.close();
        if(system===mode.value&&pressure===p.value)return;
        system=mode.value;pressure=p.value;caption();inspect();refreshPlotUnits();
        for(const box of document.querySelectorAll(".quick-plot"))box.refreshUnits?.();
    };
}

// Apply the same scale to the coupled preview, ticks and editable plot.
// Channel IDs and the solver's field arrays remain untouched.
export function plotAxes(xunit,y,title){
    const known={pressure_pa:"Pa",area_m2:"m²",flow_m3_s:"m³/s",volume_m3:"m³",residual_m3:"m³",
        pressure_mmhg:"mmHg",flow_ml_s:"mL/s"};
    const src=y==="p"&&xunit==="mL"?"mmHg":known[y]??(y==="display"?title.match(/\(([^()]+)\)$/)?.[1]:undefined);
    const horizontal=unitView(xunit),vertical=unitView(src);
    const label={pressure_pa:"压力",area_m2:"截面积",flow_m3_s:"流量",residual_m3:"守恒残差"}[y];
    if(label&&title.includes(y))title=title.replace(y,label+" ("+vertical.unit+")");
    else if(!vertical.same&&src)title=title.replace("("+src+")","("+vertical.unit+")");
    if(y==="p"&&xunit==="mL")title=title.replace("(mmHg / mL)","("+vertical.unit+" / "+horizontal.unit+")");
    return {horizontal,vertical,title};
}
export function refreshPlotUnits(){
    for(const option of document.querySelectorAll("#quantity option,#interface-quantity option")){
        option.dataset.original??=option.textContent;
        const label=option.dataset.original;
        option.textContent=unitLabel(label,label.match(/\(([^()]+)\)$/)?.[1]);
    }
    for(const svg of document.querySelectorAll("svg[data-unit-plot]"))if(svg.firstChild){
        if(svg.getClientRects().length)svg.refreshUnits?.();
        else svg.needsRefresh=true;
    }
}
