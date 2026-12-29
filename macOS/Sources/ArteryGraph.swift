import Foundation

struct VesselEnd:Identifiable,Hashable {
    let label:String
    let node:Int
    let inlet:Bool
    var id:String {label+(inlet ? ".in":".out")}
    var name:String {"n\(node)"}
    var side:String {inlet ? "sn":"tn"}
    var title:String {name+(inlet ? " 入口":" 出口")}
}

/// Boundary conditions are indexed by vessel identity and end. Node numbers are only solver addresses.
struct ArteryGraph:Equatable {
    var parameters:SJ
    var branches:[SJ]
    var conditions:[String:SJ]
    var positions:[String:CGPoint]=[:]
    let external:[String:String]
    let connections:[String:SJ]
    var selected:String
    var trial:SJ
    init(node:SJ,block:SJ){
        parameters=node["params"]
        branches=parameters["config"]["network"].items
        trial=parameters["trial"]
        conditions=Dictionary(trial["states"].items.map{($0[0].text,$0[1])},uniquingKeysWith:{first,_ in first})
        connections=Dictionary(block["ports"].items.filter{!$0["key"].isNull}.map{($0["key"].text,$0)},uniquingKeysWith:{first,_ in first})
        external=Dictionary(block["ports"].items.compactMap { p -> (String,String)? in
            guard !p["key"].isNull,!p["origin"].isNull,p["origin"].text != "树内设置" else{return nil}
            return (p["key"].text,p["origin"].text)
        },uniquingKeysWith:{first,_ in first})
        selected=branches.first?["label"].text ?? ""
        for layout in trial["layout"].items {
            let x=layout["x"].value,y=layout["y"].value
            if x.isFinite && y.isFinite && abs(x)<1e6 && abs(y)<1e6 {positions[layout["label"].text]=CGPoint(x:x,y:y)}
        }
        if positions.count != branches.count {rearrange()}
    }
    var index:Int? {branches.firstIndex{$0["label"].text==selected}}
    var current:SJ {index.map{branches[$0]} ?? .null}
    var ends:[VesselEnd] {
        let all=branches.flatMap { b in [VesselEnd(label:b["label"].text,node:b["sn"].int,inlet:true),
                                           VesselEnd(label:b["label"].text,node:b["tn"].int,inlet:false)] }
        return Dictionary(grouping:all,by:\.node).values.filter{$0.count==1}.compactMap(\.first).sorted{$0.node<$1.node}
    }
    var selectedEnds:[VesselEnd] {ends.filter{$0.label==selected}}
    var lastNode:Int {branches.reduce(0){max($0,$1["sn"].int,$1["tn"].int)}}
    var canSplit:Bool {selectedEnds.isEmpty && current["vesselType"].text != "vein"}
    mutating func rearrange(){
        // Level order also supports converging venous branches and connected cycles.
        var ranks=[String:Int](),lanes=[Int:Int]()
        var pending=branches
        let incoming=Dictionary(grouping:branches,by:{$0["tn"].int})
        positions.removeAll()
        while !pending.isEmpty {
            var deferred=[SJ]()
            for vessel in pending {
                let parents=incoming[vessel["sn"].int] ?? []
                let known=parents.compactMap{ranks[$0["label"].text]}
                if known.count<parents.count {deferred.append(vessel);continue}
                ranks[vessel["label"].text]=(known.max() ?? -1)+1
            }
            if pending.count==deferred.count {
                ranks[deferred.removeFirst()["label"].text]=0
            }
            pending=deferred
        }
        for branch in branches {
            let label=branch["label"].text
            let column=ranks[label] ?? 0,lane=lanes[column,default:0]
            lanes[column]=lane+1
            positions[label]=CGPoint(x:44+column*220,y:44+lane*100)
        }
        let most=lanes.values.max() ?? 1
        for (name,rank) in ranks {
            positions[name]?.y+=Double(most-(lanes[rank] ?? 1))*50
        }
    }
    mutating func compact(){
        let all=branches.flatMap{[$0["sn"].int,$0["tn"].int]}
        let numbers=Dictionary(uniqueKeysWithValues:Set(all).sorted().enumerated().map{($1,$0+1)})
        for i in branches.indices {
            for key in ["sn","tn"] {branches[i][key] = .integer(numbers[branches[i][key].int] ?? 0)}
        }
    }
    mutating func rewire(_ a:String,_ side:String,_ b:String?,_ target:String?)throws{
        guard let i=branches.firstIndex(where:{$0["label"].text==a}),["sn","tn"].contains(side) else {return}
        let match=branches.first{$0["label"].text==b}
        let n=match?[target ?? "tn"].int ?? (lastNode+1)
        guard branches[i][side=="sn" ? "tn":"sn"].int != n else{throw StudioFailure("不能连接同一血管的两端")}
        branches[i][side] = .integer(n)
        compact();fillNewEnds()
    }
    mutating func fillNewEnds(fallback:SJ?=nil,inlet:Bool?=nil){
        for end in ends where conditions[end.id]==nil {
            let constant:SJ=["unit":"mmHg","constant":75,"method":"linear","harmonics":1,"text":"","repeat":false]
            conditions[end.id]=(inlet==end.inlet ? fallback:nil) ?? constant
        }
    }
    private func unique(_ prefix:String)->String {
        var index=1
        let ids=Set(branches.map{$0["label"].text})
        while ids.contains(prefix+String(index)){index+=1}
        return prefix+String(index)
    }
    private mutating func append(_ prototype:SJ,_ name:String,_ a:Int,_ b:Int) {
        var part=prototype
        part["sn"] = .integer(a);part["tn"] = .integer(b)
        part["inlet"] = .null;part["outletType"] = .null;part["label"] = .string(unique(name))
        if name=="Link" {part["L"]=0.001;part["M"]=2}
        branches.append(part)
    }
    mutating func insert()throws {
        guard branches.count<256,let i=index else {throw StudioFailure("最多 256 段血管")}
        let original=branches[i],point=positions[selected] ?? .zero
        append(original,"Branch",original["tn"].int,lastNode+1)
        selected=branches.last!["label"].text
        positions[selected]=CGPoint(x:point.x+205,y:point.y+75)
        fillNewEnds()
    }
    mutating func remove()throws{
        guard let i=index,branches.count>1 else{throw StudioFailure("至少保留一段血管")}
        branches.remove(at:i);positions.removeValue(forKey:selected)
        selected=branches[0]["label"].text;compact();fillNewEnds()
    }
    mutating func branch(_ end:VesselEnd,inputs:Int,outputs:Int)throws {
        guard (1...63).contains(inputs),(1...63).contains(outputs),(3...64).contains(inputs+outputs),external[end.id]==nil,
              let original=branches.first(where:{$0["label"].text==end.label}) else {throw StudioFailure("选择未外接的端口，至少一进一出，合计 3–64 端。")}
        let links=(inputs+outputs-3)/2
        guard branches.count+links+inputs+outputs-1<=256 else{throw StudioFailure("生成后超过 256 段")}
        var next=lastNode+1,chain=[Int]()
        for i in 0...links {
            if i==(end.inlet ? links:0){chain.append(end.node)}else{chain.append(next);next+=1}
        }
        for i in 0..<links {append(original,"Link",chain[i],chain[i+1])}
        for i in 0..<(inputs+outputs) where i != (end.inlet ? inputs+outputs-1:0) {
            let k=i<3 ? 0:min(links,1+(i-3)/2)
            if i<inputs {append(original,"In",next,chain[k])}
            else {append(original,"Out",chain[k],next)}
            next+=1
        }
        fillNewEnds(fallback:conditions[end.id],inlet:end.inlet)
        rearrange()
    }
    mutating func split(_ profile:[CGPoint])throws{
        guard canSplit,let i=index,profile.count>=3,profile.first?.x==0,profile.last?.x==1,
              profile.allSatisfy({$0.y>0 && $0.y.isFinite}),branches.count+profile.count-2<=256 else {
            throw StudioFailure("请选择内部动脉，确保长度和各点半径为正，且总管段数不超过 256。")
        }
        var next=lastNode+1
        let original=branches.remove(at:i)
        var n=original["sn"].int
        for j in 0..<(profile.count-1){
            let a=profile[j],b=profile[j+1]
            let fraction=b.x-a.x
            guard fraction>0 else {throw StudioFailure("管腔坐标必须严格递增")}
            var v=original
            v["sn"] = .integer(n)
            n=j==profile.count-2 ? original["tn"].int:next;next+=1
            v["tn"] = .integer(n)
            v["label"] = .string(j==0 ? selected:unique("Lesion"))
            for name in ["R0","inlet","outletType"] {v[name] = .null}
            v["Rp"] = .number(a.y);v["Rd"] = .number(b.y)
            v["L"] = .number(original["L"].value*fraction)
            v["M"] = .number(max(2,(original["M"].value*fraction).rounded(.toNearestOrEven)))
            if j>0 && !v["R_proximal"].isNull {v["R_proximal"]=0}
            if j+2<profile.count && !v["R_distal"].isNull {v["R_distal"]=0}
            branches.insert(v,at:i+j)
        }
        rearrange()
    }
    func linkedValues(_ key:String)->SJ {
        guard let owner=connections[key]?["linkedOwner"].text,!owner.isEmpty else{return .null}
        let value=conditions[key]?["linkedRcr"] ?? .null
        return value["owner"].text==owner ? value:["owner":.string(owner)]
    }
    func regulated(_ key:String)->Bool {
        if external[key] != nil {
            let link=linkedValues(key)
            return link.isNull ? connections[key]?["regulated"].flag==true:link["regulation"]["enabled"].flag
        }
        return conditions[key]?["load"]["params"]["regulation"]["enabled"].flag==true
    }
    /// Apply as one undoable edit. A signal cannot silently replace an active controller.
    mutating func copyBoundary(from source:VesselEnd,to targets:Set<String>,adjustable:Set<String>,
                               overwrite:Bool=false,convolutionOnly:Bool=false)throws {
        guard external[source.id]==nil,let data=conditions[source.id],!targets.isEmpty else{
            throw StudioFailure("请选择未外接的端口。")
        }
        let valid=Set(ends.filter{$0.inlet==source.inlet && $0.id != source.id && external[$0.id]==nil}.map(\.id))
        guard targets.isSubset(of:valid) else{throw StudioFailure("请重新检查目标端口和外部连接。")}
        var next=conditions
        for key in targets.sorted() {
            guard var current=conditions[key] else{throw StudioFailure("未找到 \(key) 的边界。")}
            if convolutionOnly {
                guard data["load"]["kind"].text=="singleTree",current["load"]["kind"].text=="singleTree" else{
                    throw StudioFailure("只有单端小血管树之间可以同步卷积设置。")
                }
                for field in ["convolution","tailTolerance"] {
                    current["load"]["params"][field]=data["load"]["params"][field]
                }
                next[key]=current
            }else{
                var result=data.with("linkedRcr",current["linkedRcr"])
                if !overwrite {
                    if adjustable.contains(data["load"]["kind"].text) {
                        result["load"]["params"]["regulation"]=current["load"]["params"]["regulation"]
                    }else if regulated(key) {
                        throw StudioFailure("\(key) 仍在调节。请取消选择，或明确允许覆盖调节设置。")
                    }
                }
                next[key]=result
            }
        }
        conditions=next
    }
    func snapshot() throws ->SJ {
        let ports=ends
        let keys=Set(ports.map(\.id))
        if let missing=external.keys.first(where:{!keys.contains($0)}) {throw StudioFailure("\(missing) 仍连接主画布，请先断开外部模块。")}
        var next=parameters,network=branches,rows=[SJ](),layout=[SJ]()
        for i in network.indices {
            let name=network[i]["label"].text
            for (suffix,key) in [(".in","inlet"),(".out","outletType")] {network[i][key]=keys.contains(name+suffix) ? "external":.null}
            let p=positions[name] ?? .zero
            layout.append(["label":.string(name),"x":.number(p.x),"y":.number(p.y)])
        }
        for end in ports {
            guard let value=conditions[end.id] else{throw StudioFailure("需要设置 \(end.id) 的边界")}
            rows.append([.string(end.id),value])
        }
        next["config"]["network"] = .array(network)
        next["trial"]=trial;next["trial"]["layout"] = .array(layout)
        next["trial"]["states"] = .array(rows)
        if !trial["maxDt"].text.isEmpty && trial["maxDt"].value<=0 {throw StudioFailure("最大步长须为正数")}
        next["trial"]["maxDt"] = .string(trial["maxDt"].text)
        if !keys.contains(trial["focus"].text),let first=ports.first {next["trial"]["focus"] = .string(first.id)}
        return next
    }
}
