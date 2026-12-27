import Foundation
import simd
import CryptoKit

struct StudioFailure: LocalizedError {
    let errorDescription: String?
    init(_ reason: String) { errorDescription = reason }
}

extension URL {
    func child(_ file: String) -> URL { appendingPathComponent(file) }

    func checked(_ relative: String, maxBytes: Int = 64 << 20) throws -> URL {
        let parts = relative.split(separator: "/", omittingEmptySubsequences: false)
        guard !parts.isEmpty, parts.allSatisfy({ !$0.isEmpty && $0 != ".." && $0 != "." }) else {
            throw StudioFailure("文件路径无效 \(relative)")
        }
        let root = resolvingSymlinksInPath().standardizedFileURL
        let url = root.child(relative).resolvingSymlinksInPath().standardizedFileURL
        guard url.path.hasPrefix(root.path + "/") else { throw StudioFailure("文件超出项目目录") }
        let info = try url.resourceValues(forKeys: [.fileSizeKey, .isRegularFileKey])
        guard info.isRegularFile == true, let size = info.fileSize, size <= maxBytes else {
            throw StudioFailure("文件异常或过大 \(relative)")
        }
        return url
    }

    func decode<T: Decodable>(_ type: T.Type, file: String) throws -> T {
        try JSONDecoder().decode(T.self, from: Data(contentsOf: checked(file, maxBytes: 8 << 20)))
    }
}

struct CaseInfo: Decodable, Sendable {
    struct Port: Decodable, Identifiable {
        var id: Int { tag }
        let tag: Int
        let branch, role: String
    }
    struct Record: Decodable {
        let ports: [Port]
        let coordinates, units, measurement_phase, source, wall_thickness_source, solver_revision: String
    }
    struct Domain: Decodable {
        let nodes, tetrahedra: Int
    }
    struct Timing: Decodable {
        let steps: Int
        let dt_s: Double
    }
    let schema: String
    let solver_case: String
    let record: Record
    let geometry: [String: Domain]
    let files: [String: String]
    let time: Timing

    static func check(_ source: URL) throws -> Self {
        let parent = source.deletingLastPathComponent()
        let info = try parent.decode(Self.self, file: source.lastPathComponent)
        guard info.schema == "eon.anatomical-case.v1", info.files[info.solver_case] != nil,
              info.files.count <= 256, info.time.dt_s > 0, info.time.steps > 0,
              Set(info.record.ports.map(\.tag)).count == info.record.ports.count else {
            throw StudioFailure("病例记录版本、端口或求解参数不完整")
        }
        for (relative, expected) in info.files.sorted(by: { $0.key < $1.key }) {
            let file = try parent.checked(relative, maxBytes: 2 << 30)
            let reader = try FileHandle(forReadingFrom: file)
            defer { try? reader.close() }
            var hash = SHA256()
            while let bytes = try reader.read(upToCount: 1 << 20), !bytes.isEmpty {
                hash.update(data: bytes)
            }
            guard hash.finalize().map({ String(format: "%02x", $0) }).joined() == expected else {
                throw StudioFailure("内容与病例记录不符，请重新生成交接文件。\(relative)")
            }
        }
        return info
    }
}

struct ViewIndex: Decodable, Sendable {
    let version, count: Int
    let fields: [String]
    let metrics: [[String]]
    let times: [Double]?
    let time_s: Double?
    let cut: Bool
    let bounds: [[Double]]?
    let domainRanges: [String: [String: [Double]]]?

    func validate() throws {
        guard version == 1, (3...2_000_000).contains(count),
              (1...512).contains(fields.count), Set(fields).count == fields.count,
              fields.allSatisfy({ !$0.isEmpty && $0.count < 256 }) else {
            throw StudioFailure("结果格式、网格大小或物理量无效")
        }
        if let t = times {
            guard !t.isEmpty, t.count <= 10_000, t.allSatisfy(\.isFinite),
                  zip(t,t.dropFirst()).allSatisfy({ $0 < $1 }) else {
                throw StudioFailure("快照时间需要严格递增")
            }
        }
    }
}

