using System.Text.Json.Nodes;

namespace EONStudio;

// These are explanations of the constitutive laws. Parameter discovery and
// validation remain the responsibility of the solver catalog, never this table.
internal sealed record ModuleEquations(string Summary,string Notes,params string[] Lines)
{
    public string CopyText=>string.Join(Environment.NewLine,Lines.Select(line=>"$"+line+"$"));
    const string Drop=@"\Delta P=P_{in}-P_{out}";
    const string Branch="ΔP 为入口减出口压力（mmHg），Q 从 in 向 out 为正（mL/s）。";
    const string Storage=@"\frac{dV}{dt}=Q_{in}-Q_{out}";
    const string Elastic=@"P-P_{ext}=\frac{V-V_0}{C}";
    const string Area=@"\frac{\partial A}{\partial t}+\frac{\partial Q}{\partial x}=0";
    const string Flux=@"\frac{\partial Q}{\partial t}+\frac{\partial (Q^2/A)}{\partial x}+\frac{A}{\rho}\frac{\partial P}{\partial x}=F";
    const string Wall=@"P-P_{ext}-P_d=\beta(\sqrt{A/A_0}-1)";
    const string Stiffness=@"A_0=\pi R_0^2,\quad \beta=\frac{Eh_0}{(1-\sigma^2)R_0}";
    const string Vessel="A 为截面积（m²），Q 为轴向流量（m³/s），P 为管内压力（Pa）。ρ 为血液密度，F 为黏性摩擦项，σ 为泊松比。";
    const string Hill=@"H(s)=\frac{1}{[1+(\tau_1/s)^{m_1}][1+(s/\tau_2)^{m_2}]}";
    const string Activation=@"E(t)=E_p+E_a\,a(t)";
    const string Viscous=@"P-P_{ext}=E(t)(V-V_0)+(S+Slope\,P)\frac{dV}{dt}";

