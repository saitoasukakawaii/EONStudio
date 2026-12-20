# 周期结构树 FFT 与独立微循环速度复测

以下记录 Speed 构建的历史对照。最新 C++ 求解器的性能和数值误差见 [SmallTree 验收](cpp-smalltree.zh-CN.md)。

2026-12-20 · Windows x64 本机，GCC 与 GFortran 12.2，双精度，`-O2 -fno-fast-math -ffp-contract=off`。以下结果描述所测工况和设备。验收时保留原有 CFL、残差和牛顿迭代阈值。

## 逆变换

同一进程、相同输入，每个长度交替调用 51 次取中位数，计入每次调用的准备时间。旧版与新版均为 Studio 自编内核。FFTW 3.3.11 仅作为本机测量参考，使用 ESTIMATE，每次建立和释放计划。

| 样本数 | 初版 ms | 加速版 ms | 初版耗时与加速版之比 | FFTW 参考 ms |
|---|---:|---:|---:|---:|
| 16384 | 0.838 | 0.222 | 3.78 | 0.109 |
| 16000 | 5.951 | 0.192 | 30.93 | 0.125 |
| 16001 | 6.115 | 1.638 | 3.73 | 0.699 |

当时的内核将旋转因子按块分解为两个独立角度的乘积，减少三角函数调用。蝶形运算按连续地址访问。16000 可以分解为 128 × 125，因此只需按 5 分解三层再进行 128 点变换。其他无法仅用 2、5 分解的长度保留 Bluestein 路径，三次内部变换复用旋转因子。代价是增加了一张复数表。表和缓冲区均按调用分配，没有跨求解器共享可变状态。

28 种长度的独立 DFT 对照与三种采样长度的两拍颈总动脉测试均通过。与初版 wpf-sst 相比，阻抗、流量、速度和面积文件逐字节相同，时域导纳最大绝对差 3.56×10⁻¹⁵ 以内，压力最大绝对差 1.01×10⁻¹⁰ Pa 以内。详见[数值约定与测试](periodic-sst.zh-CN.md)。每个周期 SST 末端只在初始化时调用逆变换，不能把上表的倍率应用于整段求解。

## 独立微循环性能回退定位

1. 上一版的本地 MinGW 构建使用 MSVCRT 路径。更早的 UCRT64 包使用 UCRT 数学函数。相同编译器和求解对象仅替换周期 SST 时，pairedMultiWK 与 pairedTree 均给出相同的 CSV。两种模型的推进不调用该周期 SST 逆变换。
2. 保持同一批对象文件，分别重链接部分数学函数。一个 2000 步的 pairedMultiWK 算例中，基线推进约 297 ms，单独换 exp 约 145 ms，单独换 log 约 297 ms，exp、log、pow 一起换成 UCRT 后约 98 ms。该组试验定位了本机推进阶段的主要差异。改变优化级别或更换复数数学函数无法单独消除回退。
3. pairedTree 初始化还要为卷积权重求大量频域响应。[并行采样](../native/studio_samples.hpp)在独立频率点数达到 1024 时使用最多 4 个工作线程，包含调用线程。每个频点及其镜像仅有一个写入者。所有工作完成后才进入原 FFT，发生错误时传播异常。只开启并行时，singleTree 和 pairedTree 的 CSV 与串行版字节一致。
4. 保持微循环 CLI 仅使用其支持的外部端口。独立编译两个入口文件并关闭其中的旧 SST 调用，避免引入无关的 Fortran 运行库。完整 HREATS 保留周期 SST。WPF 的 `eon-driven.exe`、`eon-outlets.exe`、`eon-multiscale.exe`、`eon-cardio0d.exe` 沿用原二进制。此次实测的微循环收益只代表 `eon-micro.exe`。

## 解压后的实际包

比较上一版 wpf-sst 和本次 wpf-speed。每组交替启动两个独立进程各五次，取中位数，使用相同算例和最小 Windows 搜索路径。总耗时包含进程启动和 CSV 写入。初始化与推进由命令行工具单独计时。

| 算例 | 总耗时 ms，旧 → 新 | 初始化 ms，旧 → 新 | 推进 ms，旧 → 新 |
|---|---:|---:|---:|
| multiWK | 31.7 → 26.5 | 0.68 → 0.65 | 13.3 → 7.0 |
| singleTree | 398.4 → 128.4 | 357.2 → 95.9 | 19.0 → 12.5 |
| pairedMultiWK | 246.6 → 96.5 | 1.16 → 1.28 | 222.3 → 74.2 |
| pairedTree | 950.0 → 264.5 | 704.4 → 167.1 | 224.8 → 76.4 |

四个算例的时间列一致，最大压力差 8.88×10⁻¹¹ Pa，最大流量差 1.32×10⁻¹⁹ m³/s 以内。另一次三版本交替比较中，pairedMultiWK 原 UCRT64 包、上一版、本版中位耗时分别为 112、253、110 ms，pairedTree 分别为 751、1074、299 ms。不同轮次的机器负载不同。

## 如何复测

在固定版本的临时 1D 副本上完成 Studio 原有补丁后，在同一工作目录运行 `python -B packaging/smalltree.py upstream-cardio1d coupling`。配置 [Studio CMake 工程](../packaging/workbench/micro.cmake)。优先使用 UCRT64。旧版 MinGW-w64 x64 使用 MSVCRT 时可显式设置 `-DSTUDIO_MICRO_UCRT_MATH=ON`，只从 Windows UCRT 引入 exp、log、pow。该选项不更改内存分配、文件操作或 C++ 对象的运行库。CI 使用 UCRT64，保持该选项关闭。

[对照脚本](../tests/benchmark_micro.py)接收两个便携包内的 engine 目录。运行 `python -B tests/benchmark_micro.py OLD/engine NEW/engine --rounds 5`。脚本为每个算例创建临时目录，逐点比较各次 SI 输出、有限性和体积残差。性能受系统负载影响，在 CI 中执行[真实末端的数值回归](../tests/check_outlets.py)，不按绝对毫秒数判定成败。
