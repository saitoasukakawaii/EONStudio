# Liang 上臂袖带与 0D–1D 混合闭环

## 边缘网格与强塌陷通量更新

当前桌面包为 EONStudio-Liang-Edge-20261218-win-x64.zip，当前研究包为 LiangEdge-20261218.zip。混合 1D 支路与 55 段两项加载预设改用物理边缘对齐的网格。见 [数值实现](EDGE.md)。新研究包在解压目录运行 `python -B run.py pulse_4` 或 `python -B run.py edge --workers 2`。以下记录保留上一版 LiangLoop 包的命令与结果作为对照。

## LiangLoop 基准版

桌面试验版 EONStudio-Liang-Mixed-20261218-win-x64.zip 提供 8 个入口。解压到新目录后双击 Liang-Cuff.cmd，或运行 EONStudio.exe --liang。更新了独立引擎、eon-multiscale、混合图编译器和模块窗口。55 段快捷组为 12 拍，0D 三腔混合组为 22 拍，1D 局部混合组为 8 拍。

## 混合求解

在研究包根目录阅读 README.md 和 results/report.html。执行 python -B run.py quick --audit。生成配置、时间协议、24 个基础与加密算例的运行方式以及论文对照详见包内说明。loop_cases.py 构造 20 个算例，loop_check.py 产生额外的网格与宏步对照。loop_audit.py 按接受步核对每个接口、累计体积通量、重建储血和壁压，compare.py 生成报告。

支持在瞬态 .eon 图的 settings.cuff 内按 label 植入。0D 需要 RK4、纯 R 和 pinit_mmhg，1D 需要至少 20.5 cm 的内部均匀动脉，网格步长不超过 2.25 cm。完整示例见研究包 cases/example_0d.eon 与 cases/example_1d.eon。计时加载不适用于周期稳态求解。默认保留连续管腔。闭环各压力端口由接口迭代提供压力并交换体积。55 段组为 29 个接口，根部接心脏，28 个出口接 RCR 和静脉回路。

本节以下各项描述局部基准。与混合闭环使用的负荷和协议不同。

### 0D 分段复张

新模式将一个 CuffSegment 按长度均分为多个储血腔。每腔独立更新体积、压力和松弛记忆。串联的两个半腔阻力相加，内部面按压差、惯性和阻力更新流量，端口用半腔阻力与原有网络连接。总初始阻力和参考血量保持不变。各腔接受按边缘传压函数积分得到的外压，物理袖带范围内的体积变化统一反馈给气囊。与 1D 相比，未包含袖带外侧的两段过渡区。

- 配置 cells 取 3 至 63 的奇数，默认单腔。edge_ratio 为半过渡宽度与袖带长度之比，示例取 0.0225/0.16。inertance 为内部面合计的初始惯性，单位 mmHg·s²/mL，省略时作纯阻力分段。研究示例按密度 1060 kg/m³ 和初始面积计算，植入旧网络时应核对这些假设。
- 原名称指中心腔，例如 P_brachial。两端腔压为 P_brachial_c1 和 P_brachial_c7，流量使用 Q_brachial_in 和 Q_brachial_out。中心归一化容积按 cells × V_brachial / V0 计算。对放气期间多次开闭的波形，同时记录首次和末次向上跨过 1 的采样时刻。
- 修正边缘三次平滑函数的原函数，使其在过渡带内端连续。对 7 腔，两个端腔实际传压系数为 0.8154296875，中心为 1。气囊排量仍统计物理范围内的全部血量变化。
- 在独立 160 mmHg 基准中，单腔和七腔的中心复张时刻分别为 8.4185、5.1625 s，最小表压分别为 −22.97、38.74 mmHg。细化到 0.25 ms 输出并收紧容差后七腔复张为 5.16225 s。3、5、7、9 腔在 1 ms 输出下分别为 6.012、5.434、5.163、5.141 s，见 results/standalone/reopening.csv。不要与混合闭环的远端复张时刻混用。

### 1D 局部闭塞

这是可选的工程近似。它在单个内部截面模拟通流受限，未求解血管壁接触应力。省略 contact_ratio 和 open_ratio 时继续使用原 Liang 连续管腔。示例用 42 个单元，contact_face=21 表示从上游起第 21 个单元之后的内部面。

