import SwiftUI
import Charts

struct DissectionStudy: Decodable, Sendable {
    struct Flow: Decodable, Sendable, Identifiable {
        let label: String
        let raw, linear: Double
        let otherSide, recovered: Double?
        var id: String { label }

        enum SignCheck: String {
            case same = "同号"
            case opposite = "异号"
            case mismatch = "两侧异号"
            case changed = "修正变号"
            case zero = "含零值"
        }

        // Both cuts use the true-to-false orientation. A conflict within
        // the 3D result takes priority over the 1D/3D sign comparison.
        var signCheck: SignCheck {
            if raw == 0 || otherSide == 0 { return .zero }
            if let otherSide, raw.sign != otherSide.sign { return .mismatch }
            if recovered == 0 || linear == 0 { return .zero }
            if let recovered, raw.sign != recovered.sign { return .changed }
            return raw.sign != linear.sign ? .opposite : .same
        }
    }
    struct Point: Decodable, Sendable, Identifiable {
        let t, fraction: Double
        var id: Double { t }
    }
    struct Run: Decodable, Sendable, Identifiable {
        let id, label: String
        let flows: [Flow]
        let rawError, projectedError, flap, peakPressure, end, forward, reverse: Double
        let half: Double?
        let washout: [Point]
    }
    let version: Int
    let cases: [Run]

    static func load(_ root: URL) throws -> Self {
        let data = try root.decode(Self.self,file:"dissection-study.json")
        guard data.version == 2, data.cases.count == 8, Set(data.cases.map(\.id)).count == 8,
              data.cases.first?.id == "reference" else { throw StudioFailure("夹层对照数据不全") }
        for r in data.cases {
            guard (3...5).contains(r.flows.count), Set(r.flows.map(\.id)).count == r.flows.count,
                  r.flows.contains(where: { $0.label == "远端破口" }),
                  r.flows.allSatisfy({ f in
                      f.label.hasSuffix("破口") ? (f.otherSide != nil && f.recovered != nil)
                                            : (f.otherSide == nil && f.recovered == nil)
                  }),
                  r.washout.count >= 2, r.washout.first?.t == 0, r.washout.first?.fraction == 1,
                  r.end == r.washout.last?.t, r.end > 0,
                  zip(r.washout,r.washout.dropFirst()).allSatisfy({ $0.t < $1.t }),
                  r.washout.allSatisfy({ $0.fraction >= 0 && $0.fraction <= 1.001 }),
                  r.half.map({ $0 > 0 && $0 <= r.end }) ?? true
            else { throw StudioFailure("夹层对照的端口或示踪剂记录有误") }
        }
        return data
    }
}

struct DissectionReview: View {
    let data: DissectionStudy
    @State private var selected: String
    @State private var showRecovery: Bool

    init(data: DissectionStudy, selection: String = "reference", recovery: Bool = false) {
        self.data = data
        _selected = State(initialValue: selection)
        _showRecovery = State(initialValue: recovery)
    }

