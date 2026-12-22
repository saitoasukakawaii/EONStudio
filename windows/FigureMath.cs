using SkiaSharp;

namespace EONStudio;

// An inline formula is data, never executable markup. Each box uses a text baseline.
internal sealed class FigureMath : IDisposable
{
    internal sealed record Box(float Width,float Up,float Down,Action<SKCanvas,SKPaint,float,float> Draw)
    {
        public float Height=>Up+Down;
        public void Center(SKCanvas canvas,SKPaint paint,float x,float y,float room)
        {
            if(room<=0||Width<=0)return;
            canvas.Save();
            try{
                canvas.Translate(x,y);
                if(Width>room)canvas.Scale(room/Width);
                Draw(canvas,paint,-Width/2,(Up-Down)/2);
            }finally{canvas.Restore();}
        }
    }

    readonly Dictionary<(string,float),SKFont> fonts=[];
    readonly Dictionary<string,SKTypeface> faces=[];
    readonly Dictionary<(string,float),Box> labels=[];
    readonly string family;
    public FigureMath(string family)=>this.family=family;
    public void Dispose()
    {
        foreach(var f in fonts.Values)f.Dispose();
        foreach(var f in faces.Values)f.Dispose();
        fonts.Clear();faces.Clear();labels.Clear();
    }

    SKFont Font(string name,float size)
    {
        if(fonts.TryGetValue((name,size),out var font))return font;
        if(!faces.TryGetValue(name,out var face))faces[name]=face=SKTypeface.FromFamilyName(name);
        return fonts[(name,size)]=new SKFont(face,size){Subpixel=true};
    }

    Box Text(string value,float size,bool math=false)
    {
        var font=Font(math?"Cambria Math":family,size);
        if(!font.ContainsGlyphs(value))font=Font("Microsoft YaHei UI",size);
        var width=font.MeasureText(value,out var bounds);
        return new(Math.Max(bounds.Right,width),Math.Max(.78f*size,-bounds.Top),Math.Max(.22f*size,bounds.Bottom),
            (c,p,x,y)=>c.DrawText(value,x,y,SKTextAlign.Left,font,p));
    }

    static Box Row(List<Box> boxes)
    {
        if(boxes.Count==0)throw new FormatException("缺少公式内容");
        if(boxes.Count==1)return boxes[0];
        return new(boxes.Sum(b=>b.Width),boxes.Max(b=>b.Up),boxes.Max(b=>b.Down),(c,p,x,y)=>{
            foreach(var b in boxes){b.Draw(c,p,x,y);x+=b.Width;}
        });
    }

    static Box Scripts(Box body,Box? upper,Box? lower,float size)
    {
        float up=Math.Max(size*.51f,body.Up*.75f)+(upper?.Down??0)*.45f;
        float down=Math.Max(size*.28f,body.Down*.8f)+(lower?.Up??0)*.12f;
        if(upper!=null&&lower!=null)down=Math.Max(down,upper.Down+lower.Up+size*.12f-up);
        return new(body.Width+Math.Max(upper?.Width??0,lower?.Width??0)+size*.08f,
            upper==null?body.Up:Math.Max(body.Up,up+upper.Up),
            lower==null?body.Down:Math.Max(body.Down,down+lower.Down),(c,p,x,y)=>{
                body.Draw(c,p,x,y);
                float start=x+body.Width+size*.04f;
                upper?.Draw(c,p,start,y-up);
                lower?.Draw(c,p,start,y+down);
            });
    }

    static Box Fraction(Box top,Box bottom,float size)
    {
        float width=Math.Max(top.Width,bottom.Width)+size*.35f,mid=-.25f*size,gap=size*.16f;
        return new(width,top.Height+gap-mid,bottom.Height+gap+mid,(c,p,x,y)=>{
            top.Draw(c,p,x+(width-top.Width)/2,y+mid-gap-top.Down);
            bottom.Draw(c,p,x+(width-bottom.Width)/2,y+mid+gap+bottom.Up);
            p.StrokeWidth=Math.Max(.9f,size*.055f);
            c.DrawLine(x,y+mid,x+width,y+mid,p);
        });
    }

    static Box Root(Box body,float size)
    {
        float stem=.67f*size,top=body.Up+size*.12f;
        return new(stem+body.Width+size*.12f,top+.05f*size,body.Down,(c,p,x,y)=>{
            p.StrokeWidth=Math.Max(.9f,size*.055f);
            float h=y+body.Down;
            c.DrawLine(x,y-size*.12f,x+stem*.21f,y-size*.24f,p);
            c.DrawLine(x+stem*.21f,y-size*.24f,x+stem*.49f,h,p);
            c.DrawLine(x+stem*.49f,h,x+stem*.91f,y-top,p);
            c.DrawLine(x+stem*.91f,y-top,x+stem+body.Width+size*.07f,y-top,p);
            body.Draw(c,p,x+stem,y);
        });
    }

