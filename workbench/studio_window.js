const kind=new URLSearchParams(location.search).get("view");
document.body.className=kind;
try{
    const receive=window.opener?.studioReceive;
    if(!receive)throw Error("请在原工程里打开分析或绘图窗口");
    const payload=receive(location.hash.slice(1),window);
    document.getElementById("waiting").remove();
    if(kind==="figure"){
        const {editFigure}=await import("./plot_window.js");
        await editFigure(payload);
    }else if(kind==="tree-waves"){
        const {renderTreeWaves}=await import("./tree_waves.js");
        renderTreeWaves(payload);
    }else if(kind==="mixed"){
        const css=document.createElement("link");
        css.rel="stylesheet";css.href="multiscale.css";document.head.prepend(css);
        document.body.classList.add("flat-workbench");
        payload();
    }else{
        const {zeroStudy}=await import("./zero_window.js");
        await zeroStudy(kind,payload);
    }
}catch(error){
    document.body.textContent=error.message;
}
