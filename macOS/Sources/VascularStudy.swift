import Foundation
import CryptoKit
import CoreGraphics

/// A review is tied to the exact grayscale stack and contour records the user saw.
struct VascularStudy:Sendable {
    let root:URL
    let raw:SJ
    let digest:String
    let images:Data
    let volume:Data
    let rows:[SJ]
    let outlets:[Int]
    let shape:[Int]
    let geometry:ImageGeometry
    var branches:[SJ] {raw["branches"].items}
    var segments:Int {rows.count-branches.count}
    var contacts:[SJ] {raw["contacts"].items}
    var dual:Bool {raw["dual"].flag}
    func branchIndex(_ section:Int)->Int {
        branches.firstIndex{branch in
            let list=branch["sections"].items
            return section >= (list.first?["id"].int ?? 0) && section <= (list.last?["id"].int ?? 0)
        } ?? 0
    }
    func endSection(_ node:Int)->SJ {
        for branch in branches {
            if branch["start"].int==node {return branch["sections"].items.first ?? .null}
            if branch["end"].int==node {return branch["sections"].items.last ?? .null}
        }
        return .null
    }
    func endName(_ node:Int)->String {
        let row=endSection(node)
        let area=dual ? (row["lumen"].int==2 ? " · 假腔":" · 真腔"):""
        return "N\(node)"+area
    }
    func nearest(_ contact:SJ)->Int {
        let point=contact["point"].numbers
        func distance(_ row:SJ)->Double{
            zip(point,row["point"].numbers).map{($0-$1)*($0-$1)}.reduce(0,+)
        }
        return rows.min{distance($0)<distance($1)}?["id"].int ?? 0
    }
    var clipped:[Int] {rows.filter{$0["clipped"].int>0}.map{$0["id"].int}}
    static func hash(_ data:Data)->String {SHA256.hash(data:data).map{String(format:"%02x",$0)}.joined()}
    init(_ root:URL)throws{
        let record=try Data(contentsOf:root.checked("study.json",maxBytes:4_000_000))
        let data=try SJ(data:record)
        let sheets=try Data(contentsOf:root.checked("sections.bin",maxBytes:512*97*97))
        let body=try Data(contentsOf:root.checked("volume.bin",maxBytes:16_000_000))
        let dims=data["shape"].items.map(\.int)
        let branches=data["branches"].items, nodes=data["nodes"].items
        let rows=branches.flatMap{$0["sections"].items}
        let ends=nodes.filter{$0["degree"].int==1}.map{$0["id"].int}
        let contacts=data["contacts"].items
        let spatial=data["spatial"]
        func vector(_ point:SJ)->Bool {point.items.count==3 && point.items.allSatisfy{
            if case .number(let n)=$0 {return abs(n)<=1e6};return false
        }}
        guard data["format"].text=="eonstudio-sections",data["version"].int==1,data["pixels"].int==97,
              data["units"].text=="mm",dims.count==3,dims.allSatisfy({(1...8_000_000).contains($0)}),
              dims[0]<=8_000_000/dims[1]/dims[2],body.count==2*dims.reduce(1,*),
              Self.hash(sheets)==data["sections_sha256"].text,Self.hash(body)==data["volume_sha256"].text,
              vector(spatial["origin"]),vector(spatial["spacing"]),spatial["spacing"].numbers.allSatisfy({$0>=0.01 && $0<=20}),
              spatial["direction"].items.count==3,spatial["direction"].items.allSatisfy(vector),
              (2...512).contains(rows.count),sheets.count==rows.count*97*97,
              (2...64).contains(ends.count),nodes.count<=256,(1...127).contains(branches.count),
              nodes.enumerated().allSatisfy({$0.offset+1==$0.element["id"].int && vector($0.element["point"])}),
              branches.enumerated().allSatisfy({$0.offset+1==$0.element["id"].int && $0.element["sections"].items.count>=2}),
              contacts.count<=64,contacts.enumerated().allSatisfy({$0.offset+1==$0.element["id"].int && vector($0.element["point"])})
        else{throw StudioFailure("截面记录、灰度或坐标不一致，请重新提取。")}
        guard let matrix=ImageGeometry(dims,spatial["spacing"].numbers,spatial["origin"].numbers,spatial["direction"].items.map(\.numbers)),
              contacts.allSatisfy({matrix.location($0["point"].numbers) != nil}) else{
            throw StudioFailure("影像方向或接触点超出数据范围。")
        }
        self.geometry=matrix
        var degree=[Int:Int]()
        for branch in branches{
            let a=branch["start"].int,b=branch["end"].int
            let segments=branch["sections"].items
            guard (1...nodes.count).contains(a),(1...nodes.count).contains(b),a != b,
                  segments.first?["point"]==nodes[a-1]["point"],segments.last?["point"]==nodes[b-1]["point"],
                  segments.first?["s"]==0,segments.last?["s"]==branch["length"],
                  branch["length"].value>0,branch["length"].value<=1e6,
                  zip(segments,segments.dropFirst()).allSatisfy({$0["s"].value<$1["s"].value})
            else{throw StudioFailure("支路端点、位置或长度记录不完整。")}
            degree[a,default:0]+=1;degree[b,default:0]+=1
        }
        guard nodes.allSatisfy({degree[$0["id"].int]==$0["degree"].int}),
              contacts.allSatisfy({(1...branches.count).contains($0["branch"].int) && $0["area"].value>0})
        else{throw StudioFailure("端口、分叉或接触记录不一致。")}
        for (index,row) in rows.enumerated(){
            let half=row["half"].value
            guard row["id"]==SJ.integer(index),case .number=row["s"],
                  case .number=row["half"],case .number=row["clipped"],(0...24).contains(row["clipped"].int),
                  vector(row["point"]),matrix.location(row["point"].numbers) != nil,
                  vector(row["u"]),vector(row["v"]),row["s"].value>=0,row["s"].value<=1e6,
                  (0.001...500).contains(half),Self.valid(row["radii"].numbers,half:half)
            else{throw StudioFailure("第 \(index+1) 个截面的几何或半径不完整。")}
        }
        self.root=root;raw=data;digest=Self.hash(record);images=sheets;volume=body
        self.rows=rows;outlets=ends;shape=dims
    }
    static func valid(_ values:[Double],half:Double)->Bool {
        values.count==24 && values.allSatisfy{$0>0 && $0<=half*(1+1e-8)}
    }
    static func validEdit(_ values:[Double],row:SJ)->Bool {
        let raw=row["radii"].numbers
        return raw.count==24 && valid(values,half:row["half"].value) &&
            zip(values,raw).allSatisfy{$0 >= 0.5*$1-1e-9 && $0 <= 1.5*$1+1e-9}
    }
    static func area(_ radii:[Double])->Double {
        guard radii.count==24 else{return 0}
        let products=radii.indices.map{radii[$0]*radii[($0+1)%24]}
        return 0.5*sin(Double.pi/12)*products.reduce(0,+)
    }
    func pixels(_ section:Int)throws->CGImage {
        guard rows.indices.contains(section) else{throw StudioFailure("截面编号无效")}
        let offset=section*97*97
        let data=images.subdata(in:offset..<(offset+97*97))
        guard let src=CGDataProvider(data:data as CFData),
              let image=CGImage(width:97,height:97,bitsPerComponent:8,bitsPerPixel:8,bytesPerRow:97,
                                space:CGColorSpaceCreateDeviceGray(),bitmapInfo:[],provider:src,decode:nil,
                                shouldInterpolate:true,intent:.defaultIntent) else{throw StudioFailure("无法读取截面图像。")}
        return image
    }
    func index(_ point:SJ)->[Double] {
        geometry.location(point.numbers) ?? [0,0,0]
    }
    func contactSlice(_ contact:SJ,axis:Int,offset:Int,overlay:Bool)throws->(PixelImage,CGPoint,CGSize) {
        guard (0..<3).contains(axis),shape.indices.contains(axis),let xyz=geometry.location(contact["point"].numbers),
              (-shape[axis]...shape[axis]).contains(offset) else{throw StudioFailure("接触点或层号不在影像范围内。")}
        let (col,row)=VolumeStack.axes(axis)
        let width=shape[col],height=shape[row],layer=min(shape[axis]-1,max(0,Int(xyz[axis].rounded())+offset))
        let strides=[shape[1]*shape[2],shape[2],1],total=volume.count/2
        var bytes=Data(count:width*height*4)
        bytes.withUnsafeMutableBytes{(pixels:UnsafeMutableRawBufferPointer) in
            volume.withUnsafeBytes{(src:UnsafeRawBufferPointer) in
                for y in 0..<height {
                    for x in 0..<width{
                        let i=layer*strides[axis]+x*strides[col]+y*strides[row]
                        let k=(y*width+x)*4,v=src[i]
                        switch overlay ? src[total+i]:0 {
                        case 1:pixels[k]=v/3;pixels[k+1]=110+v/2;pixels[k+2]=100+v/2
                        case 2:pixels[k]=156+v/3;pixels[k+1]=64+v/3;pixels[k+2]=v/5
                        default:pixels[k]=v;pixels[k+1]=v;pixels[k+2]=v
                        }
                        pixels[k+3]=255
                    }
                }
            }
        }
        let spacing=raw["spatial"]["spacing"].numbers
        let dimensions=CGSize(width:Double(width)*spacing[col],height:Double(height)*spacing[row])
        let marker=CGPoint(x:(xyz[col]+0.5)/Double(width),y:(xyz[row]+0.5)/Double(height))
        return (PixelImage(width:width,height:height,bytes:bytes),marker,dimensions)
    }
}

