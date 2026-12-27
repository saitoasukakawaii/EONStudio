import SwiftUI

private enum TreeTool:String,Identifiable {case lumen,condition,junction,batch;var id:String{rawValue}}

struct TreeEditor:View {
    @ObservedObject var model:CardioStore
    @State private var draft:ArteryGraph
    @State private var undo=[ArteryGraph]()
    @State private var search=""
    @State private var filter=0
    @State private var tool:TreeTool?
    @State private var terminal:VesselEnd?
    @State private var incoming=1
    @State private var outgoing=2
    @State private var batch=Set<String>()
    @State private var scale=0.8
    @State private var fitMode=true
    @State private var alert:String?
    @State private var cycles=1
    @State private var target:String?
    private let id:String
    init(model:CardioStore) {
        self.model=model
        var snapshot=ArteryGraph(node:model.selected,block:model.block)
        if let port=snapshot.ends.first(where:{snapshot.external[$0.id] != nil}) {snapshot.selected=port.label}
        _draft=State(initialValue:snapshot);id=model.selected["id"].text
    }
    private func change(_ edit:(inout ArteryGraph)throws->Void){
        do{
            var copy=draft
            try edit(&copy)
            guard copy != draft else{return}
            if undo.count>=50 {undo.removeFirst()}
            undo.append(draft);draft=copy
            model.failure=nil
        }catch{alert=error.localizedDescription}
    }
    private func apply(){
        do{model.edit(["op":"tree","id":.string(id),"params":try draft.snapshot()],close:true)}
        catch{model.failure=error.localizedDescription}
    }
    var body:some View{
        CardioDialog(model:model,title:"血管树 · \(id)",subtitle:"\(draft.branches.count) 段血管 · \(draft.ends.count) 个端口 · \(draft.external.count) 个外部连接",submit:apply,
                     width:min(1190,(NSScreen.main?.visibleFrame.width ?? 1320)-80),
                     height:min(760,(NSScreen.main?.visibleFrame.height ?? 880)-125)){
            VStack(spacing:0) {
                actions
                Divider()
                StudioPanes(leading:190,trailing:305,minimumCenter:306){
                    vesselList
                }center:{
                    GeometryReader {geo in
                        let w=(draft.positions.values.map(\.x).max() ?? 0)+208
                        let h=(draft.positions.values.map(\.y).max() ?? 0)+100
                        let fit=max(0.16,min(1.2,min(geo.size.width/w,geo.size.height/h)))
                        TreeBoard(graph:draft,scale:fitMode ? fit:scale,target:$target,select:{draft.selected=$0},
                                  move:{name,point in fitMode=false;change{$0.positions[name]=point}},
                                  wire:{a,side,b,dest in change{try $0.rewire(a,side,b,dest)}})
                            .onChange(of:fit,initial:true){_,v in if fitMode {scale=v}}
                            .onChange(of:fitMode){_,yes in if yes {scale=fit}}
                    }
                }right:{
                    ScrollView {inspector.padding(15)}
                }
                Divider()
                timeBar
            }
        }.sheet(item:$tool){item in
            switch item {
            case .lumen:
                LumenEditor(shape:LumenShape(vessel:draft.current),editable:draft.canSplit) { points in
                    change{try $0.split(points)}
                }
            case .condition:
                if let terminal,let state=draft.conditions[terminal.id] {
                    EndEditor(model:model,end:terminal,initial:state){result in
                        change{$0.conditions[terminal.id]=result}
                    }
                }
            case .junction:if let terminal{junction(terminal)}
            case .batch:if let terminal{batchPanel(terminal)}
            }
        }.alert("无法编辑血管树",isPresented:Binding(get:{alert != nil},set:{if !$0{alert=nil}})){
            Button("好"){alert=nil}
        }message:{Text(alert ?? "")}
    }
    private var actions:some View {
        HStack(spacing:9) {
            Button{if let step=undo.popLast(){draft=step}}label:{Label("撤销",systemImage:"arrow.uturn.backward")}.disabled(undo.isEmpty)
            Button("新增下游"){change{try $0.insert()};target=draft.selected}
            Button("删除管段"){change{try $0.remove()}}
            Button("几何与病变…"){tool = .lumen}
            Button("自动布局"){change{$0.rearrange()};fitMode=true}
            Spacer()
            Text("拖动端点改线 · 拖至空白处断开").foregroundStyle(.secondary).font(.caption)
            Button{fitMode=true}label:{Image(systemName:"arrow.up.left.and.arrow.down.right")}.help("适配视图")
            Button{fitMode=false;scale=max(0.16,scale/1.2)}label:{Image(systemName:"minus")}
            Text("\(Int((scale*100).rounded()))%").monospacedDigit().frame(width:40)
            Button{fitMode=false;scale=min(2.5,scale*1.2)}label:{Image(systemName:"plus")}
        }.controlSize(.small).padding(11)
    }
    private var timeBar:some View {
        HStack(spacing:15){
            ScalarField("时长",$draft.trial.field("duration"),units:"s")
            ScalarField("区间",$draft.trial.field("steps"))
            ScalarField("最大步长",$draft.trial.field("maxDt"),units:"s",placeholder:"自动",allowEmpty:true)
            Stepper("\(cycles) 拍",value:$cycles,in:1...60)
            Button("按周期设置"){
                let rate=model.state["canvas"]["settings"]["hr"].double ?? 75
                draft.trial["duration"] = .number(Double(cycles)*60/max(1,rate))
            }
        }.padding(12)
    }
    private var vesselList:some View {
        let ends=draft.ends
        let records=draft.branches.filter{v in
            let label=v["label"].text,keys=ends.filter{$0.label==label}.map(\.id)
            let match=search.isEmpty || label.localizedCaseInsensitiveContains(search) || ["n"+v["sn"].text,"n"+v["tn"].text].contains(search.lowercased())
            return match && (filter==0 || (filter==1 && !keys.isEmpty) || (filter==2 && keys.contains(where:{draft.external[$0] != nil})))
        }
        return VStack(spacing:8) {
            TextField("名称或 n38",text:$search).textFieldStyle(.roundedBorder).padding(.top,10)
            Picker("筛选",selection:$filter){
                Text("全部").tag(0);Text("端口").tag(1);Text("外接").tag(2)
            }.pickerStyle(.segmented).labelsHidden()
            ScrollView {
                LazyVStack(alignment:.leading,spacing:3){
                    ForEach(records.indices,id:\.self){i in
                        let item=records[i],name=item["label"].text
                        Button {
                            draft.selected=name;target=name
                        }label:{
                            VStack(alignment:.leading,spacing:3){
                                Text(name).lineLimit(1).truncationMode(.middle)
                                Text("n\(item["sn"].text) → n\(item["tn"].text)").font(.caption.monospaced()).foregroundStyle(.secondary)
                            }.frame(maxWidth:.infinity,alignment:.leading).padding(6)
                                .background(name==draft.selected ? Color.accentColor.opacity(0.15):.clear,in:RoundedRectangle(cornerRadius:6))
                                .contentShape(Rectangle())
                        }.buttonStyle(.plain).help(name)
                    }
                }
            }
        }.padding(.horizontal,8).background(.bar)
    }
    @ViewBuilder private var inspector:some View {
        if let index=draft.index {
            VStack(alignment:.leading,spacing:13){
                StudioSectionTitle(draft.selected)
                Text("n\(draft.current["sn"].text)   →   n\(draft.current["tn"].text)").font(.caption.monospaced())
                ForEach(draft.selectedEnds){end in
                    Divider();Text(end.title).fontWeight(.semibold)
                    if let linked=draft.external[end.id] {
                        Label(linked,systemImage:"link").foregroundStyle(.purple)
                        Text("在主画布编辑外接模块。").font(.caption).foregroundStyle(.secondary)
                    } else {
                        let value=draft.conditions[end.id] ?? .null
                        Text(value["load"].isNull ? value["unit"].text+" · "+(value["constant"].isNull ? value["method"].text:value["constant"].text):value["load"]["kind"].text)
                            .foregroundStyle(.secondary)
                        HStack {
                            Button("边界条件"){terminal=end;tool = .condition}
                            Button("自定义分叉"){terminal=end;tool = .junction}
                            Button("批量"){terminal=end;batch=[];tool = .batch}
                        }.controlSize(.small)
                    }
                }
                Divider();StudioSectionTitle("血管参数","SI")
                ValueFields(data:$draft.branches[index],units:["L":"m","Rp":"m","Rd":"m","R0":"m","h0":"m","E":"Pa","Pd":"Pa","Pext":"Pa","Pinit":"Pa"],
                            omit:["label","sn","tn","inlet","outletType","vesselType"]).id(draft.selected)
            }
        }
    }
    private func junction(_ end:VesselEnd)->some View {
        VStack(alignment:.leading,spacing:17){
            Text("自定义分叉 · "+end.name).font(.title2.bold())
            Stepper("流入管段  \(incoming)",value:$incoming,in:1...63)
            Stepper("流出管段  \(outgoing)",value:$outgoing,in:1...63)
            StudioNotice(text:"计数包括当前管段。多端节点将用短连接管串接，每个连接点最多四端。")
            HStack{
                Button("取消"){tool=nil}
                Spacer()
                Button("生成分叉"){
                    change{try $0.branch(end,inputs:incoming,outputs:outgoing)};tool=nil
                }.keyboardShortcut(.defaultAction).disabled(!(3...64).contains(incoming+outgoing))
            }
        }.padding(22).frame(width:430)
    }
    private func batchPanel(_ end:VesselEnd)->some View {
        let options=draft.ends.filter{$0.inlet==end.inlet && $0 != end && draft.external[$0.id]==nil}
        return VStack(alignment:.leading,spacing:12){
            Text("复制边界 · \(end.id)").font(.headline)
            Button("选择全部同类端口"){batch=Set(options.map(\.id))}
            List(options){candidate in
                Toggle(candidate.name+" · "+candidate.id,isOn:Binding(get:{batch.contains(candidate.id)},set:{on in
                    if on {batch.insert(candidate.id)}else {batch.remove(candidate.id)}
                }))
            }
            HStack{
                Button("取消"){tool=nil}
                Spacer()
                Button("覆盖 \(batch.count) 个边界"){
                    change{g in for key in batch {g.conditions[key]=g.conditions[end.id]}}
                    tool=nil
                }.disabled(batch.isEmpty)
            }
        }.padding(18).frame(width:445,height:464)
    }
}

