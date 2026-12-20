import {displayWave,changeWaveUnit,boundary,methods,quantity,units} from "./boundary.js";
import {presets,waveLibrary} from "./wave_library.js";
import {openFigure} from "./research_plot.js";
import {samples} from "./tree_lab.js";
import {outlets,renderOutlet,boundaries} from "./outlets.js";

const defaults={pressure:["mmHg",75],flow:["mL/s",0],velocity:["m/s",0]};
const add=(host,tag,text)=>{const e=document.createElement(tag);if(text!=null)e.textContent=text;host.append(e);return e;};
export function scalar(kind,value){
    const [unit,base]=defaults[kind];
    return {unit,method:"linear",harmonics:1,constant:value??base,text:"",repeat:false};
}
export function asWave(state,duration){
    if(!Object.hasOwn(state,"constant"))return structuredClone(state);
    if(!Number.isFinite(state.constant))throw Error("请填写有限的边界值");
    return {...state,method:"linear",repeat:false,text:"0,"+state.constant+"\n"+duration+","+state.constant};
}
export function checkState(kind,state){
    if(!state||typeof state!=="object")throw Error("边界参数无效");
    if(Object.hasOwn(outlets,kind)){
        const p={key:"port",name:"n1",label:"负载",end:"out"};
        const v={key:"return",name:"n2",label:"回流",end:"in",vein:true};
        boundaries([p,v],new Map([["port",{load:{kind,params:state,peer:"return"}}],["return",{}]]),()=>null);
    }else{
        if(!Object.hasOwn(defaults,kind)||!Object.hasOwn(units,state.unit)||units[state.unit][0]!==kind||
            !Object.hasOwn(methods,state.method)||!Number.isInteger(state.harmonics)||state.harmonics<1||state.harmonics>32||
            typeof state.text!=="string"||state.text.length>500000||Object.hasOwn(state,"load"))throw Error("波形类型或单位与边界不符");
        if(state.repeat!==undefined&&typeof state.repeat!=="boolean")throw Error("循环标志有误");
        if(Object.hasOwn(state,"constant"))asWave(state,1);
        else boundary(state,samples(state.text,0,1).at(-1)[0],128);
    }
    return structuredClone(state);
}
export function editBoundary(kind,initial,name,period,post,apply,zero=false){
    const dlg=document.createElement("dialog"),load=outlets[kind];
    dlg.className="research-dialog studio-tree bc-dialog";
    dlg.innerHTML='<div class="research-row"><strong></strong><button id="bc-close">取消</button></div>'+
        '<div id="load-controls" class="research-row"></div><div id="load-body"></div>'+
        '<div id="wave-controls"><div class="research-row"><label>给定方式 <select id="bc-mode"><option value="constant">定值</option><option value="wave">时变波形</option></select></label>'+
        '<label>单位 <select id="bc-unit"></select></label><label id="bc-single">边界值 <input id="bc-value" type="number" step="any"></label></div>'+
        '<div id="bc-series"><div class="wave-library"></div><div class="research-row"><label>方法 <select id="bc-method"></select></label>'+
        '<label>谐波数 <input id="bc-order" type="number" min="1" max="32"></label><label><input id="bc-loop" type="checkbox">单周期循环</label></div>'+
        '<small>每行时间 (s),数值。周期模型需覆盖一个心动周期并首尾相接。</small><textarea id="bc-data" rows="8"></textarea>'+
        '<div class="research-row"><input type="file" accept=".csv,.txt" id="bc-file"><button id="bc-preview">预览波形</button></div></div></div>'+
        '<p role="status"></p><div class="research-row"><button id="bc-apply" class="research-save">应用边界</button></div>';
    const $=s=>dlg.querySelector(s),fail=e=>{$("[role=status]").textContent=e.message;};
    $("strong").textContent=name+" · "+(load?load.title:quantity[kind]+"边界");
    const state=structuredClone(initial);
    let read;
    if(load){
        const p={key:"source",name:"n1",label:name,end:"out",baseline:initial.Pa0??10000};
        const v={key:"return",name:"n2",label:"接画布静脉入口",end:"in",vein:true,baseline:initial.Pv0??0};
        const states=new Map([[p.key,{load:{kind,params:state,peer:v.key}}],[v.key,{}]]);
        const paint=()=>{
            renderOutlet($,p,[p,v],states,paint,()=>{},fail);
            $("#tree-condition").disabled=true;
            if($("#tree-return"))$("#tree-return").disabled=true;
        };
        paint();read=()=>states.get(p.key).load.params;
    }else{
        const mode=$("#bc-mode"),unit=$("#bc-unit"),val=$("#bc-value"),method=$("#bc-method"),order=$("#bc-order"),data=$("#bc-data"),loop=$("#bc-loop");
        for(const [u,[k]] of Object.entries(units))if(k===kind)unit.add(new Option(u,u));
        for(const [m,text] of Object.entries(methods))method.add(new Option(text,m));
        function show(){
            $("#bc-series").hidden=mode.value!=="wave";$("#bc-single").hidden=mode.value==="wave";
            order.parentElement.hidden=method.value!=="fourier";loop.parentElement.hidden=zero||method.value==="fourier";
        }
        let shown,initial;
        function snapshot(){return [mode.value,unit.value,val.value,data.value,method.value,order.value,loop.checked].join("\0");}
        function set(w){
            w=displayWave(w);shown=w.unit;
            if(units[w.unit]?.[0]!==kind)throw Error("请载入"+quantity[kind]+"波形，不能更换模块的物理量");
            mode.value=Object.hasOwn(w,"constant")?"constant":"wave";
            unit.value=w.unit;method.value=w.method;order.value=w.harmonics;loop.checked=w.repeat!==false;
            val.value=w.constant??0;data.value=w.text||"0,"+val.value+"\n"+period+","+val.value;show();
        }
        const hint=$("#bc-series small");
        if(zero)hint.textContent="每行时间 (s),数值。0D 按心率循环。末点时间 "+period+" s，首尾值相同。";
        else hint.textContent="每行时间 (s),数值。需覆盖总时长，或使用单周期循环。";
        if(kind==="flow")add($("#wave-controls"),"small",zero?"正值向节点注入，负值从节点排出。":"正方向为血管起点到终点。");
        if(kind==="velocity")add($("#wave-controls"),"small","速度只适用于 1D，按瞬时端面 Q/A 给定。");
        set(state);initial=snapshot();mode.onchange=method.onchange=show;
        unit.onchange=()=>{
            try{changeWaveUnit(val,data,shown,unit.value);shown=unit.value;}
            catch(e){unit.value=shown;fail(e);}
        };
        const wave=()=>({unit:unit.value,text:data.value,method:method.value,harmonics:order.valueAsNumber,repeat:zero||loop.checked});
        read=()=>snapshot()===initial?state:mode.value==="constant"?{...scalar(kind,val.valueAsNumber),unit:unit.value}:wave();
        waveLibrary($(".wave-library"),post,()=>({active:name,wave:{...wave(),repeat:undefined}}),set,w=>units[w.unit][0]===kind);
        const list=$("#wave-list");
        for(const [i,[,w]] of presets.entries())if(units[w.unit][0]===kind){list.value="p"+i;list.onchange();break;}
        $("#bc-file").onchange=async e=>{
            const file=e.target.files[0];if(!file)return;
            try{if(file.size>500000)throw Error("波形过大");data.value=await file.text();}catch(err){fail(err);}
        };
        $("#bc-preview").onclick=()=>{
            try{
                const w=wave(),t=samples(w.text,0,1).at(-1)[0];
                const values=boundary(w,t,256).samples.map(([x,y])=>[x,y/units[w.unit][1]]);
                openFigure({title:name,xlabel:"时间 (s)",ylabel:w.unit,series:[{name,p:values}]});
            }catch(e){fail(e);}
        };
    }
    $("#bc-apply").onclick=()=>{try{apply(checkState(kind,read()));dlg.close();}catch(e){fail(e);}};
    $("#bc-close").onclick=()=>dlg.close();dlg.onclose=()=>dlg.remove();
    document.body.append(dlg);dlg.showModal();
}

