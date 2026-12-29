import SwiftUI

struct LoadPanel:View {
    @ObservedObject var model:CardioStore
    @State private var kind:String
    @State private var values:SJ
    @State private var types=[String:SJ]()
    let terminal:Bool
    init(model:CardioStore){
        self.model=model
        let type=model.selected["type"].text,params=model.selected["params"]
        terminal=type=="BC_terminal"
        _kind=State(initialValue:terminal ? params["kind"].text:String(type.dropFirst(3)))
        _values=State(initialValue:terminal ? params["params"]:params)
    }
    private func save(){
        if let issue=OutletOptions.loadIssue(kind,values:values){model.failure=issue;return}
        guard let id=model.selectedID else{return}
        let params:SJ=terminal ? ["kind":.string(kind),"params":values]:values
        model.parameters(params,id:id,close:true)
    }
    var body:some View {
        let meta=model.library["loads"][kind]
        CardioDialog(model:model,title:terminal ? "1D 出口负载":meta["title"].text,
                     subtitle:terminal ? "接至一个血管出口。断开后恢复原树内设置。":"左端连接动脉出口，右端连接静脉入口。每个床只在动脉端计数一次。",
                     submit:save,width:846,height:602){
            VStack(spacing:0){
                if terminal {
                    Picker("负载模型",selection:$kind) {
                        ForEach(model.library["adjustable"].items.map(\.text).filter{!model.library["loads"][$0]["paired"].flag},id:\.self){ item in
                            Text(item+" · "+model.library["loads"][item]["title"].text).tag(item)
                        }
                    }.frame(maxWidth:416).padding(10).onChange(of:kind){previous,next in
                        types[previous]=values
                        values=types[next] ?? OutletOptions.loadDefaults(next,library:model.library,keeping:values)
                        model.failure=nil
                    }
                    Divider()
                }
                LoadForm(kind:kind,library:model.library,values:$values,clock:CirculationClock(model)).id(kind)
            }
        }
    }
}

struct LoadForm:View {
    let kind:String,library:SJ
    @Binding var values:SJ
    let clock:CirculationClock
    @State private var section=0
    private var meta:SJ {library["loads"][kind]}
    private var convolution:Binding<String> {
        Binding(get:{values["convolution"].isNull ? "admittance":values["convolution"].text},
                set:{values["convolution"] = .string($0)})
    }
    var body:some View {
        HSplitView{
            ScrollView {
                VStack(alignment:.leading,spacing:14){
                    StudioSectionTitle("负载参数",kind)
                    if kind=="singleTree" {
                        Picker("卷积形式",selection:convolution) {
                            Text("导纳 Y").tag("admittance");Text("阻抗 Z").tag("impedance")
                        }.pickerStyle(.segmented)
                        if !clock.mixed {
                            ScalarField("尾项容差",$values.field("tailTolerance"),placeholder:"0",allowEmpty:true)
                            Text("0 保留完整历史。自适应容差上限为 0.01。").font(.caption).foregroundStyle(.secondary)
                        } else {
                            Text("耦合计算按实际步长保留历史。").font(.caption).foregroundStyle(.secondary)
                        }
                        Divider()
                    }
                    ValueFields(data:$values,fields:meta["fields"],omit:["sections","regulation","convolution","tailTolerance"])
                    let list=values["sections"].items
                    if list.indices.contains(section) {
                        Divider()
                        HStack {
                            Picker("支路",selection:$section){
                                ForEach(list.indices,id:\.self){i in Text("\(i+1) / \(list.count)").tag(i)}
                            }
                            Button{values["sections"] = .array(list+[list[section]]);section=list.count}
                                label:{Image(systemName:"plus")}.disabled(list.count>=64).help("复制当前支路")
                            Button{
                                var next=list;next.remove(at:section);section=min(section,next.count-1);values["sections"] = .array(next)
                            } label:{Image(systemName:"minus")}.disabled(list.count<2).help("移除当前支路")
                        }
                        ValueFields(data:$values.field("sections").entry(section),fields:meta["section"]).id(section)
                    }
                    Button("恢复水力参数"){values=OutletOptions.loadDefaults(kind,library:library,keeping:values);section=0}
                        .help("保留当前调节开关和参数")
                }.padding(18)
            }.frame(minWidth:306,idealWidth:366,maxWidth:430)
            ScrollView{
                VStack(alignment:.leading,spacing:14){
                    if library["adjustable"].items.contains(.string(kind)) {
                        RegulationForm(control:$values.field("regulation"),defaults:library["regulation"],clock:clock)
                    }
                    StudioSectionTitle("结构示意",kind)
                    LoadDiagram(kind:kind,values:values,section:section)
                        .frame(height:values["regulation"]["enabled"].flag ? 145:210)
                        .background(.quaternary.opacity(0.5),in:RoundedRectangle(cornerRadius:12))
                    if !values["sections"].isNull {
                        Text("共 \(values["sections"].items.count) 条支路，当前编辑第 \(section+1) 条。示意图仅显示相邻支路。").font(.callout)
                    } else if kind.hasSuffix("Tree") {
                        Text("按根半径、截止半径、分叉指数和面积比预览前几级分叉。").font(.callout)
                    }
                }.padding(16)
            }.frame(minWidth:336)
        }
    }
}

