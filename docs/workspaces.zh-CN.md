# EONStudio 多工作区使用与验收

完整 Windows 包解压后保留目录结构。EONStudio.exe 和 EONStudio.Native.exe 进入首页，工作区左上角可切换窗口。各工作区也可独立启动，关闭首页不会中断其他窗口。所有 EXE 共享同目录的 EONStudio.dll、.NET 运行时、engine 和 modules，单独拷贝一个 EXE 无法运行。

| 程序 | 输入与计算 | 后处理 |
| --- | --- | --- |
| EONCardio.exe | 0D、1D、0D–1D 耦合共用画布和模块库。默认打开 0D 闭环 | 原有独立图窗、波分析、参数研究及运行历史 |
| EONMedImage.exe | 单序列经典 CT 或 MR、NIfTI、NRRD、MHA、NPZ。高斯平滑、阈值或六邻域区域生长 | 正交切片、掩膜、中心线、截面编辑、带分叉的 1D 工程与 3D 管腔 |
| EONMesh.exe | 管道配方、CTA 的 tet_mesh 配方与同目录 NPZ、MSH。管道支持流固双域 | 端口分区、旋转、缩放、半域剖切、质量分布、独立 Tet4 检查和报告 |
| EONSim.exe | EONSim-new 的 YAML / JSON 算例。可从米制流体 MSH 生成一份可编辑的 Stokes 模板 | 直接打开 VTU，切换压力、速度模或分量等数值场，显示节点分布并导出 CSV |

## 从 CTA 生成血管树与分叉网格

1. 打开 EONMedImage，选「Y 形 CTA 示例」并按 F5。使用自己的影像时，先裁剪到目标区域，载入单序列目录或体文件，根据灰度调整阈值。示例阈值只适用于合成数据。在分割结果切片上按 Shift 单击目标管腔，再按 F5，可按 LPS 物理坐标选取六连通域。检查不同切面的掩膜是否漏支或连入邻近组织。
2. 设置截面间隔、短支阈值和闭运算半径，单位均为毫米。点「提取中心线与编辑截面」。重建采用最大六连通域，左上显示排除的体素和短支数量。闭运算默认关闭，打开后注意邻近血管是否粘连。短支修剪只影响中心线。分割参数或种子调整后需重新计算。
3. 在独立窗口中切换中心线投影，点击分支并滚动右侧截面。青色短线标出当前截面，橙色虚线保留原始轮廓。可拖动 24 个控制点，也可输入等效直径并应用。检查实时面积，必要时撤销或恢复原轮廓。建议重点复核分叉口、狭窄和两端。
4. 选择与影像相符的入口。示例选 N1。点击「生成模型」，取消勾选三维输出可以单独生成 1D。三维网格间距填 0 为自动，验收示例填 0.8 mm。修改入口、轮廓或网格设置后请重新生成。每次导出分别保留。
5. 「打开 1D 血管树」在新 EONCardio 窗口打开工程副本，双击树模块可检查每段和端口。段长、两端半径由截面确定，已转换为米。弹性模量 500 kPa、壁厚取平均半径的 10%、基压 10 kPa 和入口 25 Pa 三角脉冲为可编辑的试算条件。试算 0.2 秒、输出 200 个时间区间。开展研究前应重新设置材料、边界和工况。
6. 「3D → EONMesh」读取同目录的 eonmesh.json 与 lumen.npz，构建流体网格并复核质量。蓝色代表入口，青色代表管壁，红色代表出口。显示值 0、1、2 是分类色标。实际标签见 tree1d.json，入口 1，出口 2 及 100 起，壁面 3。端面范围是估计值。多出口模型禁用沿 +X 的直管求解模板。

点击「结果目录」查看 cardio.eon、tree1d.json 和 centerlines.csv。启用三维时另有以毫米为单位的 lumen.obj 和网格配方。EONMesh 输出网格使用米。跨机器移动时请保留整个目录。详细算法与独立处理命令见随包 cta-workflow.zh-CN.md。

当前适用于裁剪后的单入口、无环、单管腔血管树。分析外接框限 800 万体素，1D 最多 256 段。遇到闭环、夹层多腔或破口需单独建模。端面估计、截面编辑影响范围及材料参数均需人工复核。仅使用合成数据完成软件验证。

