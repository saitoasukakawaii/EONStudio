import Foundation
import Testing
@testable import EONStudio

@Test func directionalHandlesAndSectionArea(){
    let t=SectionTransform(side:388,half:6)
    let r=Array(repeating:3.25,count:24)
    for i in r.indices {
        let p=t.point(i,r[i])
        #expect(t.closest(p,r)==i)
        #expect(abs(t.radius(i,p)-r[i])<1e-10)
    }
    #expect(t.closest(t.center,r)==nil)
    #expect(t.point(0,6).x==386)
    #expect(t.point(6,6).y==386)
    #expect(t.radius(0,CGPoint(x:900,y:0))==6)
    #expect(t.radius(0,CGPoint(x:0,y:0))>0)
    #expect(abs(VascularStudy.area(r.map{$0*2})-4*VascularStudy.area(r))<1e-8)
    #expect(!VascularStudy.valid(Array(repeating:0.0,count:24),half:6))
    #expect(!VascularStudy.valid(r+[1],half:6))
    #expect(!VascularStudy.valid(r,half:2))
}

@Test func geometryProjectionInMillimetres(){
    let rows:[SJ]=[["point":[0,0,0]],["point":[6,0,20]],["point":[12,0,20]]]
    let view=VascularProjection(rows,axis:1,size:CGSize(width:200,height:150))
    #expect(view.points[0].y>view.points[1].y)
    #expect(view.points[1].y==view.points[2].y)
    #expect(view.points[1].x-view.points[0].x==view.points[2].x-view.points[1].x)
    #expect(view.closest(view.points[1])==1)
    #expect(view.closest(.zero)==nil)
    #expect(view.translated([6,0,20],by:CGSize(width:-5,height:15))==[5,0,17])
}

@Test func matchedTimingAndUnitFields(){
    let tree=CirculationClock(settings:["hr":75,"duration_s":5],route:"tree",trial:["duration":32])
    let mixed=CirculationClock(settings:["hr":75,"duration_s":12],route:"mixed",trial:["duration":99])
    let periodic=CirculationClock(settings:["hr":60,"periodic":["max_cycles":6]],route:"mixed",trial:.null)
    #expect(tree.beats==40 && mixed.beats==15 && periodic.periodic && periodic.beats==6)
    #expect(tree.interval(["tau":48,"updateCycles":0])==6)
    #expect(tree.interval(["tau":48,"updateCycles":8])==8)
    #expect(OutletOptions.issue(["gain":0.51]) != nil)
    #expect(OutletOptions.issue(["updateCycles":1.5]) != nil)
    #expect(OutletOptions.issue(["tau":0]) != nil)
    #expect(OutletOptions.issue(["gain":0.5,"radiusTolerance":0,"referenceFlow":0])==nil)
    #expect(OutletOptions.loadIssue("singleTree",values:["tailTolerance":0.011]) != nil)
    #expect(OutletOptions.ml(OutletOptions.si(4.25))==4.25)
    #expect(OutletOptions.si("2e-")=="2e-")
    let pair=SignalUnits.medical.conversion("Pa·s/m³")
    #expect(pair.label=="mmHg·s/mL")
    #expect(abs(pair.factor*133.322387415e6-1)<1e-10)
}

@Test func searchAcrossFields(){
    #expect(StudioSearch.matches("  WIND   调节  ",in:["Windkessel","外周调节"]))
    #expect(!StudioSearch.matches("CTA Y",in:["CTA","双腔"]))
    #expect(StudioSearch.next(["a","b","c"],from:nil,by:1)=="a")
    #expect(StudioSearch.next(["a","b","c"],from:"c",by:1)=="c")
    #expect(StudioSearch.next(["a","b","c"],from:"b",by:-1)=="a")
    #expect(StudioSearch.next([String](),from:nil,by:1)==nil)
}

@Test func solverTopologyAndTimeBudgets(){
    func plan(_ route:String,_ settings:SJ=[:],trial:SJ = .null,wave:Bool=false)->SolverPlan{
        SolverPlan(route:route,portCount:20,pureWave:wave,options:settings,trial:trial,
                   zero:["steps_per_cycle":800,"min_cycles":2,"max_cycles":50,"tol":1e-5])
    }
    #expect(SolverPlan.tabs("tree")==[2])
    #expect(SolverPlan.tabs("zero")==[1])
    #expect(!SolverPlan.tabs("mixed").contains(1))
    let tree=plan("tree",["hr":60],trial:["duration":8,"steps":5000])
    #expect(tree.stepsLimit==5000 && tree.issue()==nil && tree.dt==0.0016)
    #expect(plan("tree",trial:["duration":8,"steps":5001]).issue()?.tab==2)
    #expect(plan("tree",trial:["duration":8,"steps":2.1]).issue()?.tab==2)
    #expect(plan("tree",trial:["duration":61,"steps":800],wave:true).issue()?.tab==2)
    #expect(plan("tree",trial:["duration":90,"steps":800],wave:false).issue()==nil)
    #expect(plan("tree",["cfl":1.01]).issue()?.tab==2)
    #expect(plan("zero",["hr":75]).dt==0.001)
    #expect(plan("zero",["periodic":[:]]).issue()?.tab==0)
    #expect(plan("zero",["hr":"1e"]).issue()?.tab==0)
    #expect(plan("mixed",["duration_s":3.2,"macro_dt_s":0.0004]).issue()==nil)
    #expect(plan("mixed",["periodic":["max_cycles":201]]).issue()?.tab==3)
    #expect(plan("mixed",["periodic":["max_cycles":5,"phases":12]]).issue()==nil)
    #expect(plan("mixed",["coupling":["max_iterations":2.2]]).issue()?.tab==4)
    #expect(plan("mixed",["adaptive":["relative":0.11]]).issue()?.tab==5)
}

@Test func cropSelectionAndLimits(){
    var crop=DicomCrop([100,200,300])
    #expect(crop.full)
    #expect(crop.count==6_000_000)
    crop.select(CGPoint(x:0.88,y:0.8),CGPoint(x:0.13,y:0.25),axis:2)
    #expect(crop.start==[14,51,1])
    #expect(crop.end==[88,160,300])
    #expect(crop.rect(axis:2,in:CGSize(width:100,height:200))==CGRect(x:13,y:50,width:75,height:110))
    crop.set(2,lower:91,upper:130)
    #expect(crop.box==[13,88,50,160,90,130])
    #expect(crop.count==330_000)
    crop.select(CGPoint(x:-1,y:-0.3),CGPoint(x:1.7,y:1.1),axis:0)
    #expect(crop.dimensions==[75,200,300])
    crop.set(0,lower:-1,upper:999)
    #expect(crop.full)
}
