import {createWorkbenchOnboarding} from "./workbench_onboarding.js";

const pages={
    studio:[
        ["modes","选择研究方式","在同一张画布搭建 0D、1D 或耦合模型。可新建空白模型或从算例开始。"],
        ["examples","使用模型工具","进入工作台后打开「模型工具」。当前工程分析和独立算例分开列出。"],
        ["search","查找算例","按名称或来源搜索。单击算例，将副本载入可编辑画布。"]
    ],
    surface:[
        ["geometry","设置管腔","选择已有动脉段或填写尺寸。局部形态支持狭窄和动脉瘤。"],
        ["view","查看表面","按住鼠标拖动旋转，滚轮缩放，双击恢复视角。"],
        ["stl","导出几何","保存毫米尺度的开放表面。两端未封闭，尚未生成体网格。"]
    ],
    research:[
        ["labs","选择专题","切换专题会离开当前实验。建议先保存需要的结果。"],
        ["inputs","核对输入","检查参数、数据来源和单位。原生计算仅在点击运行后启动。"],
        ["submit","运行并导出","在结果区选择曲线，打开科研绘图调整坐标和图例，或直接下载原始数据。"]
    ]
};
const page=location.pathname.split("/").pop().split(".")[0];
createWorkbenchOnboarding({key:"studio-guide-"+page,steps:pages[page].map(
    ([target,title,description])=>({target,title,description,state:"随时按 Esc 退出引导。"})
)});
