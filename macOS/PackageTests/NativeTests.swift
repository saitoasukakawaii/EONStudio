import Foundation
import Testing
@testable import EONStudio

private struct Fixture {
    let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory:true)
    var view: URL { root.child("result.eonview") }
    let title = "压力 (Pa)"

    init() throws {
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: false)
        try writeIndex()
        for k in 0...1 {
            for domain in ["fluid","solid"] {
                let folder = root.child("frames/\(k)-\(domain)")
                try FileManager.default.createDirectory(at:folder, withIntermediateDirectories:true)
                try writeIndex(frame: folder, time:Double(k+1)/10)
                try [0.0,0.0,0.0, 1.0,0.0,0.0, 0.0,1.0,0.0].withUnsafeBytes {
                    try Data($0).write(to:folder.child("xyz.bin"))
                }
                try [1010.0,1020.0,1030.0].withUnsafeBytes {
                    try Data($0).write(to:folder.child("field0.bin"))
                }
                try [UInt32(0),1,2].withUnsafeBytes {
                    try Data($0).write(to:folder.child("outer.bin"))
                }
            }
        }
        try writeTable("section,time_s,mean_pressure_Pa\n2,0.1,1010\n2,0.2,1030\n")
    }
    func writeTable(_ contents: String) throws {
        try Data(contents.utf8).write(to: root.child("solution_sections.csv"))
    }
    func writeIndex(frame: URL? = nil, time: Double? = nil, range: [Int]? = [1000,1040]) throws {
        var object: [String:Any] = [
            "version":1,"count":3,"fields":[title],"metrics":[],"cut":false
        ]
        if let time { object["time_s"] = time }
        else {
            object["times"] = [0.1,0.2]
            if let range { object["domainRanges"] = ["fluid":[title:range],"solid":[title:range]] }
        }
        try JSONSerialization.data(withJSONObject:object).write(to:(frame ?? root).child("result.eonview"))
    }
    func dispose() { try? FileManager.default.removeItem(at:root) }
}

@Test func nativeWorkerResources() throws {
    let resources = try #require(Configuration.workerResources)
    _ = try resources.checked("SuiteWorker.py")
    _ = try resources.checked("launch.py")
}

@Test func frameDataAndPhysicalUnits() throws {
    let f = try Fixture()
    defer { f.dispose() }
    let view = try Dataset(root:f.root)
    let field = try view.frame(0,solid:false,field:nil,cut:false,locked:true)
    #expect(field.minimum == 1000 && field.maximum == 1040)
    #expect(field.vertices.map(\.w) == [0.25,0.5,0.75])
    #expect(field.triangles == [0,1,2])
    let series = view.series(Measure.pressure.column,tag:2,scale:Measure.pressure.scale)
    #expect(series.count == 2)
    #expect(abs(series[0].value - 1.010)<1e-12)
    #expect(Measure.pressure.unit == "kPa")
    #expect(Measure.difference.unit == "Pa")
}

@Test func pairedTimesAndRangesAreRequired() throws {
    let f = try Fixture()
    defer { f.dispose() }
    try f.writeIndex(frame:f.root.child("frames/1-solid"),time:0.4)
    let view = try Dataset(root:f.root)
    #expect(throws:StudioFailure.self) { try view.frame(1,solid:true,field:nil,cut:false) }
    for range: [Int]? in [nil,[1020,1035],[990,1022]] {
        try f.writeIndex(range:range)
        let invalid = try Dataset(root:f.root)
        #expect(throws:StudioFailure.self) {
            try invalid.frame(0,solid:false,field:nil,cut:false,locked:true)
        }
    }
}

@Test(arguments:[
    "time_s,section\n0.1,2\n0.1,2\n",
    "time_s,section\n0.2,2\n0.1,2\n",
    "time_s,section\n0.1,2.5\n",
    "time_s,section\n0.1,\n",
    "time_s,section\nnan,2\n",
    "time_s,,section\n0.1,2\n"
])
func rejectBrokenSections(_ csv: String) throws {
    let f = try Fixture()
    defer { f.dispose() }
    try f.writeTable(csv)
    #expect(throws:StudioFailure.self) { try Dataset(root:f.root) }
}

@MainActor
@Test func changingFramesAndOpeningAnotherResult() async throws {
    let first = try Fixture()
    defer { first.dispose() }
    let second = try Fixture()
    defer { second.dispose() }
    let state = Workspace()
    func wait(_ check: () -> Bool) async throws {
        for _ in 0..<500 {
            if check() { return }
            try await Task.sleep(for:.milliseconds(5))
        }
        throw StudioFailure("Native viewer did not settle")
    }
    state.open(first.view)
    try await wait { state.busy == nil }
    #expect(state.error == nil)
    #expect(state.data?.times == [0.1,0.2])
    state.seek(1,wall:true,range:true)
    try await wait { state.frameIndex == 1 && state.solid }
    #expect(state.t == 0.2 && state.surface?.minimum == 1000)
    state.step(1)
    try await wait { state.frameIndex == 0 }
    state.seek(1)
    state.open(second.view)
    try await wait { state.busy == nil }
    #expect(state.data?.root == second.root)
    #expect(state.frameIndex == 0 && !state.solid && !state.locked)
    #expect(state.error == nil)
}

@Test func flowSignChecks() {
    typealias Flow = DissectionStudy.Flow
    func check(_ raw: Double, _ other: Double?, _ recovered: Double?, _ linear: Double) -> Flow.SignCheck {
        Flow(label:"test",raw:raw,linear:linear,otherSide:other,recovered:recovered).signCheck
    }
    #expect(check(1, nil, nil, 0.1) == .same)
    #expect(check(-0.2, nil, nil, 0.1) == .opposite)
    #expect(check(0.03229, 0.02881, 0.03422, -0.02096) == .opposite)
    #expect(check(0.00158, -0.00051, -0.00186, -0.06284) == .mismatch)
    #expect(check(0.001, 0.002, -0.001, 0.001) == .changed)
    #expect(check(0.001, 0, 0.002, 0.003) == .zero)
    #expect(check(0, nil, nil, 0.1) == .zero)
}
