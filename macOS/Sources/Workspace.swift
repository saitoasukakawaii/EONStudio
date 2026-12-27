import AppKit
import SwiftUI
import UniformTypeIdentifiers

@MainActor
final class Workspace: ObservableObject {
    enum Page: String, Hashable {
        case viewer = "三维场"
        case curves = "截面波形"
        case regions = "分区指标"
        case record = "病例与求解"
        case comparison = "刚柔壁对照"
        case dissection = "夹层对照"
    }
    @Published var page: Page = .viewer
    @Published var caseURL: URL?
    @Published var record: CaseInfo?
    @Published var data: Dataset?
    @Published var surface: Surface?
    @Published var frameIndex = 0
    @Published var solid = false
    @Published var cut = false
    @Published var wire = false
    @Published var locked = false
    @Published var reset = 0
    @Published var playing = false
    @Published var title = "主动脉弓"
    @Published var error: String?
    @Published var busy: String?
    @Published var job: URL?
    @Published var ranks = 1
    @Published var isRunning = false
    @Published var isDemo = false
    @Published var selectedSection = 2
    @Published var metric = Measure.flow
    @Published var selectedRegion = 1
    let dissectionStudy = Configuration.exampleResources.flatMap { try? DissectionStudy.load($0) }
    let comparison = Configuration.exampleResources.flatMap { try? Comparison.load($0) }
    private var process: Process?
    private var interrupted = false
    private var serial = UUID()
    private var frameTask: Task<Void,Never>?
    private var playTask: Task<Void,Never>?
    private var requested: Int?

    var t: Double {
        guard let data, data.times.indices.contains(frameIndex) else { return 0 }
        return data.times[frameIndex]
    }
    var sample: URL? { Configuration.exampleResources?.child("Demo/result.eonview") }
    var dissectionSample: URL? { Configuration.exampleResources?.child("TwoLumens/result.eonview") }
    var shortCase: URL? { Configuration.exampleResources?.child("Case/anatomy.eoncase") }

    func pick() {
        let panel = NSOpenPanel()
        let formats = ["eoncase","eonview","pvd","pvtu","vtu","msh"]
        panel.allowedContentTypes = formats.compactMap { UTType(filenameExtension: $0) }
        panel.prompt = "打开"
        panel.message = "打开解剖病例、求解结果、配对的流固时间序列或网格"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        open(url)
    }

    func open(_ url: URL) {
        guard !isRunning, url.isFileURL else { return }
        stop()
        error = nil
        let key = UUID()
        serial = key
        frameTask?.cancel()
        requested = nil
        switch url.pathExtension.lowercased() {
        case "eoncase":
            busy = "校验病例文件…"
            Task {
                do {
                    let value = try await Task.detached(priority: .userInitiated) { try CaseInfo.check(url) }.value
                    guard serial == key else { return }
                    record = value
                    data = nil
                    surface = nil
                    caseURL = url
                    title = url == shortCase ? "主动脉弓 · 快速算例" : url.deletingPathExtension().lastPathComponent
                    job = nil
                    isDemo = false
                    page = .record
                    busy = nil
                } catch { failed(error,key: key) }
            }
        case "eonview":
            guard url.lastPathComponent == "result.eonview" else {
                failed(StudioFailure("请选择结果目录中的 result.eonview"),key: key)
                return
            }
            let demo = url == sample || url == dissectionSample
            load(url.deletingLastPathComponent(), key: key,
                 title: demo ? (url == sample ? "分叉主动脉弓" : "双腔夹层") : url.deletingLastPathComponent().lastPathComponent, demo: demo)
        case "pvd","vtu","pvtu","msh":
            run(url, ranks: 1)
        default:
            failed(StudioFailure("不支持此文件，请选择 .eoncase、result.eonview、.pvd、.pvtu、.vtu 或 .msh。"),key: key)
        }
    }

    private func load(_ dir: URL, key: UUID, title: String, demo: Bool = false, source: URL? = nil) {
        busy = "读取场数据…"
        Task {
            do {
                let (dataset,mesh,k) = try await Task.detached(priority: .userInitiated) {
                    let dataset = try Dataset(root: dir)
                    let k = demo ? min(7,dataset.times.count - 1) : 0
                    let mesh = try dataset.frame(k,solid: false,field: nil,cut: false)
                    return (dataset,mesh,k)
                }.value
                guard key == serial else { return }
                self.title = title
                data = dataset
                surface = mesh
                record = dataset.info
                isDemo = demo
                job = demo ? nil : dir
                caseURL = source
                if let index = dataset.dissection, let pair = index.station_pairs?.first(where: {
                    availableSections.contains($0.true_section) && availableSections.contains($0.false_section)
                }) {
                    selectedSection = pair.true_section
                    metric = .difference
                } else {
                    selectedSection = availableSections.contains(2) ? 2 : availableSections.first ?? 0
                    metric = .flow
                }
                selectedRegion = availableRegions.contains(1) ? 1 : availableRegions.first ?? 0
                frameIndex = k
                reset += 1
                solid = false
                cut = false
                locked = false
                page = .viewer
                busy = nil
            } catch { failed(error,key: key) }
        }
    }

