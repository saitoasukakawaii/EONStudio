# Windows 闭源发行依赖审查

2026-12-20 · 适用于本地 `EONStudio-WPF-Speed-win-x64-20261220.zip`，SHA-256 为 `4ab1d806319782766a1d65e446b75b7031c8009d5e8df65f58a274782964a158`。这是研发包的工程审查。尚未核实所有权属合同、第三方源码交付与用户许可条款，不能据此批准对外发行。

## 原生 C++ 结构树构建

2026-12-20 · `EONStudio-WPF-CppTree-win-x64-20261220.zip`，SHA-256 为 `2d377b4a673fa12677dccbd7d1ac712bbae89c927d1d64400c33f6d5ba74c82f`。新编译了 HREATS 和独立微循环。两个程序共用 EONCardio1D 的 C++ 树模型，周期逆变换由 Studio 的 C++ 代码提供。[构建与结果核对](cpp-smalltree.zh-CN.md)记录了基线与已知波形差异。

- 检查 495 个 EXE、DLL、PYD 的 PE 导入表，并检索旧例程和库符号。未发现 libquadmath、libgfortran、FFTW、CJY01、旧阻抗驱动。新构建不再编译 `root_imp.f90`、`special_functions.f90` 或其他 Fortran 对象。旧基线和诊断对照程序仅留在本机测试目录。
- `engine/native` 保留 libgcc、libstdc++、libwinpthread，其他程序仍然需要它们。历史构建机清单中的编译工具与本包实际装载的依赖分开记录。未对第三方源码、模型数据或其他商业发布条件做权利确认。

## 后续 WPF 绘图变更

2026-12-20 的 Figures 构建从 Windows 构建和分发清单中移除了独立绘图器及其 Matplot++、CImg 路径。旧包的绘图风险记录仅适用于旧构建。后续按实际分发版本检查 ScottPlot.WPF、ScottPlot、SkiaSharp、原生运行库与字体等，保留相应声明。其他模块的权属、再分发及数据来源仍须单独审查。

本机便携包 `EONStudio-WPF-Figures-win-x64-20261220.zip` 的 SHA-256 为 `1e2734d54dba9877c7e2ac8b8230804fa5d1eb85bb11eb9ecbac8858bffae96b`。解压索引中 343 个引擎文件的 SHA-256 一致。对发行目录的 EXE 和 DLL 做字符串检查未见 `cimg_library` 或 `Matplot++`。这种检查仅用于识别已知构建残留，不能证明所有二进制的来源或权属。

## 商业发布前应优先处理

