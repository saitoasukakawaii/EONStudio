import SwiftUI
import AppKit
import ImageIO
import PDFKit
import Foundation

@main struct FigureCheck {
    @MainActor static func main() throws {
        let destination=URL(fileURLWithPath:CommandLine.arguments[1])
        try FileManager.default.createDirectory(at:destination,withIntermediateDirectories:true)
        let webp=URL(fileURLWithPath:CommandLine.arguments[2])
        let x=(0...600).map{Double($0)/600}
        let y=x.map{90+26*sin(2*Double.pi*$0)}
        var spec=PlotSpec(title:"主动脉压力 · $P_{LV}$",xTitle:"时间 (s)",yTitle:"压力 (mmHg)",
                          lines:[PlotLine("近端",x,y),PlotLine("远端",x,y.map{$0*0.83},index:1)])
        spec.lines[1].style="dash"
        spec.notes=[PlotNote(vertical:true,x:0.3,y:90,label:"A"),PlotNote(vertical:false,x:0.41,y:105,label:"$\\Delta P / Q$")]
        for kind in ["svg","pdf","png","jpg","tif","bmp","gif","webp"] {
            let data=try PlotDrawing.export(spec,width:960,height:560,format:kind,webP:webp)
            let url=destination.child("plot."+kind)
            try data.write(to:url,options:.atomic)
            if kind=="svg" {
                precondition(XMLParser(data:data).parse() && String(decoding:data,as:UTF8.self).contains("polyline"))
            } else if kind=="pdf" {
                let doc=PDFDocument(data:data)
                precondition(doc?.pageCount==1 && doc?.page(at:0)?.bounds(for:.mediaBox).width==960)
            } else {
                guard let src=CGImageSourceCreateWithData(data as CFData,nil),let image=CGImageSourceCreateImageAtIndex(src,0,nil),
                      image.width==960 && image.height==560 else {throw StudioFailure("Cannot decode "+kind)}
            }
            print("PASS",kind,data.count)
        }
        let t=(0..<100000).map{Double($0)*0.0001}
        var signal=t.map(sin)
        signal[48762]=813;signal[77777] = -401
        let line=PlotLine("extrema",t,signal)
        let display=line.reduced()
        precondition(display.first==0 && display.last==99999 && display.contains(48762) && display.contains(77777))
        let values=line.measure(77777,48762)!
        precondition(values.range==1214 && values.dt<0 && values.count==29016)
        print("PASS full-resolution cursor and extremum preservation")
        let a=528,b=211
        let csv=try spec.lines[0].measurementCSV(a,b,periodic:true)
        let text=String(decoding:csv,as:UTF8.self)
        precondition(text.contains("A_phase_s,A_value,B_phase_s,B_value,delta_s,delta_value,count"))
        let row=text.split(separator:"\n")[1].split(separator:",",omittingEmptySubsequences:false)
        precondition(row.count==15 && Double(row[6])!<0 && row[8]=="318")
        let image=try PlotDrawing.measurementImage(spec,line:spec.lines[0],a:a,b:b)
        try image.write(to:destination.child("measurement.png"),options:.atomic)
        print("PASS signed measurements, 15-column Windows CSV and annotated PNG",image.count)
    }
}
