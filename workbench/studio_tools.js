import {mountResearch} from "./research.js";

const $=id=>document.getElementById(id);
const mode=!location.pathname.endsWith("multiscale.html")?"zero":
    new URLSearchParams(location.search).get("study")==="tree"?"tree":"mixed";
const examples={
    zero:[["zero","袖带加压"],["fit","RC 联合反演"]],
    tree:[["one","袖带加压"],["branch","下游分叉响应"],["micro","配对微循环"],["wave","三点波形 CSV"]],
    mixed:[["one","1D 袖带 · 血管本构"],["heart-loss","心脏与狭窄闭环"],["periodic","病变与直管对照 · RCR"],["wave","三点波形 CSV"]]
};
const menu=document.createElement("dialog");
menu.id="studio-tools";
menu.innerHTML=`<div class="tool-head"><strong></strong><button type="button">关闭</button></div>
    <section><h3>当前工程</h3><div class="tool-actions"></div><p role="status"></p></section>
    <section><h3>独立算例</h3><p>使用内置网络或导入的数据，保留当前画布和计算结果。</p>
    <div class="tool-actions"></div></section>`;
menu.querySelector("strong").textContent={zero:"0D 集总模型",tree:"1D 血管网络",mixed:"0D–1D 耦合"}[mode]+" · 模型工具";
menu.querySelector("button").onclick=()=>menu.close();
document.body.append(menu);
const [actions,other]=menu.querySelectorAll(".tool-actions"),message=menu.querySelector("p");
function button(parent,label,action){
    const b=document.createElement("button");b.type="button";b.textContent=label;b.onclick=action;parent.append(b);
}
function focusPanel(id,study){
    const panel=$(id);
    if(!panel||panel.hidden){message.textContent="请先在当前工程运行基线，确认结果包含所需通道。";return;}
    if(study){
        const choice=$("study-mode");
        if(!choice.querySelector('[value="'+study+'"]:enabled')){message.textContent="该分析不可用，请核对求解结果与 EONOpt。";return;}
        choice.value=study;choice.dispatchEvent(new Event("change"));
    }
    menu.close();panel.open=true;panel.scrollIntoView({block:"start"});
}
if(mode==="zero"){
    message.textContent="在画布连接心腔、瓣膜和外周负载，运行后可查看波形和压力–容积环。";
    button(actions,"查看选中组件",()=>{menu.close();$("fields").scrollIntoView({block:"nearest"});});
}else if(mode==="tree"){
    button(actions,"边界波形与 1D 试算",()=>{menu.close();$("solve-tree")?.click();});
}else{
    button(actions,"参数敏感性",()=>focusPanel("study-workbench","sensitivity"));
    button(actions,"参数反演",()=>focusPanel("study-workbench","inverse"));
    button(actions,"三点波分析",()=>focusPanel("lesion-workbench"));
}
if(mode!=="zero"){
    const a=document.createElement("a");a.href="surface.html";a.target="_blank";
    a.textContent="3D 几何与 STL · 导入工程 ↗";other.append(a);
}
for(const [key,label] of examples[mode]){
    let dialog;
    button(other,label,()=>{
        if(!dialog){
            dialog=document.createElement("dialog");
            dialog.className="studio-example";
            const root=dialog.appendChild(document.createElement("div")).attachShadow({mode:"open"});
            root.innerHTML=`<link rel="stylesheet" href="studio.css"><link rel="stylesheet" href="research.css">
                <div class="row"><h1 id="title"></h1><button type="button">返回模型工具</button></div>
                <p>独立算例 · 不读取或修改当前画布。关闭后可在本工作页再次打开。</p>
                <div class="desk"><form id="study"><fieldset id="inputs"></fieldset><button id="submit">运行分析</button></form>
                <div id="output"><p role="status" id="status">核对输入后运行。</p><div id="results"></div></div></div>`;
            root.querySelector("button").onclick=()=>dialog.close();
            document.body.append(dialog);mountResearch(root,key);
        }
        dialog.showModal();
    });
}
$("model-tools").onclick=()=>menu.showModal();
