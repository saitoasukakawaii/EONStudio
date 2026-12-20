// A native junction has at most four incident characteristics. Larger modules
// use a balanced, explicit network. Every extra link is a real, editable vessel.
export function junctionNetwork(catalog,n,m,length=.02,radius=.003){
    if(![n,m].every(x=>Number.isInteger(x)&&x>=1)||n+m>64)throw Error("进、出端各至少 1 个，合计最多 64 个端口。");
    if(![length,radius].every(x=>Number.isFinite(x)&&x>0))throw Error("管长和半径须为正数。");
    const network=[];
    let id=1,inlet=0,outlet=0,link=0;
    function add(sn,tn,label){
        network.push({...catalog.Vessel1D.defaults,label,sn,tn,L:length,R0:radius,h0:.1*radius,M:Math.max(8,Math.ceil(length/.005))});
    }
    function group(center,count,enter,fan){
        const k=Math.min(fan,count);
        for(let i=0;i<k;i++){
            const size=Math.floor(count/k)+(i<count%k?1:0),end=++id;
            const label=size>1?"Link"+(++link):enter?"In"+(++inlet):"Out"+(++outlet);
            if(enter)add(end,center,label);else add(center,end,label);
            if(size>1)group(end,size,enter,3);
        }
    }
    group(1,n,true,m===1?3:2);
    group(1,m,false,n===1?3:2);
    return network;
}

export function configureJunction(catalog,accept){
    const dlg=document.createElement("dialog");
    dlg.className="research-dialog studio-junction";
    dlg.innerHTML=`<form><h3>自定义节点条件</h3>
        <div class="research-row"><label>入口数 N <input type="number" name="n" min="1" max="63" value="2"></label>
        <label>出口数 M <input type="number" name="m" min="1" max="63" value="2"></label></div>
        <div class="research-row"><label>支管长度 (mm) <input type="number" name="length" step="any" value="20"></label>
        <label>支管半径 (mm) <input type="number" name="radius" step="any" value="3"></label></div>
        <p>流量守恒　ΣQ入 = ΣQ出<br>总压连续　P + ρu²/2 相等</p>
        <p class="junction-hint"></p><div class="research-row"><button type="button">取消</button>
        <button type="submit" class="research-save">生成节点模块</button></div></form>`;
    const form=dlg.querySelector("form"),out=form.querySelector(".junction-hint");
    function preview(){
        try{
            const [n,m,l,r]=[...form.querySelectorAll("input")].map(e=>e.valueAsNumber);
            const network=junctionNetwork(catalog,n,m,l/1000,r/1000);
            const extra=network.length-n-m;
            out.textContent=n+" 进 "+m+" 出 · "+(extra?
                "超过单节点 4 端口上限，将增加 "+extra+" 段 Link 连接管，形成多级节点。连接管有容积、阻力和传播时间。":
                "单节点，每个端口带一段弹性支管。")+" 双击模块可分别编辑管段。";
            return network;
        }catch(e){out.textContent=e.message;}
    }
    form.oninput=preview;
    form.onsubmit=e=>{e.preventDefault();const network=preview();if(network){dlg.close();accept(network);}};
    form.querySelector("button").onclick=()=>dlg.close();
    dlg.onclose=()=>dlg.remove();
    document.body.append(dlg);preview();dlg.showModal();
}
