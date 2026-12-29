import Foundation
import Testing
@testable import EONStudio

/// Run only when the caller supplies a complete application for this release.
@Test(.enabled(if: Configuration.developmentApp != nil))
@MainActor func developerAppUsesOneRuntime()async throws{
    let app=try #require(Configuration.developmentApp)
    let resources=app.child("Contents/Resources")
    let kit=resources.child("Cardio")
    let service=SuiteService()
    let scratch=try service.create(FileManager.default.temporaryDirectory)
    defer{try? FileManager.default.removeItem(at:scratch)}
    let cardio=CardioService(root:scratch)
    #expect(Configuration.exampleResources==resources)
    #expect(service.runtime==kit && cardio.runtime==kit)
    #expect(cardio.host==kit.child("dotnet/dotnet"))
    #expect(service.solver==kit.child("solver/bin/eonsim"))
    for name in ["Demo/result.eonview","TwoLumens/result.eonview","Case/anatomy.eoncase"] {
        #expect(FileManager.default.fileExists(atPath:resources.child(name).path))
    }
    let catalog=try await cardio.request("catalog")
    #expect(catalog["examples"].items.count==69)
    #expect(catalog["examples"].items.contains{$0["key"].text=="heartRegulated"})
    var input=SuiteInput(solver:service.solver)
    input.example = .branch
    let result=try service.create(scratch)
    try await service.run(input.request(for:.image),in:result)
    let loaded=try SuiteResult.load(result.child("result.eonview"),for:.image)
    #expect(loaded.volume?.shape==[97,65,91])
    let spec=PlotSpec(title:"预览",xTitle:"s",yTitle:"mm",lines:[PlotLine("d",[0,1],[1,2])])
    let webp=try PlotDrawing.export(spec,width:480,height:320,format:"webp")
    #expect(String(decoding:webp.prefix(4),as:UTF8.self)=="RIFF")
    #expect(String(decoding:webp.dropFirst(8).prefix(4),as:UTF8.self)=="WEBP")
}
