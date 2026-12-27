import SwiftUI
import Charts

func compact(_ n: Double?, _ digits: Int = 4) -> String {
    guard let n, n.isFinite else { return "—" }
    return String(format: "%.*g",digits,n)
}

func sectionName(_ tag: Int, in record: CaseInfo?) -> String {
    let branch = record?.record.ports.first { $0.tag == tag }?.branch
    let labels = ["ascending_inlet":"升主动脉入口", "brachiocephalic":"头臂干",
                  "left_common_carotid":"左颈总动脉", "left_subclavian":"左锁骨下动脉",
                  "descending_outlet":"降主动脉出口","TL outlet":"真腔出口","FL outlet":"假腔出口",
                  "common plane with sealed proximal FL":"近端入口平面（假腔零流量）"]
    if let branch { return labels[branch] ?? branch }
    if record?.record.source.contains("synthetic curved square duct") == true {
        return [6:"升主动脉中段",7:"弓部中段",8:"降主动脉中段"][tag] ?? "截面 \(tag)"
    }
    return "截面 \(tag)"
}

struct Curve: View {
    @ObservedObject var state: Workspace
    let small: Bool
    var body: some View {
        let index = state.data?.dissection
        let paired = index?.station(state.selectedSection) != nil
        let m = state.metric
        let series = state.data?.series(m.column, tag: state.selectedSection, scale: m.scale) ?? []
        let nearest = series.min { abs($0.time - state.t) < abs($1.time - state.t) }
        VStack(alignment: .leading,spacing: small ? 8 : 20) {
            HStack {
                Picker("截面", selection: $state.selectedSection) {
                    ForEach(state.availableSections,id: \.self) { id in
                        Text(index?.sectionTitle(id,info:state.record) ?? sectionName(id,in:state.record)).tag(id)
                    }
                }.labelsHidden().fixedSize()
                .onChange(of:state.selectedSection) { _,id in
                    if index?.station(id) == nil && state.metric == .difference { state.metric = .relative }
                }
                Picker("指标",selection: $state.metric) {
                    ForEach(Measure.allCases.filter { paired || $0 != .difference }) { value in Text(value.rawValue).tag(value) }
                }.labelsHidden().fixedSize()
                Spacer()
                Text("\(compact(nearest?.value,5)) \(m.unit)").font(.system(.headline, design: .rounded)).monospacedDigit()
                if !small {
                    Button { state.exportSeries(series) } label: { Label("导出 CSV",systemImage:"square.and.arrow.up") }
                        .disabled(series.isEmpty)
                }
            }
            if series.isEmpty {
                ContentUnavailableView("没有可显示的测量数据", systemImage:"chart.xyaxis.line")
            } else {
                Chart {
                    ForEach(series) { point in
                        LineMark(x: .value("时间",point.time),y: .value(m.unit,point.value))
                            .foregroundStyle(Color.teal)
                            .lineStyle(StrokeStyle(lineWidth: small ? 1.8 : 2.6))
                    }
                    if let point = nearest {
                        RuleMark(x: .value("快照",point.time)).foregroundStyle(.secondary.opacity(0.6))
                            .lineStyle(StrokeStyle(lineWidth: 1,dash: [3,3]))
                        PointMark(x: .value("时间",point.time),y: .value(m.unit,point.value))
                            .symbolSize(small ? 40 : 72).foregroundStyle(.teal)
                    }
                }
                .chartXScale(domain: (series.first!.time)...(max(series.last!.time,series.first!.time+1e-9)))
                .chartYScale(domain: .automatic(includesZero: false))
                .chartXAxis { AxisMarks(values: .automatic(desiredCount: small ? 6 : 10)) }
                .chartYAxis { AxisMarks(position: .leading, values: .automatic(desiredCount: small ? 3 : 7)) }
                .chartOverlay { proxy in
                    GeometryReader { geometry in
                        Rectangle().fill(.clear).contentShape(Rectangle())
                            .gesture(DragGesture(minimumDistance: 0).onChanged { drag in
                                guard let area = proxy.plotFrame, let data = state.data,
                                      let t: Double = proxy.value(atX: drag.location.x - geometry[area].minX),
                                      let k = data.times.indices.min(by: { abs(data.times[$0]-t) < abs(data.times[$1]-t) })
                                else { return }
                                state.stop()
                                state.seek(k)
                            })
                    }
                }
                if !small {
                    HStack(spacing: 36) {
                        LabeledContent("最小值", value: compact(series.map(\.value).min(),6))
                        LabeledContent("最大值", value: compact(series.map(\.value).max(),6))
                        LabeledContent("单位", value: m.unit)
                    }.monospacedDigit()
                    Text("横轴为求解时间（秒）。选择曲线位置可跳转到最近快照。" +
                         (index?.directions ?? "端口沿流体外法向为正，入口流入为负。") +
                         "相对流量按步末截面积分流速与网格速度之差。几何扫掠体积另算。" +
                         (index == nil ? "" : "图中为原始通量，局部体积收支可能有偏差。"))
                        .foregroundStyle(.secondary).font(.callout)
                }
            }
        }
    }
}

