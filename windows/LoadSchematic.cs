using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace EONStudio;

// Draw a bounded preview only. The solver retains the full tree and every WK mode.
internal sealed class LoadSchematic : FrameworkElement
{
    static Brush Paint(string value){
        var b=(SolidColorBrush)new BrushConverter().ConvertFromString(value)!;
        b.Freeze();return b;
    }
    static readonly Brush Artery=Paint("#D04C65"),Vein=Paint("#2770C5"),Purple=Paint("#7955C6"),
        Ink=Paint("#213B59"),Muted=Paint("#526987"),Line=Paint("#DCE5F0"),Blue=Paint("#2363DF"),
        Tint=Paint("#EFF5FF"),Soft=Paint("#F7F9FD"),Teal=Paint("#087F79");
    static readonly Typeface Face=new("Segoe UI, Microsoft YaHei UI");
    static readonly Typeface Strong=new(Face.FontFamily,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
    readonly List<(Rect Bounds,int Index)> targets=[];
    string kind="";
    JsonObject data=new();
    int selected;
    public Action<int>? Choose;
    internal int HiddenCount {get;private set;}
    internal int LeafRows {get;private set;}
    internal IEnumerable<int> VisibleRows=>targets.Select(t=>t.Index);
    public void Update(string model,JsonObject values,int index){
        kind=model;data=values;selected=index;InvalidateVisual();
    }
    int Hit(Point point){
        foreach(var (bounds,index) in targets)if(bounds.Contains(point))return index;
        return -1;
    }
    protected override void OnMouseMove(MouseEventArgs e){
        base.OnMouseMove(e);Cursor=Hit(e.GetPosition(this))>=0?Cursors.Hand:Cursors.Arrow;
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){
        base.OnMouseLeftButtonDown(e);
        int index=Hit(e.GetPosition(this));
        if(index>=0){e.Handled=true;Choose?.Invoke(index);}
    }
    static void Wire(DrawingContext d,Brush color,double x,double y,double u,double v,double thickness=1.7){
        var pen=new Pen(color,thickness){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        d.DrawLine(pen,new Point(x,y),new Point(u,v));
    }
    void Label(DrawingContext d,string text,double x,double y,Brush color,double size=13,bool bold=false){
        var t=new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
            bold?Strong:Face,size,color,VisualTreeHelper.GetDpi(this).PixelsPerDip);
        d.DrawText(t,new Point(x-t.Width/2,y-t.Height/2));
    }
    static void Port(DrawingContext d,double x,double y,Brush color){
        d.DrawEllipse(Brushes.White,new Pen(color,3),new Point(x,y),6,6);
    }
    static void Dots(DrawingContext d,double x,double y){
        for(int j=-1;j<=1;j++)d.DrawEllipse(Muted,null,new Point(x+7*j,y),1.8,1.8);
    }
    double V(string key)=>TreeModel.Value(data[key]);
    protected override void OnRender(DrawingContext d){
        base.OnRender(d);
        targets.Clear();HiddenCount=LeafRows=0;
        if(kind==""||ActualWidth<1||ActualHeight<1)return;
        d.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        if(data["sections"] is JsonArray sections)DrawWK(d,sections);
        else DrawTree(d);
    }

    void DrawTree(DrawingContext d){
        bool pair=kind=="pairedTree";
        double root=V("root"),cut=V("cutoff"),expo=V("expo"),asym=V("asym");
        double a=Math.Pow(1+Math.Pow(asym,expo/2),-1/expo),b=a*Math.Sqrt(asym);
        bool strict=data["strictMinimum"]!.GetValue<bool>();
        double w=ActualWidth,h=ActualHeight,mid=h/2;
        int depth=h>=305?3:2;
        bool leafR=!pair&&V("leafR")>0;
        double start=28,stop=pair?w/2-24:w-(leafR?130:91),step=(stop-start)/(depth+1);
        double Width(double r)=>Math.Clamp(10*Math.Sqrt(r/root),1.6,10);
        void Branch(int level,double r,double y,double height){
            double bend=step*.65;
            double x=start+step*level+(level==0?0:bend),u=start+step*(level+1);
            Wire(d,Artery,x,y,u,y,Width(r));
            if(pair)Wire(d,Vein,w-x,y,w-u,y,Width(r));
            bool splits=r>cut&&(!strict||r*b>=cut);
            if(!splits||level==depth){
                LeafRows++;
                double right=pair?w-u:w-33,center=(u+right-(leafR?40:0))/2;
                if(splits){
                    HiddenCount++;
                    Wire(d,Artery,u,y,center-15,y,2.3);
                    Dots(d,center,y);
                    Wire(d,pair?Vein:Teal,center+15,y,right,y,2.3);
                }else Wire(d,pair?Purple:Teal,u,y,right,y,2.3);
                if(!pair){
                    if(leafR)Resistor(d,right-21,y,Teal);
                    d.DrawEllipse(Teal,null,new Point(right,y),4.2,4.2);
                }
                return;
            }
            foreach(int sign in new[]{-1,1}){
                double child=r*(sign<0?a:b),next=y+sign*height/4;
                // Leave a horizontal run between bifurcations.
                void Arm(double origin,double dx,Brush color){
                    var curve=new StreamGeometry();
                    using(var g=curve.Open()){
                        g.BeginFigure(new Point(origin,y),false,false);
                        g.BezierTo(new Point(origin+dx*.55,y),new Point(origin+dx*.45,next),new Point(origin+dx,next),true,true);
                    }
                    d.DrawGeometry(null,new Pen(color,Width(child)),curve);
                }
                Arm(u,bend,Artery);if(pair)Arm(w-u,-bend,Vein);
                Branch(level+1,child,next,height/2);
            }
        }
        Label(d,"动脉出口",48,14,Artery,13,true);
        Label(d,pair?"静脉入口":"远端压力",w-48,14,pair?Vein:Teal,13,true);
        Branch(0,root,mid,Math.Max(40,h-90));
        Port(d,start,mid,Artery);
        if(pair)Port(d,w-start,mid,Vein);
        Label(d,$"根半径  {root*1000:G4} mm",w*.23,h-16,Ink,12,true);
        Label(d,$"截断半径  {cut*1e6:G4} μm",w*.73,h-16,Ink,12,true);
        if(HiddenCount>0)Label(d,"···  省略更细分支",w/2,14,Muted,12);
    }

    static void Resistor(DrawingContext d,double x,double y,Brush color){
        d.DrawRoundedRectangle(Brushes.White,new Pen(color,1.6),new Rect(x-13,y-5,26,10),1,1);
    }
    static void Capacitor(DrawingContext d,double x,double y,Brush color){
        d.DrawRectangle(Brushes.White,null,new Rect(x-4,y-3,8,6));
        for(int k=-1;k<=1;k+=2)Wire(d,color,x+4*k,y-8,x+4*k,y+8,2);
    }
    static void Inertance(DrawingContext d,double x,double y,Brush color){
        d.DrawRectangle(Brushes.White,null,new Rect(x-16,y-2,32,5));
        var coil=new StreamGeometry();
        using(var g=coil.Open()){
            g.BeginFigure(new Point(x-16,y),false,false);
            for(int i=-1;i<=2;i++)g.ArcTo(new Point(x+i*8,y),new Size(4,6),0,false,SweepDirection.Clockwise,true,true);
        }
        d.DrawGeometry(null,new Pen(color,1.6),coil);
    }
    static void Circuit(DrawingContext d,double x,double y,bool parallel,bool hasI,Brush color){
        Wire(d,color,x-76,y,x-56,y);Wire(d,color,x+56,y,x+76,y);
        foreach(int sign in new[]{-1,1}){
            double side=x+56*sign;
            Wire(d,color,side,y-15,side,y+15);
            d.DrawEllipse(color,null,new Point(side,y),2.8,2.8);
            Wire(d,color,x-56,y+15*sign,x+56,y+15*sign);
        }
        Capacitor(d,x,y-15,color);
        Resistor(d,x+(parallel||!hasI?0:-24),y+15,color);
        if(parallel)Wire(d,color,x-56,y,x+56,y);
        if(hasI)Inertance(d,x+(parallel?0:23),y+(parallel?0:15),color);
    }
    // Each paired mode sees wa*Qa + wv*Qv. Its pressure contributes to
    // both ports via the same weights, not via a bank of parallel vessels.
    void DrawWK(DrawingContext d,JsonArray sections){
        double w=ActualWidth,h=ActualHeight;
        bool pair=kind=="pairedMultiWK";
        bool compact=h<335;
        double top=pair?(compact?88:108):65,gap=compact?17:22,row=compact?46:60;
        var shown=new SortedSet<int>{0,selected,sections.Count-1};
        int Gaps()=>shown.Zip(shown.Skip(1),(i,j)=>j-i>1).Count(skip=>skip);
        double Need()=>top+Gaps()*gap+shown.Count*row;
        // Fill around the active branch, retaining both ends and charging
        // each discontinuity for the space occupied by its omission label.
        for(int k=1;k<sections.Count&&Need()+row-gap<=h;k++){
            foreach(int index in new[]{selected+k,selected-k}){
                if(index<0||index>=sections.Count||!shown.Add(index))continue;
                if(Need()>h)shown.Remove(index);
            }
        }
        HiddenCount=sections.Count-shown.Count;
        double scale=Math.Min(1,Math.Min(w/405,h/Need()));
        d.PushTransform(new ScaleTransform(scale,scale));
        w/=scale;h/=scale;double m=w/2;
        if(compact)d.PushTransform(new ScaleTransform(1,.86));
        double y=39;
        Wire(d,Artery,25,y,m,y,2);Wire(d,pair?Vein:Teal,m,y,w-25,y,2);
        Port(d,25,y,Artery);Port(d,w-25,y,pair?Vein:Teal);
        Label(d,"动脉出口",36,12,Artery,12,true);
        Label(d,pair?"静脉入口":"远端压力",w-36,12,pair?Vein:Teal,12,true);
        void Series(double x,string text,Brush color,bool source){
            if(source){
                var path=new StreamGeometry();
                using(var g=path.Open()){
                    g.BeginFigure(new Point(x-13,y),true,true);
                    g.PolyLineTo([new Point(x,y-10),new Point(x+13,y),new Point(x,y+10)],true,true);
                }
                d.DrawGeometry(Brushes.White,new Pen(color,1.6),path);
            }else Resistor(d,x,y,color);
            Label(d,text,x,y-25,color,12,true);
        }
        Series(w*.21,"Rp",Artery,false);
        if(pair){
            Series(w*.79,"Rv",Vein,false);
            Series(w*.355,"Σ wa·p",Purple,true);Series(w*.645,"Σ wv·p",Purple,true);
            d.DrawEllipse(Ink,null,new Point(m,y),3,3);
            Wire(d,Ink,m,y,m,56);Wire(d,Ink,m-10,56,m+10,56);
            Wire(d,Ink,m-10,62,m+10,62);Wire(d,Ink,m,62,m,77);
            for(int i=0;i<3;i++)Wire(d,Ink,m-10+3*i,77+4*i,m+10-3*i,77+4*i);
            Label(d,"Ctotal",m+36,62,Ink,12,true);
        }else Series(m,"Σ p",Purple,true);
        if(compact)d.Pop();
        Wire(d,Line,0,top-7,w,top-7,1);
        double stride=Math.Min(78,(h-top-Gaps()*gap)/shown.Count);
        int prev=-1;
        foreach(int i in shown){
            if(i>prev+1){
                Label(d,$"···    省略 {i-prev-1} 条支路    ···",m,top+gap/2,Muted,12);
                top+=gap;
            }
            var section=sections[i]!;
            bool active=selected==i,parallel=section["parallel"]?.GetValue<bool>()==true;
            bool inertia=TreeModel.Value(section["I"])>0;
            double cy=top+stride/2;
            var rect=new Rect(1,top+2,w-2,stride-4);
            d.DrawRoundedRectangle(active?Tint:Soft,new Pen(active?Blue:Line,1),rect,7,7);
            targets.Add((new Rect(rect.X*scale,rect.Y*scale,rect.Width*scale,rect.Height*scale),i));
            Label(d,$"支路 {i+1}",w*.115,cy,active?Blue:Ink,13,true);
            if(compact)d.PushTransform(new ScaleTransform(.9,.76,w*.435,cy));
            Circuit(d,w*.435,cy,parallel,inertia,active?Blue:Purple);
            if(compact)d.Pop();
            Label(d,parallel?"C ∥ R ∥ I":inertia?"C ∥ (R + I)":"C ∥ R",w*.81,cy-(pair?10:0),Ink,13,true);
            if(pair){
                string Weight(string key)=>TreeModel.Value(section[key]).ToString("G3",CultureInfo.InvariantCulture);
                Label(d,$"wa {Weight("wa")}   wv {Weight("wv")}",w*.81,cy+10,Muted,11);
            }
            prev=i;top+=stride;
        }
        d.Pop();
    }
}