export function zeroBoundary(box,m,hr,apply){
    if(!["Pressure","Junction"].includes(m.type))return;
    const pressure=m.type==="Pressure",key=pressure?"P":"Qsource",kind=pressure?"pressure":"flow";
    const panel=document.createElement("section");panel.className="bc-zero";
    box.prepend(panel);
    const button=add(panel,"button",quantity[kind]+"边界 · "+(m.studioBoundary?"时变波形":"定值")+" · 编辑");
    button.type="button";button.id="zero-boundary";
    if(m.studioBoundary){
        const value=box.querySelector('[name="'+key+'"]');if(value)value.disabled=true;
        add(panel,"small","按一个心动周期重复。标量字段只记录首点。");
    }
    button.onclick=()=>editBoundary(kind,m.studioBoundary?.input??scalar(kind,m[key]??0),m.name,60/hr,
        async (url,body)=>{const r=await fetch(url,{method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify(body)});const v=await r.json();if(!r.ok)throw Error(v.error);return v;},
        input=>{
            const next=zeroDriver(m,input,hr);
            apply(next);
        },true);
}

export function zeroDriver(m,input,hr){
    const pressure=m.type==="Pressure",key=pressure?"P":"Qsource",kind=pressure?"pressure":"flow";
    if(!["Pressure","Junction"].includes(m.type)||units[input.unit]?.[0]!==kind)
        throw Error("0D 只支持同类型的压力或流量边界");
    const scale=pressure?1/units.mmHg[1]:1e6;
    const next=structuredClone(m);
    if(Object.hasOwn(input,"constant")){
        next[key]=input.constant*units[input.unit][1]*scale;
        delete next.studioBoundary;
    }else{
        const T=60/hr,end=samples(input.text,0,1).at(-1)[0];
        if(Math.abs(T-end)>1e-8*T)throw Error("周期需与当前心率一致，末点时间应为 "+T+" s");
        const values=boundary(input,end,512).samples.map(([x,y])=>[x,y*scale]);
        if(Math.abs(values[0][1]-values.at(-1)[1])>1e-8*Math.max(1,Math.abs(values[0][1])))throw Error("周期首末值需相同");
        next[key]=values[0][1];next.studioBoundary={kind,input,samples:values};
    }
    return next;
}
