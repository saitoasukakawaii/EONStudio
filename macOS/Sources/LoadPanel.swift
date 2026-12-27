import SwiftUI

struct LoadPanel:View {
    @ObservedObject var model:CardioStore
    @State var values:SJ
    var kind:String
    init(model:CardioStore){
        self.model=model;_values=State(initialValue:model.selected["params"])
        kind=String(model.selected["type"].text.dropFirst(3))
    }
    var body:some View {
        let meta=model.library["loads"][kind]
        CardioDialog(model:model,title:meta["title"].text,subtitle:"左端连接动脉出口，右端连接静脉入口。参数使用 SI 单位。",submit:{
            if let id=model.selectedID {model.parameters(values,id:id,close:true)}
        },width:857,height:594){
            LoadForm(kind:kind,meta:meta,values:$values)
        }
    }
}
struct LoadForm:View {
    let kind:String,meta:SJ
    @Binding var values:SJ
    @State private var section=0
    var body:some View {
        HSplitView{
            ScrollView {
                VStack(alignment:.leading,spacing:14){
                    StudioSectionTitle("负载参数")
                    ValueFields(data:$values,fields:meta["fields"],omit:["sections"])
                    let list=values["sections"].items
                    if list.indices.contains(section) {
                        Divider()
                        HStack {
                            Picker("支路",selection:$section){
                                ForEach(list.indices,id:\.self){i in Text("\(i+1) / \(list.count)").tag(i)}
                            }
                            Button{values["sections"] = .array(list+[list[section]]);section=list.count}
                                label:{Image(systemName:"plus")}.disabled(list.count>=64)
                            Button{
                                var next=list;next.remove(at:section);section=min(section,next.count-1);values["sections"] = .array(next)
                            } label:{Image(systemName:"minus")}.disabled(list.count<2)
                        }
                        ValueFields(data:$values.field("sections").entry(section),fields:meta["section"]).id(section)
                    }
                }.padding(18)
            }.frame(minWidth:300,idealWidth:360,maxWidth:440)
            VStack(alignment:.leading,spacing:15){
                StudioSectionTitle("结构示意",kind)
                LoadDiagram(kind:kind,values:values,section:section)
                    .frame(minHeight:180).background(.quaternary.opacity(0.5),in:RoundedRectangle(cornerRadius:12))
                if !values["sections"].isNull {
                    Text("共 \(values["sections"].items.count) 条支路，当前编辑第 \(section+1) 条。示意图仅显示相邻支路。").font(.callout)
                } else if kind.hasSuffix("Tree") {
                    Text("根据根半径、截断半径、分叉指数和面积比预览前几级分叉。").font(.callout)
                }
                Button("恢复预设参数"){values=meta["defaults"];section=0}
            }.padding(18).frame(minWidth:310)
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
