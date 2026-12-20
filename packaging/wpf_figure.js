// Only plotted values cross the desktop boundary. Paths, keys and solver
// requests remain inside the local editor.
export async function openFigure(spec){
    try{
        const {title="",xlabel="",ylabel="",source}=spec;
        const series=spec.series.map(({name="",discrete,p})=>({name,discrete:!!discrete,p}));
        if(source){
            const {csv,xKey}=source;
            const response=await fetch("/api/studio/curves",{method:"POST",headers:{"Content-Type":"application/json"},
                body:JSON.stringify({csv,keys:[xKey,...series.map(s=>s.name)]})});
            const data=await response.json();
            if(!response.ok)throw Error(data.error||"无法读取完整采样");
            series.forEach((s,i)=>{s.p=data.rows.map(row=>[row[0],row[i+1]]);});
        }
        if(!window.chrome?.webview?.postMessage)throw Error("请在 EONStudio 桌面程序中打开独立图窗");
        if(!series.length||series.length>32||series.reduce((sum,s)=>sum+s.p.length,0)>200000)
            throw Error("每个图窗最多支持 32 条曲线，共 200000 个采样点");
        window.chrome.webview.postMessage({type:"eon-figure",title,xlabel,ylabel,series});
    }catch(error){
        window.alert(error.message);
    }
}
