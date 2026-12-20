import {inflows,pressures} from "./tree_data.js";
import {samples} from "./tree_lab.js";
import {units} from "./boundary.js";

function series(unit,rows,harmonics=3){
    return {unit,method:"fourier",harmonics,text:"time_s,value\n"+rows.map(p=>p.join(",")).join("\n")};
}
const pulse=[0,.2,.65,1,.8,.47,.21,.06,-.03,.03,.06,.04,.03,.02,.01,0,0];
export const presets=[
    ["压力 · 示例脉搏",series("Pa",pulse.map((v,i)=>[i/16,10000+1200*v]))],
    ["流量 · 示例脉搏",series("mL/s",pulse.map((v,i)=>[i/16,50*v]))],
    ["速度 · 示例脉搏",series("cm/s",pulse.map((v,i)=>[i/16,20*v]))],
    ...Object.entries(inflows).map(([key,rows])=>[({JCJ9:"JCJ9 / JCJ58",ADAN77:"ADAN77 / ADAN17"})[key]??key,rows])
        .map(([key,rows])=>[key+" · 入口流量",series("m³/s",rows,8)]),
    ...Object.values(pressures).map(rows=>["腕部 / 上肢 · 入口压力",{...series("Pa",rows,2),method:"linear",repeat:true}])
];

export function waveLibrary(root,post,current,apply,accept=()=>true){
    root.innerHTML='<div class="research-row"><b>波形库</b><select id="wave-list" aria-label="库中波形"></select>'+
        '<button id="wave-use">载入当前端口</button><button id="wave-remove">删除自存波形</button></div>'+
        '<div class="research-row"><input id="wave-name" maxlength="60" placeholder="新波形名称" aria-label="新波形名称">'+
        '<button id="wave-save">存入我的波形库</button><small></small></div>';
    const $=sel=>root.querySelector(sel),list=$("#wave-list"),name=$("#wave-name"),info=$("small");
    const remove=$("#wave-remove");
    const call=(action,fields={})=>post("/api/studio/waves",{action,...fields});
    function populate(names,select){
        list.replaceChildren();
        for(const [i,[label,w]] of presets.entries())if(accept(w))list.add(new Option(label+" ("+w.unit+")","p"+i));
        for(const n of names)list.add(new Option("我的 · "+n,"u"+n));
        if(select)list.value="u"+select;
        list.onchange();
    }
    list.onchange=()=>{
        remove.disabled=!list.value.startsWith("u");
        remove.textContent="删除自存波形";
        info.textContent=remove.disabled?"内置波形可修改后另存。入口流量取自上游采样，使用傅里叶拟合循环。":"自存波形仅保存在本机当前用户目录。";
    };
    function action(button,fn){
        button.onclick=async()=>{
            button.disabled=true;
            try{await fn();}catch(e){info.textContent=e.message;}
            finally{button.disabled=button===remove&&!list.value.startsWith("u");}
        };
    }
    action($("#wave-use"),async()=>{
        const id=list.value,initial=current();
        const w=id.startsWith("u")?(await call("get",{name:id.slice(1)})).wave:presets[+id.slice(1)][1];
        if(id!==list.value||JSON.stringify(current())!==JSON.stringify(initial))throw Error("端口或输入已变化，请重新载入");
        apply(w);info.textContent="已载入 "+w.unit+"，请核对方向、幅值和试算时长。";
    });
    action($("#wave-save"),async()=>{
        const n=name.value.trim(),w=current().wave;
        if(!n)throw Error("请先填写波形名称");
        samples(w.text,0,units[w.unit][1]);
        const result=await call("save",{name:n,wave:w});
        populate(result.names,n);name.value="";info.textContent="已保存到本机，重新启动后可用。";
    });
    action(remove,async()=>{
        if(!list.value.startsWith("u"))return;
        if(remove.textContent!=="确认删除"){remove.textContent="确认删除";return;}
        const result=await call("delete",{name:list.value.slice(1)});
        populate(result.names);
    });
    root.oninput=e=>e.stopPropagation();
    populate([]);
    call("list").then(({names})=>{if(names.length){const id=list.value;populate(names);list.value=id;list.onchange();}})
        .catch(e=>{info.textContent=e.message;});
}