- 当截面两侧均受压时，取两侧 A/Ab 的较大值。低于 0.15 时完全关闭，高于 0.23 时全开，中间用三次平滑函数过渡。这两个阈值是试验选择，未经标定。动量通量在普通 HLL 通量与两侧各自的镜面反射通量之间过渡。两侧共享同一体积通量，关闭时严格为零。腔内保留正面积和局部储血量。
- cuff_segments.csv 追加 face、aperture、face_flux_m3_s、face_volume_m3、closed_s、closed_leak_m3。前两项状态和截面通量对应输出窗最后一个接受步，face_volume_m3 为窗内有符号积分。closed_s 和 closed_leak_m3 分别累计完全关闭时长和该期间绝对通过量。单元中心流量 flow_m3_s 可以因局部储血而非零。
- 独立闭塞试验 results/standalone/closure.csv 中，42、82、162 单元的完全闭塞时长分别为 1.1851、1.0640、1.0295 s。所有闭塞算例的闭塞期通过量均为零。42 单元强制拒步 6302 次后累计闭塞 1.1849 s。90 mmHg 下未闭塞。闭塞比取 0.10、0.20 并保持过渡区间宽度为 0.08 时，闭塞时长分别为 0.4070、1.6194 s。时长对阈值与网格敏感。

## 独立基准

研究包中可使用 python -B standalone.py arm --peak 160，也可将 arm 换为 reflection、lumped、segmented、contact、wk3、slow、matched 或 reference。

- reflection 用 2012 论文的三段树，分别执行开放和全反射末端。后者的端面流量严格为零。端面压力是超收缩压袖带波形的替代量。RT 表示该边界的反射系数。
- arm 用 2013 壁律、气囊和局部肱动脉网格。lumped 将受压血管简化为一个储血腔和两侧变阻力。wk3 把 1D 远端换成三元 Windkessel。level 可选 0 到 5，0 对应对照组。切换档位时示例保持 Ab 不变，未按受试者重拟合。
- 快速加载从第 1 秒开始，2 秒充气，默认保压 1 秒，3 秒放气。1D 再观察 1 秒，0D 再观察 5 秒。slow 用 5 秒充气、2 秒保压、标称每秒 2.5 mmHg 放气。160 mmHg 算例全长 73 秒。hold 以秒为单位，指定保压时间后仍会放气。
- matched 保留普通动脉高压侧平方根关系，在 60 mmHg 处对低压侧 Liang 曲线的值和斜率做匹配，关闭松弛。这是方便旧血管树植入的工程选项。reference 保留原动脉壁。两者与原始 2013 模式应分别做对照。

## 已有模型植入

以下命令在运行包根目录执行。源代码仓库中对应脚本位于 native/liang。输入为 JSON 格式的 YAML 时只需标准库，其他 YAML 需 PyYAML。输出采用新文件，保留入口波形相对路径，运行时请让波形文件位于工作目录中。

```powershell
python -B source/native/liang/insert.py cases/liang_reference.yaml brachial baseline.yaml --peak 0
python -B source/native/liang/insert.py cases/liang_reference.yaml brachial loaded.yaml --peak 160
python -B source/native/liang/insert.py cases/liang_reference.yaml brachial paper.yaml --radius 0.00155
python -B source/native/liang/insert.py cases/liang_reference.yaml brachial face.yaml --radius 0.00155 --contact 0.15 0.23
```

1D 按 label 选择内部均匀弹性血管，需要 Pinit、R0、E、hR 或 h0。脚本替换整段壁律，居中施加外压，保留拓扑和长度。需至少 20.5 cm，其中袖带宽 16 cm，两侧边缘过渡各向外延伸 2.25 cm。长血管应先按实际位置分段。默认匹配原动脉，传入 --radius 时以米给定零跨壁压下的等效半径，启用原式。用户指定的固定 dt 或 nsteps 会保留。插入工具不会自动改写分叉、锥形血管或端口，也不覆盖旧袖带。

0D 在已有 RK4 模型中可用 `python -B source/native/liang/insert.py old.yaml arm_R new.yaml --v0 1.20763 --pinit 95 --cells 7` 替换名为 arm_R 的纯阻力。V0 用 mL，Pinit 用 mmHg。保留初始总阻力，新增储血量和顺应性。闭环模型需要重新核对初始总血量、周期间平衡和压力基线。

## 数学与数值实现