struct Timeline: View {
    @ObservedObject var state: Workspace
    var body: some View {
        if let data = state.data, data.times.count > 1 {
            HStack(spacing: 13) {
                Button { state.step(-1) } label: { Image(systemName:"backward.frame.fill") }.help("上一帧")
                Button { state.play() } label: {
                    Image(systemName:state.playing ? "pause.fill" : "play.fill").frame(width: 18)
                }.help(state.playing ? "暂停" : "播放")
                Button { state.step(1) } label: { Image(systemName:"forward.frame.fill") }.help("下一帧")
                Slider(value: Binding(get: { Double(state.frameIndex) },set: { state.stop(); state.seek(Int($0.rounded())) }),
                       in: 0...Double(data.times.count-1),step: 1)
                    .accessibilityLabel("快照时间")
                Text("\(state.frameIndex+1) / \(data.times.count)").foregroundStyle(.secondary)
                Text(String(format:"%.4f s",state.t)).fontWeight(.semibold)
            }.buttonStyle(.plain).monospacedDigit().padding(.vertical,3)
        }
    }
}

struct Viewer: View {
    @ObservedObject var state: Workspace
    var body: some View {
        if let mesh = state.surface, let dataset = state.data {
            VStack(spacing: 12) {
                HStack(spacing: 10) {
                    if dataset.isPaired {
                        Picker("域",selection: Binding(get: { state.solid },set: { state.seek(state.frameIndex,wall:$0) })) {
                            Text("流体").tag(false)
                            Text("管壁").tag(true)
                        }.labelsHidden().pickerStyle(.segmented).frame(width: 132)
                    }
                    Picker("物理量",selection: Binding(get: { mesh.field },set: { state.seek(state.frameIndex,field:$0) })) {
                        ForEach(mesh.metadata.fields,id: \.self) { Text($0).tag($0) }
                    }.labelsHidden().frame(maxWidth: 198)
                    Spacer()
                    if dataset.index.domainRanges != nil {
                        Toggle(isOn: Binding(get: { state.locked },set: { state.seek(state.frameIndex,range:$0) })) {
                            Image(systemName:state.locked ? "lock.fill" : "lock.open")
                        }.toggleStyle(.button).help("固定整个时间序列的色标")
                    }
                    Toggle(isOn: Binding(get: { state.cut },set: { state.seek(state.frameIndex,half:$0) })) {
                        Label("剖切",systemImage:"square.split.diagonal")
                    }.toggleStyle(.button).disabled(!mesh.metadata.cut).help("显示网格半剖面")
                    Toggle(isOn:$state.wire) {
                        Label("网格",systemImage:"skew")
                    }.toggleStyle(.button).help("叠加三角形边线")
                    Button { state.reset += 1 } label: { Image(systemName:"viewfinder") }.help("复位视角")
                }
                ZStack {
                    ModelCanvas(surface: mesh, wire: state.wire, reset: state.reset)
                    VStack {
                        HStack {
                            Text("\(mesh.metadata.count.formatted()) 节点   ·   \((mesh.triangles.count/3).formatted()) 三角面")
                            Spacer()
                            Text("拖动旋转    滚动缩放")
                        }.foregroundStyle(.white.opacity(0.66)).font(.caption)
                        Spacer()
                        HStack(alignment: .bottom) {
                            Text(mesh.field).foregroundStyle(.white)
                            Spacer()
                            VStack(spacing: 4) {
                                LinearGradient(colors: palette, startPoint: .leading, endPoint: .trailing)
                                    .frame(height: 6).clipShape(Capsule())
                                HStack {
                                    Text(compact(mesh.minimum,6))
                                    Spacer()
                                    Text(state.locked ? "全时段" : "当前帧")
                                    Spacer()
                                    Text(compact(mesh.maximum,6))
                                }.foregroundStyle(.white.opacity(0.9)).monospacedDigit().font(.caption)
                            }.frame(width: 234)
                        }
                    }.padding(18).allowsHitTesting(false)
                }.clipShape(RoundedRectangle(cornerRadius: 14)).frame(minHeight: 246)
                if !state.availableSections.isEmpty {
                    Curve(state: state, small: true).frame(height: 125)
                }
                Timeline(state:state)
            }.padding(.horizontal,20).padding(.vertical,16)
        }
    }
}
