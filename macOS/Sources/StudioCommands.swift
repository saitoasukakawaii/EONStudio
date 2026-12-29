import SwiftUI

@MainActor struct StudioCommands:Commands{
    let session:StudioSession
    @ObservedObject var cardio:CardioStore
    @ObservedObject var viewer:Workspace
    @ObservedObject private var image:SuiteStore
    @ObservedObject private var mesh:SuiteStore
    @ObservedObject private var simulation:SuiteStore
    @FocusedValue(\.studioWindow) private var area
    @Environment(\.openWindow) private var openWindow
    init(_ session:StudioSession){
        self.session=session;self.cardio=session.cardio;self.viewer=session.viewer
        self.image=session.image;self.mesh=session.mesh;self.simulation=session.sim
    }
    private var current:SuiteStore? {
        switch area {case "image":image;case "mesh":mesh;case "sim":simulation;default:nil}
    }
    private var suiteReady:Bool {current?.running==false && current?.presentingDialog==false}
    private var canStop:Bool {area=="viewer" ? viewer.isRunning:area=="cardio" ? cardio.running:current?.running==true}
    private var editing:Bool {area=="cardio" && !cardio.running && cardio.panel==nil}
    private func functionKey(_ n:Int)->KeyEquivalent {KeyEquivalent(Character(UnicodeScalar(0xF703+n)!))}
    var body:some Commands{
        CommandGroup(replacing:.help){
            Button("EON Studio 使用指南"){openWindow(id:"guide")}
                .keyboardShortcut("/",modifiers:[.command,.shift])
        }
        CommandGroup(replacing:.newItem){
            Button("新建心血管工程"){session.useCardio{$0.example("empty")}}
                .keyboardShortcut("n").disabled(cardio.running || cardio.panel != nil)
            Button("打开…"){
                if area=="cardio"{cardio.chooseOpen()}
                else if let current{current.choose()}
                else if area=="viewer"{viewer.pick()}
                else {session.choose()}
            }.keyboardShortcut("o").disabled(current != nil && !suiteReady || (area=="cardio" && !editing))
            Button("选择工作区并打开…"){session.choose()}.keyboardShortcut("o",modifiers:[.command,.shift])
            Menu("最近的心血管工程"){
                ForEach(cardio.recent,id:\.self){path in
                    let url=URL(fileURLWithPath:path)
                    Button(url.lastPathComponent){session.open(url)}.help(path)
                }
                Divider()
                Button("清空最近列表（保留文件）"){cardio.recent=[];cardio.persist()}
            }.disabled(cardio.recent.isEmpty || cardio.running)
            if area=="cardio" {Button("恢复未保存的工程…"){cardio.findDrafts()}.disabled(!editing)}
        }
        CommandGroup(replacing:.saveItem){
            if area=="cardio"{
                Button("保存工程"){cardio.save()}.keyboardShortcut("s").disabled(!editing)
                Button("工程另存为…"){cardio.save(asCopy:true)}.keyboardShortcut("s",modifiers:[.command,.shift]).disabled(!editing)
                Divider()
                Button("导入 0D 配置…"){cardio.chooseOpen(importModel:true)}.disabled(!editing)
                Button("导入结果包…"){cardio.importPackage()}.disabled(!editing)
                Button("导出结果包…"){cardio.exportPackage()}.disabled(!editing || !cardio.hasOutput)
            }else if let current{
                if current.module == .image {
                    Button("保存截面复核…"){current.saveReview()}.keyboardShortcut("s").disabled(current.running || !current.hasReview || current.panel != nil || current.catalog != nil)
                }else{
                    Button("另存配置…"){current.saveInput()}.keyboardShortcut("s").disabled(!current.editable || !suiteReady)
                }
                Button("保存图像…"){current.savePicture()}.keyboardShortcut("s",modifiers:[.command,.shift]).disabled(!suiteReady || current.result==nil)
                Button("导出 CSV…"){current.exportCSV()}.disabled(!suiteReady || current.result==nil)
            }
        }
        CommandMenu("工作区"){
            Button("查找操作…"){if let area {session.beginSearch(in:area)}}
                .keyboardShortcut("k").disabled(!StudioWindows.ids.contains(area ?? "") || current?.presentingDialog==true || (area=="cardio" && cardio.panel != nil))
            Divider()
            Button("EON Studio"){openWindow(id:"main")}.keyboardShortcut("0",modifiers:[.command,.option])
            Divider()
            Button("EONCardio · 血流建模"){openWindow(id:"cardio")}.keyboardShortcut("1")
            Button("EONMedImage · 医学影像"){openWindow(id:"image")}.keyboardShortcut("2")
            Button("EONMesh · 网格生成与检查"){openWindow(id:"mesh")}.keyboardShortcut("3")
            Button("EONSim · 有限元求解"){openWindow(id:"sim")}.keyboardShortcut("4")
            Button("三维分析与回放"){openWindow(id:"viewer")}.keyboardShortcut("5")
        }
        CommandMenu("计算"){
            Button("编译检查"){cardio.solve(check:true)}
                .keyboardShortcut(functionKey(4),modifiers:[]).disabled(!editing || cardio.nodes.isEmpty)
            Button("运行当前输入"){
                if editing{cardio.solve()}else if let current,current.panel==nil,!current.reviewOpen{current.run()}
            }.keyboardShortcut(functionKey(5),modifiers:[]).disabled(!(editing && !cardio.nodes.isEmpty) && !suiteReady)
            Button("停止任务"){
                if area=="cardio"{cardio.stop()}else if area=="viewer"{viewer.cancel()}else{current?.stop()}
            }.keyboardShortcut(functionKey(6),modifiers:[]).disabled(!canStop)
            Divider()
            Button("计算历史…"){if editing{cardio.runs()}else{current?.findHistory()}}
                .keyboardShortcut("h",modifiers:[.command,.shift]).disabled(!editing && !suiteReady)
            Button("求解设置…"){cardio.panel = .solver}.disabled(!editing)
            Button("离散加密…"){cardio.panel = .refinement}.disabled(!editing)
            Button("参数研究…"){cardio.panel = .study}.disabled(!editing)
            Button("研究工具…"){cardio.panel = .research}.disabled(!editing)
            Button("波分析…"){cardio.panel = .waves}.disabled(!editing)
            Button("沿程分布…"){cardio.panel = .profiles}.disabled(!editing || !cardio.output["profiles"].flag)
        }
        CommandMenu("建模"){
            Button("打开算例库…"){cardio.panel = .scenarios}.keyboardShortcut("l",modifiers:[.command,.shift]).disabled(!editing)
            Button("查找模块或通道…"){cardio.findModule()}.keyboardShortcut("f").disabled(!editing)
            Button("定位模块与树端口…"){cardio.panel = .locate}.keyboardShortcut("g").disabled(!editing)
            Button("查找结果通道…"){
                cardio.page = .results
                Task{@MainActor in await Task.yield();cardio.findModule()}
            }.keyboardShortcut("l").disabled(!editing || !cardio.hasOutput)
            Button("适配画布"){cardio.fit();cardio.page = .canvas}.keyboardShortcut("0").disabled(!editing)
            Button("撤销画布修改",action:cardio.undo).disabled(!editing || !cardio.canUndo)
            Button("重做画布修改",action:cardio.redo).disabled(!editing || !cardio.canRedo)
            Divider()
            Button("询问 AI · 所选内容…"){
                if let input=NSApp.keyWindow?.firstResponder as? NSTextView,
                   !(input.delegate is NSSecureTextField),input.selectedRange().length>0 {
                    cardio.askAboutSelection((input.string as NSString).substring(with:input.selectedRange()))
                }else{cardio.askAboutSelection()}
            }.keyboardShortcut("i",modifiers:[.command,.option]).disabled(!editing)
        }
        CommandMenu("回放"){
            Button((area=="viewer" ? viewer.playing:current?.playing==true) ? "暂停":"播放"){
                if area=="viewer"{viewer.play()}else{current?.play()}
            }.keyboardShortcut(.space,modifiers:[]).disabled(!playable)
            Button("上一帧"){if area=="viewer"{viewer.step(-1)}else{current?.step(-1)}}
                .keyboardShortcut(.leftArrow,modifiers:[]).disabled(!playable)
            Button("下一帧"){if area=="viewer"{viewer.step(1)}else{current?.step(1)}}
                .keyboardShortcut(.rightArrow,modifiers:[]).disabled(!playable)
            Button("复位视角"){if area=="viewer"{viewer.reset+=1}else{current?.restore()}}
                .keyboardShortcut("0",modifiers:[.command,.shift]).disabled(current==nil && area != "viewer")
        }
    }
    private var playable:Bool{
        if area=="viewer"{return viewer.data?.isPaired==true && viewer.page != .record && viewer.page != .comparison && viewer.page != .dissection}
        return current?.paired==true && suiteReady
    }
}