struct Sample: Identifiable, Sendable {
    let time: Double
    let value: Double
    var id: Double { time }
}

struct NumericTable: Sendable {
    let rows: [[String: Double]]
    init(_ root: URL, file: String) throws {
        guard FileManager.default.fileExists(atPath: root.child(file).path) else { rows = []; return }
        let raw = try String(contentsOf: root.checked(file), encoding: .utf8)
        let lines = raw.split(whereSeparator: \.isNewline)
        let header = lines.first?.split(separator: ",", omittingEmptySubsequences: false).map(String.init) ?? []
        guard !header.isEmpty, !header.contains(""), Set(header).count == header.count else {
            throw StudioFailure("表头无效 \(file)")
        }
        rows = try lines.dropFirst().map { line in
            let values = line.split(separator: ",", omittingEmptySubsequences: false)
            guard values.count == header.count else { throw StudioFailure("记录列数错误 \(file)") }
            var row = [String: Double]()
            for (key, text) in zip(header, values) {
                if text.isEmpty { continue }
                guard let x = Double(text), x.isFinite else { throw StudioFailure("无效数值 \(key)") }
                row[key] = x
            }
            return row
        }
    }
}

/// A physical group can have several lumen sections. Never infer a section from a mesh tag.
struct DissectionIndex: Decodable, Sendable {
    struct PortGroup: Decodable {
        let tag, section: Int
        let lumen: String
    }
    struct Tear: Decodable {
        let status: String
        let region, true_side, false_side: Int?
    }
    struct Station: Decodable {
        let true_section, false_section: Int
        let z_mm: Double
    }

    let schema, units, port_positive, tear_positive, pressure_difference: String
    let tears: [String: Tear]
    let true_region, false_region: Int
    let port_groups: [PortGroup]
    let station_pairs: [Station]?

    static func read(_ root: URL, info: CaseInfo?) throws -> Self? {
        let file = "dissection.json"
        guard let info, let expected = info.files[file] else { return nil }
        let data = try Data(contentsOf: root.checked(file,maxBytes:8 << 20))
        guard SHA256.hash(data: data).map({ String(format:"%02x",$0) }).joined() == expected else {
            throw StudioFailure("夹层截面与病例记录不符")
        }
        let map = try JSONDecoder().decode(Self.self,from:data)
        var ids = map.port_groups.map(\.section)
        var regions = [map.true_region,map.false_region]
        let ports = Set(info.record.ports.map(\.tag))
        guard map.schema == "eonmesh.dissection-sections.v1", map.units == "SI",
              map.port_positive == "outward", map.tear_positive == "true_to_false",
              map.pressure_difference == "true_minus_false",
              map.port_groups.allSatisfy({ ports.contains($0.tag) && ["true","false"].contains($0.lumen) }) else {
            throw StudioFailure("夹层截面的端口、方向或单位无效")
        }
        for tear in map.tears.values {
            if tear.status == "absent", tear.region == nil, tear.true_side == nil, tear.false_side == nil { continue }
            guard tear.status == "open", let region = tear.region, let tl = tear.true_side, let fl = tear.false_side
            else { throw StudioFailure("破口状态和两侧编号不一致") }
            ids += [tl,fl]
            regions.append(region)
        }
        for pair in map.station_pairs ?? [] { ids += [pair.true_section,pair.false_section] }
        guard ids.count == Set(ids).count, regions.count == Set(regions).count else {
            throw StudioFailure("夹层截面或区域编号重复")
        }
        return map
    }