## 从合成管道开始

1. 在 EONMedImage 点击「载入示例」，按 F5。初始灰度阈值仅用于合成数据。实际影像按需要设置上下限，种子输入为 LPS 毫米坐标。DICOM 目录只放一组常规单帧 CT 或 MR，切片必须平行且等距。压缩传输语法需要可用解码器。仅在本机处理，输出目录可能含输入路径、配置和影像数据，请按原始数据的访问范围保管。
2. 选择 XZ 或 YZ 平面，滚轮移动切片。点击「独立绘图」或双击图像可查看沿体素 Z 轴的截面积或等效半径。二者按原始分辨率计算。屏幕灰度按分位数映射，导出的 PNG 是可视化图像。
3. 「等面积直管 → EONMesh」将每层掩膜总面积 A 转为等效圆半径 √(A/π)，沿体素 Z 轴选取最多 32 个截面，生成沿 +X 的直管配方。该近似丢弃中心线弯曲、截面形状和分叉，多个区域会合并计面积。用于单管方法测试。分叉请使用「提取中心线与编辑截面」。
4. 在 EONMesh 编辑 stations、sectors、radial_layers、axial_size 等字段并运行。生成器会复核输出。双域配方将 fluid.msh、solid.msh 分开保存。视图默认显示流体域，可另行打开固体域。最小平均比是四面体单元极小值，着色为相邻单元质量在节点上的算术平均。
5. 「传至 EONSim」只传递流体网格，默认按入口标签 1、出口 2、壁面 3 生成沿 +X 的 1 Pa 压差模板。务必核对边界方向、标签、物性与网格单位。按 F5 计算，选择速度模和「半域剖切」检查狭窄区。剖切按单元中心相对 Y 中面的所在侧取半域，显示保留单元的表面，未插值到精确截面。
6. 新工作区的每次计算写入独立目录。默认位置为 %LOCALAPPDATA%\EONStudio\Workspaces，可在左下更改。整目录移动后从首页打开 result.eonview 可以重读结果，保留其配套的 BIN、CSV 和网格。读取结果不运行原始算例，左侧仍是当前计算输入。0D/1D 结果继续从 EONCardio 的运行历史和结果包打开。

## GPU 显示

影像、网格和三维节点场的结果区右上角可以选择渲染方式和显卡，悬停查看完整名称和专用显存。默认以 D3D11 使用专用显存较大的兼容显卡。在带 Vulkan 的完整包中，展开列表选择「Vulkan · RTX 4060 Ti」等项目即可切换。选择只作用于当前窗口，保留当前相机、剖切状态和已加载的结果。远程桌面或多显卡跨屏显示时，可试用显示器所在显卡。

Vulkan 路径要求显卡驱动提供 Vulkan 1.3、动态渲染、几何着色器、Win32 外部显存与键控互斥量，并能与同一设备的 Direct3D 共享 BGRA 纹理。运行时从系统加载 vulkan-1.dll。无需单独安装 SDK 或着色器编译器。条件不满足时隐藏对应 Vulkan 选项。Vulkan 绘制失败会尝试同一显卡的 D3D11，再回到 CPU。最终显示仍使用 WPF 的 D3DImage。

GPU 负责影像切片和掩膜、网格、线框与三维场显示。原始节点数据、数值求解、分割算法、曲线统计和 CSV 保持原有精度与计算路径。极密的网格线会随屏幕上的间距缩小而淡出，放大后可查看。边缘抗锯齿可能使 GPU 与 CPU 导出的 PNG 在轮廓附近有细微差别。

## 三维求解环境

本机测试采用 EONSim-new 的 Linux 可执行文件，通过默认 WSL 发行版单进程运行，使用本机 PETSc、MPI、HDF5 等动态库。Windows 包不包含 WSL 系统或整套 Linux 依赖。在其他主机需准备兼容环境，或从「选择」指定已配好依赖的 eonsim 可执行文件。Windows EXE 直接启动，Linux 文件使用默认 /mnt 盘符挂载。只运行可信算例和程序。已验证 Linux 路径，尚未验证 Windows 原生求解器。