    internal static ModuleEquations? For(string type,JsonObject? values=null)
    {
        if(TreeModel.Trees[type] is JsonObject preset){values??=preset;type=TreeModel.Kind;}
        string kind=ZeroModels.Extended(type)?type[2..]:type;
        values??=Project.Entry(type)?["defaults"] as JsonObject;
        bool On(string key)=>values?[key] is JsonValue v&&TreeModel.Value(v)>0;
        if(kind.StartsWith("Chamber_",StringComparison.Ordinal))return Heart(kind[8..]);
        if(BoundarySignal.IsSource(type))return Boundary(type,values);
        if(kind==TerminalBoundary.Kind)return new("单个血管出口的 Windkessel 或结构树负载。",
            "首式给出心动周期，HR 的单位为次/分。开启调节后每拍推进相对半径 a，仅在指定间隔且超过阈值时刷新负载。末式为 Windkessel 远端阻力缩放，结构树直接重算频域响应。",
            @"T=\frac{60}{HR}",@"a_{k+1}=a_k+(1-e^{-T/\tau})(a_*-a_k)",@"R_d=R_{d0}a^{-4}");
        if(kind is "R" or "RL" or "Valve" or "RC" or "RCL" or "RLC"){
            bool storage=kind is "RC" or "RCL" or "RLC";
            string law=@"\Delta P=RQ"+(On("K")?@"+KQ|Q|":"")+(On("L")?@"+L\frac{dQ}{dt}":"");
            string losses="R 为线性阻力，K 为二次损失系数，L 为惯性。取零的附加项省略。";
            if(storage)return new("入口顺应性与下游支路联立求解。",Branch+"入口压力满足下方容积关系，支路流量 Q 等于流出量。"+losses,
                law,Drop,@"P_{in}-P_{ext}=\frac{V-V_0}{C}",Storage);
            if(kind=="Valve")return new("只允许正向流动。",Branch+"第一式适用于开启时。流量降至零且压差不为正时关闭。有惯性时，逆压差下仍可暂时维持正向流动。"+losses,
                law,Drop,@"Q\geq 0");
            return new(kind=="R"?"压差由阻力损失决定。":"惯性使流量变化滞后于压差变化。",Branch+losses,law,Drop);
        }
        return kind switch {
            "Junction" or "Net"=>new("节点不储存血液，各支路共用节点压力。",
                "流入量与外加流量之和等于流出量，单位为 mL/s。无外部流量源时 Qsrc 为零。P_pa 仅是耦合求解的压力初猜。",
                @"\sum Q_{in}+Q_{src}=\sum Q_{out}",@"P_i=P_{node}"),
            "Ground"=>new("提供零表压参考。","表压为零，流量由所连接的支路决定。可用作顺应性 ref 端的压力参考。",@"P_{ref}=0"),
            "Pressure"=>new("指定节点的压力值。","P 为设定表压（mmHg）。双击可改为时变压力边界。",@"P(t)=P_0"),
            "C"=>new(On("beta")?"顺应性随跨壁压力指数衰减。":"跨壁压力决定储血容积。",
                "跨壁压力 Ptm 等于管内压减去外压与 ref 参考压力。ref 未连接时取零。V、V₀ 分别为当前和零跨壁压容积（mL），C 的单位为 mL/mmHg。"+
                (On("beta")?"β 为衰减系数（1/mmHg），对数真数必须为正。":"β 为零时采用线性关系。"),
                On("beta")?@"P_{tm}=-\frac{1}{\beta}\ln(1-\frac{\beta(V-V_0)}{C})":@"P_{tm}=\frac{V-V_0}{C}",
                @"P_{tm}=P-P_{ext}-P_{ref}",Storage),
            "RCR"=>new("近端阻力、储血腔与远端阻力构成三元模型。",
                "中间腔压力 Pc 随净流入变化。Rp、Rd 分别为近端和远端阻力，C 为顺应性。Vinit 决定初始腔压。压力用 mmHg，流量用 mL/s。",
                @"C\frac{dP_c}{dt}=Q_{in}-Q_{out}",@"Q_{in}=\frac{P_{in}-P_c}{R_p},\quad Q_{out}=\frac{P_c-P_{out}}{R_d}",
                @"P_c=P_{ext}+\frac{V-V_0}{C}"),
            "Chamber"=>Heart(values?["activation"]?.ToString()??"liang_ventricle"),
            "Orifice"=>new("单向孔口按正压差的平方根通流。",Branch+"CQ 为流量系数。压差为零或反向时，流量为零。",
                @"Q=C_Q\sqrt{\mathrm{max}(\Delta P,0)}",Drop),
            "Leaflet"=>new("瓣叶开度决定有效流量系数。",Branch+"θ 为瓣叶角度，参考角 ref_deg 与限位角以度输入，计算使用弧度。平方比值 g 表示开口比例。瓣叶未闭合时允许短暂反流。末式为未触及限位时的角加速度，Q⁺ 为正向流量部分。",
                @"Q=C_Q g\,\mathrm{sgn}(\Delta P)\sqrt{|\Delta P|}",@"g=(\frac{1-\cos\theta}{1-\cos\theta_{ref}})^2",
                @"\omega=\frac{d\theta}{dt},\quad Q^+=\mathrm{max}(Q,0)",
                @"\frac{d\omega}{dt}=(K_p\Delta P+K_bQ)\cos\theta-K_f\omega-K_vQ^+\sin(2\theta)"),
            "MynardValve"=>new("瓣口面积由连续开度 ζ 决定。",
                "ζ 在 0 到 1 之间。ΔP 为入口减出口压力，先换算到 dyn/cm²。面积 A 用 cm²，长度 ℓ 用 cm，密度 ρ 用 g/cm³。面积为零时 Q 为零。开度变化的两式分别用于正压差和负压差。",
                @"A=A_{min}+(A_{max}-A_{min})\zeta", @"\frac{dQ}{dt}=\frac{A\Delta P}{\rho\ell}-\frac{Q|Q|}{2A\ell}",
                @"\frac{d\zeta}{dt}=K_{vo}\Delta P(1-\zeta),\quad \Delta P\geq 0",
                @"\frac{d\zeta}{dt}=K_{vc}\Delta P\zeta,\quad \Delta P<0"),
            "MynardHeart"=>new("四个心腔通过心包压与室间隔相互作用。",
                "VΣ 为四腔容积加额外容积 Vextra（mL）。Vpc0 为心包参考容积，Φ 为容积尺度，Kpc 决定压力尺度（mmHg）。心腔压力还受对侧腔压和流量影响，见 Mynard 心腔。",
                @"P_{pc}=K_{pc}\exp(\frac{V_\Sigma-V_{pc0}}{\Phi})", @"V_\Sigma=V_{extra}+\sum_i V_i"),
            "Diaphragm"=>new("房室间隔运动改变心房与心室容积。",
                "x 是间隔位移（m），u 是速度，A 是面积（m²）。压差为心室减心房压力（Pa）。Ea、Ev 代表两腔瞬时弹性。扫掠流量（mL/s）从心房扣除并加到心室。",
                @"m\frac{du}{dt}=F-K_fu-K_ex", @"F=K_{sta}E_a-K_{stv}E_v+A(P_v-P_a)",@"u=\frac{dx}{dt},\quad Q_{sweep}=10^6Au"),
            "Bed"=>new("入口跨壁压力调节末梢血管床的流导。",Branch+"Pzf 为零流阈值。R₀ 为参考跨壁压 Ptm0 下的阻力。流导最低为零，流导为正时允许反流。",
                @"Q=G\Delta P",@"G=\frac{\mathrm{max}(P_{in}-P_{ext}-P_{zf},0)}{R_0(P_{tm0}-P_{zf})}",Drop),
            "CoronaryLayer"=>new("心肌内压力作用于冠脉两级储血腔。",
                "i 为动脉侧或静脉侧，Pim 为心肌内压力。Vᵢ₀ 为该侧参考容积，Ptmᵢ 为参考跨壁压。两腔依次通过 R1、Rm、R2 连接。",
                @"P_i=P_{im}+P_{tm,i}+\frac{V_i-V_{i0}}{C_i}",Storage),
            "Cuff"=>new("袖带按充气、保压、放气三个阶段加载。",
                "u 是从充气开始计的时间，首式适用于充气阶段。随后保持峰值再线性放气。默认气囊模型中，非零指令压力下按受压段加权容积变化 ΔV（mL）修正表压（mmHg），结果下限为零。air_ml 为零时直接使用指令压力，卸压后为零。",
                @"P_{cmd}=P_{peak}\frac{u}{t_{inflate}}",@"P_{cuff}=\mathrm{max}(0,P_{cmd}+(760+P_{cmd})\frac{\Delta V}{V_{air}-\Delta V})"),
            "CuffSegment"=>new("袖带压力通过组织传递到受压血管段。",
                "η 为传递系数 transmission，r 为 V/V₀。默认血管壁的两式分别描述压瘪和扩张。a、b 的单位为 1/mmHg。两侧各分配一半初始阻力，并随容积变化。",
                @"P_{tm}=P-P_{ext}-\eta P_{cuff}",@"r=\exp(aP_{tm}),\quad P_{tm}\leq 0",
                @"r=1+\frac{a}{b}(1-e^{-bP_{tm}}),\quad P_{tm}>0",@"R_{side}=\frac{R}{2}(\frac{V_{init}}{V})^2",Storage),
            "BC_pairedTree"=>new("两端压力共同决定结构树的动静脉流量。",
                "i、j 分别取动脉端 a 或静脉端 v，流入负载为正。Y 为两端口导纳，时域核 W 将各端相对初压的变化转换为流量增量。q₀ 为初压对应的稳态流量。末式为等时间步下的历史卷积。",
                @"q_i(s)=\sum_j Y_{ij}(s)P_j(s)",@"q_i^n=q_{i0}+\sum_{k=0}^{n}\sum_j W_{ij}^k(P_j^{n-k}-P_{j0})"),
            "BC_pairedMultiWK"=>new("动静脉端共享总顺应性与多条储能支路。",
                "两端均以流入负载为正，Pc 为公共压力。i 代表动脉端或静脉端，端阻分别为 Rp、Rv。第 j 条支路的流量由权重 wa、wv 投影，支路压力按相同权重叠加到两端。压力用 Pa，流量用 m³/s。",
                @"C_{total}\frac{dP_c}{dt}=q_a+q_v",@"Q_j=w_{aj}q_a+w_{vj}q_v",@"P_i=P_c+R_iq_i+\sum_j w_{ij}p_j"),
            "Vessel1D" or "TaperedVessel1D"=>new(kind=="Vessel1D"?"等径动脉的弹性管壁随压力扩张。":"参考半径沿轴向从近端过渡到远端。",
                Vessel+" A₀ 为参考截面积，Pd 为参考压力。E 与 h₀ 分别为管壁杨氏模量和厚度。",
                kind=="Vessel1D"?Wall:@"R_0(x)=R_p+(R_d-R_p)\frac{x}{L}",kind=="Vessel1D"?Stiffness:Wall,
                kind=="Vessel1D"?@"\Delta x=L/M":Stiffness,Area,Flux),
            "Vein1D"=>new("静脉在负跨壁压力下可发生塌陷。",Vessel+" r 是截面积比，K 为静脉壁刚度，Pinit 是初压。A₀ 对应零跨壁压。",
                @"P-P_{ext}=K(r^{10}-r^{-3/2})",@"r=\frac{A}{A_0},\quad K=\frac{E}{12(1-\sigma^2)}(\frac{h_0}{R_0})^3",Area,Flux),
            TreeModel.Kind=>new((values?["config"]?["network"] is JsonArray segments?$"{segments.Count} 段血管分别":"各血管段")+"满足质量与动量守恒，分叉和汇聚处流量平衡。",
                Vessel+" 前两式为一维血流的连续形式。无额外源项时，节点流入与流出相等。各段管壁、几何与端口负载由树内设置决定，外接边界优先。双击血管树可逐段查看与修改。",
                Area,Flux,@"\sum Q_{in}=\sum Q_{out}",@"Q=Au"),
            _=>null
        };
    }

