# EON Studio 0.11.0 原生 Mac 工作台

使用者先看[工作区与 Windows 功能对照](PORTING.md)和[操作便利性审查](USABILITY.md)。主应用包含四个工作区和原有的三维分析窗口。四个同级应用可直接进入各自的工作区，使用主应用中的计算资源。交付包在 Apple Silicon、macOS 26.3、Apple M4 Pro 上验证。完整包暂定最低系统为 macOS 26，Swift 客户端的编译目标为 macOS 14。随包动态库的部署目标决定了完整包的最低版本。

## 从应用开始

解压 `EONStudio-0.11.0-macOS-arm64.zip` 后双击 `EONStudio.app`。默认配置即可离线运行本机求解器，无需自行安装 .NET SDK、Python、MPI、WSL 或开发工具。使用在线服务需要另行配置。可用下列方式验证常用操作。

1. 在首页选择“随包样例 → 左心室与体循环”，按 F4 检查工程，再按 F5 计算。⌘L 查看结果，双击曲线打开独立图窗。更改参数并保存 `.eon` 后重新打开。
2. 在 EONCardio 中选择一棵血管树或三树闭环，双击树进入内部，查看外接端口和试算设置。使用研究和后处理菜单查看沿程场、压力分离、离散加密和参数研究。修改树后先应用到工作台。
3. 按 ⌘2 从合成管道开始。运行影像分割，将等效直管传给网格工作区，再把流体网格传给 EONSim。每一步均可单独保存输入和输出。等效管适用于单管方法测试，保留的只有各截面总面积及层间距。
4. 按 ⌘5 打开三维分析。内置弓部第 5 拍有 40 对流固快照，夹层第 5 拍有 20 对。空格播放、方向键切帧、⇧⌘0 复位，支持剖切和跨帧锁色。曲线导出保留秒、m³/s、m² 和 Pa。弓部可查看分区指标、有效面和刚柔壁对照。
5. 在夹层对照中查看 12 对同位置真、假腔的压差与 8 组试验。压差取真腔减假腔。两处破口方向均以真腔向假腔为正。原始值异号、含零或修正改变符号时，程序提示暂不判断净流向。修正值用于示踪剂估算。
6. 在三维分析中打开单拍算例或 `.eoncase`。核对坐标、端口、材料和相位后选择进程数。也可打开完整的 `result.eonview`、PVD、PVTU、VTU、MSH。配对序列要求流体和管壁时刻匹配。保留病例记录、分区映射与伴随数据表才能恢复解剖名称。

7. 按 ⌘K 搜索“出口 调节”或“四腔心脏”，回车打开。检查参考流量和逐拍更新间隔，运行后对照同一工程快照的开关结果。通过历史记录恢复原来的计算。
8. 按 ⌘K 搜索“CTA 分叉”，回车后按 F5。打开“血管重建”与“沿程复核”，点曲线转到对应截面。⌘S 保存 `.eoncta`，可从文件继续复核。生成 1D 和参考网格后选择打开工程或交给 EONMesh。研究参考网格需单独检查质量和边界。

主应用也支持命令行指定第一个工作区及文件。在解压目录执行，`--workspace` 可取 `main`、`cardio`、`image`、`mesh`、`sim` 或 `viewer`，`--open` 为可选参数。

```bash
./EONStudio.app/Contents/MacOS/EONStudio --workspace cardio
./EONStudio.app/Contents/MacOS/EONStudio --workspace sim --open "/完整路径/病例.eoncase"
```

## 原生工程

- 在 Xcode 打开 [Package.swift](../Package.swift)。窗口、命令与文件入口位于 [Studio.swift](Sources/Studio.swift)、[StudioSession.swift](Sources/StudioSession.swift) 和 [StudioCommands.swift](Sources/StudioCommands.swift)。AppKit 处理画布坐标、选择及独立图窗，Metal 绘制网格，CPU 光栅化提供后备路径。
- [CardioStore.swift](Sources/CardioStore.swift) 维护工程快照、待应用的更改、历史与结果状态。[CardioService.swift](Sources/CardioService.swift) 启动本机 .NET 10 无界面工作进程。它通过标准输入、输出交换单次请求，共用 [Windows 工程及求解代码](../engine/Cardio/Cardio.csproj) 与 C++ arm64 计算程序。工作区无须启动 HTTP 服务。
- [SuiteStore.swift](Sources/SuiteStore.swift) 和 [SuiteService.swift](Sources/SuiteService.swift) 负责分割、网格与有限元工作区。[SuiteWorker.py](../engine/SuiteWorker.py) 由随包 CPython 隔离运行。原有的 [launch.py](launch.py) 处理病例和 MPI 启动。已保存的外部工具路径优先，恢复默认时清空相应自定义路径。只选择自己信任的程序。
- 按 `packaging/modules.json` 固定心血管、波分析与优化源代码。影像和网格按完整工作区 `sources.json` 中的基线及补丁构建。Mac 使用本次复核的 EONMesh `238002a29f` 加补丁，Windows 旧打包清单中为 `be97cefd07`。准备步骤在专用构建目录中检出依赖，避免覆盖同级开发仓的修改。