    private func failed(_ e: Error, key: UUID) {
        guard key == serial else { return }
        error = e.localizedDescription
        busy = nil
    }

    func run(_ url: URL, ranks: Int) {
        guard !isRunning else { return }
        stop()
        let key = UUID()
        serial = key
        let solving = url.pathExtension.lowercased() == "eoncase"
        do {
            let config = try Configuration.load()
            let (task,folder) = try config.prepare(source: url, ranks: ranks)
            interrupted = false
            job = folder
            process = task
            busy = solving ? "求解中 · \(ranks) 个进程" : "整理网格与快照…"
            isRunning = true
            task.terminationHandler = { [weak self] p in
                let status = p.terminationStatus
                Task { @MainActor [weak self] in
                    guard let self, self.serial == key else { return }
                    self.process = nil
                    self.isRunning = false
                    if self.interrupted {
                        self.busy = nil
                    } else if status == 0 {
                        self.load(folder, key: key, title: url.deletingPathExtension().lastPathComponent,
                                  source: solving ? url : nil)
                    } else {
                        self.failed(StudioFailure("任务退出，状态码 \(status)\n" + Configuration.message(folder)),key: key)
                    }
                }
            }
            try task.run()
        } catch {
            process = nil
            isRunning = false
            failed(error,key: key)
        }
    }

    func cancel() {
        if let process, process.isRunning {
            busy = "正在终止本次任务…"
            interrupted = true
            process.terminate()
        }
    }

    var availableSections: [Int] { identifiers(data?.sections, key: "section") }
    var availableRegions: [Int] { identifiers(data?.regions, key: "region") }
    private func identifiers(_ table: NumericTable?, key: String) -> [Int] {
        Array(Set(table?.rows.compactMap { $0[key].flatMap(Int.init(exactly:)) } ?? [])).sorted()
    }

    func seek(_ index: Int, wall: Bool? = nil, half: Bool? = nil, field: String? = nil, range: Bool? = nil) {
        guard let data, data.times.indices.contains(index), busy == nil else { return }
        let target = wall ?? solid
        let half = half ?? cut
        let name = field ?? (target == solid ? surface?.field : nil)
        let lock = range ?? locked
        requested = index
        frameTask?.cancel()
        frameTask = Task {
            do {
                let mesh = try await Task.detached(priority: .userInitiated) {
                    try data.frame(index, solid: target, field: name, cut: half, locked: lock)
                }.value
                guard !Task.isCancelled else { return }
                frameIndex = index
                solid = target
                locked = lock
                cut = half && mesh.metadata.cut
                surface = mesh
                requested = nil
            } catch {
                if !Task.isCancelled {
                    stop()
                    requested = nil
                    self.error = error.localizedDescription
                }
            }
        }
    }

    func step(_ count: Int) {
        guard let n = data?.times.count, n > 1 else { return }
        seek(((requested ?? frameIndex) + n + count) % n)
    }

    func play() {
        if playing { stop(); return }
        guard (data?.times.count ?? 0) > 1 else { return }
        playing = true
        playTask = Task { [weak self] in
            while !Task.isCancelled {
                if self?.requested == nil { self?.step(1) }
                try? await Task.sleep(for: .milliseconds(95))
            }
        }
    }

    func stop() {
        playTask?.cancel()
        playing = false
    }

    func exportSeries(_ points: [Sample]) {
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.commaSeparatedText]
        panel.nameFieldStringValue = "section-\(selectedSection)-\(metric.column).csv"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            let lines = points.map { "\($0.time),\($0.value / metric.scale)" }
            try ("time_s,\(metric.column)\n" + lines.joined(separator: "\n") + "\n")
                .write(to: url,atomically: true,encoding: .utf8)
        } catch { self.error = error.localizedDescription }
    }
}

enum Measure: String, CaseIterable, Identifiable {
    case flow = "空间流量"
    case relative = "相对流量"
    case area = "截面积"
    case pressure = "平均压力"
    case difference = "真腔 − 假腔"
    var id: String { rawValue }
    var column: String {
        switch self {
        case .flow: "Q_spatial_m3_s"
        case .relative: "Q_relative_BE_m3_s"
        case .area: "area_m2"
        case .pressure: "mean_pressure_Pa"
        case .difference: "true_minus_false_Pa"
        }
    }
    var unit: String {
        switch self {
        case .flow,.relative: "mL/s"
        case .area: "mm²"
        case .pressure: "kPa"
        case .difference: "Pa"
        }
    }
    var scale: Double {
        switch self {
        case .flow,.relative,.area: 1e6
        case .pressure: 0.001
        case .difference: 1
        }
    }
}
