# 跨仓库同步与原生集成

## 完整工作区包

[工作区集成与验收](workspaces.zh-CN.md)补充 EONMedImage、EONMesh 管道生成和 EONSim-new 单进程适配。完整包使用独立的 modules 清单。以下日期记录对应心血管基础包，保留原有核验范围。

## 2026-12-20 核验范围

以 [modules.json](../packaging/modules.json) 中的完整 Git 提交号为准。便携包在 `engine/native/modules.json` 保留相同的清单。更新工作台时应一并更换程序、求解器、算例和参数描述，单独覆盖某个 EXE 可能使求解输入与界面不一致。

| 仓库 | 版本 | 在 Studio 中的使用方式 |
| --- | --- | --- |
| EONCardio0D | `fe97d8b` | 0D 回路、时变边界、袖带、编译期参数提取 |
| EONCardio1D | `fcc798a` | 树库、1D 求解、末端负载、结构树与耦合端口 |
| EONCardioCoupling | `930e242` | 工作台拓扑编译、跨域推进、周期检查与变量步长 |
| EONOpt | `e128a2f` | 参数分析、拟合与反演工具 |
| EONWaveAnalysis | `5500942` | 波分析和心脏回放。新增的出口负载推断目前从 `engine/native/eon-infer.exe --help` 进入 |
| EONMesh | `be97cef` | WPF 通过 SDK 读取和检查 Tet4 网格。中心线 Hex8 生成功能保留在 EONMesh，工作台尚无生成入口 |

另核对了 EONMedImage 的 `9a72fff` 和 EONSim-new 的 `5c2ea10`。影像分割和三维求解器仍独立部署，不随此 Windows 包分发。

## 更新步骤

1. 分别核对工作仓库的未提交文件、本地分支和远端 main。对已压缩合并的分支比较文件树。保留开发分支和未提交修改，排除 build 目录下带 Studio 补丁的临时检出。
2. 更新清单和 [工作流](../.github/workflows/studio.yml) 的检出版本及构建记录。在新版 1D 上运行 `python packaging/import_trees.py <1D 仓库路径>`。单独检查 55 动脉的顺序、几何和标签，再更新来源。运行 `python tests/check_module_pins.py` 核对所有引用。
3. 在一次性检出目录按工作流顺序应用袖带、时变边界及结构树补丁。0D 的参数定义已拆分到多个头文件，反射输入摘要应包含新文件。保留耦合器对解析雅可比的适用条件，遇到时变边界或袖带时检查回退路径。
4. 用 `tests/reflect_inputs.py` 验证仅修改求解器后新字段可达编辑器、参数研究、AI 和耦合清单。用 `tests/check_reflected_mixed.py <engine 目录>` 验证真实求解、敏感性分析及反演，输入和输出路径均包含中文和空格。
5. 检查单端与成对末端负载、不同周期采样数、袖带耦合和 1D 波形。完整解压后以 `EONStudio.Native.exe --native-check <空的结果目录>` 检查原生工作台。复核导出图、网格错误提示以及运行时文件摘要。

## Windows 路径约定

保留系统传入的宽字符路径，使用原生文件流打开清单并交给 YAML 解析器。版本查询和求解必须共用同一个入口。仅在纯英文临时目录执行测试会漏掉中文路径被错误转换后无法创建结果目录的问题。