独立算例支持 mesh 和 fsi.domains.solid_mesh 指向的现有 MSH。相对路径从输入算例所在目录解析，运行副本改写为本次任务目录中的输入，主输出固定为 solution.vtu。其他外部资源、MPI 多进程、分区、集群提交、HDF5/XDMF 和整套高级参数尚未接入。多帧 VTU 载入末帧，可另行打开其他帧。后处理使用标量或向量节点数据。内置查看器面向线性 Tet4、Hex8、Wedge6、Pyramid5、Tri3 和 Quad4 的中小规模结果，最多 200 万节点和 200 万单元。影像最多 1.28 亿体素。

## 构建与回归

- Windows 的 MSVC 构建使用 Windows SDK 编译 eon_view 目标，链接系统 D3D11、DXGI、D3D9 与 D3DCompiler。将生成的 eon_view.dll 置于 NativeDir 再发布。支持 Direct3D 11.0 及以上硬件，无需安装 CUDA。检查完整包时设置 EON_TEST_REQUIRE_GPU=1，防止 GPU 出错转为软件模式后误报通过。
- 默认 CMake 构建只启用 D3D11 和 CPU。启用 Vulkan 时另加 `-DEON_VULKAN=ON -DEON_VK_INCLUDE=<Vulkan-Headers/include> -DEON_DXC=<dxc.exe>`。本地验证采用 [Vulkan-Headers 1.3.290](https://github.com/KhronosGroup/Vulkan-Headers/tree/v1.3.290) 与 [支持 SPIR-V 的 DXC 1.8.2407](https://github.com/microsoft/DirectXShaderCompiler/releases/tag/v1.8.2407)。常规 Windows SDK 的 dxc.exe 可能缺少 SPIR-V 生成器。编译时将六个着色器嵌入动态库，发布时保留 ThirdParty/Vulkan-Headers/LICENSE.txt。
- 设置环境变量 `EON_TEST_REQUIRE_VULKAN=1` 后运行下列两个测试。窗口测试选用首个兼容的 Vulkan 设备并验证来回切换和交互，离屏测试分别列出每块显卡通过检测的后端。两者都应在 Vulkan 不可用时失败。
- 在有 GPU 的 Windows 主机上运行 `python tests/check_rendering.py <程序目录> <新的验证目录> [更多 result.eonview 文件]`。测试使用 1,048,576 个三角形、1024 × 1024 × 48 合成体数据，并报告每个设备预热后 21 次绘制的中位耗时。每帧等待 GPU 完成，显示器刷新、桌面合成、初始上传与 PNG 回读不在该时间内。

- 在带有原生求解器和嵌入式 Python 3.13 x64 的心血管便携目录上构建。用当前 windows/EONStudio.csproj 执行 Release 自包含发布，保留原有 catalog.json 和 engine 文件。单独的 dotnet publish 不会下载三个仓库或 PETSc。
- 使用 packaging/stage_suite.py 给新目录加入模块。参数 --app 指向发布目录，--med、--mesh、--sim 指向三个仓库，--packages 指向 CPython 3.13 x64 的 site-packages，--solver 指向要随包测试的求解器。--archive 可选，目标 ZIP 必须尚不存在。模块依赖包括 EONMedImage 原生扩展 API 7、NumPy、SciPy、scikit-image、SimpleITK、pydicom、meshio、rich 及随包依赖，保留许可证和版本记录。
- 使用包内 engine/python/python.exe -I -B -X utf8 tests/check_cta.py <新目录> 验证旋转的合成 DICOM、种子、分支和网格。再运行 EONMedImage.exe --cta-check <另一个新目录>，检查 passed.txt、四张界面截图、solve1d/ports.csv 和网格报告。
- modules/sources.json 记录打包时各源码仓库的 HEAD。预编译求解器和原生扩展以实际文件摘要为准，仓库 HEAD 不能证明二进制来源。modules/files.json 与 engine/files.json 分开维护，更新计算适配器后重新构建清单。
- 执行 python tests/check_suite.py <解压目录> <新的验收目录>。依次验证首页、四个独立程序、真实合成管道计算、网格字节一致性、后处理重读和原工作台回归。无 WSL 的构建机可用 --skip-sim 选测，需单列未验证的三维计算。仅用合成数据验收，结果不用于临床决策。
