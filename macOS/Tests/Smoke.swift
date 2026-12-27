import Foundation
import Metal
import CoreGraphics
import ImageIO
import UniformTypeIdentifiers

func check(_ ok: Bool, _ reason: String) throws {
    if !ok { throw StudioFailure(reason) }
}

func fails(_ block: () throws -> Void) throws {
    do { try block() } catch { return }
    throw StudioFailure("Malformed input was accepted")
}

// Off-screen render, no NSApplication or desktop interaction. Use the same
// shader and vertex layout as the interactive view, and verify the GPU output.
@discardableResult func rasterize(_ mesh: Surface, into dest: URL) throws -> [UInt8] {
    let n = 640
    guard let device = MTLCreateSystemDefaultDevice() else { throw StudioFailure("No Metal device available") }
    let lib = try device.makeLibrary(source: fieldShader, options: nil)
    let d = MTLRenderPipelineDescriptor()
    d.vertexFunction = lib.makeFunction(name: "project")
    d.fragmentFunction = lib.makeFunction(name: "shade")
    d.colorAttachments[0].pixelFormat = .rgba8Unorm
    d.depthAttachmentPixelFormat = .depth32Float
    let pipeline = try device.makeRenderPipelineState(descriptor:d)
    let desc = MTLTextureDescriptor.texture2DDescriptor(pixelFormat:.rgba8Unorm,width:n,height:n,mipmapped:false)
    desc.usage = .renderTarget
    desc.storageMode = .shared
    let target = device.makeTexture(descriptor: desc)!
    desc.pixelFormat = .depth32Float
    desc.storageMode = .private
    let depth = device.makeTexture(descriptor:desc)!
    let pass = MTLRenderPassDescriptor()
    pass.colorAttachments[0].texture = target
    pass.colorAttachments[0].loadAction = .clear
    pass.colorAttachments[0].storeAction = .store
    pass.colorAttachments[0].clearColor = MTLClearColorMake(0.048,0.083,0.132,1)
    pass.depthAttachment.texture = depth
    pass.depthAttachment.loadAction = .clear
    pass.depthAttachment.clearDepth = 1.0
    let buffer = device.makeCommandQueue()!.makeCommandBuffer()!
    let enc = buffer.makeRenderCommandEncoder(descriptor:pass)!
    let depthTest = MTLDepthStencilDescriptor()
    depthTest.depthCompareFunction = .lessEqual
    depthTest.isDepthWriteEnabled = true
    enc.setDepthStencilState(device.makeDepthStencilState(descriptor:depthTest))
    enc.setRenderPipelineState(pipeline)
    let v = mesh.vertices.withUnsafeBytes { device.makeBuffer(bytes:$0.baseAddress!,length:$0.count)! }
    let f = mesh.triangles.withUnsafeBytes { device.makeBuffer(bytes:$0.baseAddress!,length:$0.count)! }
    enc.setVertexBuffer(v,offset:0,index:0)
    var args = (SIMD4<Float>(-0.30,0.20,1.62,1.62),SIMD4<Float>.zero)
    enc.setVertexBytes(&args,length:32,index:1)
    enc.drawIndexedPrimitives(type:.triangle,indexCount:mesh.triangles.count,indexType:.uint32,indexBuffer:f,indexBufferOffset:0)
    enc.endEncoding()
    buffer.commit()
    buffer.waitUntilCompleted()
    try check(buffer.status == .completed,"Metal command failed")
    var bytes = [UInt8](repeating:0,count:n*n*4)
    bytes.withUnsafeMutableBytes { target.getBytes($0.baseAddress!,bytesPerRow:n*4,from:MTLRegionMake2D(0,0,n,n),mipmapLevel:0) }
    let colors = Set(bytes.withUnsafeBytes { Array($0.bindMemory(to:UInt32.self)) })
    try check(colors.count > 150,"Expected non-uniform surface")
    let img = CGImage(width:n,height:n,bitsPerComponent:8,bitsPerPixel:32,bytesPerRow:4*n,
        space:CGColorSpaceCreateDeviceRGB(),bitmapInfo:CGBitmapInfo(rawValue:CGImageAlphaInfo.last.rawValue),
        provider:CGDataProvider(data:Data(bytes) as CFData)!,decode:nil,shouldInterpolate:false,intent:.defaultIntent)!
    let output = CGImageDestinationCreateWithURL(dest as CFURL,UTType.png.identifier as CFString,1,nil)!
    CGImageDestinationAddImage(output,img,nil)
    try check(CGImageDestinationFinalize(output),"Failed to save Metal evidence")
    print("PASS GPU",device.name,colors.count,"colors")
    return bytes
}

