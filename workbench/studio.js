import {caseLibrary} from "./case_library.js";
for(const a of document.querySelectorAll("#modes a"))a.target="_blank";
const verified=[
    ["shi_hose_2009","Shi & Hose","Physiome · 第 36 拍 24 条曲线及四瓣净搏出量"],
    ["regazzoni","Regazzoni 四腔心","svZeroDSolver · 第 3 拍 24 条曲线"],
    ["cvsim6","CVSim 六分室","静息 70 bpm · 第 24 拍 18 条曲线及 6 个积分"],
    ["R_R","串联阻力"],["R_RCR","三元 Windkessel"],["R_steadyPressure","压力边界 · 定值"],
    ["stenosis_R","狭窄与末端阻力"],["bifurcationR_R1","分叉网络 R1"],
    ["bifurcationR_R2","分叉网络 R2"],["confluenceR_R","汇流网络"]
];
const rows=verified.map(([key,title,scope])=>["已验证 0D",title,scope||"svZeroDSolver · 恒流下的端口压力和流量","multiscale.html?study=zero&zeroCase="+key,key]);
for(const c of caseLibrary.filter(c=>c.file))rows.push(["耦合回归",c.title,c.description,"multiscale.html?case="+c.id,c.id]);
const $=id=>document.getElementById(id);
let filter="全部";
for(const name of ["全部","已验证 0D","耦合回归"]){
    const b=document.createElement("button");
    b.textContent=name;b.onclick=()=>{filter=name;render();};
    $("filters").append(b);
}
function render(){
    for(const b of $("filters").children)b.setAttribute("aria-pressed",b.textContent===filter);
    const matches=rows.filter(row=>(filter==="全部"||filter===row[0])&&row.join(" ").toLowerCase().includes($("search").value.trim().toLowerCase()));
    $("count").textContent=matches.length+" 个算例";
    $("examples").replaceChildren();
    for(const [kind,title,note,url] of matches){
        const a=document.createElement("a");a.href=url;a.target="_blank";a.className="case"+(kind==="耦合回归"?" reg":"");
        for(const [tag,value] of [["b",kind],["strong",title],["span",note],["em","导入画布 ↗"]]){
            const e=document.createElement(tag);e.textContent=value;a.append(e);
        }
        $("examples").append(a);
    }
}
$("search").oninput=render;render();