struct VascularDraft:Sendable {
    struct Previous:Sendable {
        let study:VascularStudy
        let section:Int
        let edits:[Int:[Double]]
        let approved:Set<Int>
    }
    var study:VascularStudy?
    var previous:Previous?
    var section=0
    var edits=[Int:[Double]]()
    var undo=[(Int,[Double]?)]()
    var approved=Set<Int>()
    var blind=Set<Int>()
    var inlet=1
    var interval="3",spur="2",closing="0",step="0.8"
    var automaticStep=true
    var phase:AcquisitionPhase = .unspecified
    var loops=false
    var mesh=true
    var built:URL?
    var summary:SJ = .null
    var dirty=false
    var row:SJ {
        guard let study,study.rows.indices.contains(section) else{return .null}
        return study.rows[section]
    }
    var radii:[Double] {edits[section] ?? row["radii"].numbers}
    var area:Double {VascularStudy.area(radii)}
    var diameter:Double {2*sqrt(area/Double.pi)}
    func bounds(_ key:Int)->ClosedRange<Double>{
        let initial=row["radii"][key].value
        return 0.5*initial...min(initial*1.5,row["half"].value)
    }
    func clamp(_ key:Int,_ value:Double)->Double{
        let allowed=bounds(key)
        return min(allowed.upperBound,max(allowed.lowerBound,value))
    }
    var diameterRange:ClosedRange<Double>{
        let r=radii,d=diameter
        var low=0.0,high=Double.greatestFiniteMagnitude
        for key in r.indices {
            let range=bounds(key)
            low=max(low,d*range.lowerBound/r[key])
            high=min(high,d*range.upperBound/r[key])
        }
        return min(low,d)...max(high,d)
    }
    func resized(_ target:Double)->[Double]?{
        guard target.isFinite,target>0,diameter>0 else{return nil}
        let ratio=target/diameter
        let next=radii.map{$0*ratio}
        return VascularStudy.validEdit(next,row:row) ? next:nil
    }
    var pending:[Int] {study?.contacts.map{$0["id"].int}.filter{!approved.contains($0)} ?? []}
    var branch:SJ {
        guard let study else{return .null}
        return study.branches[study.branchIndex(section)]
    }
    var canMove:Bool {
        let list=branch["sections"].items
        return !list.isEmpty && list.first?["id"].int != section && list.last?["id"].int != section && edits.isEmpty
    }
    func centerOffset(x:Double,y:Double)->[Double] {
        let point=row["point"].numbers,u=row["u"].numbers,v=row["v"].numbers
        return point.indices.map{point[$0]+x*u[$0]+y*v[$0]}
    }
    mutating func approve(_ id:Int,_ value:Bool){
        guard study?.contacts.contains(where:{$0["id"].int==id})==true,approved.contains(id) != value else{return}
        if value {approved.insert(id)}else{approved.remove(id)}
        invalidate()
    }
    mutating func cycle(_ choices:[Int]) {
        if let next=choices.first(where:{$0>section}) ?? choices.first {section=next}
    }
    mutating func invalidate(){
        built=nil;summary = .null;dirty=true
    }
    mutating func install(_ data:VascularStudy,move:Bool=false){
        if move,let old=study {
            previous=Previous(study:old,section:section,edits:edits,approved:approved)
            invalidate()
        }else{
            previous=nil;section=0;inlet=data.outlets[0];blind=[];dirty=false
            built=nil;summary = .null
        }
        study=data;edits=[:];undo=[];approved=[]
        if !data.rows.indices.contains(section){section=0}
        interval=data.raw["interval"].text;spur=data.raw["spur"].text;closing=data.raw["closing"].text
        loops=data.dual || data.raw["loops"].flag || data.raw["cycles"].int>0
    }
    mutating func undoCenter(){
        guard let before=previous else{return}
        study=before.study;section=before.section;edits=before.edits;approved=before.approved
        previous=nil;undo=[];invalidate()
    }
    mutating func edit(_ next:[Double]?) {
        if let next,!VascularStudy.validEdit(next,row:row){return}
        guard edits[section] != next else{return}
        if undo.count>=100 {undo.removeFirst()}
        undo.append((section,edits[section]));edits[section]=next;invalidate()
    }
    mutating func undoEdit(){
        guard let (key,r)=undo.popLast()else{return}
        section=key;edits[key]=r;invalidate()
    }
    mutating func toggleBlind(_ n:Int){
        guard inlet != n,study?.outlets.contains(n)==true else{return}
        if blind.contains(n){blind.remove(n)}else{blind.insert(n)}
        invalidate()
    }
    mutating func chooseInlet(_ n:Int){
        guard study?.outlets.contains(n)==true else{return}
        guard n != inlet else{return}
        inlet=n;blind.remove(n);invalidate()
    }
    func reconstruction()throws->SJ {
        guard let study else{throw StudioFailure("请先提取中心线。")}
        guard pending.isEmpty else{throw StudioFailure("请先逐个复核 \(pending.count) 个接触候选。")}
        guard study.outlets.contains(inlet),!blind.contains(inlet),blind.isSubset(of:Set(study.outlets)),
              blind.count<study.outlets.count-1 else{throw StudioFailure("需要至少一个开放出口，请取消一个盲端。")}
        guard study.segments<=256 else{throw StudioFailure("1D 工程最多 256 段。请增大截面间距并重新提取。")}
        guard let h=Double(!mesh ? "1":(automaticStep ? "0":step)),automaticStep || (0.05...5).contains(h) else{throw StudioFailure("请选择自动或输入 0.05 – 5 mm 的网格间距。")}
        let revision=Dictionary(uniqueKeysWithValues:edits.map{(String($0.key),SJ.values($0.value))})
        return ["module":"reconstruct","source":.string(study.root.path),"studyDigest":.string(study.digest),
                "inlet":.integer(inlet),"edits":.object(revision),"step":.number(h),"mesh":.bool(mesh),
                "approved":.array(approved.sorted().map(SJ.integer)),"blind":.array(blind.sorted().map(SJ.integer))]
    }
    func center(_ point:[Double])throws->SJ {
        guard let study,point.count==3,point.allSatisfy(\.isFinite),edits.isEmpty else{
            throw StudioFailure("先移动中心，再修订轮廓。请撤销轮廓编辑或载入原始截面。")
        }
        return ["module":"move_center","source":.string(study.root.path),"studyDigest":.string(study.digest),
                "section":.integer(section),"point":.values(point)]
    }
    func extract(_ volume:VolumeStack)throws->SJ{
        guard let spacing=Double(interval),(0.1...30).contains(spacing),
              let length=Double(spur),(0...50).contains(length),
              let radius=Double(closing),(0...5).contains(radius) else{
            throw StudioFailure("截面间距应为 0.1 – 30 mm，短枝阈值 0 – 50 mm，闭合半径 0 – 5 mm。")
        }
        return ["module":"sections","source":.string(volume.root.path),"interval":.number(spacing),
                "spur":.number(length),"closing":.number(volume.dual ? 0:radius),"dual":.bool(volume.dual),
                "loops":.bool(volume.dual || loops)]
    }
}