    static ModuleEquations Boundary(string type,JsonObject? data)
    {
        var signal=data?["unit"]==null?BoundarySignal.Default(type):BoundarySignal.Read(type,data);
        var (symbol,description)=type switch {
            "BC_pressure"=>("P","指定端口压力。"),
            "BC_flow"=>("Q","指定边界流量，0D 中正值表示向回路注入。"),
            _=>("u","指定 1D 端口的截面平均速度，流量等于速度乘以截面积。")
        };
        string law=signal.Value!=null?symbol+"(t)="+symbol+"_0":symbol+"(t)=f(t)";
        List<string> lines=[law];
        string note=signal.Value!=null?"当前采用常值。双击可切换为周期波形。":
            "f 由输入的时间与采样值按"+BoundarySignal.Methods[signal.Method]+"生成。T 为波形周期，时间以秒计。";
        if(signal.Value==null){
            lines.Add("f(t+T)=f(t)");
            if(signal.Method=="linear"){
                lines.Add(@"f(t)=(1-\lambda)y_i+\lambda\,y_{i+1}");
                lines.Add(@"\lambda=\frac{t-t_i}{t_{i+1}-t_i}");
                note+=" yᵢ 为采样值，λ 为相邻采样时间之间的相对位置。";
            }else if(signal.Method=="quadratic"){
                lines.Add(@"f(t)=\sum_{j=0}^2 y_j\prod_{k\neq j}\frac{t-t_k}{t_j-t_k}");
                note+=" 每段取三个相邻样本做二次插值，j 与 k 为这三个点的局部编号。";
            }else if(signal.Method=="spline"){
                lines.Add(@"f_i(t)=a_i+b_i s+c_i s^2+d_i s^3,\quad s=t-t_i");
                lines.Add(@"f''(0)=f''(T)=0");
                note+=" 各段在内部节点的函数值、一阶与二阶导数连续，两端二阶导数为零。";
            }else if(signal.Method=="fourier"){
                note+=$" N 为谐波阶数，当前取 {signal.Order}。";
                lines.Add(@"f(t)=a_0+\sum_{k=1}^N(a_k\cos(k\omega t)+b_k\sin(k\omega t))");
                lines.Add(@"\omega=2\pi/T");
            }
        }
        if(type=="BC_velocity")lines.Add("Q=Au");
        return new(description,note+" 当前单位为 "+signal.Unit+"。",lines.ToArray());
    }

