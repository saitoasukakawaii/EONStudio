import Foundation
import simd

/// Offscreen PNG export and portable fallback share the orthographic camera and palette with Metal.
enum SurfaceRaster {
    private static let stops:[SIMD3<Float>]=[
        SIMD3(0.13,0.22,0.58),SIMD3(0.05,0.56,0.76),SIMD3(0.12,0.77,0.68),
        SIMD3(0.88,0.87,0.39),SIMD3(0.98,0.44,0.23),SIMD3(0.77,0.12,0.28)]
    static func pixel(_ value:Float,_ light:Float,_ edge:Bool)->UInt32{
        let t=min(1,max(0,value))*5
        let i=min(4,Int(t))
        let f=t-Float(i)
        var rgb=(stops[i]*(1-f)+stops[i+1]*f)*light
        if edge {rgb=rgb*0.56+SIMD3<Float>(0.025,0.065,0.14)*0.44}
        return 0xff000000 | UInt32(255*rgb.x) | (UInt32(255*rgb.y)<<8) | (UInt32(255*rgb.z)<<16)
    }
    static func render(_ surface:Surface,camera:SurfaceCamera,wire:Bool,width:Int,height:Int)throws->PixelImage{
        guard (2...8192).contains(width),(2...8192).contains(height),width*height<=24_000_000 else{throw StudioFailure("图像大小超出范围")}
        let s=Float(min(width,height))*camera.zoom*0.81
        let cw=cos(camera.yaw),sw=sin(camera.yaw),cp=cos(camera.pitch),sp=sin(camera.pitch)
        let sun=simd_normalize(SIMD3<Float>(-0.3,-0.6,0.8))
        let midX=Float(width)/2-0.5,midY=Float(height)/2-0.5
        var projected=[SIMD4<Float>]()
        projected.reserveCapacity(surface.vertices.count)
        for (i,v) in surface.vertices.enumerated() {
            if (i&0x7fff)==0{try Task.checkCancellation()}
            let x=cw*v.x+sw*v.z,depth=cw*v.z-sw*v.x
            let y=cp*v.y-sp*depth,z=sp*v.y+cp*depth
            projected.append(SIMD4(midX+x*s,midY-y*s,z*s,v.w))
        }
        var pixels=[UInt32](repeating:0xff22150c,count:width*height)
        var depth=[Float](repeating:-Float.infinity,count:pixels.count)
        let faces=surface.triangles
        for offset in stride(from:0,to:faces.count,by:3){
            if offset%6144==0{try Task.checkCancellation()}
            let a=projected[Int(faces[offset])],b=projected[Int(faces[offset+1])],c=projected[Int(faces[offset+2])]
            let u=b-a,v=c-a
            let normal=simd_cross(SIMD3(u.x,u.y,u.z),SIMD3(v.x,v.y,v.z))
            guard abs(normal.z)>1e-8 else {continue}
            let x0=max(0,Int(ceil(min(a.x,b.x,c.x)))),x1=min(width-1,Int(floor(max(a.x,b.x,c.x))))
            let y0=max(0,Int(ceil(min(a.y,b.y,c.y)))),y1=min(height-1,Int(floor(max(a.y,b.y,c.y))))
            if x0>x1 || y0>y1 {continue}
            let light=0.75+0.25*max(0,simd_dot(simd_normalize(normal.z<0 ? -normal:normal),sun))
            let inv=1/normal.z
            let edgeA=wire ? hypotf(v.x-u.x,v.y-u.y)*abs(inv)*0.59:0
            let edgeB=wire ? hypotf(v.x,v.y)*abs(inv)*0.59:0
            let edgeC=wire ? hypotf(u.x,u.y)*abs(inv)*0.59:0
            for y in y0...y1 {
                let ry=Float(y)-a.y
                var dest=y*width+x0
                for x in x0...x1{
                    defer{dest+=1}
                    let rx=Float(x)-a.x
                    let k=(rx*v.y-ry*v.x)*inv
                    let j=(ry*u.x-rx*u.y)*inv
                    let m=1-k-j
                    if min(k,j,m) < -0.000001 {continue}
                    let z=a.z+k*u.z+j*v.z
                    if z<depth[dest] {continue}
                    let value=a.w+k*u.w+j*v.w
                    pixels[dest]=pixel(value,light,wire && (m<edgeA || k<edgeB || j<edgeC))
                    depth[dest]=z
                }
            }
        }
        return PixelImage(width:width,height:height,bytes:pixels.withUnsafeBytes{Data($0)})
    }
}
