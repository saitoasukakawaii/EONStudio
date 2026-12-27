import SwiftUI
import Foundation

@MainActor @main struct SuiteContract {
    static func main()async{
        do{try await verify()}catch{print("FAIL",error.localizedDescription,error);exit(1)}
    }
    static func verify()async throws{
        let args=CommandLine.arguments
        let stage=URL(fileURLWithPath:args[1]),assets=URL(fileURLWithPath:args[2]),runtime=URL(fileURLWithPath:args[3])
        let output=stage.child("Suite validation "+UUID().uuidString)
        let service=SuiteService(runtime:runtime,output:output)
        let image=SuiteStore(.image,service:service,usePreferences:false)
        let mesh=SuiteStore(.mesh,service:service,usePreferences:false)
        let sim=SuiteStore(.sim,service:service,usePreferences:false)
        func ready(_ store:SuiteStore)async throws{
            await store.settled()
            if let error=store.error{throw StudioFailure(error)}
            try check(store.ready,"No result \(store.status)")
        }
        print("RUN",output.path)
        image.sample();image.run();try await ready(image)
        guard let volume=image.result?.volume,let tube=image.result?.transfer else{throw StudioFailure("Missing volume")}
        for i in 0...2{
            image.setPlane(i)
            let pixels=try volume.slice(axis:i,index:image.slice,overlay:true)
            try pixels.png().write(to:stage.child("slice\(i).png"))
            try check(pixels.bytes.count==pixels.width*pixels.height*4,"slice bytes")
        }
        image.chooseSeed(x:0.5,y:0.5)
        try check(image.stale && image.input.seed=="6.72,6.72,16","LPS coordinates")
        image.run();try await ready(image)
        try check(!image.stale && image.result?.volume?.profile==volume.profile,"region grow")
        print("PASS segment, masked orthogonal PNG slices, connected component, LPS")
        mesh.select(tube);mesh.run();try await ready(mesh)
        guard let fluid=mesh.result?.transfer,let surface=mesh.mesh else {throw StudioFailure("Missing mesh")}
        let field=try mesh.nodeField()
        let plot=try field.histogram()
        try check(plot.lines[0].y.reduce(0,+)==Double(surface.vertices.count),"histogram coverage")
        let file=output.child("full.csv")
        try field.export(file);try field.export(file)
        let csv=try String(contentsOf:file,encoding:.utf8)
        try check(csv.split(separator:"\n").count==field.count+1,"CSV coverage")
        mesh.inspect(fluid);try await ready(mesh)
        let audit=mesh.audit["report"]
        try check(audit["nodes"].int==surface.vertices.count && audit["minMeanRatio"].value>0,"SDK audit")
        print("PASS generated mesh and SDK",audit["nodes"].int,"nodes",audit["cells"].int,"elements")
        mesh.change(cut:true);try await ready(mesh)
        try check(mesh.mesh!.triangles != surface.triangles,"cut geometry")
        let cpu=try SurfaceRaster.render(surface,camera:SurfaceCamera(),wire:false,width:640,height:640)
        try cpu.png().write(to:stage.child("cpu-mesh.png"))
        try SurfaceRaster.render(mesh.mesh!,camera:SurfaceCamera(),wire:true,width:860,height:670).png().write(to:stage.child("cpu-cut.png"))
        if args.contains("--metal"){
            let gpu=try rasterize(surface,into:stage.child("metal-mesh.png"))
            var channelError=0.0,foreground=0,disagreement=0
            for p in stride(from:0,to:gpu.count,by:4) {
                let a=gpu[p+2] != 34 || gpu[p] != 12,b=cpu.bytes[p+2] != 34 || cpu.bytes[p] != 12
                if a || b{foreground+=1}
                if a != b {disagreement+=1}
                for i in 0..<3{channelError+=abs(Double(gpu[p+i])-Double(cpu.bytes[p+i]))}
            }
            let mean=channelError/Double(foreground*3)
            print("GPU/CPU",mean,"mean channel error",disagreement,"of",foreground,"foreground pixels")
            try check(foreground>2000 && disagreement*100<foreground && mean<4,"GPU/CPU mismatch")
        }
        mesh.sample(wall:true);mesh.run();try await ready(mesh)
        try check(mesh.alternateMesh != nil,"missing second domain")
        mesh.select(mesh.alternateMesh!);mesh.run();try await ready(mesh)
        print("PASS second-domain readback and mesh histograms")
        sim.reopen(assets.child("Demo/result.eonview"));try await ready(sim)
        try check(sim.paired && sim.times.count==40,"series")
        for i in (2...18).reversed(){sim.change(frame:i)}
        sim.change(frame:24,solid:true,cut:true,locked:true);try await ready(sim)
        try check(sim.solid && sim.frame==24 && sim.mesh?.metadata.time_s==sim.times[24] && sim.locked,"stale frame")
        sim.change(frame:1,solid:false);try await ready(sim)
        try check(sim.frame==1 && !sim.solid && sim.field=="压力 (Pa)","fluid switch")
        print("PASS paired replay, rapid seeks, lock and domain switch")
        if args.contains("--solve") {
            sim.select(fluid);sim.run();try await ready(sim)
            try check(sim.fields.contains("压力 (Pa)") && sim.logs.contains("status=success"),"pressure solve")
            try check(sim.mesh!.maximum>0.6 && sim.mesh!.minimum<0.4,"pressure range")
            print("PASS complete image > mesh > FEM",sim.mesh!.minimum,sim.mesh!.maximum)
            sim.sample();sim.input.ranks=2;sim.run();try await ready(sim)
            try check(sim.mesh!.minimum>1.999 && sim.mesh!.maximum<2.001,"Couette rank-2")
            print("PASS two-process PETSc worker")
            sim.select(assets.child("Case/anatomy.eoncase"));sim.run();try await ready(sim)
            try check(sim.paired && sim.result?.dataset?.info != nil,"anatomical handoff")
            print("PASS bundled .eoncase",sim.times.count,"paired frames")
        }
        image.input.low="9999";image.input.high="10000";image.run();await image.settled()
        try check(image.error?.contains("种子不在阈值")==true,"seed error")
        image.input.seed="";image.run();await image.settled()
        try check(image.error?.contains("阈值区间内没有体素")==true,"short error log")
        image.sample();image.run();image.stop();await image.settled()
        try check(!image.running && image.error==nil,"stop")
        print("PASS errors and cancellation")
    }
}