## 开发和构建

Swift 客户端测试可在本仓库根目录直接执行。脚本兼容只有 Command Line Tools 的环境。测试包括工程、交互状态、文件分派、离散测量和数据校验。运行完整计算需要下文生成的运行时及示例。

```bash
bash macOS/swift-package.sh test -j 4
```

完整构建按包含九个同级仓库的工作区组织。单仓源码归档含 `EONStudio` 目录，完整运行时还需要其余仓库、依赖和数值数据。持有完整跨仓归档时，在归档解压目录执行 `python3 scripts/bootstrap.py build/research --mac-petsc --native-studio`，进入 `build/research` 后再执行下面的步骤。

1. 准备 Apple Silicon Swift 6 工具链、CMake、Ninja、Node.js、uv、Python 3.12、Homebrew 的 yaml-cpp、jsoncpp、Eigen、WebP 及匹配的 PETSc、MPI、HDF5、METIS。已测 Swift 6.3.3、PETSc 3.26.2。按工作区说明加载 PETSc 环境和 pkg-config 路径。
2. 将 .NET 10 arm64 SDK 放在 `build/dotnet`，或用 `EON_DOTNET_ROOT` 指向包含 `dotnet` 可执行文件的 SDK 目录。已测 SDK 10.0.100。Python 需含可重定位的 `libpython3.12.dylib` 和标准库，默认使用 uv 的独立 CPython。`EON_PYTHON` 可指定解释器。首次安装依赖需要网络或本地缓存。
3. 以下命令均在完整工作区根目录执行。若已有 `build/sim/eonsim` 和配套环境，可跳过数值组件构建。应用构建按需生成两套演示数据，使用工作区内的对照表。

```bash
uv venv --python 3.12 .venv
uv pip install --python .venv/bin/python -r requirements-mac.txt
bash scripts/build-macos.sh --numerics-only
bash scripts/build-studio.sh
bash EONStudio/macOS/package.sh "$PWD/build/mac"
```

`macOS/assemble-engine.sh` 编译心血管和影像网格组件，组装包内运行时、动态库与来源清单。`macOS/build.sh` 编译原生程序和图标并校验五个应用。仅改 Swift 时可用 `EON_USE_STAGED_RUNTIME=1 bash scripts/build-studio.sh`。仅需重新组装运行时且底层 C++ 源码与依赖均未变动时可用 `EON_REUSE_NATIVE=1 bash scripts/build-studio.sh`。修改底层求解器或头文件后请完整构建。

在完整工作区中运行 `bash EONStudio/macOS/swift-package.sh run` 可调试 SwiftPM 客户端。默认读取 `build/mac-port/runtime` 和 `build/mac/EONStudio.app` 中的样例。如果默认应用版本与源码不匹配，运行脚本会优先查找同版的 `build/mac-0.11/EONStudio.app`。可显式设置 `EON_STUDIO_DEV_APP` 指向可信的主应用绝对路径。此时心血管、影像、求解器、示例和 WebP 均使用指定应用的资源。脚本还会核对版本和签名。Xcode 可在运行方案中配置同名变量。正式应用始终使用包内资源。

在完整工作区执行以下命令，可让 SwiftPM 测试直接核对指定应用的算例、影像、解剖样例和 WebP 编码。

```bash
EON_STUDIO_DEV_APP="$PWD/build/mac-0.11/EONStudio.app" bash EONStudio/macOS/swift-package.sh test -j 4
```

## 验收和归档

- `bash EONStudio/macOS/verify-port.sh "$PWD/build/mac/EONStudio.app"` 检查本机构建。`bash EONStudio/macOS/package.sh "$PWD/build/mac"` 在指定构建目录内生成版本化 ZIP，从带中文和空格的路径解压，使用受限环境重跑整套检查，最后写入 SHA-256。若使用独立的 `build/mac-0.11` 目录，替换两条命令中的路径即可。此步骤需要本机 MPI 回环通信及 Metal 设备访问。测试离屏绘制自己的视图，不读取桌面。
- `python3 scripts/package-studio-source.py` 生成新版源代码和配套补丁，并在独立检出目录复核补丁还原结果。原研究归档及历史校验值单独保留。
- 查看打包输出的 `Evidence` 行可找到本次所有日志、数值对照和离屏截图。旧的工作区汇总工具可能固定了上版预设数，应以这次的验收目录为准。
- 此版本使用本机临时签名。尚未进行公证、其他 Mac 分发测试和真实窗口交互验收。自动检查口径及已知诊断见[功能对照](PORTING.md)。
