// Transfer in memory only. Never put model or observation data into a URL.
const pending=new Map(),active=new Set();
if(typeof window!=="undefined")window.studioReceive=(token,child)=>{
    const launch=pending.get(token);
    if(!launch||child.opener!==window||child.location.origin!==location.origin)throw Error("请从原工程重新打开窗口");
    pending.delete(token);
    active.add(child);
    child.addEventListener("pagehide",()=>active.delete(child),{once:true});
    return launch(child);
};
if(typeof window!=="undefined")window.addEventListener("pagehide",()=>{
    for(const child of active)if(!child.closed)child.close();
});
export function popout(kind,launch){
    const token=crypto.randomUUID();
    pending.set(token,launch);
    const popup=window.open("/studio_window.html?view="+kind+"#"+token,"_blank","popup,width=1240,height=840,resizable=yes,scrollbars=yes");
    // WebView2 can defer creation of a native child until its view is ready.
    setTimeout(()=>{
        if(pending.delete(token))alert("窗口未能打开，请允许本机工作台弹出窗口后重试。");
    },15000);
    return popup;
}
