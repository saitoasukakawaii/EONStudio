import Foundation

/// Quantities come from the reviewed polygon, never from a projection of the grayscale.
struct BranchProfile:Sendable {
    struct Point:Sendable {
        let id:Int
        let distance:Double
        let before,area:Double
        let edited:Bool
        let clipped:Int
        let center:[Double]
        var diameter:Double {2*sqrt(area/Double.pi)}
        var original:Double {2*sqrt(before/Double.pi)}
    }
    let branch:Int
    let points:[Point]
    init(_ study:VascularStudy,branch:Int,edits:[Int:[Double]]){
        let record=study.branches[branch]
        self.branch=record["id"].int
        points=record["sections"].items.map{row in
            let id=row["id"].int
            let initial=VascularStudy.area(row["radii"].numbers)
            return Point(id:id,distance:row["s"].value,before:initial,
                         area:edits[id].map(VascularStudy.area) ?? initial,edited:edits[id] != nil,
                         clipped:row["clipped"].int,center:row["point"].numbers)
        }
    }
    var length:Double {points.last?.distance ?? 0}
    var minimum:Int {points.indices.min{points[$0].area<points[$1].area} ?? 0}
    func position(_ i:Int)->Double {points[i].distance/length}
    func nearest(_ fraction:Double)->Int {
        let d=max(0,min(1,fraction))*length
        return points.indices.min{abs(points[$0].distance-d)<abs(points[$1].distance-d)} ?? 0
    }
    func next(after index:Int,where condition:(Point)->Bool)->Int?{
        let matches=points.indices.filter{condition(points[$0])}
        return matches.first(where:{$0>index}) ?? matches.first
    }
    var csv:Data {
        var result="branch_id,section_id_zero_based,distance_mm,original_area_mm2,reviewed_area_mm2,original_diameter_mm,reviewed_diameter_mm,edited,clipped_rays,lps_x_mm,lps_y_mm,lps_z_mm\n"
        for row in points {
            let values=[row.distance,row.before,row.area,row.original,row.diameter].map{String($0)}
            let coordinates=row.center.map{String($0)}
            result+=([String(branch),String(row.id)]+values+[row.edited ? "1":"0",String(row.clipped)]+coordinates).joined(separator:",")+"\n"
        }
        return Data(result.utf8)
    }
}

enum StripProjection:String,CaseIterable,Sendable{
    case single, mip, mean, minip
    var title:String{
        switch self {case .single:"单层";case .mip:"最大值";case .mean:"平均值";case .minip:"最小值"}
    }
    var usesPeak:Bool {self == .mip || self == .minip}
}

struct StripRequest:Equatable,Sendable{
    /// 0-based position in the study. The worker takes a 1-based branch number.
    let index:Int
    let projection:StripProjection
    let thickness:Int
    init(_ index:Int,_ projection:StripProjection = .single,_ thickness:Int=4){
        self.index=index;self.projection=projection;self.thickness=projection == .single ? 0:thickness
    }
}

struct CurvedStrip:Sendable {
    static let angles=[0,45,90,135]
    let request:StripRequest
    let digest:String
    let half:Double
    let depthSamples:Int
    let plain:[PixelImage]
    let overlay:[PixelImage]
    init(_ root:URL,study:VascularStudy,request:StripRequest)throws{
        let doc=try SJ(data:Data(contentsOf:root.checked("strip.json",maxBytes:32<<10)))
        let pixels=try Data(contentsOf:root.checked("strip.bin",maxBytes:2_000_000))
        guard study.branches.indices.contains(request.index) else{throw StudioFailure("找不到指定支路")}
        let branch=study.branches[request.index],rows=branch["sections"].items
        let w=doc["width"].int,h=doc["height"].int
        guard doc["format"].text=="eonstudio-cpr",doc["version"].int==1,doc["sampling"].text=="display-gray8",
              doc["affine"]==false,doc["unit"].text=="mm",doc["study"].text==study.digest,
              doc["branch"]==branch["id"],doc["angles"].items==Self.angles.map(SJ.integer),
              doc["sections"].items==rows.map({$0["id"]}),doc["length"]==rows.last?["s"],
              doc["half"].value==rows.map({$0["half"].value}).max(),w==1025,h==129,
              doc["projection"].text==request.projection.rawValue,doc["thickness"]==SJ.integer(request.thickness),
              doc["overlayAt"].text==(request.projection.usesPeak ? "peak":"center"),
              (1...33).contains(doc["depthSamples"].int),doc["depthSamples"].int%2==1,
              pixels.count==w*h*2*Self.angles.count,VascularStudy.hash(pixels)==doc["hash"].text
        else{throw StudioFailure("沿程图与当前支路、投影或复核记录不一致，请重试。")}
        self.request=request;digest=study.digest;half=doc["half"].value;depthSamples=doc["depthSamples"].int
        var raw:[PixelImage]=[],mixed:[PixelImage]=[]
        for i in Self.angles.indices {
            try Task.checkCancellation()
            var rgb=[UInt8](repeating:255,count:w*h*4),tint=rgb
            for j in 0..<w*h{
                let k=(i*w*h+j)*2,n=j*4,g=pixels[k],l=pixels[k+1]
                if l==255 {
                    // Outside the source FOV. A pattern distinguishes missing samples from low grayscale.
                    let v:UInt8=((j%w)/10+(j/w)/5).isMultiple(of:2) ? 28:36
                    rgb[n]=v;rgb[n+1]=v+4;rgb[n+2]=v+10
                }else{rgb[n]=g;rgb[n+1]=g;rgb[n+2]=g}
                switch l{
                case 0,254,255:
                    tint[n]=rgb[n];tint[n+1]=rgb[n+1];tint[n+2]=rgb[n+2]
                case 1:tint[n]=g/3;tint[n+1]=132+g/3;tint[n+2]=140+g/3
                case 2 where study.dual:tint[n]=155+g/3;tint[n+1]=76+g/3;tint[n+2]=g/4
                default:throw StudioFailure("沿程图标签超出范围")
                }
            }
            raw.append(PixelImage(width:w,height:h,bytes:Data(rgb)))
            mixed.append(PixelImage(width:w,height:h,bytes:Data(tint)))
        }
        self.plain=raw;self.overlay=mixed
    }
}

extension SuiteService {
    func curvedStrip(_ study:VascularStudy,request:StripRequest)async throws->CurvedStrip {
        let root=try create(FileManager.default.temporaryDirectory)
        defer{try? FileManager.default.removeItem(at:root)}
        let message:SJ=["module":"branch_cpr","source":.string(study.root.path),"studyDigest":.string(study.digest),
                        "branch":.integer(request.index+1),"projection":.string(request.projection.rawValue),
                        "thickness":.integer(request.thickness)]
        try await run(message,in:root)
        try Task.checkCancellation()
        return try CurvedStrip(root,study:study,request:request)
    }
}
