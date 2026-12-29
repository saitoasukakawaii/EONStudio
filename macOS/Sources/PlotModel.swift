import SwiftUI

struct PlotLine:Identifiable,Equatable,Sendable {
    static let palette=["#1778D3","#E04F59","#0A9B83","#8657D3","#D78C12","#589F44","#C44694","#417B95"]
    let id:UUID
    var name:String
    var channel:String
    var unit:String
    let x:[Double], y:[Double]
    var color:String
    var width:Double=2
    var marker:Double=0
    var style="solid"
    var visible=true
    var hold=false
    var elapsed=false
    init(_ name:String,_ x:[Double],_ y:[Double],unit:String="",index:Int=0) {
        id=UUID();self.name=name;self.channel=name;self.unit=unit
        let count=min(x.count,y.count)
        self.x=Array(x.prefix(count));self.y=Array(y.prefix(count))
        color=Self.palette[index % Self.palette.count]
    }
    var count:Int { x.count }
    func nearest(_ value:Double)->Int {
        guard count>1 else {return 0}
        var a=0,b=count-1
        while b-a>1 {
            let mid=a+(b-a)/2
            if x[mid]<value {a=mid}else{b=mid}
        }
        return abs(x[a]-value)<=abs(x[b]-value) ? a:b
    }
    func reduced(_ limit:Int=2048)->[Int] {
        // Whole-resolution export and measurement are independent from this envelope preview.
        guard count>limit*2+2 else {return Array(x.indices)}
        var sample=[0]
        for i in 0..<limit {
            let a=1+i*(count-2)/limit,b=1+(i+1)*(count-2)/limit
            var low=a,high=a
            for j in a..<b {
                if y[j]<y[low]{low=j}
                if y[j]>y[high]{high=j}
            }
            sample.append(min(low,high))
            if low != high {sample.append(max(low,high))}
        }
        sample.append(count-1)
        return sample
    }
    func measure(_ i:Int,_ j:Int)->PlotMeasurement? {
        let start=min(i,j),end=max(i,j)
        guard start>=0,end<count else {return nil}
        var low=start,high=start,mean=0.0
        for k in start...end {
            if y[k]<y[low]{low=k};if y[k]>y[high]{high=k}
            mean += (y[k]-mean)/Double(k-start+1)
        }
        return PlotMeasurement(dt:x[j]-x[i],dy:y[j]-y[i],count:end-start+1,
                               low:y[low],high:y[high],minTime:x[low],maxTime:x[high],mean:mean)
    }
    func measurementCSV(_ a:Int,_ b:Int,periodic:Bool)throws->Data {
        guard let result=measure(a,b) else{throw StudioFailure("测量区间无效")}
        let key=periodic ? "phase_s":"time_s"
        let header="channel,unit,A_\(key),A_value,B_\(key),B_value,delta_s,delta_value,count,min_\(key),min,max_\(key),max,sample_mean,peak_to_peak"
        let row=[x[a],y[a],x[b],y[b],result.dt,result.dy,Double(result.count),result.minTime,result.low,
                 result.maxTime,result.high,result.mean,result.range].enumerated().map{$0.offset==6 ? String(result.count):String($0.element)}
        let fields=[channel,unit].map{"\""+$0.replacingOccurrences(of:"\"",with:"\"\"")+"\""}
        return Data(("\u{feff}"+header+"\n"+(fields+row).joined(separator:",")+"\n").utf8)
    }
    var dash:[CGFloat] {
        switch style {case "dash":[7,4];case "dot":[1,4];case "dashdot":[7,4,1,4];default:[]}
    }
}
struct PlotMeasurement:Sendable {
    let dt,dy:Double
    let count:Int
    let low,high,minTime,maxTime,mean:Double
    var range:Double {high-low}

}

struct PlotBounds:Equatable,Sendable {
    var left:Double,right:Double,bottom:Double,top:Double
    var dx:Double {right-left}
    var dy:Double {top-bottom}
    var valid:Bool { dx>0 && dy>0 && dx.isFinite && dy.isFinite }
    static func fit(_ lines:[PlotLine])->Self {
        var x0=Double.infinity,x1 = -Double.infinity,y0=Double.infinity,y1 = -Double.infinity
        for line in lines where line.visible && line.count>0 {
            for v in line.x where v.isFinite {x0=min(x0,v);x1=max(x1,v)}
            for v in line.y where v.isFinite {y0=min(y0,v);y1=max(y1,v)}
        }
        if !x0.isFinite || !y0.isFinite {return Self(left:0,right:1,bottom:0,top:1)}
        let h=x1==x0 ? max(0.001,abs(x0)*0.05):0.02*(x1-x0)
        let v=y1==y0 ? max(1e-8,abs(y0)*0.075):0.085*(y1-y0)
        return Self(left:x0-h,right:x1+h,bottom:y0-v,top:y1+v)
    }
    func shifted(x:Double,y:Double)->Self{
        Self(left:left+x,right:right+x,bottom:bottom+y,top:top+y)
    }
    func zoom(_ factor:Double,x:Double,y:Double)->Self {
        let next=Self(left:x+(left-x)*factor,right:x+(right-x)*factor,bottom:y+(bottom-y)*factor,top:y+(top-y)*factor)
        return next.valid && next.dx>1e-20 && next.dy>1e-20 ? next:self
    }
}