    private func tearName(_ name: String) -> String {
        ["proximal":"近端破口","distal":"远端破口"][name] ?? name
    }
    func regionTitle(_ id: Int) -> String {
        if id == true_region { return "真腔" }
        if id == false_region { return "假腔" }
        return tears.first { $0.value.region == id }.map { tearName($0.key) } ?? "区域 \(id)"
    }
    func station(_ id: Int) -> Station? {
        station_pairs?.first { $0.true_section == id || $0.false_section == id }
    }
    func sectionTitle(_ id: Int, info: CaseInfo?) -> String {
        if let group = port_groups.first(where:{ $0.section == id }) {
            let lumen = group.lumen == "true" ? "真腔" : "假腔"
            let role = info?.record.ports.first { $0.tag == group.tag }?.role == "inlet" ? "入口" : "出口"
            return "\(lumen)\(role) · \(group.tag)"
        }
        for (key,tear) in tears {
            if tear.true_side == id { return "\(tearName(key)) · 真腔侧" }
            if tear.false_side == id { return "\(tearName(key)) · 假腔侧" }
        }
        if let pair = station(id) {
            let lumen = pair.true_section == id ? "真腔" : "假腔"
            return "\(lumen) · z = \(String(format:"%.4g",pair.z_mm)) mm"
        }
        return "截面 \(id)"
    }
    var directions: String {
        "端口向外为正，破口两侧均以真腔流向假腔为正，轴向截面沿 +z 为正。压差按同一位置的真腔压力减假腔压力计算。"
    }
}

struct Dataset: Sendable {
    let root: URL
    let index: ViewIndex
    let info: CaseInfo?
    let dissection: DissectionIndex?
    let sections, regions, tissue: NumericTable
    let times: [Double]
    let isPaired: Bool

    init(root: URL) throws {
        self.root = root
        index = try root.decode(ViewIndex.self, file: "result.eonview")
        try index.validate()
        isPaired = index.times != nil
        times = index.times ?? [0]
        let manifest = "input.eoncase.json"
        info = FileManager.default.fileExists(atPath: root.child(manifest).path)
            ? try root.decode(CaseInfo.self, file: manifest) : nil
        dissection = try DissectionIndex.read(root,info:info)
        sections = try NumericTable(root, file: "solution_sections.csv")
        var previous: [Int:Double] = [:]
        for row in sections.rows {
            guard let raw = row["section"], let id = Int(exactly: raw), let time = row["time_s"],
                  time > (previous[id] ?? -.infinity) else {
                throw StudioFailure("各截面的编号必须为整数，采样时间需要严格递增")
            }
            previous[id] = time
        }
        regions = try NumericTable(root, file: "solution_vascular.csv")
        tissue = try NumericTable(root, file: "solution_tissue.csv")
    }

    func prefix(_ index: Int, _ solid: Bool) -> String {
        isPaired ? "frames/\(index)-\(solid ? "solid" : "fluid")/" : ""
    }

    func series(_ column: String, tag: Int, scale: Double) -> [Sample] {
        if column == "true_minus_false_Pa" {
            guard let pair = dissection?.station(tag) else { return [] }
            let tl = series("mean_pressure_Pa",tag:pair.true_section,scale:1)
            let fl = series("mean_pressure_Pa",tag:pair.false_section,scale:1)
            guard tl.count == fl.count, zip(tl,fl).allSatisfy({ $0.time == $1.time }) else { return [] }
            return zip(tl,fl).map { Sample(time:$0.time,value:($0.value - $1.value)*scale) }
        }
        return sections.rows.compactMap { row in
            guard row["section"] == Double(tag), let t = row["time_s"],
                  let value = row[column], let start = times.first, let end = times.last,
                  t + 1e-9 >= start, t <= end + 1e-9 else { return nil }
            return Sample(time: t, value: value * scale)
        }
    }

