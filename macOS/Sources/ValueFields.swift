import SwiftUI

extension Binding where Value==SJ {
    func field(_ key:String)->Binding<SJ> {
        Binding<SJ>(get:{wrappedValue[key]},set:{wrappedValue[key]=$0})
    }
    func entry(_ index:Int)->Binding<SJ> {
        Binding<SJ>(get:{wrappedValue[index]},set:{wrappedValue[index]=$0})
    }
    var text:Binding<String> { Binding<String>(get:{wrappedValue.text},set:{wrappedValue = .string($0)}) }
    var flag:Binding<Bool> { Binding<Bool>(get:{wrappedValue.flag},set:{wrappedValue = .bool($0)}) }
}

/// Keep incomplete numbers local while typing and reject non-finite values in the model validator.
struct ScalarField:View {
    let label:String
    let symbol:String?
    let units:String
    @State private var numeric:Bool
    let placeholder:String
    let allowEmpty:Bool
    @Binding var value:SJ
    @State private var draft:String
    @FocusState private var focused:Bool
    init(_ label:String,_ value:Binding<SJ>,units:String="",key:String?=nil,
         numeric:Bool=true,placeholder:String="",allowEmpty:Bool=false){
        self.label=label; _value=value; self.units=units; symbol=key;_numeric=State(initialValue:numeric)
        self.placeholder=placeholder;self.allowEmpty=allowEmpty
        _draft=State(initialValue:value.wrappedValue.text)
    }
    // A narrow inspector can hide the exponent. Formatting must never be written back as a user edit.
    static func display(_ exact:String,focused:Bool,numeric:Bool)->String {
        guard numeric,!focused,exact.count>13,let x=Double(exact),x.isFinite else{return exact}
        return studioFormat(x,7)
    }
    private var input:Binding<String> {
        Binding(get:{Self.display(draft,focused:focused,numeric:numeric)},set:{text in
            draft=text
            if allowEmpty && text.isEmpty {value = .null}
            else if numeric,let x=Double(text),x.isFinite {value = .number(x)}
            else {value = .string(text)}
        })
    }
    var valid:Bool { !numeric || (allowEmpty && draft.isEmpty) || Double(draft)?.isFinite == true }
    var body:some View {
        HStack(alignment:.center,spacing:6) {
            VStack(alignment:.leading,spacing:1) {
                Text(label).lineLimit(2).fixedSize(horizontal:false,vertical:true)
                if let symbol,symbol != label {Text(symbol).font(.caption2.monospaced()).foregroundStyle(.secondary)}
            }
            Spacer(minLength:2)
            TextField(placeholder,text:input).textFieldStyle(.roundedBorder)
                .font(.system(.body,design:.monospaced)).multilineTextAlignment(.trailing)
                .frame(minWidth:66,idealWidth:104,maxWidth:numeric ? 150:240)
                .focused($focused).foregroundStyle(valid ? Color.primary:Color.red)
                .accessibilityLabel(label).accessibilityValue(draft+" "+units).help(draft)
                .onChange(of:value){ _,input in if !focused {draft=input.text} }
                .onChange(of:focused){_,editing in if !editing {draft=value.text} }
            if !units.isEmpty {Text(units).font(.caption).foregroundStyle(.secondary).lineLimit(1).minimumScaleFactor(0.7)}
        }.help(symbol ?? label)
    }
}

struct ValueFields:View {
    @Binding var data:SJ
    var units:SJ = [:]
    var fields:SJ = [:]
    var omit:Set<String> = []
    var hideContainers=false
    private static let names = [
        "C":"顺应性","R":"阻力","R0":"半径","Vinit":"初始容积","Qinit":"初始流量","Pinit":"初始压力",
        "Pext":"外部压力","Pout":"出口压力","P":"压力","P_pa":"节点压力","Pd":"舒张压力",
        "E":"弹性模量","Ea":"主动弹性","Ep":"被动弹性","V0":"无应力容积","S":"黏性系数",
        "h0":"壁厚","M":"网格数","label":"血管名","sn":"起点","tn":"终点","L":"长度或惯性",
        "Rp":"近端参数","Rd":"远端参数","activation":"激活模型","rho":"密度","mu":"动力黏度",
        "duration":"时长","steps":"区间数","maxDt":"最大步长","root":"根半径","cutoff":"截止半径",
        "asym":"分支面积比","parallel":"并联","I":"惯性","hr":"心率","integrator":"积分器"
    ]
    var body:some View {
        VStack(alignment:.leading,spacing:10) {
            ForEach(data.keys.filter{!omit.contains($0)},id:\.self) { key in
                let label=fields[key]["label"].text.isEmpty ? (Self.names[key] ?? key):fields[key]["label"].text
                let unit=fields[key]["unit"].text.isEmpty ? units[key].text:fields[key]["unit"].text
                let value=$data.field(key)
                switch data[key] {
                case .bool:
                    Toggle(label,isOn:value.flag).help(key)
                case .number,.string:
                    ScalarField(label,value,units:unit,key:key,numeric:data[key].double != nil || fields[key]["type"].text=="real")
                case .array,.object:
                    if !hideContainers { JSONTextField(label:key,value:value).id(key) }
                case .null:EmptyView()
                }
            }
        }
    }
}

struct JSONTextField:View {
    let label:String
    @Binding var value:SJ
    @State private var draft:String
    @State private var error:String?
    init(label:String,value:Binding<SJ>){
        self.label=label;_value=value
        _draft=State(initialValue:value.wrappedValue.pretty)
    }
    var body:some View {
        DisclosureGroup(label){
            TextEditor(text:$draft).font(.system(.caption,design:.monospaced)).frame(minHeight:140)
                .border(.separator)
                .onChange(of:draft){_,text in
                    do{value=try SJ(json:text);error=nil}
                    catch{self.error="JSON 语法不完整"}
                }
            if let error {Text(error).foregroundStyle(.red)}
        }
    }
}

struct CardioDialog<Content:View>:View {
    @ObservedObject var model:CardioStore
    let title:String
    var subtitle:String = ""
    var action:String = "应用"
    var submit:(()->Void)?=nil
    var width:CGFloat=740
    var height:CGFloat=542
    @ViewBuilder var content:()->Content
    var body:some View {
        VStack(alignment:.leading,spacing:0) {
            HStack {
                VStack(alignment:.leading,spacing:4){
                    Text(title).font(.title2.weight(.semibold))
                    if !subtitle.isEmpty {Text(subtitle).foregroundStyle(.secondary).lineLimit(2)}
                }
                Spacer()
            }.padding(18)
            Divider()
            content().frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.topLeading).disabled(model.running)
            Divider()
            HStack {
                if let message=model.busy {StudioProgress(text:message,start:model.began,stop:model.stop)}
                else if let error=model.failure {
                    Text(error).foregroundStyle(.red).lineLimit(3).textSelection(.enabled).help(error)
                }
                Spacer()
                Button(submit==nil ? "关闭":"取消"){model.panel=nil;model.failure=nil}
                    .keyboardShortcut(.cancelAction).disabled(model.running)
                if let submit {Button(action,action:submit).keyboardShortcut(.defaultAction).disabled(model.running)}
            }.padding(16)
        }.frame(width:width,height:height)
            .interactiveDismissDisabled(model.running)
    }
}