struct LoadDiagram:View {
    let kind:String,values:SJ,section:Int
    var body:some View {
        Canvas { ctx,size in
            let w=size.width,h=size.height,y=h/2
            func stroke(_ vertices:[CGPoint],_ color:Color,_ width:Double=2){
                var p=Path();p.addLines(vertices);ctx.stroke(p,with:.color(color),style:StrokeStyle(lineWidth:width,lineCap:.round,lineJoin:.round))
            }
            func label(_ text:String,_ x:Double,_ y:Double,_ color:Color){
                ctx.draw(Text(text).font(.caption.weight(.semibold)).foregroundStyle(color),at:CGPoint(x:x,y:y))
            }
            func point(_ x:Double,_ y:Double)->CGPoint {CGPoint(x:x,y:y)}
            let paired=kind.hasPrefix("paired")
            label("动脉",30,y-22,.red)
            label(paired ? "静脉":"下游",w-30,y-22,.blue)
            if kind.hasSuffix("Tree") {
                func branch(_ x:Double,_ cy:Double,_ length:Double,_ r:Double,_ depth:Int,_ direction:Double,_ color:Color){
                    let end=x+direction*length
                    stroke([point(x,cy),point(end,cy)],color,max(1.3,min(12,r*4500)))
                    guard depth<5,r>max(1e-6,values["cutoff"].value) else {return}
                    let split=max(0.001,min(1,values["asym"].value)),expo=max(0.1,values["expo"].value)
                    let factor=pow(1/(1+pow(split,expo/2)),1/expo)
                    for side in [-1.0,1.0] {
                        let ny=cy+side*(h*0.215)/pow(2,Double(depth))
                        let nx=end+direction*length*0.64
                        let child=r*factor*(side>0 ? sqrt(split):1)
                        stroke([point(end,cy),point(nx,ny)],color,max(1.2,min(9,child*4500)))
                        branch(nx,ny,length*0.67,child,depth+1,direction,color)
                    }
                }
                let length=(paired ? 0.092:0.176)*w
                branch(12,y,length,values["root"].value,0,1,.red)
                if paired {branch(w-12,y,length,values["root"].value,0,-1,.blue)}
                return
            }
            let count=max(1,values["sections"].items.count)
            let first=max(0,min(section-3,count-7))
            let shown=min(7,count)
            let dy=min(60.0,(h-35)/Double(shown))
            let top=y-0.5*Double(shown-1)*dy
            let left=w*0.19,right=w*0.81
            stroke([point(8,y),point(left,y)],.red,3)
            stroke([point(w-8,y),point(right,y)],.blue,3)
            for k in 0..<shown {
                let cy=top+Double(k)*dy
                let color:Color=k+first==section ? .teal:.secondary
                stroke([point(left,y),point(left,cy),point(right,cy),point(right,y)],color,1.4)
                var zig=[CGPoint]()
                for j in 0...8 {zig.append(point(w*0.25+Double(j)*w*0.026,cy+(j==0 || j==8 ? 0:j%2==0 ? -6:6)))}
                stroke(zig,color)
                label(count==1 ? kind:"\(first+k+1)",w*0.52,cy-11,color)
                if kind.contains("WK") || kind.contains("C") {
                    let x=w*0.62
                    for side in [-4.0,4.0]{stroke([point(x+side,cy-10),point(x+side,cy+10)],color)}
                }
            }
        }
    }
}
