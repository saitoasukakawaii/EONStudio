import {range,project,colors} from "./research_plot.js";
import {editor} from "./figure_editor.js";
import {formats,svgView,encodeFigure} from "./figure_formats.js";
import {compose} from "./plot_scene.js";

function field(parent,name,value,change,type="text"){
    const label=document.createElement("label"),e=document.createElement("input");
    label.textContent=name;e.setAttribute("aria-label",name);
    e.type=type;e.value=value;
    if(type==="number")e.step="any";
    if(type==="text")e.maxLength=160;
    e.onchange=()=>change(type==="number"?e.valueAsNumber:e.value);
    label.append(e);parent.append(label);
    return e;
}

export async function editFigure({spec,settings,remember}){
    spec=structuredClone(spec);
    document.title="后处理绘图 · "+spec.title;
    const dialog=document.createElement("dialog");
    dialog.className="research-dialog";dialog.setAttribute("aria-label","后处理绘图");
    dialog.innerHTML='<div class="research-row"><strong>后处理绘图</strong><button id="reset">恢复原图</button><button id="close">关闭</button></div>'+
        '<p role="status">正在读取曲线…</p><div class="research-preview"></div>'+
        '<div class="plot-controls"><div id="label-tools" class="figure-options" hidden></div><div class="research-row">'+
        '<label>格式 <select aria-label="图片格式"></select></label><label>位图倍率 <select aria-label="位图倍率"><option>1</option><option selected>2</option><option>3</option></select></label>'+
        '<button class="research-save" disabled>保存图片</button></div>'+
        '<div class="research-fields"></div><div class="figure-options" id="bounds"></div>'+
        '<details class="data-copy"><summary>编辑绘图数据副本</summary><small>每行 x,y。改动只影响本图，原始结果保持不变。</small>'+
        '<select aria-label="编辑曲线"></select><textarea rows="6" aria-label="绘图坐标"></textarea>'+
        '<button>更新绘图副本</button></details><div id="styles"></div></div>';
    document.body.replaceChildren(dialog);dialog.showModal();
    const $=s=>dialog.querySelector(s),preview=$(".research-preview"),status=$("p"),save=$(".research-save");
    const controller=new AbortController();
    dialog.onclose=()=>{controller.abort();window.close();};
    $("#close").onclick=()=>dialog.close();
    const [format,scale]=dialog.querySelectorAll("select");
    for(const f of formats)format.add(new Option(f.toUpperCase(),f));
    format.value="svg";
    try{
        if(spec.source){
            const {csv,xKey}=spec.source;
            const r=await fetch("/api/studio/curves",{method:"POST",headers:{"Content-Type":"application/json"},
                body:JSON.stringify({csv,keys:[xKey,...spec.series.map(s=>s.name)]}),signal:controller.signal});
            const data=await r.json();
            if(!r.ok)throw Error(data.error||"无法读取完整采样");
            spec.series.forEach((s,i)=>{s.p=data.rows.map(r=>[r[0],r[i+1]]);});
        }
        const {limits,nx,ny}=range(spec.series);
        const {engine,paths}=await project(spec.series,limits,controller.signal,spec.localOnly);
        const initial={title:spec.title,xlabel:spec.xlabel,ylabel:spec.ylabel,
            font:"sans-serif",titleSize:23,axisSize:16,tickSize:15,legendSize:16,ink:"#23384d",width:1.4,
            legend:"下方",columns:2,labels:{},limits:[...limits],background:"#ffffff",
            grid:true,gridColor:"#dbe4eb",nx,ny,xticks:"",yticks:"",digits:6,marks:[],
            series:spec.series.map((s,id)=>({id,name:s.name,visible:true,discrete:!!s.discrete,
                color:s.color||colors[id%colors.length],radius:3,width:s.discrete?1.8:2.2,pattern:"实线"}))};
        let draft,scene,coordinates;
        const report=message=>{status.textContent=message;status.dataset.error="";};
        function describe(){
            scale.disabled=["svg","pdf","eps","emf"].includes(format.value);
            delete status.dataset.error;
            status.textContent=(draft.series.some(s=>s.data)?"含自定义绘图数据":engine)+" · "+coordinates.reduce((n,p)=>n+p.length,0)+" 个采样点 · 双击图中文字可编辑位置、字号和颜色。"+
                (scale.disabled?"":"  "+scene.width*scale.value+" × "+scene.height*scale.value+" px");
        }
        function refresh(){
            const next=compose(draft,limits,coordinates);
            preview.replaceChildren(svgView(next));scene=next;
            remember?.(draft);
            describe();
        }
        function render(state){
            draft=structuredClone(state);
            const [a,b,c,d]=limits;
            coordinates=draft.series.map((s,i)=>s.data?s.data.map(([x,y])=>[800*(x-a)/(b-a),400*(d-y)/(d-c)]):paths[i]);
            const curve=$(".data-copy select"),data=$(".data-copy textarea");
            curve.replaceChildren();
            draft.series.forEach((s,i)=>curve.add(new Option(s.name||"曲线 "+(i+1),i)));
            const points=s=>s.data??spec.series[s.id].p;
            curve.onchange=()=>{data.value=points(draft.series[curve.value]).map(p=>p.join(",")).join("\n");};
            $(".data-copy").ontoggle=e=>{if(e.target.open)curve.onchange();};
            $(".data-copy").open=false;
            function auto(next){
                const axes=range(next.series.map(s=>({p:points(s),discrete:s.discrete})));
                return {...next,...axes,xticks:"",yticks:""};
            }
            $(".data-copy button").onclick=()=>{
                try{
                    const next=structuredClone(draft);
                    const item=next.series[curve.value];
                    item.data=data.value.trim().split(/\r?\n/).map(line=>{
                        const cells=line.split(",");
                        if(cells.length!==2||cells.some(v=>!v.trim()||!Number.isFinite(Number(v))))throw Error("请按 x,y 输入有限数值");
                        return cells.map(Number);
                    });
                    const result=auto(next);
                    const mapped=item.data.map(([x,y])=>[800*(x-a)/(b-a),400*(d-y)/(d-c)]);
                    compose(result,limits,coordinates.with(Number(curve.value),mapped));
                    render(result);
                }catch(e){report(e.message);}
            };
            const labels=$("#label-tools"),bounds=$("#bounds"),fields=$(".research-fields");
            fields.replaceChildren();bounds.replaceChildren();labels.hidden=true;
            $(".figure-tools")?.remove();
            const textFields=new Map();
            function textField(label,key,owner,property){
                textFields.set(key,field(fields,label,owner[property],v=>{owner[property]=v;refresh();}));
            }
            textField("图题","title",draft,"title");textField("横轴与单位","xlabel",draft,"xlabel");textField("纵轴与单位","ylabel",draft,"ylabel");
            draft.series.forEach((s,i)=>textField("图例 "+(i+1),"series"+s.id,s,"name"));
            const inputs=["X 下限","X 上限","Y 下限","Y 上限"].map((s,i)=>field(bounds,s,draft.limits[i],()=>{},"number"));
            function button(root,text,fn){
                const b=document.createElement("button");b.textContent=text;b.onclick=fn;root.append(b);
            }
            button(bounds,"应用范围",()=>{
                const values=inputs.map(e=>e.valueAsNumber);
                const [a,b,c,d]=values;
                if(![...values,b-a,d-c].every(Number.isFinite)||!(a<b&&c<d)){report("请填写有限且递增的坐标范围");return;}
                const next={...draft,limits:values,xticks:"",yticks:""};
                try{compose(next,limits,coordinates);render(next);}catch(e){report(e.message);}
            });
            button(bounds,"自动范围",()=>{
                try{render(auto(draft));}catch(e){report(e.message);}
            });
            preview.ondblclick=e=>{
                if(e.target.tagName!=="text")return;
                const t=scene.labels[[...preview.querySelectorAll("text")].indexOf(e.target)];
                if(!t)return;
                labels.hidden=false;labels.replaceChildren();
                const change=(key,v)=>{
                    if(typeof v==="number"&&(!Number.isFinite(v)||(key==="size"&&(v<1||v>120)))){
                        report("坐标须为有限数，字号范围 1–120");return;
                    }
                    draft.labels[t.key]={...draft.labels[t.key],[key]:v};refresh();
                };
                field(labels,"文字",t.text,v=>{
                    const el=textFields.get(t.key);
                    if(el){el.value=v;el.onchange();}
                    else change("text",v);
                });
                for(const [k,name] of [["x","水平位置"],["y","垂直位置"],["size","字号"]])field(labels,name,t[k],v=>change(k,v),"number");
                field(labels,"文字颜色",t.color,v=>change("color",v),"color");
                button(labels,"重置位置和样式",()=>{delete draft.labels[t.key];labels.hidden=true;refresh();});
                button(labels,"完成",()=>{labels.hidden=true;});
                labels.scrollIntoView({block:"nearest"});
            };
            refresh();
            editor(dialog,draft,draft.limits,refresh,()=>scene,()=>draft.series.flatMap((s,i)=>{
                if(!s.visible)return [];
                const title=[draft.title,s.name].filter(Boolean).join(" · ");
                return [{title,scene:compose({...draft,title,series:[s]},limits,[coordinates[i]])}];
            }));
            $("#styles").append($(".figure-tools"));
        }
        $("#reset").onclick=()=>render(initial);
        render(settings||initial);
        format.onchange=scale.onchange=describe;
        save.disabled=false;
        save.onclick=async()=>{
            save.disabled=true;
            try{
                const ext=format.value,file=await encodeFigure(scene,ext,Number(scale.value));
                const a=document.createElement("a");
                a.href=URL.createObjectURL(file);a.download="EON-"+(draft.title||"figure").slice(0,64).replace(/[\\/:*?"<>|]/g,"-")+"."+ext;
                a.click();setTimeout(()=>URL.revokeObjectURL(a.href),30000);
            }catch(error){report(error.message);}
            finally{save.disabled=false;}
        };
    }catch(error){status.textContent="无法生成图形 · "+error.message;}
}