    public static bool HasFormula(string text)=>text.Contains('$');
    public Box Layout(string source,float size,out string? issue)
    {
        issue=null;
        if(labels.TryGetValue((source,size),out var cached))return cached;
        if(labels.Count>=128)labels.Clear();
        Box box;
        try{
            if(!HasFormula(source))box=Text(source,size);
            else{
                if(source.Length>512)throw new FormatException("公式标签最多 512 个字符");
                var parts=source.Split('$');
                if(parts.Length%2==0)throw new FormatException("公式两端都要有 $");
                List<Box> row=[];
                for(int i=0;i<parts.Length;i++){
                    if(i%2!=0)row.Add(new Parser(this,parts[i]).Read(size));
                    else if(parts[i].Length!=0)row.Add(Text(parts[i],size));
                }
                box=Row(row);
            }
        }catch(FormatException ex){
            issue=ex.Message+"，暂按原文显示";
            return Text(source,size);
        }
        labels[(source,size)]=box;
        return box;
    }

    static readonly Dictionary<string,string> symbols=new(StringComparer.Ordinal){
        ["alpha"]="α",["beta"]="β",["gamma"]="γ",["delta"]="δ",["epsilon"]="ε",["varepsilon"]="ϵ",
        ["zeta"]="ζ",["eta"]="η",["theta"]="θ",["iota"]="ι",["kappa"]="κ",["lambda"]="λ",
        ["mu"]="μ",["nu"]="ν",["xi"]="ξ",["omicron"]="ο",["pi"]="π",["rho"]="ρ",["sigma"]="σ",
        ["tau"]="τ",["upsilon"]="υ",["phi"]="φ",["varphi"]="ϕ",["chi"]="χ",["psi"]="ψ",["omega"]="ω",
        ["Gamma"]="Γ",["Delta"]="Δ",["Theta"]="Θ",["Lambda"]="Λ",["Xi"]="Ξ",["Pi"]="Π",
        ["Sigma"]="Σ",["Phi"]="Φ",["Psi"]="Ψ",["Omega"]="Ω",["partial"]="∂",["nabla"]="∇",
        ["ell"]="ℓ",["infty"]="∞",["pm"]="±",["mp"]="∓",["times"]="×",["cdot"]="·",["div"]="÷",
        ["le"]="≤",["ge"]="≥",["leq"]="≤",["geq"]="≥",["neq"]="≠",["approx"]="≈",["propto"]="∝",
        ["int"]="∫",["sum"]="∑",["prod"]="∏",["to"]="→",["rightarrow"]="→",["degree"]="°",
        ["sin"]="sin",["cos"]="cos",["tan"]="tan",["exp"]="exp",["log"]="log",["ln"]="ln",
        ["quad"]="    ",[","]=" ",["%"]="%",["_"]="_",["{"]="{",["}"]="}"
    };

    sealed class Parser(FigureMath owner,string source)
    {
        int at;
        public Box Read(float size)
        {
            var value=Sequence(size,0);
            if(at!=source.Length)throw new FormatException("多余的 }");
            return value;
        }
        Box Sequence(float size,int depth)
        {
            List<Box> list=[];
            while(at<source.Length&&source[at]!='}'){
                var atom=Atom(size,depth);
                Box? up=null,down=null;
                while(at<source.Length&&source[at] is '^' or '_'){
                    bool upper=source[at++]=='^';
                    if(upper?up!=null:down!=null)throw new FormatException("上下标重复，请使用花括号分组");
                    var script=Atom(Math.Max(6,size*.7f),depth+1);
                    if(upper)up=script;else down=script;
                }
                list.Add(up==null&&down==null?atom:Scripts(atom,up,down,size));
            }
            return Row(list);
        }
        void Expect(char ch)
        {
            if(at>=source.Length||source[at]!=ch)throw new FormatException("请检查公式的花括号");
            at++;
        }
        Box Group(float size,int depth)
        {
            Expect('{');
            var col=Sequence(size,depth+1);
            Expect('}');
            return col;
        }
        Box Atom(float size,int depth)
        {
            if(depth>12)throw new FormatException("公式嵌套过深");
            if(at>=source.Length||source[at] is '}' or '_' or '^')throw new FormatException("缺少公式项");
            if(source[at]=='{')return Group(size,depth);
            if(source[at]!='\\'){
                int start=at++;
                if(char.IsSurrogatePair(source,start))at++;
                return owner.Text(source[start..at],size,true);
            }
            int pos=++at;
            while(at<source.Length&&char.IsAsciiLetter(source[at]))at++;
            if(at==pos&&at<source.Length)at++;
            var command=source[pos..at];
            switch(command){
                case "frac":case "dfrac":
                    float f=Math.Max(7,size*.87f);
                    return Fraction(Group(f,depth),Group(f,depth),size);
                case "sqrt":return Root(Group(size,depth),size);
                case "mathrm":case "text":
                    Expect('{');int start=at;
                    while(at<source.Length&&source[at]!='}')at++;
                    string text=source[start..at];Expect('}');
                    return owner.Text(text,size,command=="mathrm");
                default:
                    if(symbols.TryGetValue(command,out var s))return owner.Text(s,size,true);
                    throw new FormatException("暂不支持 \\"+command);
            }
        }
    }
}
