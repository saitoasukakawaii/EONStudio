import SwiftUI

struct Overview: View {
    @ObservedObject var state: Workspace
    var body: some View {
        if let info = state.record {
            Form {
                Section("解剖模型") {
                    LabeledContent("数据来源",value: info.record.source.contains("synthetic curved square duct")
                        ? "合成模型 · 弯曲方管与弓上三分支" : info.record.source)
                    LabeledContent("坐标与单位",value: "\(info.record.coordinates) · \(info.record.units)")
                    LabeledContent("测量相位",value: info.record.measurement_phase)
                    LabeledContent("壁厚来源",value: info.record.wall_thickness_source)
                    ForEach(["fluid","solid"],id: \.self) { name in
                        if let mesh = info.geometry[name] {
                            LabeledContent(name == "fluid" ? "流体" : "管壁",
                                value: "\(mesh.nodes.formatted()) 节点  ·  \(mesh.tetrahedra.formatted()) 四面体")
                        }
                    }
                }
                Section("端口") {
                    ForEach(info.record.ports) { port in
                        LabeledContent("\(port.tag)   \(sectionName(port.tag,in: info))",
                                       value: port.role == "inlet" ? "入口" : "出口")
                    }
                }
                Section("计算") {
                    LabeledContent("时间离散",value: "\(info.time.steps) 步 × \(compact(info.time.dt_s)) s")
                    if let url = state.caseURL {
                        LabeledContent("文件",value: url.lastPathComponent)
                        Stepper(value: $state.ranks, in: 1...64) {
                            LabeledContent("MPI 进程数",value: "\(state.ranks)")
                        }.disabled(state.isRunning)
                        HStack {
                            Label("病例包含 \(info.files.count) 个关联文件",systemImage:"checkmark.shield")
                                .foregroundStyle(.secondary)
                            Spacer()
                            Button("开始求解",systemImage:"play.fill") {
                                state.run(url,ranks:state.ranks)
                            }.buttonStyle(.borderedProminent).disabled(state.busy != nil)
                        }
                    } else {
                        Text("当前打开的是结果快照。如需重新计算，请打开包含网格和边界文件的 .eoncase 病例。")
                            .foregroundStyle(.secondary)
                    }
                    DisclosureGroup("求解器版本") {
                        Text(info.record.solver_revision).font(.system(.caption,design:.monospaced)).textSelection(.enabled)
                    }
                }
            }.formStyle(.grouped)
        }
    }
}

