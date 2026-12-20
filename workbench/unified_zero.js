import {zeroConfig} from "./unified_model.js";
import {bindZeroStudy} from "./zero_bridge.js";
import {beginRun} from "./run_logs.js";
import {quickPlot} from "./quick_plot.js";
import {download} from "./tree_lab.js";
import {scalar} from "./boundary_editor.js";
import {zeroFields,globalFields} from "./parameter_model.js";

export function setupZero(context,workspace){
    const {post,getGraph,update,locked,busy=()=>{},status}=context;
    const result=document.createElement("section");result.id="zero-result";result.hidden=true;
    document.querySelector("footer").prepend(result);
    const clear=()=>{result.hidden=true;result.replaceChildren();};
    const read=()=>zeroConfig(getGraph(),workspace.options.zero);
    bindZeroStudy({read,apply(config){
        if(locked())throw Error("请等待求解结束");
        const g=getGraph(),baseline=read(),next=structuredClone(g);
        for(const k of Object.keys(globalFields)){
            if(!Object.hasOwn(config,k)||config[k]===baseline[k])continue;
            if(Object.hasOwn(next.settings,k))next.settings[k]=config[k];
            else throw Error("全局参数 "+k+" 需在求解工况中修改");
        }
        for(const [i,m] of config.modules.entries()){
            const n=next.nodes.find(v=>v.id===m.name);
            for(const [k,field] of Object.entries(zeroFields(m))){
                if(field.type==="text"||m[k]===baseline.modules[i][k])continue;
                if(!n||n.type==="Ground")throw Error("接地为固定零压，请使用可调压力边界");
                if(n.type==="BC_pressure"||n.type==="BC_flow"){
                    if(!Object.hasOwn(n.params,"constant"))throw Error("波形驱动的边界请在边界窗口修改");
                    n.params=scalar(n.type.slice(3),m[k]);
                }else if(n.type==="Junction")throw Error("外部供流请使用流量边界");
                else n.params[k]=m[k];
            }
        }
        zeroConfig(next,workspace.options.zero);
        for(const [i,n] of g.nodes.entries())n.params=next.nodes[i].params;
        g.settings=next.settings;update("应用 0D 反演参数");
    }});
    async function solve(){
        const config=read(),trace=beginRun("0D 集总","统一建模工作台");
        const ctrl=new AbortController();
        clear();workspace.running=ctrl;busy(true);
        status("0D 集总模型正在求解…");
        try{
            const data=await post("/api/run",{config},ctrl.signal);
            if(ctrl.signal.aborted)return;
            if(JSON.stringify(read())!==JSON.stringify(config))throw Error("模型已变化，旧求解结果不再适用");
            const {series,summary}=data,t=series.phase_s;
            const text="0D · "+summary.cycles+" 个周期 · "+(summary.converged?"已收敛":"未收敛")+" · 每周期 "+t.length+" 个时间步";
            status(text);trace.finish(text);
            const bar=document.createElement("div");bar.className="research-row";
            const title=document.createElement("strong");title.textContent=text;bar.append(title);
            const csv=document.createElement("button");csv.textContent="导出 CSV";
            csv.onclick=()=>{
                const keys=Object.keys(series),lines=[keys.join(",")];
                for(let i=0;i<t.length;i++)lines.push(keys.map(k=>series[k][i]).join(","));
                download(lines.join("\n"),"zero-results.csv");
            };
            const close=document.createElement("button");close.textContent="收起";
            close.onclick=()=>{result.hidden=true;};
            bar.append(csv,close);result.append(bar);
            const charts=[];
            for(const [prefix,label,unit] of [["P_","压力","mmHg"],["Q_","流量","mL/s"],["V_","容积","mL"],["Mean_Q_","平均流量","mL/s"]]){
                const names=Object.keys(series).filter(k=>k.startsWith(prefix));
                for(let j=0;j<names.length;j+=32){
                    const group=names.slice(j,j+32);
                    charts.push({title:"0D · "+label+(names.length>32?" · "+(j/32+1):""),xlabel:"周期时间 (s)",ylabel:unit,
                        series:group.map(name=>({name,p:t.map((x,i)=>[x,series[name][i]])}))});
                }
            }
            for(const p of Object.keys(series).filter(k=>k.startsWith("P_"))){
                const v=series["V_"+p.slice(2)];
                if(v?.some(x=>x!==v[0]))
                    charts.push({title:p.slice(2)+" · 压力容积环",xlabel:"容积 (mL)",ylabel:"压力 (mmHg)",
                        series:[{name:p.slice(2),p:v.map((x,i)=>[x,series[p][i]])}]});
            }
            result.hidden=false;
            if(charts.length)quickPlot(result,...charts);
            if(data.warning){
                const note=document.createElement("p");note.textContent=data.warning;result.append(note);
            }
            result.scrollIntoView({block:"nearest"});
        }catch(e){
            if(e.name==="AbortError"){trace.finish("已取消",true);status("已取消 0D 求解");}
            else{trace.error(e);throw e;}
        }finally{workspace.running=null;busy(false);}
    }
    return {read,solve,clear,result};
}
