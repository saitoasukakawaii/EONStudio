import SwiftUI
import Charts

/// Results from one locked acceptance study. Never attach these gates to an
/// unrelated case, even if it happens to share section IDs with the example.
struct Comparison: Decodable, Sendable {
    struct Region: Decodable, Sendable {
        let name: String
        let osi, common, coverage, shared, tawss, helicity: Double?
    }
    struct Record: Decodable, Sendable, Identifiable {
        let group, model: String
        let dt: Double
        let level: Int
        let periodic: Bool
        let branch: [Double]
        let wall: [Region]
        var id: String { group + "/" + model }
        var label: String { model == "fixed" ? "固定壁" : "弹性壁" }
    }
    struct Gate: Decodable, Sendable, Identifiable {
        let id: String
        let count: Int
        let failed: [String]
    }
    let version: Int
    let groups: [Record]
    let gates: [Gate]

    static func load(_ root: URL) throws -> Comparison {
        let data = try root.decode(Comparison.self, file: "comparisons.json")
        guard data.version == 1, data.groups.count == 12, data.gates.count == 12,
              Set(data.groups.map(\.id)).count == 12,
              data.groups.allSatisfy({ $0.wall.count == 6 && $0.branch.count == 4 }),
              data.gates.allSatisfy({ $0.failed.count <= $0.count }) else {
            throw StudioFailure("缺失配对试验或验收记录")
        }
        return data
    }
}

struct Comparisons: View {
    let data: Comparison
    @State private var region = 1
    @State private var common = true
    @State private var group = "space_time"
    @State private var chosen = "space-space3"
    let names = ["头臂干","左颈总动脉","左锁骨下动脉","降主动脉"]
    let cases = ["base","space","space3","time","time2","space_time"]
    let captions = ["base":"粗网格 · 40 ms","space":"中网格 · 40 ms","space3":"细网格 · 40 ms",
                    "time":"粗网格 · 20 ms","time2":"粗网格 · 10 ms","space_time":"中网格 · 20 ms"]
    let pairs = ["base-space","space-space3","base-time","time-time2","space-space_time","time-space_time"]
    let labels = ["flow":"流量","pressure_gauge_increment":"压力增量","area":"面积",
                  "wall_displacement":"壁位移","stress":"应力","absolute_helicity":"绝对螺旋度",
                  "TAWSS":"时间平均剪应力","OSI":"OSI"]
    let sites = ["ascending_inlet":"升主动脉入口","descending_outlet":"降主动脉出口",
                 "ascending":"升主动脉","arch":"弓部","descending":"降主动脉",
                 "brachiocephalic":"头臂干","left_common_carotid":"左颈总动脉","left_subclavian":"左锁骨下动脉"]

    func pct(_ x: Double?) -> String {
        guard let x else { return "—" }
        return String(format:"%.1f%%",100*x)
    }

    func gateLabel(_ id: String) -> String {
        id.split(separator:"-").map { captions[String($0)] ?? String($0) }.joined(separator:" → ")
    }

    func detail(_ key: String) -> String {
        key.split(separator:"/").map { labels[String($0)] ?? sites[String($0)] ?? String($0) }
            .joined(separator:"  ·  ")
    }

    @ViewBuilder var wall: some View {
        VStack(alignment: .leading,spacing:12) {
            HStack {
                Text("OSI 与可比较面积").font(.title3.bold())
                Spacer()
                Picker("分区",selection:$region) {
                    ForEach(0..<6,id:\.self) { i in Text(data.groups[0].wall[i].name).tag(i) }
                }.fixedSize()
                Toggle("只看共同有效面",isOn:$common).toggleStyle(.switch).controlSize(.small)
            }
            let study = data.groups.filter { $0.dt == 0.04 }.sorted { $0.level < $1.level }
            Chart(study) { trial in
                let r = trial.wall[region]
                if let value = common ? r.common : r.osi {
                    BarMark(x:.value("网格",["粗网格","中网格","细网格"][trial.level-1]),
                            y:.value("OSI",value),width:.ratio(0.6))
                    .position(by:.value("模型",trial.label))
                    .foregroundStyle(by:.value("模型",trial.label))
                    .cornerRadius(3)
                    .annotation(position:.top) {
                        Text(compact(value,3)).font(.caption.monospacedDigit())
                    }
                }
            }.chartForegroundStyleScale(["固定壁":Color.blue,"弹性壁":Color.teal])
                .chartYScale(domain:0...0.5).frame(height:182)
            HStack {
                ForEach(study.filter { $0.model == "fixed" }) { r in
                    VStack {
                        Text(pct(r.wall[region].shared)).font(.headline).monospacedDigit()
                        Text("共同有效面积").font(.caption).foregroundStyle(.secondary)
                    }.frame(maxWidth:.infinity)
                }
            }
            Text("三种网格均用 40 ms 步长。全周期剪切始终为零的面无法定义 OSI。同一对网格只比较双方有效的三角面，可以减少面积选择带来的偏差。")
                .foregroundStyle(.secondary).font(.callout)
        }
    }

    @ViewBuilder var branches: some View {
        VStack(alignment:.leading,spacing:12) {
            HStack {
                Text("出口每搏量").font(.title3.bold())
                Spacer()
                Picker("试验",selection:$group) {
                    ForEach(cases,id:\.self) { id in Text(captions[id] ?? id).tag(id) }
                }.fixedSize()
            }
            Grid(alignment:.trailing,horizontalSpacing:20,verticalSpacing:10) {
                GridRow {
                    Text("mL").gridColumnAlignment(.leading)
                    ForEach(names,id:\.self) { Text($0).frame(maxWidth:.infinity,alignment:.trailing) }
                }.foregroundStyle(.secondary)
                Divider()
                ForEach(data.groups.filter { $0.group == group }) { r in
                    GridRow {
                        Text(r.label)
                        ForEach(0..<4,id:\.self) { k in Text(String(format:"%.4f",r.branch[k])) }
                    }.monospacedDigit()
                }
            }
        }
    }

    @ViewBuilder var failures: some View {
        VStack(alignment:.leading,spacing:12) {
            HStack {
                Text("加密检查").font(.title3.bold())
                Spacer()
                Picker("对照",selection:$chosen) {
                    ForEach(pairs,id:\.self) { key in Text(gateLabel(key)).tag(key) }
                }.fixedSize()
            }
            ForEach(data.gates.filter { $0.id.hasPrefix(chosen+"/") }) { gate in
                DisclosureGroup {
                    ForEach(gate.failed,id:\.self) { f in
                        Text(detail(f)).frame(maxWidth:.infinity,alignment:.leading).padding(.vertical,2)
                    }
                } label: {
                    HStack {
                        Text(gate.id.hasSuffix("/fixed") ? "固定壁" : "弹性壁")
                        Spacer()
                        Text("\(gate.failed.count) / \(gate.count) 项未通过")
                            .foregroundStyle(gate.failed.isEmpty ? Color.teal : Color.orange)
                    }
                }
            }
        }
    }
    var body: some View {
        ScrollView {
            VStack(alignment:.leading,spacing:22) {
                Text("合成主动脉弓   /   指定入口与相同外周负载").foregroundStyle(.secondary).font(.callout)
                wall
                Divider()
                branches
                Divider()
                failures
            }.padding(24)
        }
    }
}