| 组件与实物证据 | 风险和下一步 |
|---|---|
| EONOpt、EONCardio0D、EONCardio1D、EONCardioCoupling、EONWaveAnalysis | 按[版本锁定清单](../packaging/modules.json)核对签约单位、贡献者、学校和实验室的权利。固定版 [EONOpt 自述](https://github.com/saitoasukakawaii/EONOpt/blob/3a4465f2e3e387c30bfe9f6a7fcab8af248d9958/README.md)明确尚未选定许可证。其他四个本地源码副本根目录未见通用许可文件。持有完整权利的一方可另行授权，审查需留存依据。 |
| 旧版周期 SST 的 `root_imp.f90` | 源文件标注 Mette Olufsen、Math-Tech。需核实该版本的商用、修改及再分发授权，或独立重新实现阻抗模型后验证。Speed 和 Figures 构建移除了旧 `f90_tools.f90`，仍包含原始阻抗代码。特殊函数 CJY01 的作者 Shanjie Zhang 与 Jianming Jin 要求版权致谢，已收录到 `ThirdParty/CJY01.txt`。 |
| 旧版 `HREATS-TFBLAB.exe` 的 libquadmath | 在 Speed 和 Figures 包中， `eon-micro.exe` 已脱离 Fortran，HREATS 通过可替换的 `libquadmath-0.dll` 导入 `quadmath_snprintf`。包内有 LGPL 文本。对外分发前仍要准备匹配此 DLL 的完整库源码、补丁与构建材料，核对实际分发方式和用户协议。须保留用户替换兼容库、调试相关修改的权利，测试换库时完整性检查是否阻碍使用。 |
| 旧 Speed 包的绘图程序 `eon-plot.exe` | 导入表没有 CImg DLL，但二进制有 `cimg_library` 的方法和异常符号。Matplot++ 的 MIT 声明未覆盖所有嵌入代码。确认所用 CImg 头文件版本、许可证选择、修改记录与源码提供方式，同时核对 nodesoup 等内嵌组件。Figures 包已停用该路径。 |
| 血管树、参数、压力与流量数据 | 对 `engine/native-trees.json`、`engine/cases`、波形和预设逐项追溯原作者、附件版本、来源、商业再分发范围及修改说明。包内 `wave-lesion.md` 对 Jin 与 Alastruey 的一组补充材料标有 CC BY 4.0。其他论文数据必须分别确认。 |
| Windows 运行时 | `Microsoft.Windows.SDK.NET.Ref/10.0.19041.57` 元数据指向 SDK 许可链接，本机缓存没有许可正文。需对照实发文件、SDK 许可和可再分发清单。Python 附带的 `vcruntime140*.dll` 与 WPF 运行时相关组件也应按各自来源核对。 |

[GCC 12.2 的 libquadmath 许可](https://github.com/gcc-mirror/gcc/blob/releases/gcc-12.2.0/libquadmath/COPYING.LIB)第 4 和第 6 节涉及库副本、链接和再分发。选择动态链接后仍要处理随包 DLL 的分发义务。对静态链接还应评估目标文件、重新链接和书面提供等适用路径。[GCC 运行库例外](https://github.com/gcc-mirror/gcc/blob/releases/gcc-12.2.0/COPYING.RUNTIME)只适用于明确附加例外且满足编译条件的代码，不能直接套用到 libquadmath。发布前可将受许可保护的可替换库纳入独立的兼容性校验路径，保留默认的损坏检测和更换时的明确提示。

[CImg 官方说明](https://cimg.eu/)给出了核心库双重许可选择。优先评估所用版本是否可以采用 CeCILL-C 路径。微软的 [Visual C++ 再分发要求](https://learn.microsoft.com/en-us/cpp/windows/redistributing-visual-cpp-files)和 [Windows SDK 包信息](https://www.nuget.org/packages/Microsoft.Windows.SDK.NET.Ref/10.0.19041.57)应与本机安装许可一并核对。按 [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) 分享授权材料时，要署名、给出许可链接并说明改动。

## 已收集的声明与剩余核验

[声明收集脚本](../packaging/third_party.py)以实际发布的 `EONStudio.deps.json` 为准，读取匹配版本的 NuGet 缓存。新包 `ThirdParty/managed.json` 的 30 条托管及运行时记录有 29 条提供了声明文件路径，含 WebView2 的共享引用。这个比例只反映声明文件的收集情况。没有计入所有静态库、数据、脚本和原生 DLL。

- Dirkster.AvalonDock 4.74.1 使用 [Ms-PL](https://opensource.org/license/ms-pl)。保留原声明并核对目标代码的许可兼容性，若交付其源码，需按 Ms-PL 处理。
- [Nodify](https://github.com/miroiu/nodify/blob/v7.3.0/LICENSE)、[OpenTK](https://github.com/opentk/opentk/blob/4.9.4/LICENSE.md)、[GLWpfControl](https://github.com/opentk/GLWpfControl/blob/4.3.3/LICENSE.md) 按固定版本补入 MIT 署名及许可文字。ScottPlot、GLFW、WebView2 SDK、.NET 运行时保留包内可用的许可、版权及第三方声明。WebView2 Runtime 若改为随包交付需另审。
- SkiaSharp 3.119.0、HarfBuzzSharp 8.3.1.1 已附组件声明。原生包的汇总声明里可见 GIF 代码的多重许可。需要根据具体版本和启用的编解码器确认适用范围。不能把汇总声明里出现的每个许可证都推定为当前程序的许可证，亦不能只看 NuGet 顶层 MIT。
- `engine/python/LICENSE.txt`、PyYAML 的 `dist-info/licenses`、Drawflow 的 vendor 目录、JsonCpp 和 yaml-cpp 的 cases 目录已有许可资料。继续核实 CPython 嵌入包中的 OpenSSL、SQLite、libffi、压缩与 XML 组件及相应版本。特别检查有没有缺失 NOTICE。
- EONOpt 的 NLopt、OpenTURNS、Ceres、Ipopt 等适配器在[固定版本配置](https://github.com/saitoasukakawaii/EONOpt/blob/3a4465f2e3e387c30bfe9f6a7fcab8af248d9958/CMakeLists.txt)中默认关闭。以后启用时须重新审查。
- 新包本地编译器的 GCC、MinGW-w64 和 winpthreads 许可文件已附。旧工具仍带有不同版本的 UCRT64 运行库，应按每个二进制的实际构建环境补全来源。远端流水线生成的包须重新核对，不能复用本地审查结论。

## Eigen 使用范围复核

锁定的 EONCardio1D 版本已有[原生节点求解器](https://github.com/saitoasukakawaii/EONCardio1D/blob/33dbcd2de5e5a055765caa39cbdb8f1a445aaca4/include/eoncardio1d/JunctionRoot.hpp)。[上游迁移记录](https://github.com/saitoasukakawaii/EONCardio1D/blob/33dbcd2de5e5a055765caa39cbdb8f1a445aaca4/validation/native-junction-no-eigen.md)说明了历史用途。两管连接和狭窄求解 4 个未知量，分叉与汇聚求解 6 个，三分叉求解 8 个。现有 C++ 代码以定长数组、解析雅可比、带行缩放的部分选主元消元及回溯求解，不需要新建通用矩阵库。

Studio 的 Linux 工作流以前安装 libeigen3-dev，Windows 工作流下载 Eigen 头文件并传入未使用的 CMake 路径。两处已清理，并禁用 Eigen3 自动发现。[头文件检查](../tests/check_solver_headers.py)读取 GCC 依赖文件或 Ninja 依赖报告，要求出现原生节点求解器且没有 Eigen 头文件。节点测试覆盖 4、6、8 个未知量、奇异矩阵、正面积约束和失败回滚。另对实际方程做了 132 组雅可比检查。

此前发布的本地测试包仍保留原始构建环境清单中的 Eigen 字样。对 497 个 EXE、DLL、PYD 文件的辅助扫描未发现典型 Eigen 符号或头文件路径。模板内联及符号剥离可能消除这些痕迹，因此优先以实际编译依赖为依据。0D 仓库的 [svZeroDSolver 对照构建](https://github.com/saitoasukakawaii/EONCardio0D/blob/f7b6626fcbb5312e84d9032d8e1c4be82cd4736e/validation/svzero/sv.mk)单独使用 Eigen。该对照程序未随 Studio 分发。未来启用其他工具或引入新头文件时重新审查。

## 每次构建如何复核

1. 用实际 EXE 和 DLL 生成导入表，核对 PE 的非系统依赖闭包。对静态链接保留链接映射、编译器版本、编译选项和归档库来源。用符号表与源码交叉印证，剥离符号后的字符串扫描不足以判定许可。
2. 对照 `ThirdParty/managed.json`、包内各许可文件、`engine/native/NOTICE.txt`、上游依赖清单，清点新增和删除项。核实许可版本与文件哈希，给每个需要源码交付的库准备同版可获取的源包。
3. 分清安装工具与实际交付文件。将算法实现、第三方补丁、模型数据和外部 AI 服务分别登记。用户配置 API 凭据时另行审查服务条款和数据处理，防止授权检查或诊断上传病例与模型。
4. 商业发布前由权利人和法律顾问复核适用条款、最终用户协议、声明和源码提供方式。对最终签名后的 ZIP 再执行全套检查。