    private var current: DissectionStudy.Run { data.cases.first { $0.id == selected } ?? data.cases[0] }
    private func number(_ d: Double) -> String { String(format:"%.5f",d) }
    private func measure(_ name: String, _ text: String) -> some View {
        VStack(alignment:.leading,spacing:5) {
            Text(name).foregroundStyle(.secondary).font(.caption)
            Text(text).font(.system(.title3,design:.rounded,weight:.semibold)).monospacedDigit()
        }.frame(maxWidth:.infinity,alignment:.leading)
    }
    private var transfer: some View {
        Grid(alignment:.trailing,horizontalSpacing:12,verticalSpacing:10) {
            GridRow {
                Text("mL / 拍").gridColumnAlignment(.leading)
                Text("3D 出口 / 真腔侧").frame(maxWidth:.infinity,alignment:.trailing)
                Text("3D 假腔侧").frame(maxWidth:.infinity,alignment:.trailing)
                if showRecovery { Text("3D 修正").frame(maxWidth:.infinity,alignment:.trailing) }
                Text("1D 频域").frame(maxWidth:.infinity,alignment:.trailing)
                Text("符号核对").frame(maxWidth:.infinity,alignment:.trailing)
            }.foregroundStyle(.secondary)
            Divider()
            ForEach(current.flows) { f in
                GridRow {
                    Text(f.label)
                    Text(number(f.raw))
                    Text(f.otherSide.map(number) ?? "—")
                    if showRecovery { Text(f.recovered.map(number) ?? "—").foregroundStyle(.secondary) }
                    Text(number(f.linear))
                    switch f.signCheck {
                    case .mismatch, .changed, .zero:
                        Text(f.signCheck.rawValue).fontWeight(.semibold).foregroundStyle(.orange)
                    case .opposite:
                        Label(f.signCheck.rawValue,systemImage:"arrow.left.and.right").foregroundStyle(.orange)
                    case .same:
                        Text(f.signCheck.rawValue).foregroundStyle(.secondary)
                    }
                }
            }
        }.monospacedDigit()
    }
    private var washout: some View {
        Chart {
            RuleMark(y:.value("剩余",50)).foregroundStyle(.secondary.opacity(0.6))
                .lineStyle(StrokeStyle(lineWidth:1,dash:[4,4]))
            ForEach(data.cases.filter { $0.id == "reference" || $0.id == selected }) { run in
                ForEach(run.washout) { p in
                    LineMark(x:.value("时间",p.t),y:.value("初始质量占比",100*p.fraction),
                             series:.value("算例",run.id))
                        .foregroundStyle(by:.value("算例",run.label))
                        .lineStyle(StrokeStyle(lineWidth:run.id == selected ? 2.5 : 1.4))
                }
            }
        }
        .chartForegroundStyleScale(range: [Color.teal,Color.indigo])
        .chartYScale(domain:0...100)
        .chartXScale(domain:0...current.end)
        .chartXAxisLabel("时间（秒）")
        .chartYAxisLabel("假腔内余量（%）")
        .frame(height:206)
    }

    private var imbalance: String {
        var raw = "假腔原始收支偏差 \(number(current.rawError)) mL"
        if let value = current.flows.first(where: { $0.label == "假腔远端" })?.raw, value != 0 {
            raw += String(format:"（占假腔远端净体积的 %.1f%%）",abs(current.rawError/value)*100)
        }
        if !showRecovery { return raw }
        return raw + "，修正后 \(compact(current.projectedError)) mL"
    }
    private var duration: String {
        if let t = current.half { return "半量时间 \(compact(t)) s" }
        return "观察至 \(compact(current.end)) s 仍未减半"
    }
    private var rate: String { "\(compact(current.forward)) / \(compact(current.reverse))" }

    var body: some View {
        ScrollView {
            VStack(alignment:.leading,spacing:15) {
                HStack {
                    Text("双腔夹层").font(.title2.bold())
                    Spacer()
                    Picker("合成算例",selection:$selected) {
                        ForEach(data.cases) { run in Text(run.label).tag(run.id) }
                    }.fixedSize()
                }
                Text("同一组入口波形，末拍 0.8 s。近端封堵表示几何闭合。三维回放只展示原型。")
                    .foregroundStyle(.secondary)
                HStack(spacing:16) {
                    measure("最大绝对压差",compact(current.peakPressure)+" Pa")
                    measure("膜片横向位移峰值",compact(current.flap)+" μm")
                    measure("假腔中段正向 / 反向  mL",rate)
                }
                Divider()
                HStack {
                    Text("分支与破口的净输送体积").font(.title3.bold())
                    Spacer()
                    Toggle("列出内部通量修正",isOn:$showRecovery)
                }
                transfer
                Text("出口向外为正。破口两侧均取真腔流向假腔为正。符号核对比较 3D 原始值与 1D，破口以真腔侧为准。")
                    .foregroundStyle(.secondary).font(.callout)
                ForEach(current.flows.filter { [.mismatch, .changed, .zero].contains($0.signCheck) }) { f in
                    Text("\(f.label)\(f.signCheck.rawValue)，暂不判断净流向。")
                        .font(.callout.bold()).foregroundStyle(.orange)
                }
                Label(imbalance,systemImage:"exclamationmark.triangle").foregroundStyle(.orange)
                if showRecovery {
                    Text("修正列取破口真腔侧。修正仅调整内部面，用于示踪剂输送，不能证明原始三维流场已收敛。")
                        .font(.callout).foregroundStyle(.secondary)
                }
                Divider()
                HStack {
                    Text("假腔示踪剂洗脱").font(.title3.bold())
                    Spacer()
                    Text(duration).monospacedDigit()
                }
                washout
                Text("从假腔内浓度为 1 开始，使用修正通量重复第 5 拍。曲线表示仍位于假腔的示踪剂质量占比，不能用于推断血栓风险。")
                    .font(.callout).foregroundStyle(.secondary)
            }.padding(24)
        }
    }
}
