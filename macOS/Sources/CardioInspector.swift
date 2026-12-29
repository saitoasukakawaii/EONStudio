import SwiftUI
import AppKit

struct ModuleLibrary:View {
    @ObservedObject var model:CardioStore
    @State var search=""
    @State var catalog=true
    @FocusState private var focusSearch:Bool
    private func submit(){
        guard !search.isEmpty,!model.running else{return}
        let items=catalog ? model.library["modules"].items:model.blocks
        let found=items.filter{CardioStore.matches($0,search)}
        let exact=found.filter{$0[catalog ? "kind":"id"].text.caseInsensitiveCompare(search) == .orderedSame}
        guard let item=exact.count==1 ? exact.first:(found.count==1 ? found.first:nil) else{
            model.status=found.isEmpty ? "没有匹配的模块":"匹配多个模块，请继续输入或从列表中选择"
            return
        }
        if catalog {model.add(item["kind"].text)}else{model.locate(item["id"].text)}
        search=""
    }
    var body:some View {
        VStack(spacing:0) {
            Picker("导航",selection:$catalog){Text("模块库").tag(true);Text("工程").tag(false)}
                .pickerStyle(.segmented).labelsHidden().padding(.horizontal,10).padding(.top,12)
            TextField(catalog ? "搜索模块":"定位节点",text:$search).textFieldStyle(.roundedBorder)
                .focused($focusSearch)
                .onSubmit(submit)
                .onExitCommand{if search.isEmpty{focusSearch=false}else{search=""}}
                .onChange(of:model.findID){_,_ in catalog=true;focusSearch=true}
                .onAppear{if model.findID>0 {focusSearch=true}}
                .help("⌘F 搜索模块，回车添加唯一匹配，Esc 清除")
                .padding(10)
            ScrollView {
                VStack(alignment:.leading,spacing:3) {
                    if catalog {
                        ForEach(["0D 模块","1D 血管","边界与负载","血管树","0D 扩展"],id:\.self) { group in
                            let list=model.library["modules"].items.filter{m in
                                m["group"].text==group && CardioStore.matches(m,search)
                            }
                            if !list.isEmpty {
                                Text(group).font(.caption.bold()).foregroundStyle(.secondary)
                                    .padding(.top,9).padding(.horizontal,8).padding(.bottom,3)
                                ForEach(list.indices,id:\.self) { i in
                                    let item=list[i], kind=item["kind"].text
                                    Button{model.add(kind)} label:{ModuleRow(item:item,selected:false)}
                                        .buttonStyle(.plain)
                                        .id(kind).help("单击添加或拖到画布 · \(kind)")
                                        .onDrag {NSItemProvider(object:("eon-module/"+kind) as NSString)}
                                }
                            }
                        }
                    } else {
                        ForEach(model.blocks.indices,id:\.self) { i in
                            let b=model.blocks[i], id=b["id"].text
                            if CardioStore.matches(b,search) {
                                Button{model.locate(id)} label:{ModuleRow(item:b.with("title",.string(id)),selected:model.selection.contains(id))}
                                    .buttonStyle(.plain)
                            }
                        }
                    }
                }.padding(.horizontal,7).padding(.bottom,12)
            }
            Divider()
            Button {model.panel = .scenarios} label:{
                Label("算例库 · \(model.library["examples"].items.count)",systemImage:"books.vertical")
                    .frame(maxWidth:.infinity)
            }.padding(12)
        }.background(.bar)
    }
}
private struct ModuleRow:View {
    let item:SJ
    let selected:Bool
    @State private var hovered=false
    var body:some View {
        let tint=Color(nsColor:NSColor(studio:item["ink"].text))
        HStack(spacing:9){
            Image(systemName:moduleSymbol(item["kind"].text)).foregroundStyle(tint).font(.system(size:13,weight:.medium))
                .frame(width:25,height:25).background(tint.opacity(0.11),in:RoundedRectangle(cornerRadius:7))
            Text(item["title"].text).lineLimit(1).truncationMode(.middle)
            Spacer(minLength:0)
            if hovered && !selected {Image(systemName:"plus").font(.caption).foregroundStyle(.secondary)}
        }.padding(.horizontal,6).padding(.vertical,4)
            .background(selected ? Color.accentColor.opacity(0.14):hovered ? Color.primary.opacity(0.06):.clear,in:RoundedRectangle(cornerRadius:6))
            .contentShape(Rectangle()).onHover{hovered=$0}
    }
}

