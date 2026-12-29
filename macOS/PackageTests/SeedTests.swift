import Foundation
import Testing
@testable import EONStudio

@Test func independentSeedSelection()throws{
    let geometry=try #require(ImageGeometry([20,15,5],[0.5,1,2],[50,20,0],[[0,-1,0],[1,0,0],[0,0,1]]))
    var input=SuiteInput(solver:URL(fileURLWithPath:"/unused"))
    #expect(input.seedIssue()==nil)
    input.dual=true
    input.seed="49，20，2；48，21，2"
    input.falseSeed="49,20.1,2"
    #expect(input.seedIssue()==nil)
    #expect(input.seedIssue(in:geometry)?.contains("同一体素")==true)
    input.falseSeed="49,22,2;48,21,2"
    #expect(input.seedIssue()?.contains("第 2 个")==true)
    #expect(throws:StudioFailure.self){try input.request(for:.image)}
    input.falseSeed="49,20.4,2"
    #expect(input.seedIssue(in:geometry)==nil)
    input.falseSeed="59,20.4,2"
    #expect(input.seedIssue(in:geometry)?.contains("范围外")==true)
    input.falseSeed=Array(repeating:"43,21,2",count:257).joined(separator:";")
    #expect(input.seedIssue()?.contains("256")==true)
}

@Test func numberOfViewsAndDepth(){
    #expect(CurvedStrip.angles==[0,45,90,135])
    #expect(StripRequest(0,.single,8).thickness==0)
    #expect(StripRequest(0,.mip,8).thickness==8)
    #expect(StripProjection.mean.usesPeak==false)
    #expect(StripProjection.minip.usesPeak)
}