struct Regions: View {
    @ObservedObject var state: Workspace
    func name(_ id: Int) -> String {
        if let dissection = state.data?.dissection { return dissection.regionTitle(id) }
        if state.record?.record.source.contains("synthetic curved square duct") == true,
           (0..<6).contains(id) {
            return ["升主动脉","弓部","降主动脉","头臂干","左颈总动脉","左锁骨下动脉"][id]
        }
        return "区域 \(id)"
    }
    func percent(_ row: [String: Double], _ key: String) -> String {
        guard let v = row[key] else { return "—" }
        return String(format: "%.2f %%", v*100)
    }
    var body: some View {
        let tag = Double(state.selectedRegion)
        let end = state.data?.regions.rows.last(where: { $0["region"] == tag }) ?? [:]
        let instant = state.data?.regions.rows.first(where: {
            $0["region"] == tag && abs(($0["time_s"] ?? -1) - state.t) < 1e-8
        }) ?? [:]
        let wall = state.data?.tissue.rows.first(where: {
            $0["region"] == tag && abs(($0["time_s"] ?? -1) - state.t) < 1e-8
        }) ?? [:]
        VStack {
            Form {
                Section {
                    Picker("解剖分区",selection: $state.selectedRegion) {
                        ForEach(state.availableRegions,id:\.self) { tag in Text(name(tag)).tag(tag) }
                    }
                }
                Section("壁面统计  ·  积分时长 \(compact(end["elapsed_s"])) s") {
                    LabeledContent("时间平均壁面剪应力 TAWSS",value: "\(compact(end["TAWSS_Pa"])) Pa")
                    LabeledContent("振荡剪切指数 OSI",value: compact(end["OSI"]))
                    LabeledContent("OSI 有效壁面",value: percent(end,"OSI_valid_area_fraction"))
                    LabeledContent("超过 \(compact(end["OSI_threshold"])) 的有效壁面占比",value:percent(end,"high_OSI_valid_area_fraction"))
                    LabeledContent("相对停留时间 RRT（有限值）",value: "\(compact(end["RRT_Pa_inv"])) Pa⁻¹")
                    LabeledContent("RRT 有限 / 发散壁面",value: percent(end,"RRT_finite_area_fraction")+" / "+percent(end,"RRT_divergent_area_fraction"))
                    Text("恒零剪切的 OSI 无定义，完全抵消时 RRT 发散。空值不会按零处理。跨网格比较前应检查两张网格的有效面积。")
                        .font(.callout).foregroundStyle(.secondary)
                }
                Section("瞬时值  ·  \(compact(state.t,6)) s") {
                    LabeledContent("绝对螺旋度体积分",value:"\(compact(instant["H_absolute_m4_s2"])) m⁴/s²")
                    LabeledContent("局部归一化螺旋度均值",value:compact(instant["mean_LNH"]))
                    LabeledContent("归一化有效体积",value:percent(instant,"LNH_valid_volume_fraction"))
                    LabeledContent("流体对管壁做功率（表面积分）",value:"\(compact(instant["fluid_to_wall_power_W"])) W")
                    if !wall.isEmpty {
                        LabeledContent("最大主应力",value:"\(compact(wall["max_principal_Pa"])) Pa")
                        LabeledContent("最大位移",value:"\(compact(wall["max_displacement_m"])) m")
                    }
                }
            }.formStyle(.grouped)
            Timeline(state:state).padding(.horizontal,20).padding(.bottom,12)
        }
    }
}

struct Preferences: View {
    var solverChanged:()->Void = {}
    private var bundled:Bool {Configuration.bundledResources != nil}
    @AppStorage("workspace") var workspace = Configuration.defaultWorkspace
    @AppStorage("interpreter") var interpreter = ""
    @AppStorage("solver") var solver = ""
    @AppStorage("runDirectory") var runDirectory = ""

    func field(_ title: String, _ value: Binding<String>, _ example: String, isDirectory: Bool) -> some View {
        HStack {
            TextField(title,text:value,prompt:Text(example))
            Button("选择…") {
                let panel = NSOpenPanel()
                panel.canChooseDirectories = isDirectory
                panel.canChooseFiles = !isDirectory
                if panel.runModal() == .OK, let url = panel.url { value.wrappedValue = url.path }
            }
        }
    }
    var body: some View {
        Form {
            Section("三维分析与回放") {
                field("工作区", $workspace, "EONMesh 和 EONSim-new 所在目录",isDirectory:true)
                field("Python", $interpreter, bundled ? "随应用提供":".venv/bin/python",isDirectory:false)
                field("EONSim", $solver, bundled ? "随应用提供":"build/sim/eonsim",isDirectory:false)
                field("结果目录", $runDirectory, bundled ? "~/Library/Application Support/EONStudio/EONSim":"build/mac/runs",isDirectory:true)
            }
            Text(bundled ? "留空会使用随应用提供的 Python 和 EONSim。仅在选择外部 Python 时需要源码工作区。三维求解工作区有独立的输出目录。":"开发环境使用工作区中的路径。每次计算使用独立目录。")
                .foregroundStyle(.secondary)
            Text("仅使用可信的本机程序。心血管工具在 EONCardio 的求解菜单中配置。")
                .foregroundStyle(.secondary)
            Button("恢复默认路径") {
                workspace = Configuration.defaultWorkspace
                interpreter = ""
                solver = ""
                runDirectory = ""
            }
        }.formStyle(.grouped).frame(width:560,height:425)
            .onChange(of:solver){_,_ in solverChanged()}
    }
}
