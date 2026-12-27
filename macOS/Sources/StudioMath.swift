import AppKit
import SwiftUI

/// Inline engineering labels. Keep unrecognized commands intact for transparent copy/export.
enum StudioMath {
    struct Part {
        var text:String
        var level:Int
    }
    static let greek=[
        "alpha":"α","beta":"β","gamma":"γ","delta":"δ","epsilon":"ε","zeta":"ζ","eta":"η","theta":"θ","iota":"ι",
        "kappa":"κ","lambda":"λ","mu":"μ","nu":"ν","xi":"ξ","pi":"π","rho":"ρ","sigma":"σ","tau":"τ","phi":"φ",
        "chi":"χ","psi":"ψ","omega":"ω","Gamma":"Γ","Delta":"Δ","Theta":"Θ","Lambda":"Λ","Pi":"Π","Sigma":"Σ",
        "Phi":"Φ","Psi":"Ψ","Omega":"Ω","partial":"∂","cdot":"·","times":"×","to":"→","approx":"≈","infty":"∞",
        "ge":"≥","le":"≤","pm":"±","sum":"∑","int":"∫","cos":"cos","sin":"sin","log":"log","exp":"exp",
        "quad":"  ","qquad":"    ","left":"","right":"","mathrm":"","text":"","operatorname":"","big":"","Big":""
    ]
    static func parts(_ value:String)->[Part] {
        let letters=Array(value.prefix(8192))
        var idx=0,parts=[Part](),math=false
        func add(_ value:String,_ level:Int) {
            if parts.last?.level==level {parts[parts.count-1].text+=value}
            else {parts.append(Part(text:value,level:level))}
        }
        func read(_ level:Int,_ depth:Int,one:Bool=false) {
            guard depth<24 else {return}
            while idx<letters.count {
                let c=letters[idx];idx+=1
                if c=="$" {math.toggle()}
                else if !math {add(String(c),level)}
                else if c=="}" {return}
                else if c=="{" {read(level,depth+1)}
                else if c=="_" || c=="^" {read(c=="_" ? -1:1,depth+1,one:true)}
                else if c=="\\" {
                    let begin=idx
                    while idx<letters.count && letters[idx].isLetter {idx+=1}
                    let name=String(letters[begin..<idx])
                    if name=="frac" || name=="dfrac" {
                        add("(",level);read(level,depth+1,one:true);add(")⁄(",level);read(level,depth+1,one:true);add(")",level)
                    } else if name=="sqrt" {
                        add("√(",level);read(level,depth+1,one:true);add(")",level)
                    } else if name.isEmpty && idx<letters.count {
                        add(letters[idx]=="," ? " ":String(letters[idx]),level);idx+=1
                    } else {add(greek[name] ?? "\\"+name,level)}
                } else {add(String(c),level)}
                if one {return}
            }
        }
        read(0,0)
        return parts
    }
    @MainActor static func label(_ value:String,font:NSFont,color:NSColor)->NSAttributedString {
        let result=NSMutableAttributedString(string:"")
        for part in parts(value) {
            let f=part.level==0 ? font:NSFontManager.shared.convert(font,toSize:font.pointSize*0.73)
            let offset=font.pointSize*(part.level==1 ? 0.36:part.level == -1 ? -0.2:0)
            result.append(NSAttributedString(string:part.text,attributes:[.font:f,.baselineOffset:offset,.foregroundColor:color]))
        }
        return result
    }
}

struct StudioEquation:View {
    let source:String
    var body:some View {
        Text(AttributedString(StudioMath.label("$"+source+"$",font:NSFont(name:"Times New Roman",size:19) ?? .systemFont(ofSize:18),
                                              color:.labelColor)))
            .textSelection(.enabled)
    }
}