    static ModuleEquations Heart(string activation)
    {
        const string volume="V 是心腔容积，V₀ 是零压容积（mL）。a(t) 是激活函数，Ep 与 Ea 是被动弹性与主动弹性增量（mmHg/mL）。";
        const string hill="s 是自激活开始的周期内时间。双 Hill 函数 H 在 s 为零时取零，并按周期内峰值归一化。";
        const string viscosity="S 与 Slope 分别决定黏性阻力的常数项和压力相关项。";
        const string norm=@"a(t)=H(s)/H_{max}";
        return activation switch {
            "mynard"=>new("Mynard 心腔与对侧心腔及心包联立求压。",
                volume+hill+" j 为对侧同类心腔，Es 为间隔弹性，q 为净流出量，qv 为同侧心室净流出量。μ 为 muAV 经压力单位转换后的系数。Ppc 为四腔心模块给出的心包压力。",
                Activation,Hill,norm,@"E_s=\kappa_i E_i+\kappa_j E_j",@"E_*=\frac{E_i E_s}{E_i+E_s}-\mu q_v",
                @"P_i=P_{pc}+E_*[(V_i-V_0)(1-K_s q_i)+P_j/E_s]"),
            "two_hill"=>new("双 Hill 激活控制心腔弹性。",volume+hill+viscosity,Activation,Hill,norm,Viscous),
            "mixed_cosine" or "cosine_exp"=>new("主动线性压力与被动指数压力按激活程度混合。",
                "v 为相对零压容积的增量（mL）。Ees 为收缩末弹性，A 与 B 决定被动压力曲线。"+
                (activation=="cosine_exp"?"余弦上升至 transition 时刻，此后按时间常数 τ 指数衰减。":"激活按余弦曲线上升和回落。"),
                @"P=P_{ext}+aP_a+(1-a)P_p",@"v=V-V_0,\quad P_a=E_{es}v",@"P_p=A(e^{Bv}-1)"),
            "cosine"=>new("余弦脉冲控制心腔收缩和舒张。",
                volume+viscosity+"s 从 start 起计，先按 rise 上升，再按 fall 回落，其余时间激活为零。未设 Pactive 时该项为零。",
                Activation,@"a_{rise}=\frac{1-\cos(\pi s/t_{rise})}{2}",@"a_{fall}=\frac{1+\cos(\pi(s-t_{rise})/t_{fall})}{2}",
                Viscous+@"+P_{active}a(t)"),
            "liang_atrium"=>new("Liang 心房激活按余弦脉冲变化。",
                volume+viscosity+"s 从心房激活起点计时，ta 为半脉宽。脉冲外的激活为零。T 为心动周期，时间单位为秒。",
                Activation,Viscous,@"a(t)=\frac{1-\cos(\pi s/t_a)}{2},\quad 0\leq s<2t_a",
                @"t_a=0.6t_v,\quad t_v=0.714(-0.33T^2+0.69T+0.029)"),
            _=>new("Liang 心室激活包含收缩期与指数舒张期。",
                volume+viscosity+"x 是本周期内时间，T 为心动周期，tv 为收缩期时长，τ 为舒张时间常数。前一段用于 x ≤ tv，后一段用于 x > tv，时间单位为秒。",
                Activation,Viscous,@"t_v=0.714(-0.33T^2+0.69T+0.029)",
                @"a_1=\frac{1-\cos(\pi x/t_v)}{2}+e^{-(T-t_v)/\tau}\cos(\frac{\pi x}{2t_v})",@"a_2=e^{-(x-t_v)/\tau}")
        };
    }
}