1. [Liang 等，2012](https://doi.org/10.1142/S0219519411004605)，图 1、表 1、2.1.3 和 2.3 节。主动脉近端、降主动脉和肱动脉用 9、44.8、25 cm，参考波速 5 m/s，降主动脉 RT 为 0.37。以 Pd 为反射参考，肱动脉 RT 从 0 切换至 1。使用合成射血波、现有黏弹性实现及约 5 mm 网格。paper12.py 另用 1 mm 网格和 50 μs 步长复算主波形，原始逐点射血曲线仍缺失。
2. [Liang 等，2013](https://doi.org/10.1080/10255842.2011.610305)，图 1、表 1–2、式 (4)–(9)。设 r=A/Ab，0D 取 V/Vb。弹性压为 Es·expm1(λs(r−1))+Ec·(1−r^−λc)，Pb=0，Ac=Ab。r<1 时摩阻放大 1/r。g=0.017/0.010，跨壁压为 gφ+h，h 的导数为 ((1−g)φ−h)/0.010，初态取松弛平衡。1D 冻结当前 h 求波速、特征积分、动量通量和节点状态，步内用两端弹性压平均值指数更新 h。塌陷区采用半隐式摩擦。0D 将 h 加入 RK4 状态。
3. 气囊用 PA=760 mmHg、Vco=131.1 mL、Veo=1337.7 mL、Ecf=2.121×10⁸ mmHg、n=4。标称压力按参考血量换算注气体积，实际压力由血量变化和气体方程反求。零指令视为排气。压力边缘用平滑三次函数，排量按物理袖带内单元覆盖长度积分。气囊反馈会使实际峰压偏离标称值。假设参考半径 1.55 mm，局部输入和下游负荷为示例参数。
4. 1D 沿用既有 CFL 自适应。solver.cuffIterate 启用步中压力迭代，容差 10⁻⁶ mmHg，最多 12 次。自适应模式遇到非法状态、未收敛或单步截面相对变化超过 cuffAreaFraction（默认 0.25）时回滚，时间步减半，最多重试 12 次。恢复壁记忆、节点、WK3 电容压力及诊断量。固定步长与严格波形耦合不擅自缩步。0D 的 Cuff.adaptive_rtol=1e−6 启用 RK4 整步与两个半步误差估计，按需递归二分，输出时间间隔不变。未开启时保留固定 RK4。
5. 旧 Pressurization 到 Tpend 后维持终值。Cuff 模式另有放气阶段。1D 输出用 SI，cuff.csv 和 cuff_segments.csv 的压力列标明 mmHg。compressed_s 按面积低于 Ab 统计，黏弹性条件下与负跨壁压持续时间可能不同。400 Hz 线性重采样，0.15 Hz 双向 Butterworth 高通。离线滤波方式和过渡段处理是实现选择。逐拍包络只用慢放气的 12 到 68 秒，每秒一拍，不做血压诊断。

## 基础算例的验证结果与限制

- 2012 最后一拍开放和全反射端压峰值为 104.796 和 122.787 mmHg。最大流量绝对值为 39.343 和 0 mL/s。
- 2013 快速加载 1D 和 0D 实际峰压为 150.337 和 149.825 mmHg。入口、阻抗和空间分辨率不同，不能据此认定两个模型等价。
- 零载荷匹配模式与原动脉在第 6–7 秒、远端 x=52.5 mm、每毫秒插值对照，最大压差 2.69×10⁻⁵ mmHg。该结论仅适用于给定匹配算例。
- 1D 将 CFL 从 0.38 减至 0.19，峰压差 0.00064 mmHg。受压段从 41 加密到 321 单元，峰压差 0.0182 mmHg，最小中心面积比从 0.08657 变为 0.10142。161 到 321 单元该比值仍相差约 0.9%。精细塌陷研究需继续检查空间收敛。2013 壁律维持正面积，未建模接触闭塞。
- 1D 将截面变化阈值收紧为 0.02，触发 6547 次拒步，接受 37110 步，节点解算 74220 次，最大受压段血量残差 4.09×10⁻¹⁴ mL。WK3 对照拒步 3920 次。0D 在输出间隔 0.5 ms 时与固定 0.1 ms 对照，实际气压最大差 1.07×10⁻⁸ mmHg。5 ms 固定步触发阻力稳定性限制，自适应可完成。
- 0D 腔内表压最低约 −23 mmHg，放气结束后约 1.42 秒才重新超过 Vb。两侧共用同一塌陷面积可能夸大复张延迟。本次已用分段储血和端部压差进行对照，后续需补齐实测气囊、组织、管壁参数和个体化循环边界验证。数值守恒无法证明生理准确性。

## 构建与复查

Studio 的 native/liang/install.py 对照 packaging/modules.json 校验三个依赖版本，在编译前应用补丁并安装共用头文件。可重复执行。0D 使用 C++17，1D 使用 C++20。保留旧 Babbs 入口。研究包附三个静态链接求解器、脚本、补丁和输入，桌面程序单独打包。

```powershell
python -B source/native/liang/verify.py native
python -B source/native/liang/study.py new-work new-report --run native
python -B source/native/liang/reopening.py new-report --run native
python -B source/native/liang/report.py new-report
```

第二条需要 NumPy 和全新的工作目录，包含 321 单元长计算。建议留足数 GB 磁盘空间。运行包内 results 是已完成的汇总，原始高频场数据可用上述命令重新生成。