struct PlotNote:Identifiable,Equatable,Sendable {
    var id=UUID()
    var vertical:Bool
    var x:Double
    var y:Double
    var label=""
    var color="#DC543F"
}
struct PlotSpec:Equatable,Sendable {
    var title=""
    var xTitle="时间 (s)"
    var yTitle=""
    var lines:[PlotLine]=[]
    var grid=true
    var legend=true
    var legendX:Double=0.98
    var legendY:Double=0.04
    var font="Helvetica Neue"
    var fontSize:Double=12
    var paper="#FFFFFF"
    var ink="#26374E"
    var xTicks:[Double]=[]
    var yTicks:[Double]=[]
    var notes:[PlotNote]=[]
    var view:PlotBounds?
    var extent:PlotBounds {view ?? PlotBounds.fit(lines)}
    static func csv(_ lines:[PlotLine],axis:String="time_s")->String {
        guard let first=lines.first else{return ""}
        let aligned=lines.allSatisfy{$0.x==first.x}
        let maxCount=lines.map(\.count).max() ?? 0
        func cell(_ raw:String)->String{"\""+raw.replacingOccurrences(of:"\"",with:"\"\"")+"\""}
        func label(_ line:PlotLine)->String {cell(line.name+(line.unit.isEmpty ? "":" [\(line.unit)]"))}
        var csv=(aligned ? [cell(axis)]+lines.map(label):lines.flatMap{[cell(axis),label($0)]}).joined(separator:",")+"\n"
        for i in 0..<maxCount {
            var row=aligned ? [String(first.x[i])]:[]
            for line in lines {
                if !aligned {row.append(i<line.count ? String(line.x[i]):"")}
                row.append(i<line.count ? String(line.y[i]):"")
            }
            csv+=row.joined(separator:",")+"\n"
        }
        return csv
    }
}

extension CardioStore {
    var phaseAxis:Bool {
        output["periodic"].flag && output["traces"].items.first(where:{$0["name"].text==channelNames.first})?["elapsed"].flag != true
    }
    func series()->[PlotLine] {
        let records=output["traces"].items
        var all=[PlotLine]()
        func append(_ trace:SJ,history:String?=nil) {
            let units=scale.conversion(trace["unit"].text)
            let caption=trace["caption"].text.isEmpty ? trace["name"].text:trace["caption"].text
            var curve=PlotLine(caption,trace["x"].numbers,trace["y"].numbers.map{$0*units.factor},unit:units.label,index:all.count)
            curve.channel=trace["name"].text
            curve.hold=trace["hold"].flag;curve.elapsed=trace["elapsed"].flag
            if let history {
                curve.name+=" · "+String(history.prefix(19))
                curve.channel+=" @ "+history
                curve.style="dash"
            }
            all.append(curve)
        }
        for name in channelNames {
            guard let trace=records.first(where:{$0["name"].text==name}),!trace["x"].isNull else {continue}
            append(trace)
        }
        for item in comparisons {
            append(item["trace"],history:URL(fileURLWithPath:item["folder"].text).lastPathComponent)
        }
        return all
    }
    func chooseChannel(_ name:String,add:Bool) {
        guard !running else{return}
        var selected=channelNames
        if !add { selected=[name] }
        else if selected.contains(name) {selected.removeAll{$0==name}}
        else if selected.count+comparisons.count>=4 {failure="一张图最多选择 4 条曲线";return}
        else {
            let traces=output["traces"].items
            let first=traces.first{$0["name"].text==selected.first}
            let next=traces.first{$0["name"].text==name}
            if let first,let next,first["unit"] != next["unit"] || first["elapsed"].flag != next["elapsed"].flag {
                failure="请选择单位相同且使用同一时间轴的通道";return
            }
            selected.append(name)
        }
        let resolved=selected
        func display(_ result:SJ){
            let traces=result["traces"].items.filter{resolved.contains($0["name"].text)}
            guard resolved.count==traces.count,traces.allSatisfy({!$0["x"].isNull && $0["elapsed"].flag==traces.first?["elapsed"].flag && $0["unit"]==traces.first?["unit"]}) else{
                failure="请叠加单位与时间轴相同的通道";return
            }
            if resolved.first != channelNames.first || !add {comparisons=[]}
            if result["folder"] != output["folder"] {return}
            output=result;channelNames=resolved
        }
        if output["traces"].items.contains(where:{resolved.contains($0["name"].text) && $0["x"].isNull}) {
            perform("replay",["folder":output["folder"],"channels":.strings(resolved)],label:"读取原始采样") { data in
                display(data["output"])
            }
        } else {display(output)}
    }
}
