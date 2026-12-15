# EON Studio

Windows 原生 0D–1D 心血管建模工作台，研究预览版。当前示例为短瞬态合成网络，仅用于检查软件接口与守恒。未进行生理校准或临床验证。

## 在 Windows 上开始

1. 将 Windows x64 便携测试包完整解压到本地目录，双击 `EONStudio.exe`。内含 .NET 10、工程校验库、嵌入式 Python、图编译器、耦合求解器和配套 DLL。保留同目录下的 `engine` 文件夹。公开的 [Studio 构建记录](https://github.com/saitoasukakawaii/EONStudio/actions/workflows/studio.yml) 中 `EONStudio-win-x64` 为仅含客户端的构建，需要自行配置外部工具。
2. 默认打开 [pulse.eon](examples/pulse.eon)。选中血管 aorta，在属性面板修改长度 L 或网格数 M。几何量使用米，压力边界 P 使用 mmHg，血管参考压力 Pd 使用 Pa。输入小数时使用英文句点。
3. 在左侧添加组件，拖动节点排版，从一个圆点拖到另一个圆点形成连接。在右侧列表选中连接后可将其断开。单端口为 p，双端口从左至右为 in、out。连线定义液压连通关系，流动可反向。点击“适应画布”复位视图。
4. 使用“保存”保留未接完的草稿。工程文件只保存模型和布局。另存时会将省略的组件默认值写入文件。
5. 首次使用完整包时，直接点击“检查工程”或“运行”。已有外部配置会继续生效。打开“工具设置”选择“是”可清除外部路径，恢复随包工具。选择“否”可依次指定受信任的 Python 3、[multiscale_graph.py](https://github.com/saitoasukakawaii/EONCardioCoupling/blob/29efeba76f05bce90e58bea61fba1a4431abd146/tools/multiscale_graph.py) 和 eon-multiscale.exe。仅检查工程时可跳过求解器。
6. 在“计算参数”选择瞬态或周期模式。点击“检查工程”运行原生结构校验和上游图编译器。点击“运行”将重新编译当前内存快照，随后启动独立求解器。点击“停止”请求终止进程树。运行期间禁止修改工程。
7. 在“结果曲线”下拉框切换瞬态接口压力和体积残差，或浏览周期计算末拍的 SI 通道。周期完成和周期收敛分开显示。图表对应上一次运行快照，参数修改后须重新运行。

“任务目录”打开最近一次任务。每次运行使用独立的 `%LOCALAPPDATA%\EONStudio\runs\` 子目录，保留 input.eon、manifest.json、run.log、error.log 和 output 下的原始文件。实时面板限制刷新频率，完整输出以磁盘日志为准。成功预览要求进程退出码为零、回执与计算模式一致且曲线数据可读。超过 200 万个预览值时请直接处理 CSV。

## 曲线对比、导出和历史记录

1. 在“结果曲线”中选择主曲线，再从“对比曲线”中选一个通道，点击“叠加”。同一张图最多显示 4 条曲线。只列出单位相同且每个采样时刻完全一致的通道。切换主曲线会清除叠加，底部显示采样数和主曲线的最小、最大值。
2. 瞬态结果提供各接口的压力和体积残差。周期结果从 periodic_channels.csv 读取通道类型，显示压力、流量、体积和面积。接口流量为相位区间的平均流入量，和血管内的采样流量含义不同，比较时请留意方向与定义。
3. 点击“导出 CSV”，在任务目录外保存当前图中的全部曲线。首列为 time_s 或 phase_s，后续各列带有通道名和当前显示单位。文件用带 BOM 的 UTF-8 编码，保留原始采样点和双精度数值。可用“停止”取消导出，先前的目标文件会保留。
4. 点击“运行历史”查看已完成的计算，选择一项并打开曲线。历史结果沿用原任务的时间轴与收敛状态。当前模型、编辑历史和未保存的参数会保留。“任务目录”可定位原始文件。
5. 选定主曲线后点击“对比任务”，选择另一条历史记录。仅叠加同计算模式、同名、同单位且采样网格完全一致的通道，不做插值。底部显示主曲线与最后一条叠加曲线的最大绝对差。跨任务 CSV 列名带完整任务 ID。同名通道在不同工程中可能对应不同物理位置，请核对任务快照。
6. 点击“沿程分布”查看指定血管上的压力（若有）、流量或横截面积。拖动滑块或逐帧查看。瞬态按 fields.csv 输出时刻读取，包含初始帧和终点。周期按末拍相位读取，单元中心坐标从 periodic_labels.csv 读取并与编译网格核对。空间窗口单独导出当前帧，横轴为 x_m 或 x_mm。
7. 勾选“常用单位”后显示与导出均采用 mmHg、mL/s、mm²、mL 和 mm，时间与相位仍以秒计。1 mmHg 按求解器约定换算为 133.322387415 Pa。取消勾选恢复原始 SI 数据。版本 2 索引校验瞬态 fields.csv 或周期 periodic_labels.csv。版本 1 仍可重开时间和相位曲线，查看沿程分布前需要重新运行。

## 波形测量与空间视图（0.4）

- 点击“波形测量”切换已叠加的通道。拖动 A/B 游标，或用方向键逐点调整。时间差与数值差按 B 减 A 计算。最小值、最大值、首次极值时刻、样本算术平均和峰峰值覆盖两点之间的闭区间。均值按采样点等权，不能用作非均匀时间网格的积分平均。周期结果只统计已记录的末拍相位，不补相位零或跨拍回绕。可导出统计 CSV。
- “沿程分布”中点击“时空云图”。横轴按血管轴向距离，纵轴从上到下按真实时间或相位，取最近采样帧。点击云图选择单元及时刻，用滑块或方向键可逐个访问所有原始样本。显示栅格最多 2048 行，稠密数据请用逐帧功能查看。点“测量单元波形”可分析选定单元的完整波形。
- “血管网络”按编译清单中的 1D 域、起点和终点编号连接，方向沿原始单元序号递增。色带按各单元数值着色，点击可选中血管与单元。只显示各域内部的拓扑，不表示解剖位置、血管间长度比例或通过 0D 元件的连接。云图和网络对每个物理量使用跨全部时刻及血管的统一色标，缺少该量的血管显示灰色。“导出当前帧”仍导出选中血管的沿程曲线。

## 运行记录完整性

新任务只有在求解器成功退出并通过结果检查后才生成 studio-result.json。重开前会校验工程快照、编译清单、完成回执和绘图数据的 SHA-256，并再次检查曲线结构。校验覆盖绘图所需的文件，其他原始数据和日志未纳入。旧版任务、只编译的任务以及失败或中断的任务不会出现在列表中，原始文件仍可在 runs 目录查阅。

## 撤销与工程恢复

使用工具栏或 Ctrl+Z 撤销、Ctrl+Y 重做。修改节点、连接、布局、属性或计算设置会清除旧曲线。删除节点和相连的边算一步，同一属性框内连续输入也算一步。保存后仍可撤销，标题中的星号表示存在未保存的编辑。切换工程后历史重置。最多可撤销 64 步，历史快照总量限制为 16 MiB。

未保存的编辑在约 2 秒内写入 `%LOCALAPPDATA%\EONStudio\recovery` 下独立的 .draft 副本。副本采用 .eon v2 格式，仅包含最近通过结构校验的模型、参数和布局。崩溃前尚未写盘的修改、无效输入、未应用的弹窗设置和撤销历史不会恢复。看到写入失败提示时请手动保存。

异常退出后，启动时可以将副本打开为未命名工程、删除该副本或取消并留到下次处理。其他运行中的工作台占用的副本会被跳过。恢复后请另存，原工程不会自动改写。保存成功、撤销至保存点或明确放弃当前工程时，会清理对应副本。

## 设置计算参数

“计算参数”窗口按常规、周期收敛和界面耦合分组。点击“应用”后设置才会进入工程，旧曲线随之清除。点击“取消”保留原工程。数值留空或下拉框选“默认”可恢复默认行为。字段下方显示对应的工程键名，右侧显示默认值。

- **瞬态**按指定时长运行，输出间隔控制场数据的保存频率。**周期**按心率确定每拍时长，末拍的相位点从一个相位间隔开始，到整拍结束。在窗口内切换模式会保留尚未应用的编辑。切回瞬态并应用会移除 periodic 配置。
- **周期收敛**按相邻两拍比较。首拍只提供基准。例如连续稳定拍数为 2 时，至少需要 3 拍才能收敛。即便未收敛也能预览完整末拍，状态会显示已计算拍数和连续稳定拍数。程序核对 periodic.json、complete.json 和末拍相位网格。
- **界面耦合**支持 dense 和 sparse_gmres。显式设置耦合参数时，外部求解器必须支持 `--coupling-options-version` 并返回 `EON_MULTISCALE_CONTROLS_1`。未填的流量绝对和相对容差在瞬态下默认为 1e-12 m³/s 和 1e-8，在周期下默认为 1e-13 m³/s 和 1e-9。显式值会跨模式保留。
- **快速检查**可从 pulse.eon 开始，周期模式设每拍 16 个相位、最大 2 拍、连续稳定 2 拍，选择 sparse_gmres 和重启长度 12。预期状态为完成 2 拍且未收敛。该检查只验证参数传递和结果读取。

## 兼容范围

- 支持 .eon v2 的 Pressure、C、Chamber、R、RL、Valve、RCR、Junction、Vessel1D、TaperedVessel1D 和 Vein1D。校验器拒绝 Network1D 封装树、旧版文件和未知字段。纯 0D 网络请使用 EONCardio0D。
- 可编辑基础标量和 periodic、coupling 嵌套设置。导入和保存时检查字段名、类型与取值范围。上游编译器负责物理接口规则与数值预算。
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


## Windows 一体化测试包

[portable 作业](.github/workflows/studio.yml) 使用 UCRT64 GCC 和 GFortran 构建完整 0D–1D 进程，并记录原生依赖、编译选项和各仓库提交。MSVC 工程库采用静态 CRT。通过 PE 导入表递归收集求解器需要的非系统 DLL。打包脚本核对 CPython 3.13.12 嵌入式发行包的 SHA-256，随包工具使用相对安装目录，在每次任务前校验文件。校验值用于发现文件损坏，不能替代发布者签名。

在 Windows 上按工作流完成编译和 mixed-payload 暂存后，可以用以下命令组装并验证便携包。输出目录和 ZIP 路径应为新建路径。

```powershell
dotnet publish windows/EONStudio.csproj -c Release -r win-x64 --self-contained true -o portable
python -B packaging/stage_windows.py --app portable --native mixed-payload --archive EONStudio.zip --cache python.zip
python -B packaging/test_portable.py EONStudio.zip evidence
python -B coupling/tests/audit_multiscale_gui.py evidence/native/output
python -B tests/audit_exports.py evidence
```

测试在含中文和空格的临时目录启动 ZIP 内的工作台，只保留 Windows 系统搜索路径。运行默认瞬态工程和两拍稀疏 GMRES，重开结果并对照原始数据。此测试使用默认工具配置，建议在无外部工具覆盖的测试账户下运行。公开的 studio-portable-evidence 包含校验记录、合成算例输出和依赖信息。内部测试 ZIP 与公开客户端分开交付。正式分发前仍需完成第三方许可审查和签名。

### Y 形分叉示例

工具栏的“分叉示例”载入 fork.eon。算例采用 EONCardioCoupling 29efeba 的 examples/multiscale/bifurcation.eon 参数，在工作台中按流向重新布置。运行后打开“沿程分布” → “血管网络”，点击 root、left、right 任一色带查看单元值，再选择“测量单元波形”。Windows 便携包测试逐一切换三条血管，并对照原始 fields.csv 核对末帧全部 30 个单元的坐标和压力。

“波形测量”和“沿程分布”窗口的“导出 PNG”会保存当前视图、单位和读数。对于超出可视范围的网络，只保存窗口内可见部分。PNG 和 CSV 均须保存在运行目录外。
