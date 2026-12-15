# EON Studio

Windows 原生 0D–1D 心血管建模工作台，研究预览版。当前示例为短瞬态合成网络，仅用于检查软件接口与守恒。未进行生理校准或临床验证。

## 在 Windows 上开始

1. 从 [Studio 构建记录](https://github.com/saitoasukakawaii/EONStudio/actions/workflows/studio.yml) 打开通过检查的运行，下载 `EONStudio-win-x64`，解压全部文件，运行 `EONStudio.exe`。包内含 .NET 10 运行时和 C++ 工程库。使用 MSVC 动态运行库的构建还需安装 VC++ x64 运行库。
2. 默认打开 [pulse.eon](examples/pulse.eon)。选中血管 aorta，在属性面板修改长度 L 或网格数 M。几何量使用米，压力边界 P 使用 mmHg，血管参考压力 Pd 使用 Pa。输入小数时使用英文句点。
3. 在左侧添加组件，拖动节点排版，从一个圆点拖到另一个圆点形成连接。在右侧列表选中连接后可将其断开。单端口为 p，双端口从左至右为 in、out。连线定义液压连通关系，流动可反向。点击“适应画布”复位视图。
4. 使用“保存”保留未接完的草稿。工程文件只保存模型和布局。另存时会将省略的组件默认值写入文件。
5. 要检查工程或计算，打开“工具设置”，依次选择受信任的 Python 3 解释器、[multiscale_graph.py](https://github.com/saitoasukakawaii/EONCardioCoupling/blob/29efeba76f05bce90e58bea61fba1a4431abd146/tools/multiscale_graph.py) 和原生 `eon-multiscale.exe`。仅编译检查时可取消最后一步。脚本只需 Python 标准库。求解器需保留配套 DLL。三者均为外部工具，未随桌面包提供。
6. 点击“检查工程”运行原生结构校验和上游图编译器。点击“运行”将重新编译当前内存快照，随后启动独立求解器。点击“停止”请求终止进程树。运行期间禁止修改工程。
7. 在“结果曲线”下拉框切换瞬态接口压力和体积残差，或浏览周期计算末拍的 SI 通道。周期完成和周期收敛分开显示。图表对应上一次运行快照，参数修改后须重新运行。

“任务目录”打开最近一次任务。每次运行使用独立的 `%LOCALAPPDATA%\EONStudio\runs\` 子目录，保留 input.eon、manifest.json、run.log、error.log 和 output 下的原始文件。实时面板限制刷新频率，完整输出以磁盘日志为准。成功预览要求进程退出码为零、回执与计算模式一致且曲线数据可读。超过 200 万个预览值时请直接处理 CSV。

## 兼容范围

- 支持 .eon v2 的 Pressure、C、Chamber、R、RL、Valve、RCR、Junction、Vessel1D、TaperedVessel1D 和 Vein1D。校验器拒绝 Network1D 封装树、旧版文件和未知字段。纯 0D 网络请使用 EONCardio0D。
- 可编辑基础标量参数。已有 periodic 和 coupling 嵌套设置保留并只读展示。上游编译器负责物理接口规则与数值预算。
- WPF Fluent 主题、AvalonDock、Nodify、ScottPlot.WPF 组成 Windows 客户端。C++17 通过 C ABI 和 P/Invoke 提供结构校验，求解内核独立维护。macOS 和 Linux 当前只验证原生库。后续客户端分别计划使用 AppKit + SwiftUI 和 Qt 6 Widgets。

## 构建与测试

Windows x64 构建需要 Visual Studio C++ 工具链、CMake 3.20+ 和 .NET 10 SDK。使用 PowerShell 在仓库根目录执行以下命令。

```powershell
cmake -S . -B build -A x64
cmake --build build --config Release
dotnet publish windows/EONStudio.csproj -c Release -r win-x64 --self-contained true -o out
.\out\EONStudio.exe
```

CMake 按 SHA-256 校验 nlohmann/json 3.12.0 单头文件。离线时可传入 `-DJSON_INCLUDE_DIR=路径` 指向包含 nlohmann/json.hpp 的目录。NuGet 依赖需事先还原。

[CI 配置](.github/workflows/studio.yml) 固定了三个求解仓库的版本，包含可复现的原生构建命令。测试覆盖各平台工程检查、Windows 发布包启动与工程重开、进程异常与取消，以及 Linux 实际耦合计算。守恒检查从 exchanges.csv、ledger.csv 和 interfaces.csv 重新求和，原始证据见 studio-native-evidence 构建产物。
