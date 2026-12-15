// Plain-language explanations for the controls already present in the 0D editor.
const hints={
    R:"给定流量下的线性压降系数。R 越大，同一压差下流量越小。",
    Rp:"入口与储血腔之间的阻力，主要控制快速压力响应。",
    Rd:"储血腔下游的阻力，与 C 共同决定舒张期排流时间尺度。",
    C:"压力每增加一个单位可多储存的血量。相同充盈量下，C 越大，压力增量越小。",
    L:"流量变化率对应的惯性压差系数，反映血流加速或减速的阻力。",
    K:"随流量平方增长的附加压降系数，计算项为 K|Q|Q。",
    P:"该节点保持的压力。所需进出流量由网络确定。",
    Pext:"作用在腔室外部的压力，参与计算跨壁压。",
    Ptm0:"用于标定阻力的参考跨壁压。",Pzf:"控制微循环流动停止的阈值压力。",
    Vinit:"仿真起点的腔内容积，影响初始压力和系统总血量。",
    V0:"用于计算弹性压的参考容积，线性模型中对应零跨壁压。",
    Qinit:"带惯性支路的初始流量，正值沿入口指向出口。",
    Qsource:"正值表示向该节点持续注入流量，负值表示抽取。",
    Ep:"心肌未激活时的弹性，影响舒张期的压力与充盈。",
    Ea:"激活函数的弹性增量系数，与基础弹性共同决定时变弹性。",
    activation:"决定心动周期内激活函数的形状及其时间参数。",
    start:"相对于心搏起点的激活开始时间。",rise:"激活从零上升至峰值所用时间。",
    fall:"激活从峰值回落至零所用时间。",hr:"心动周期时长为 60 / 心率，单位为秒。",
    steps_per_cycle:"每拍划分的时间步数，决定积分步长和波形时间分辨率。",
    min_cycles:"开始判定周期收敛前至少运行的拍数。",max_cycles:"计算拍数上限，到达此值时可能尚未收敛。",
    stable_cycles:"连续满足误差要求的拍数。",tol:"相邻心搏达到周期稳定时允许的误差。",
    CQ:"孔口流量与压差平方根之间的比例系数。",Amax:"瓣膜完全打开时的最大有效面积。",
    Amin:"瓣膜关闭时保留的有效面积。",length:"用于计算瓣膜处血流惯性的等效长度。",
    rho:"血液单位体积的质量。",zeta0:"瓣膜初始开度，0 表示关闭，1 表示完全打开。",
    Kvo:"正向压差驱动瓣膜开启的速度系数。",Kvc:"反向压差驱动瓣膜关闭的速度系数。"
};
export function parameterNotes(panel){
    const note=document.createElement("div");
    note.className="in-note";note.setAttribute("role","status");
    for(const field of panel.querySelectorAll("[name]")){
        const hint=hints[field.name];if(!hint)continue;
        const label=field.closest("label");if(!label)continue;
        label.title+=" · "+hint;
        const show=()=>{note.textContent=field.name+"　"+hint;label.after(note);};
        field.addEventListener("focus",show);
        field.addEventListener("blur",()=>note.remove());
    }
}