struct ModelInspector:View {
    @ObservedObject var model:CardioStore
    var body:some View {
        ScrollView {
            VStack(alignment:.leading,spacing:16){
                if let id=model.selectedID {
                    NodeInspector(model:model,id:id).disabled(model.running).id(id+"-\(model.revision)")
                } else if let i=model.selectedLink,model.wires.indices.contains(i) {
                    let wire=model.wires[i]
                    StudioSectionTitle("选中的连接")
                    ForEach(["from","to"],id:\.self){ key in
                        let point=wire[key]
                        Button(point["node"].text+" · "+point["port"].text){ model.locate(point["node"].text) }
                    }
                    Button("断开连接",role:.destructive,action:model.deleteSelection)
                } else if model.selection.count>1 {
                    StudioSectionTitle("已选 \(model.selection.count) 个模块")
                    HStack{Button("复制"){model.copy()};Button("剪切"){model.copy(cut:true)};Button("删除",action:model.deleteSelection)}
                    ForEach(model.selection.sorted(),id:\.self){id in Button(id){model.locate(id)}.buttonStyle(.link)}
                } else {
                    StudioSectionTitle("工程概览")
                    Text(model.title).font(.title3.bold()).textSelection(.enabled)
                    HStack(spacing:12){
                        metric("模块",model.nodes.count)
                        metric("连接",model.wires.count)
                        metric("血管树",model.nodes.filter{$0["type"].text=="Network1D"}.count)
                    }
                    Divider()
                    StudioSectionTitle("求解器")
                    Label(model.routeName,systemImage:"waveform.path.ecg")
                    if model.state["solver"].text != "auto" && model.state["solver"].text != model.route {
                        StudioNotice(text:"指定的求解器与当前拓扑不符",warning:true)
                    }
                    if model.route=="zero" {
                        let data=model.state["zero"]
                        LabeledContent("每拍步数",value:data["steps_per_cycle"].text)
                        LabeledContent("最多拍数",value:data["max_cycles"].text)
                        LabeledContent("容差",value:data["tol"].text)
                    }
                    Button("求解设置…"){model.panel = .solver}
                    Divider()
                    StudioSectionTitle("画布操作")
                    Text("拖放模块，拖动端口布线。按住 ⇧ 点选多个模块，或在空白处框选。").foregroundStyle(.secondary)
                    Text("双指平移与缩放。双击血管树、信号源或配对负载进入编辑。").foregroundStyle(.secondary)
                    if model.hasOutput {
                        Divider()
                        Button("查看上次计算"){model.page = .results}
                    }
                }
            }.frame(maxWidth:.infinity,alignment:.leading).padding(16)
        }.background(Color(nsColor:.controlBackgroundColor))
    }
    private func metric(_ label:String,_ n:Int)->some View {
        VStack(alignment:.leading,spacing:2){
            Text("\(n)").font(.title2.weight(.medium)).monospacedDigit()
            Text(label).font(.caption).foregroundStyle(.secondary)
        }.frame(maxWidth:.infinity,alignment:.leading)
    }
}