#if !SUITE_VALIDATION
@main
struct Smoke {
    static func main() {
        do { try run() }
        catch { print("FAIL",error.localizedDescription,error); exit(1) }
    }
    static func run() throws {
        let root = URL(fileURLWithPath:CommandLine.arguments[1])
        let override = ProcessInfo.processInfo.environment["EON_STUDIO_TEST_APP"]
        let app = override.map { URL(fileURLWithPath:$0) } ?? root.child("build/mac/EONStudio.app")
        let resources = app.child("Contents/Resources")
        let run = root.child("build/mac/tests").child(UUID().uuidString)
        try FileManager.default.createDirectory(at:run,withIntermediateDirectories:true)
        print(run.path)
        let dataset = try Dataset(root:resources.child("Demo"))
        let study = try Comparison.load(resources)
        try check(study.groups.allSatisfy(\.periodic) && study.gates.contains(where: { !$0.failed.isEmpty }),
                  "Unexpected convergence gates")
        let quick = resources.child("Case/anatomy.eoncase")
        let info = try CaseInfo.check(quick)
        try check(info.record.ports.count == 5 && info.time.steps == 20,"Case mismatch")
        try check(dataset.isPaired && dataset.times.count == 40 && dataset.times.last == 4, "Wrong demo window")
        let q = dataset.series("Q_spatial_m3_s",tag:1,scale:1e6)
        try check(q.count == 40 && abs((q.map(\.value).min() ?? 0) + 48) < 0.001, "Inlet mismatch")
        for solid in [true,false] {
            for k in dataset.times.indices {
                for cut in [true,false] {
                    let field = try dataset.frame(k,solid:solid,field:nil,cut:cut)
                    try check(field.vertices.count == (solid ? 3663 : 1475),"Unexpected active node count")
                    try check(field.metadata.cut && field.maximum > field.minimum,"Empty field")
                    try check(field.field.hasPrefix(solid ? "位移" : "压力"),"Default field mismatch")
                }
            }
        }
        for s in [true,false] {
            let a = try dataset.frame(0,solid:s,field:nil,cut:false,locked:true)
            let b = try dataset.frame(7,solid:s,field:nil,cut:true,locked:true)
            try check(a.minimum == b.minimum && a.maximum == b.maximum,"Moving legend")
        }
        let observations = try DissectionStudy.load(resources)
        try check(observations.cases[0].flows.last?.signCheck == .opposite
                 && observations.cases[5].id == "true_branch"
                 && observations.cases[5].flows.last?.signCheck == .mismatch
                 && observations.cases[5].flows.last?.otherSide.map({ $0 < 0 }) == true
                 && observations.cases[3].half == nil
                 && observations.cases.filter { $0.flows.count == 5 }.count == 2,
                 "Direction, censoring, or branch assignments")
        let two = try Dataset(root:resources.child("TwoLumens"))
        let map = two.dissection
        try check(two.times.count == 20 && map?.station_pairs?.count == 12,"Missing double lumen series")
        try check(map?.sectionTitle(2,info:two.info) == "假腔入口 · 1"
                    && map?.sectionTitle(100,info:two.info) == "近端破口 · 真腔侧"
                    && map?.sectionTitle(103,info:two.info) == "远端破口 · 假腔侧"
                    && map?.regionTitle(1) == "假腔","Physical tags leaked into section names")
        try check(Measure.difference.unit == "Pa" && Measure.pressure.unit == "kPa", "Pressure display unit")
        let delta = two.series(Measure.difference.column,tag:202,scale:Measure.difference.scale)
        let other = two.series("true_minus_false_Pa",tag:203,scale:1)
        try check(delta.count == 20 && delta.map(\.value) == other.map(\.value)
                    && abs(delta[7].value + 2.763642972391537) < 1e-6
                    && two.series("true_minus_false_Pa",tag:100,scale:1).isEmpty,
                  "Paired pressure orientation")
        for k in two.times.indices {
            for s in [false,true] { _ = try two.frame(k,solid:s,field:nil,cut:false) }
        }
        let changed = run.child("changed")
        try FileManager.default.createDirectory(at:changed, withIntermediateDirectories:true)
        try Data("{}".utf8).write(to:changed.child("dissection.json"))
        try fails { _ = try DissectionIndex.read(changed,info:two.info) }
        print("PASS two lumens, 20 paired frames, 12 stations, tear orientation and sidecar consistency")
        let temp = run.child("test-case")
        try FileManager.default.copyItem(at:quick.deletingLastPathComponent(),to:temp)
        try Data("broken".utf8).write(to:temp.child("wall.dat"))
        try fails { _ = try CaseInfo.check(temp.child("anatomy.eoncase")) }
        try fails { _ = try dataset.frame(40,solid:true,field:nil,cut:false) }
        try fails { _ = try temp.checked("../other") }
        try FileManager.default.createSymbolicLink(at:temp.child("external"),withDestinationURL:quick)
        try fails { _ = try temp.checked("external") }
        let bad = run.child("test-frame")
        try FileManager.default.copyItem(at:dataset.root.child("frames/7-fluid"),to:bad)
        let basic = try Dataset(root:bad)
        try Data(repeating:0xff,count:12).write(to:bad.child("outer.bin"))
        try fails { _ = try basic.frame(0,solid:false,field:nil,cut:false) }
        print("PASS 40 paired frames, 160 surfaces, synchronized SI traces and invalid input rejection")
        if CommandLine.arguments.contains("--metal") {
            let mesh = try dataset.frame(7,solid:false,field:nil,cut:false)
            try rasterize(mesh,into:root.child("build/mac/pressure.png"))
        }
        for ranks in [1,2] where CommandLine.arguments.contains("--rank\(ranks)") {
            let embedded=resources.child("Cardio")
            let packaged=FileManager.default.fileExists(atPath:embedded.path)
            let cfg = Configuration(workspace:packaged ? embedded:root,
                interpreter:packaged ? embedded.child("engine/python/bin/python3"):root.child(".venv/bin/python"),
                solver:packaged ? embedded.child("solver/bin/eonsim"):root.child("build/sim/eonsim"),
                output:run,resources:resources)
            let (task,folder) = try cfg.prepare(source:quick,ranks:ranks)
            try task.run()
            task.waitUntilExit()
            try check(task.terminationStatus == 0, Configuration.message(folder))
            let solved = try Dataset(root:folder)
            try check(solved.times.count == 20 && solved.regions.rows.count == 126,"Incomplete solve")
            for k in solved.times.indices {
                for s in [false,true] {
                    let field = try solved.frame(k,solid:s,field:nil,cut:false)
                    try check(field.vertices.count == (s ? 622 : 270),"Wrong solution size")
                }
            }
            print("PASS bundled worker, MPI ranks",ranks,"20 pairs + regional data")
        }
    }
}
#endif
