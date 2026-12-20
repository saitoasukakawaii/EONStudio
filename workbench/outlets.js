import {unitView} from "./unit_system.js";
import {schema} from "./reflected.js";
import {validValue} from "./parameter_model.js";
export const outlets=schema.outlets;
const id=p=>Number(p.name.slice(1));
const veins=ports=>ports.filter(p=>p.end==="in"&&p.vein);
const owner=(p,ports,states)=>ports.find(x=>states.get(x.key)?.load?.peer===p.key);
const choices=(p,ports)=>Object.entries(outlets).filter(([_,d])=>p.end==="out"&&(!d.paired||(!p.vein&&veins(ports).length)));
const title=kind=>outlets[kind].title;
export function initialLoad(kind,p,ports,states){
    const desc=outlets[kind],params=structuredClone(desc.defaults);
    const load={kind,params};
    if("Pa0" in params)params.Pa0=p.baseline;
    if(kind==="reflection"||kind==="constant")params.Pout=p.baseline;
    if(desc.paired){
        const v=veins(ports).find(q=>!q.link&&(!owner(q,ports,states)||owner(q,ports,states)===p));
        if(!v)throw Error("需要一个未占用的静脉入口。可先在 1D 画布拖入静脉，再打开整网试算。");
        load.peer=v.key;params.Pv0=v.baseline;
    }
    return load;
}
function checkFields(obj,specs){
    if(!obj||Object.keys(obj).length!==Object.keys(specs).length)throw Error("参数数量不匹配");
    for(const [k,s] of Object.entries(specs))
        if(s.type==="boolean"?typeof obj[k]!=="boolean":!validValue(s,obj[k]))throw Error("请检查 "+k+" · "+s.label);
}
export function boundaries(ports,states,convert){
    const reserved=new Map();
    for(const p of ports){
        const l=states.get(p.key).load;
        if(!l)continue;
        const kind=l.kind;
        if(!choices(p,ports).some(([k])=>k===kind))throw Error(p.label+" 的负载与当前端口不匹配");
        if(!outlets[kind].paired)continue;
        if(!veins(ports).some(v=>v.key===l.peer)||reserved.has(l.peer))throw Error(p.label+" 的静脉入口缺失或已占用");
        reserved.set(l.peer,id(p));
    }
    return ports.map(p=>{
        const state=states.get(p.key),node=id(p);
        if(reserved.has(p.key))return {node,kind:"return",artery:reserved.get(p.key)};
        if(!state.load)return convert(p,state);
        const {kind,params,peer}=state.load,desc=outlets[kind];
        try{
            const {sections,...values}=params;
            checkFields(values,desc.fields);
            if(desc.paired&&!peer)throw Error("需要静脉入口");
            if(kind.endsWith("Tree")&&params.cutoff>params.root)throw Error("截断半径不能超过根半径");
            if(desc.defaults.sections){
                if(!Array.isArray(sections)||!sections.length||sections.length>64)throw Error("支路数须为 1 至 64");
                for(const s of sections){
                    checkFields(s,desc.section);
                    if(s.parallel&&!(s.I>0))throw Error("并联支路惯性必须为正");
                }
            }else if(sections!==undefined)throw Error("该负载不接受支路列表");
            const b={node,kind,params:structuredClone(params)};
            if(desc.paired)b.vein=id(ports.find(v=>v.key===peer));
            return b;
        }catch(e){throw Error(p.label+" · "+e.message);}
    });
}
export function restoreLoads(ports,states,waves){
    for(const w of waves){
        if(!Object.hasOwn(outlets,w.kind))continue;
        const p=ports.find(p=>id(p)===w.node);
        if(!p)throw Error("载入的负载端口不存在");
        const load={kind:w.kind,params:structuredClone(w.params)};
        if(outlets[w.kind].paired)load.peer=ports.find(v=>id(v)===w.vein)?.key;
        states.get(p.key).load=load;
    }
}
export function describePort(p,ports,states){
    const w=states.get(p.key),load=w.load;
    return p.name+" "+(p.end==="in"?"入口":"出口")+" · "+p.label+"  ["+
        (load?load.kind:owner(p,ports,states)?"配对回流":unitView(w.unit).unit)+"]";
}
function add(host,tag,text,cls){
    const el=document.createElement(tag);
    if(text)el.textContent=text;
    if(cls)el.className=cls;
    host.append(el);return el;
}
function valueEditor(host,obj,k,s,name){
    const label=add(host,"label",k+" · "+s.label+(s.unit&&s.unit!=="1"?" ("+unitView(s.unit).unit+")":""));
    const input=add(label,"input");
    input.setAttribute("aria-label",name+"."+k);
    input.dataset.loadKey=k;
    input.type=s.type==="boolean"?"checkbox":"number";
    if(input.type==="checkbox")input.checked=obj[k];
    else {
        input.step="any";
        // Keep full numerical precision in the draft. The abbreviated string
        // must always include the exponent for small compliances.
        const compact=()=>{
            if(!Number.isFinite(obj[k]))return;
            input.value=String(+unitView(s.unit).to(obj[k]).toPrecision(8));
            input.title=k+" = "+unitView(s.unit).to(obj[k])+" "+unitView(s.unit).unit;
        };
        input.onblur=compact;
        compact();
    }
    input.oninput=()=>{
        obj[k]=input.type==="checkbox"?input.checked:unitView(s.unit).from(input.valueAsNumber);
        input.setCustomValidity(input.type==="number"&&!validValue(s,obj[k])?"请检查参数范围":"");
    };
}
export function renderOutlet($,p,ports,states,changed,jump,error){
    const current=states.get(p.key),load=current.load,upstream=owner(p,ports,states);
    const host=$("#load-controls"),panel=$("#load-body");
    host.replaceChildren();panel.replaceChildren();delete panel.studioNode;delete panel.dataset.outlet;
    $("#wave-controls").hidden=!!(load||upstream);
    if(upstream){
        add(host,"strong","回流端已绑定到 "+upstream.label+" · "+title(states.get(upstream.key).load.kind));
        add(host,"button","查看动脉端").onclick=()=>jump(upstream.key);
        return;
    }
    const label=add(host,"label","边界条件 "),select=add(label,"select");
    select.id="tree-condition";select.setAttribute("aria-label","端口边界条件");
    select.add(new Option("压力 / 流量 / 速度边界","wave"));
    for(const [kind,d] of Object.entries(outlets)){
        if(p.end!=="out"||d.paired&&p.vein)continue;
        // Legacy saved load type. New pressure inputs use the shared mode selector.
        const option=new Option(kind==="constant"?"压力边界 · 旧版定值":d.title,kind);
        option.hidden=kind==="constant"&&load?.kind!==kind;
        option.disabled=d.paired&&!veins(ports).length;
        select.add(option);
    }
    select.value=load?.kind??"wave";
    select.onchange=()=>{
        try{
            if(select.value==="wave")delete current.load;
            else current.load=initialLoad(select.value,p,ports,states);
            changed();
        }catch(e){select.value=load?.kind??"wave";error(e);}
    };
    if(p.end==="out"&&!p.vein&&!veins(ports).length)
        add(panel,"small","双端微循环需要静脉入口。在主画布拖入静脉，再打开整网试算。");
    if(!load)return;
    const {kind,params}=load,desc=outlets[kind];
    if(desc.paired){
        const venous=add(add(host,"label","回流到 "),"select");
        venous.id="tree-return";
        for(const v of veins(ports)){
            const opt=new Option(v.name+" · "+v.label,v.key);
            opt.disabled=!!v.link||!!owner(v,ports,states)&&v.key!==load.peer;
            venous.add(opt);
        }
        venous.value=load.peer;
        venous.onchange=()=>{
            load.peer=venous.value;
            params.Pv0=ports.find(v=>v.key===load.peer).baseline;
            changed();
        };
    }else{
        const others=ports.filter(v=>!v.link&&v!==p&&v.end==="out"&&v.vein===p.vein);
        if(others.length){
            const batch=add(host,"button","批量指定…");batch.id="load-batch";
            batch.onclick=()=>{
                const box=add(panel,"fieldset",null,"load-batch");
                batch.hidden=true;
                add(box,"legend","复制当前负载和参数，覆盖勾选出口的现有条件");
                const all=add(box,"button","全选"),none=add(box,"button","清空");
                const list=add(box,"div",null,"load-ports");
                const targets=others.map(v=>{
                    const l=add(list,"label"),el=add(l,"input");el.type="checkbox";
                    l.append(describePort(v,ports,states));
                    return [v,el];
                });
                all.onclick=()=>targets.forEach(([,e])=>e.checked=true);
                none.onclick=()=>targets.forEach(([,e])=>e.checked=false);
                add(box,"button","确认复制","research-save").onclick=()=>{
                    for(const [v,e] of targets)if(e.checked)states.get(v.key).load=structuredClone(load);
                    changed();
                };
                add(box,"button","取消").onclick=()=>{box.remove();batch.hidden=false;};
                panel.prepend(box);
            };
        }
    }
    add(host,"button","还原该负载").onclick=()=>{const fresh=initialLoad(kind,p,ports,states);
        if(desc.paired){fresh.peer=load.peer;fresh.params.Pv0=params.Pv0;}
        current.load=fresh;changed();};
    const fields=add(panel,"div",null,"load-fields");
    for(const [k,spec] of Object.entries(desc.fields))valueEditor(fields,params,k,spec,p.label);
    if(kind==="reflection")add(panel,"small","线性压力反射系数 Γ ∈ [−1, 1]。等效阻抗为 Z₀(1+Γ)/(1−Γ)，Γ=1 为零流量。");
    if(params.sections){
        const buttons=add(panel,"div",null,"research-row");
        add(buttons,"strong",params.sections.length+" 个支路");
        const plus=add(buttons,"button","添加支路");
        plus.disabled=params.sections.length>=64;
        plus.onclick=()=>{params.sections.push(structuredClone(params.sections.at(-1)));changed();};
        const scroll=add(panel,"div",null,"load-sections");
        const table=add(scroll,"table"),head=table.createTHead().insertRow();
        for(const t of ["支路",...Object.entries(desc.section).map(([k,s])=>k+(s.unit&&s.unit!=="1"?" ("+unitView(s.unit).unit+")":"")),"操作"])
            add(head,"th",t);
        const tbody=table.createTBody();
        params.sections.forEach((s,i)=>{
            const tr=tbody.insertRow();
            tr.insertCell().textContent=i+1;
            for(const [key,d] of Object.entries(desc.section))
                valueEditor(tr.insertCell(),s,key,d,p.label+".支路"+(i+1));
            const minus=add(tr.insertCell(),"button","删除");
            minus.disabled=params.sections.length===1;
            minus.onclick=()=>{params.sections.splice(i,1);changed();};
        });
    }
    if(kind!=="constant")add(panel,"small","示例参数采用 SI 单位，请按当前血管和下游条件校准。末端压力与流量由求解器联立计算。");
    panel.dataset.outlet=p.label;
    panel.studioNode=()=>({type:kind,name:p.label,params:structuredClone(params)});
}