private struct NodeInspector:View {
    @ObservedObject var model:CardioStore
    let id:String
    private var entry:Binding<SJ>{Binding(get:{model.fields(for:id)},set:{model.stageFields($0,for:id)})}
    private var kind:String {model.selected["type"].text}
    private var fields:SJ {model.library["modules"].items.first{$0["kind"].text==kind}?["fields"] ?? .null}
    private var changed:Bool {model.pending[id] != nil}
    private var draft:SJ {entry.wrappedValue["params"]}
    private var signalLabel:String {
        let method=draft["constant"].isNull ? draft["method"].text+" · ":draft["constant"].text+" "
        return method+draft["unit"].text
    }
    var body:some View {
        let block=model.block
        HStack(spacing:9){
            Image(systemName:moduleSymbol(kind)).font(.title2).foregroundStyle(Color(nsColor:NSColor(studio:block["ink"].text)))
            VStack(alignment:.leading){
                Text(block["title"].text).font(.headline)
                Text(kind).font(.caption.monospaced()).foregroundStyle(.secondary)
            }
            Spacer()
            Button{model.deleteSelection()} label:{Image(systemName:"trash")}.buttonStyle(.borderless).help("删除模块")
        }
        TextField("标识",text:entry.field("id").text).textFieldStyle(.roundedBorder)
        if changed {
            HStack {
                Button("还原"){model.resetFields(id)}
                Spacer()
                Button(model.pending.count>1 ? "全部应用":"应用参数"){model.applyFields()}.buttonStyle(.borderedProminent)
            }
        }
        Divider()
        if kind=="Network1D" {
            Text(block["treeTitle"].text).font(.headline)
            Button("编辑血管树与边界…"){model.panel = .tree}.disabled(changed)
            ForEach(block["ports"].items.indices,id:\.self){i in
                let port=block["ports"][i]
                VStack(alignment:.leading,spacing:4) {
                    Button{model.editPort(port)}label:{
                        HStack(spacing:4) {
                            Text(port["hint"].text).font(.callout.weight(.medium))
                            Spacer()
                            if port["regulated"].flag {Label("调节",systemImage:"waveform.path.ecg").font(.caption2).foregroundStyle(.teal)}
                            Image(systemName:"chevron.right").font(.caption2)
                        }.contentShape(Rectangle())
                    }.buttonStyle(.plain).disabled(changed).help("定位端口或编辑外接负载")
                    Text(port["origin"].text+" · "+port["caption"].text).font(.caption).foregroundStyle(.secondary)
                    if !port["issue"].isNull {Text(port["issue"].text).font(.caption).foregroundStyle(.orange)}
                }
            }
        } else if ["BC_flow","BC_pressure","BC_velocity","Pressure"].contains(kind) {
            Text(signalLabel)
            Button("编辑边界信号…"){model.panel = .boundary}.disabled(changed)
        } else if kind.hasPrefix("BC_paired") || kind=="BC_terminal" {
            let values=kind=="BC_terminal" ? draft["params"]:draft
            let active=values["regulation"]["enabled"].flag
            Label(active ? "已启用末梢调节":"固定负载",systemImage:active ? "waveform.path.ecg":"equal.circle")
                .foregroundStyle(active ? Color.teal:Color.secondary)
            if active {Text(CirculationClock(model).summary).font(.caption).foregroundStyle(.secondary)}
            Button("编辑负载与调节…"){model.panel = .load}.disabled(changed)
        } else {
            StudioSectionTitle("物理参数")
            if draft.keys.isEmpty {Text("此节点没有独立参数").foregroundStyle(.secondary)}
            ValueFields(data:entry.field("params"),units:block["units"],fields:fields)
            let missing=fields.keys.filter{draft[$0].isNull && fields[$0]["optional"].flag && !["name","from","to","type"].contains($0)}
            if !missing.isEmpty {
                Menu("添加可选参数") {
                    ForEach(missing,id:\.self){ key in
                        Button(key){
                            let entry=fields[key]
                            self.entry.wrappedValue["params"][key]=entry["default"].isNull ? (entry["type"].text=="text" ? "":0):entry["default"]
                        }
                    }
                }
            }
        }
        if !block["equations"].isNull {
            Divider()
            Text(block["equations"]["summary"].text).font(.callout).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
            Button("查看方程…"){model.panel = .equation}
        }
        Button{model.askAboutSelection()} label:{Label("询问 AI",systemImage:"sparkles")}.buttonStyle(.link)
    }
}