    func frame(_ k: Int, solid: Bool, field: String?, cut: Bool, locked: Bool = false) throws -> Surface {
        guard times.indices.contains(k), isPaired || !solid else { throw StudioFailure("快照不存在") }
        let prefix = prefix(k,solid)
        let metadata = try root.decode(ViewIndex.self, file: prefix + "result.eonview")
        try metadata.validate()
        if let stamp = metadata.time_s, isPaired {
            guard stamp == times[k] else { throw StudioFailure("流固快照与时间轴不匹配") }
        } else if isPaired {
            guard let stamp = metadata.metrics.first(where: { $0.first == "物理时间" })?.last,
                  let raw = stamp.split(separator: " ").first, let t = Double(raw),
                  abs(t - times[k]) <= 1e-6 * max(1,abs(t)) else {
                throw StudioFailure("流固快照与时间轴不匹配")
            }
        }
        let preferred = solid ? "位移 (m) · 模" : "压力 (Pa)"
        let idx = metadata.fields.firstIndex(of: field ?? preferred)
            ?? metadata.fields.firstIndex(of: preferred) ?? 0
        func buffer<T>(_ filename: String, _ type: T.Type, count: Int? = nil) throws -> [T] {
            let url = try root.checked(prefix + filename, maxBytes: 288 << 20)
            let bytes = try Data(contentsOf: url, options: .mappedIfSafe)
            let stride = MemoryLayout<T>.stride
            guard bytes.count % stride == 0, count == nil || bytes.count == count! * stride else {
                throw StudioFailure("数据长度不符 \(filename)")
            }
            return bytes.withUnsafeBytes { Array($0.bindMemory(to: T.self)) }
        }
        let coords = try buffer("xyz.bin", Double.self, count: metadata.count * 3)
        let values = try buffer("field\(idx).bin", Double.self, count: metadata.count)
        let faces = try buffer(cut && metadata.cut ? "cut.bin" : "outer.bin", UInt32.self)
        guard let minV = values.min(), let maxV = values.max(), !faces.isEmpty, faces.count % 3 == 0,
              faces.allSatisfy({ $0 < metadata.count }), coords.allSatisfy(\.isFinite),
              values.allSatisfy(\.isFinite), (maxV - minV).isFinite else {
            throw StudioFailure("节点、三角形索引或物理场无效")
        }
        var lo = SIMD3<Double>(repeating: Double.infinity), hi = -lo
        for j in stride(from: 0, to: coords.count, by: 3) {
            let point = SIMD3(coords[j],coords[j+1],coords[j+2])
            lo = simd_min(lo, point)
            hi = simd_max(hi, point)
        }
        let currentMin = minV, currentMax = maxV
        var lower = currentMin, upper = currentMax
        if let bounds = index.bounds {
            guard bounds.count == 2, bounds.allSatisfy({ $0.count == 3 && $0.allSatisfy(\.isFinite) }) else {
                throw StudioFailure("全局坐标范围无效")
            }
            let low = SIMD3<Double>(bounds[0]), high = SIMD3<Double>(bounds[1])
            guard all(low .<= lo), all(high .>= hi) else {
                throw StudioFailure("快照超出声明坐标范围")
            }
            lo = low
            hi = high
        }
        if locked {
            guard let pair = index.domainRanges?[solid ? "solid" : "fluid"]?[metadata.fields[idx]],
                  pair.count == 2, pair[0] <= currentMin, pair[1] >= currentMax, (pair[1]-pair[0]).isFinite else {
                throw StudioFailure("全局物理量范围无效")
            }
            lower = pair[0]
            upper = pair[1]
        }
        let size = (hi - lo).max()
        guard size > 0, size.isFinite else { throw StudioFailure("几何尺度无效") }
        let center = lo + (hi - lo) * 0.5
        var vertices = [SIMD4<Float>]()
        vertices.reserveCapacity(values.count)
        for (i,v) in values.enumerated() {
            let p = (SIMD3(coords[i*3],coords[i*3+1],coords[i*3+2]) - center) / size
            let u = upper > lower ? (v - lower) / (upper - lower) : 0.5
            vertices.append(SIMD4(Float(p.x), Float(p.z), Float(-p.y), Float(u)))
        }
        return Surface(metadata: metadata, field: metadata.fields[idx], vertices: vertices,
                       triangles: faces, minimum: lower, maximum: upper)
    }
}

struct Surface: Sendable {
    let id = UUID()
    let metadata: ViewIndex
    let field: String
    let vertices: [SIMD4<Float>]
    let triangles: [UInt32]
    let minimum, maximum: Double
}
