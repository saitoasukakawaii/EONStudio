import Foundation
import Testing
@testable import EONStudio

private func fixtureDirectory() throws -> URL {
    let folder=FileManager.default.temporaryDirectory.child("EON 原生 "+UUID().uuidString)
    try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:false)
    return folder
}

@Test func losslessWorkspaceFields()throws{
    var model=try SJ(json:#"{"name":"分叉", "a":true, "b":false, "x":1.2e-10, "nodes":[{"foreign":"opaque","value":0}]}"#)
    #expect(model["a"] == true)
    #expect(model["b"] == false)
    #expect(model["nodes"][0]["value"] == 0)
    #expect(model["x"].value == 1.2e-10)
    model["nodes"][0]["value"]=1
    model["a"] = .null
    let restored=try SJ(data:model.data(pretty:true))
    #expect(restored["a"].isNull && restored["nodes"][0]["foreign"]=="opaque")
    #expect(restored==model)
}

@Test func draftLockAndRecovery()throws{
    let folder=try fixtureDirectory()
    defer{try? FileManager.default.removeItem(at:folder)}
    var lease:DraftLease?=try DraftLease.create(in:folder)
    let url=try #require(lease?.file)
    let value:SJ=["format":"eon-studio-workspace","canvas":["nodes":[]]]
    try lease?.write(value)
    #expect(DraftLease.available(in:folder).isEmpty)
    lease=nil
    let candidates=DraftLease.available(in:folder).map{$0.resolvingSymlinksInPath().path}
    #expect(candidates==[url.resolvingSymlinksInPath().path])
    #expect(try SJ(data:Data(contentsOf:url))==value)
    let copy=try #require(DraftLease.acquire(url,in:folder))
    #expect(DraftLease.acquire(url,in:folder)==nil)
    try copy.discard()
    try Data().write(to:folder.child("ordinary.eon"))
    #expect(DraftLease.available(in:folder).isEmpty)
}

@Test func signedCursorReadout()throws{
    let t=PlotLine("P_LV",[0,0.1,0.2,0.3],[2,1,4,10],unit:"Pa")
    let m=try #require(t.measure(3,1))
    #expect(m.count==3 && m.dy == -9 && m.dt<0)
    #expect(m.high==10 && m.low==1 && m.mean==5 && m.range==9)
    #expect(m.minTime==0.1 && m.maxTime==0.3)
    #expect(t.nearest(0.19)==2 && t.nearest(0.8)==3)
    let csv=try String(decoding:t.measurementCSV(3,1,periodic:true),as:UTF8.self)
    #expect(csv.contains("A_phase_s,A_value") && csv.contains("0.3,10.0,0.1,1.0"))
    #expect(throws:StudioFailure.self){try t.measurementCSV(-1,2,periodic:false)}
    #expect(SignalUnits.cgs.conversion("Pa").factor==10)
    #expect(SignalUnits.medical.conversion("m³/s").factor==1e6)
}

@Test func quotedCSVAndPlotSelection()throws{
    let folder=try fixtureDirectory()
    defer{try? FileManager.default.removeItem(at:folder)}
    let file=folder.child("表.csv")
    let text="\u{feff}time_s,pressure,\"note, id\"\r\n0,200,\"a\nb\"\r\n0.2,404,\"one \"\"two\"\"\"\r\n0.4,300,c\r\n1.0,fail\n"
    try Data(text.utf8).write(to:file)
    let table=try ResultRows.read(file)
    #expect(table.columns==["time_s","pressure","note, id"])
    #expect(table.rows[0][2]=="a\nb" && table.rows[1][2]=="one \"two\"")
    #expect(table.skipped==1)
    let part=table.delimited(IndexSet([0,1,99]),separator:",")
    let out=folder.child("所选.csv")
    try Data(part.utf8).write(to:out)
    let copy=try ResultRows.read(out)
    #expect(copy.columns==table.columns && copy.rows==Array(table.rows.prefix(2)))
    let exact=ResultRows(columns:["time","id"],rows:[["0.00030000000000000003","A\tB"]],partial:false)
    #expect(exact.delimited([0],separator:"\t")=="time\tid\r\n0.00030000000000000003\t\"A\tB\"\r\n")
    #expect(exact.width(for:0)>180)
    let s=try table.series(x:0,y:1,subset:IndexSet([0,2]))
    #expect(s.lines.first?.x==[0,0.4] && s.lines.first?.y==[200,300])
    #expect(throws:StudioFailure.self){try table.series(x:0,y:2,subset:[])}
    try Data("a,b\n1,\"unfinished".utf8).write(to:file)
    #expect(throws:StudioFailure.self){try ResultRows.read(file)}
}

@Test(arguments:[0,1,2])
func lumenGeometryAndSTL(curve:Int)throws{
    var shape=LumenShape(vessel:["R0":0.002,"L":0.1])
    shape.curve=curve;shape.delta = -0.5
    let profile=shape.profile
    #expect(profile.count==(curve==0 ? 5:11))
    #expect(profile[profile.count/2].y==0.001)
    let mesh=try #require(shape.surface)
    let expected=(profile.count-1)*2*48
    #expect(mesh.vertices.count==profile.count*48 && mesh.triangles.count==expected*3)
    let bytes=try shape.stl()
    let lines=String(decoding:bytes,as:UTF8.self).split(separator:"\n")
    #expect(lines.first=="solid lumen_mm" && lines.last=="endsolid lumen_mm")
    #expect(lines.filter{$0.hasPrefix("facet normal ")}.count==expected)
    let vertices=lines.filter{$0.hasPrefix("vertex ")}
    #expect(vertices.count==3*expected)
    #expect(vertices.contains("vertex 0.0 2.0 0.0") && vertices.contains("vertex 100.0 2.0 0.0"))
    #expect(!lines.contains{$0.contains("nan") || $0.contains("inf")})
}

@Test func physicalImagePlanesAndValidation()throws{
    let root=try fixtureDirectory()
    defer{try? FileManager.default.removeItem(at:root)}
    let metadata:SJ=["module":"image","version":1,"count":2,"shape":[3,2,2],"spacing":[2,3,4],
                     "fields":["A","R"],"spatial":["origin":[10,20,30],"direction":[[0,-1,0],[1,0,0],[0,0,1]]]]
    try Data(0..<12).write(to:root.child("gray.bin"))
    try Data(repeating:0,count:12).write(to:root.child("mask.bin"))
    try Data("z_mm,area_mm2,equivalent_radius_mm\n0,0,0\n4,20,2.52\n".utf8).write(to:root.child("profile.csv"))
    let volume=try VolumeStack(root:root,metadata:metadata)
    #expect(volume.point(axis:2,index:1,x:1,y:1)==[7,24,34])
    #expect(volume.point(axis:1,index:0,x:0,y:0)==[10,20,30])
    #expect(volume.point(axis:0,index:0,x:1,y:1)==[7,20,34])
    #expect(volume.planeSize(0)==CGSize(width:6,height:8))
    let seeds=try #require(volume.seeds("7,24,34；10，20，30",secondary:true))
    #expect(seeds.map(\.voxel)==[[2,1,1],[0,0,0]])
    #expect(seeds[0].position(in:volume,axis:2,index:0)==nil)
    #expect(seeds[0].position(in:volume,axis:0,index:2)==CGPoint(x:0.75,y:0.75))
    #expect(volume.seeds("7,24,36",secondary:true)==nil)
    #expect(volume.seeds("7,24,NaN",secondary:false)==nil)
    #expect(volume.seeds("7,,34",secondary:false)==nil)
    #expect(ImageGeometry([2,2,2],[1,1,1],[0,0,0],[[1,0,0],[1,0,0],[0,0,1]])==nil)
    for axis in 0..<3 {
        for level in 0..<volume.shape[axis]{
            let p=try #require(volume.point(axis:axis,index:level,x:0.25,y:0.62))
            let voxel=try #require(volume.geometry?.voxel(p))
            #expect(voxel[axis]==level)
        }
    }
    #expect(try volume.slice(axis:2,index:1,overlay:true).width==3)
    #expect(throws:StudioFailure.self){try volume.slice(axis:2,index:2,overlay:true)}
    #expect(throws:StudioFailure.self){try VolumeStack(root:root,metadata:metadata.with("shape",[100000,200000,2]))}
}

@MainActor @Test func explicitFileRouting()throws{
    let root=try fixtureDirectory()
    defer{try? FileManager.default.removeItem(at:root)}
    #expect(try StudioSession.route(root.child("arm.eon"))=="cardio")
    #expect(try StudioSession.route(root.child("血管复核.eoncta"))=="image")
    let tree=root.child("tree1d.json")
    try Data(#"{"format":"eonstudio-cta"}"#.utf8).write(to:tree)
    #expect(try StudioSession.route(tree)=="ctaTree")
    #expect(try StudioSession.route(root.child("volume.nii.gz"))=="image")
    #expect(try StudioSession.route(root.child("pair.eoncase"))=="sim")
    #expect(try StudioSession.route(root.child("fluid.msh"))=="mesh")
    let file=root.child("settings.json")
    for pair in [("geometry","mesh"),("mesh","sim"),("nodes","project")] {
        try SJ.object([pair.0:[]]).data().write(to:file)
        #expect(try StudioSession.route(file)==pair.1)
    }
    try Data("mesh: channel.msh\n".utf8).write(to:root.child("model.yml"))
    #expect(try StudioSession.route(root.child("model.yml"))=="sim")
    #expect(CardioStore.matches(["ports":[["key":"n38","origin":"RCR"]]],"n38"))
    #expect(throws:StudioFailure.self){try StudioSession.route(root.child("unknown.bin"))}
    for name in ["eon-studio-workspace","eon-1d-workspace"] {
        try SJ.object(["format":.string(name)]).data().write(to:file)
        #expect(try StudioSession.route(file)=="project")
    }
    try SJ.object(["modules":[["type":"Systemic"]]]).data().write(to:file)
    #expect(try StudioSession.route(file)=="cardio")
}

@MainActor @Test func folderDispatch()throws {
    let root=try fixtureDirectory()
    defer{try? FileManager.default.removeItem(at:root)}
    #expect(try StudioSession.route(root)=="image")
    let receipt=root.child("result.eonview")
    for module in SuiteModule.allCases {
        try SJ.object(["module":.string(module.id)]).data().write(to:receipt)
        #expect(try StudioSession.route(root)==module.id)
        #expect(StudioFiles.resolvedInput(root)==receipt)
    }
    try Data("{}".utf8).write(to:receipt)
    #expect(throws:StudioFailure.self){try StudioSession.route(root)}
}

@Test func directLaunchOrder(){
    let ids=Set(StudioWindows.ids)
    for area in ids{
        let windows=StudioWindows(["EONStudio"],preferred:area)
        #expect(windows.first==area && Set(windows.order)==ids)
        #expect(windows.order.count==6)
    }
    #expect(StudioWindows(["app","--workspace","EONMedImage"],preferred:"sim").first=="image")
    #expect(StudioWindows(["app","--workspace","bogus"],preferred:"mesh").first=="main")
}

@Test func localGuideAndDestinations(){
    let guide=GuideIndex.load(Configuration.workerResources)
    #expect(guide.sections.count==5)
    #expect(guide.sections.flatMap(\.entries).compactMap(\.destination)==StudioWindows.ids)
    #expect(guide.items(0,query:" eonmesh.EXE ").flatMap(\.entries).compactMap(\.destination)==["mesh"])
    #expect(guide.items(2,query:"").first?.entries.count==16)
    #expect(guide.items(1,query:"eoncardio   自动  调节").flatMap(\.entries).contains{$0.name=="出口调节"})
    #expect(!guide.items(1,query:"影像  裁剪 DICOM").isEmpty)
    #expect(!guide.items(0,query:"F5").isEmpty)
    #expect(guide.items(1,query:"unrecognized_search_text").isEmpty)
}