private struct EndEditor:View {
    @ObservedObject var model:CardioStore
    let end:VesselEnd
    let initial:SJ
    let apply:(SJ)->Void
    @State var kind:String
    @State var signal:SJ
    @State var values:SJ
    @Environment(\.dismiss) var dismiss
    init(model:CardioStore,end:VesselEnd,initial:SJ,apply:@escaping(SJ)->Void) {
        self.model=model;self.end=end;self.initial=initial;self.apply=apply
        let unit=initial["unit"].text
        let type=["m/s","cm/s"].contains(unit) ? "BC_velocity":["m³/s","cm³/s","mL/s","L/min"].contains(unit) ? "BC_flow":"BC_pressure"
        let key=initial["load"].isNull ? type:initial["load"]["kind"].text
        _kind=State(initialValue:key)
        _values=State(initialValue:initial["load"]["params"])
        _signal=State(initialValue:initial.with("auto",.null).with("load",.null))
    }
    var body:some View{
        VStack(spacing:12){
            HStack {
                Text(end.name+" · "+end.id).font(.headline)
                Spacer()
                Picker("类型",selection:$kind){
                    Text("压力").tag("BC_pressure");Text("流量").tag("BC_flow");Text("速度").tag("BC_velocity")
                    if !end.inlet {
                        ForEach(model.library["loads"].keys.filter{!model.library["loads"][$0]["paired"].flag},id:\.self){key in
                            Text(model.library["loads"][key]["title"].text+" · "+key).tag(key)
                        }
                    }
                }.frame(width:335)
            }
            Divider()
            if kind.hasPrefix("BC_") {BoundaryForm(model:model,signal:$signal,kind:kind,tree:true).id(kind)}
            else {LoadForm(kind:kind,meta:model.library["loads"][kind],values:$values).id(kind)}
            Divider()
            HStack {
                Button("取消"){dismiss()}
                Spacer()
                Button("更新边界"){
                    if kind.hasPrefix("BC_"){apply(signal)}
                    else {apply(initial.with("load",["kind":.string(kind),"params":values]))}
                    dismiss()
                }.keyboardShortcut(.defaultAction)
            }
        }.padding(18).frame(width:860,height:584)
            .onChange(of:kind){_,key in
                if key.hasPrefix("BC_") {
                    if !model.library["boundaries"][key].items.contains(signal["unit"]){signal=BoundaryForm.constant(key)}
                } else {values=model.library["loads"][key]["defaults"]}
            }
    }
}
