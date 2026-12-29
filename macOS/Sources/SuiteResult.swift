import Foundation

enum SuiteResult:Sendable {
    case image(VolumeStack)
    case surface(Dataset,SJ)
    static func load(_ file:URL,for module:SuiteModule)throws->Self {
        let root=file.deletingLastPathComponent()
        guard file.lastPathComponent=="result.eonview" else {throw StudioFailure("请选择结果目录中的 result.eonview")}
        let raw=try SJ(data:Data(contentsOf:root.checked("result.eonview",maxBytes:8<<20)))
        guard raw["module"].text==module.rawValue else {
            let target=SuiteModule(rawValue:raw["module"].text)?.title ?? "原始工作区"
            throw StudioFailure("请使用 \(target) 打开此结果")
        }
        if module == .image {return .image(try VolumeStack(root:root,metadata:raw))}
        return .surface(try Dataset(root:root),raw)
    }
    var root:URL {switch self {case .image(let v):v.root;case .surface(let s,_):s.root}}
    var volume:VolumeStack? {if case let .image(v)=self {return v};return nil}
    var dataset:Dataset? {if case let .surface(d,_)=self {return d};return nil}
    var vascularMesh:SJ {
        guard case let .surface(_,info)=self,info["module"].text=="mesh",!info["handoff"].flag,
              info["vascularMesh"]["units"].text=="m" else{return .null}
        return info["vascularMesh"]
    }
    var metrics:[[String]] {
        switch self {case .image(let v):v.metrics;case .surface(let d,_):d.index.metrics}
    }
    var transfer:URL? {
        switch self {
        case .image(let v):return v.handoff ? try? v.root.checked("tube.json"):nil
        case .surface(let d,let info):
            guard info["module"].text=="mesh" && info["handoff"].flag else{return nil}
            return try? d.root.checked("mesh/fluid.msh",maxBytes:1<<30)
        }
    }
}

struct NodeField:Sendable {
    let root:URL
    let index:Int,count:Int
    let title:String
    var location:URL{root.child("field\(index).bin")}
    init(data:Dataset,surface:Surface,frame:Int,solid:Bool)throws{
        guard let id=surface.metadata.fields.firstIndex(of:surface.field),data.times.indices.contains(frame)else{throw StudioFailure("无效场变量")}
        index=id;count=surface.metadata.count;title=surface.field
        let path=data.prefix(frame,solid)
        root=try data.root.checked(path+"result.eonview",maxBytes:8<<20).deletingLastPathComponent()
    }
    func numbers(_ name:String,_ n:Int)throws->[Double]{
        let bytes=try Data(contentsOf:root.checked(name,maxBytes:n*8),options:.mappedIfSafe)
        guard bytes.count==n*8 else {throw StudioFailure("场文件大小不符")}
        let values=bytes.withUnsafeBytes{Array($0.bindMemory(to:Double.self))}
        guard values.allSatisfy(\.isFinite)else{throw StudioFailure("场包含无效数值")}
        return values
    }
    func histogram()throws->PlotSpec{
        let values=try numbers(location.lastPathComponent,count)
        guard let low=values.min(),let high=values.max(),(high-low).isFinite else{throw StudioFailure("场数据为空或超出有效范围")}
        let size=64
        let span=high-low
        // A constant channel has one occupied bin. Avoid fake nonzero support or division by zero.
        var x=[low],bins=[Double(count)]
        if span>0 {
            x=(0..<size).map{low+span*((Double($0)+0.5)/Double(size))}
            bins=Array(repeating:0,count:size)
            for v in values {
                let i=min(size-1,max(0,Int((v-low)/span*Double(size))))
                bins[i]+=1
            }
        }
        var line=PlotLine(title,x,bins);line.marker=3
        return PlotSpec(title:"节点分布 · "+title,xTitle:title,yTitle:"节点数",lines:[line])
    }
    func export(_ destination:URL)throws{
        let field=try numbers(location.lastPathComponent,count)
        let xyz=try numbers("xyz.bin",count*3)
        let temp=destination.deletingLastPathComponent().child(".EON-"+UUID().uuidString)
        try Data("x_m,y_m,z_m,value\n".utf8).write(to:temp,options:.withoutOverwriting)
        let fs=FileManager.default
        defer{try? fs.removeItem(at:temp)}
        let stream=try FileHandle(forWritingTo:temp)
        defer{try? stream.close()}
        try stream.seekToEnd()
        var chunk=String()
        for i in 0..<count{
            if i%8192==0 {try Task.checkCancellation();try stream.write(contentsOf:Data(chunk.utf8));chunk.removeAll(keepingCapacity:true)}
            chunk+="\(xyz[3*i]),\(xyz[3*i+1]),\(xyz[3*i+2]),\(field[i])\n"
        }
        try stream.write(contentsOf:Data(chunk.utf8));try stream.close()
        try Task.checkCancellation()
        if fs.fileExists(atPath:destination.path){_ = try fs.replaceItemAt(destination,withItemAt:temp)}
        else {try fs.moveItem(at:temp,to:destination)}
    }
}
