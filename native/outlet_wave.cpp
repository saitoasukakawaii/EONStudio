// Standalone fixed-step 1D driver. State, convolution and the two-ended
// Newton solve belong to EONCardio1D. A velocity iteration never commits a trial.
#include "outlet_regulation.hpp"
#include <fstream>
#include <iomanip>
#include <iostream>
#include <map>
#include <memory>
#include <set>

namespace {
using namespace eon::cardio1d;
void check(bool ok, const char* message) {
    if(!ok) throw std::invalid_argument(message);
}
struct Drive {
    PortCommand command;
    bool velocity=false;
    double target=0.;
    std::vector<double> times,values,integral;
    size_t right=1;
    // Keep one period for long runs. Integrate all complete periods plus
    // the two fractional ends, without allocating a knot for each heartbeat.
    void repeat(){
        double scale=1e-12;
        for(double v:values)scale=std::max(scale,std::abs(v));
        check(std::abs(values.front()-values.back())<=1e-10*scale,"Periodic wave endpoints differ");
        integral.push_back(0.);
        for(size_t i=1;i<times.size();++i)
            integral.push_back(integral.back()+.5*(values[i]+values[i-1])*(times[i]-times[i-1]));
    }
    double prefix(double t) const {
        if(t<=0.)return 0.;
        if(t>=times.back())return integral.back();
        const auto j=std::upper_bound(times.begin(),times.end(),t)-times.begin();
        const double width=t-times[j-1];
        const double v=std::lerp(values[j-1],values[j],width/(times[j]-times[j-1]));
        return integral[j-1]+.5*width*(values[j-1]+v);
    }
    // Integrate every linear piece, even when a knot falls inside a CFL step.
    double mean(double a,double b) {
        if(!integral.empty()){
            const double period=times.back(),i=std::floor(a/period),j=std::floor(b/period);
            return ((j-i)*integral.back()+prefix(b-j*period)-prefix(a-i*period))/(b-a);
        }
        double total=0.,x=a;
        while(x<b) {
            while(right<times.size() && times[right]<=x) ++right;
            check(right<times.size(),"Wave does not cover integration interval");
            double y=std::min(b,times[right]);
            auto value=[&](double t){
                return std::lerp(values[right-1],values[right],(t-times[right-1])/(times[right]-times[right-1]));
            };
            total+=(value(x)+value(y))*.5*(y-x);
            x=y;
        }
        return total/(b-a);
    }
};
void solve(const YAML::Node& doc) {
    YAML::Node cfg=YAML::Clone(doc["config"]);
    const double duration=doc["duration"].as<double>();
    const int count=doc["steps"].as<int>();
    check(duration>0&&duration<=1800&&count>=1&&count<=10000,"Invalid grid");
    check(cfg["solver"]["couplingConservativeJunctions"].as<bool>(),"Require conservative junctions");
    auto plain=std::make_unique<CoupledNetwork>(cfg);
    const auto ports=plain->ports();
    check(!ports.empty()&&ports.size()<=64&&ports.size()*count<=100000,"Port budget");
    std::map<size_t,Drive> drivers;
    std::set<size_t> used,returns;
    YAML::Node beds(YAML::NodeType::Sequence);
    std::vector<YAML::Node> active;
    const double period=cfg["solver"]["Period"].as<double>(0.);
    int singles=0, paired=0, regulatedSingles=0, adaptive=0, adaptiveY=0, regulatedPairs=0;
    for(const auto& w:doc["waves"]) {
        const auto id=w["node"].as<size_t>();
        auto kind=w["kind"].as<std::string>();
        check(used.insert(id).second,"Duplicate boundary");
        const auto p=w["params"];
        if(p&&p["regulation"]){
            check(kind=="R"||kind=="RC"||kind=="RCR"||kind=="RCRL"||kind=="multiWK"||
                  kind=="singleTree"||kind=="pairedMultiWK"||kind=="pairedTree","Unsupported regulation type");
            auto options=regulation::settings(p["regulation"]);
            if(options.enabled){
                options.interval(period);
                active.emplace_back(w);
                if(kind=="singleTree"){
                    ++regulatedSingles;
                    if(p["tailTolerance"].as<double>(0.)>0.&&p["convolution"].as<std::string>("admittance")=="admittance")
                        ++adaptiveY;
                }
                if(kind=="pairedTree")++regulatedPairs;
            }
        }
        if(kind=="return")continue;
        Drive d{{id,Control::pressure,0.}};
        if(kind=="pressure"||kind=="flow"||kind=="velocity") {
            if(kind!="pressure") d.command.control=Control::outflow;
            d.velocity=kind=="velocity";
            for(const auto& pair:w["samples"]) {
                double x=pair[0].as<double>(),y=pair[1].as<double>();
                check(std::isfinite(y)&&std::isfinite(x)&&(d.times.empty()?x==0:x>d.times.back()),"Invalid wave");
                d.times.push_back(x);d.values.push_back(y);
            }
            check(d.times.size()>=2,"Incomplete wave");
            if(w["repeat"].as<bool>(false)){
                check(duration/d.times.back()<=1000000,"Too many wave periods");
                d.repeat();
            }else check(d.times.back()>=duration,"Incomplete wave");
        } else if(kind=="constant") {
            d.command.value=p["Pout"].as<double>();
        } else if(kind=="R"||kind=="reflection") {
            d.command.value=p["Pout"].as<double>();
            if(kind=="R") d.command.impedance=p["R"].as<double>();
            else {
                // Linear pressure reflection coefficient about user-supplied Z0.
                const double g=p["gamma"].as<double>();
                check(g>=-1&&g<=1,"Invalid reflection coefficient");
                if(g==1.) d.command={id,Control::outflow,0.};
                else d.command.impedance=p["Z0"].as<double>()*(1.+g)/(1.-g);
            }
            if(d.command.impedance>0)d.command.control=Control::impedance;
            check(std::isfinite(d.command.impedance)&&d.command.impedance>=0,"Invalid terminal resistance");
        } else {
            auto bed=YAML::Clone(p);
            bed["artery"]=id;
            bed.remove("regulation");
            if(kind=="RC"||kind=="RCR"||kind=="RCRL") {
                YAML::Node section;
                section["R"]=p["Rd"].as<double>();
                section["C"]=p["C"].as<double>();
                if(kind=="RCRL"){
                    const auto inertia=p["I"].as<double>();
                    check(micro::positive(inertia),"RCRL requires positive inertance");
                    section["I"]=inertia;
                    bed.remove("I");
                }
                bed.remove("Rd");bed.remove("C");
                bed["sections"].push_back(section);
                if(kind=="RC")bed["Rp"]=0.;
                kind="multiWK";
            }
            if(kind=="pairedMultiWK"||kind=="pairedTree") {
                const auto v=w["vein"].as<size_t>();
                check(returns.insert(v).second,"Duplicate venous return");
                bed["vein"]=v;
                if(kind=="pairedMultiWK")kind="multiWK";
            }
            bed["type"]=kind;
            if(kind=="singleTree"){
                ++singles;
                if(p["tailTolerance"].as<double>(0.)>0.)++adaptive;
            }
            if(kind=="pairedTree")++paired;
            beds.push_back(bed);
            continue;
        }
        drivers.emplace(id,std::move(d));
    }
    check(used.size()==ports.size(),"Boundary count mismatch");
    for(const auto& p:ports)check(used.count(p.node),"Missing external port");
    for(const auto& w:doc["waves"])
        check((w["kind"].as<std::string>()=="return")==bool(returns.count(w["node"].as<size_t>())),"Unmatched venous return");
    const auto interval=duration/count;
    double limit=.65*plain->maxDt();
    if(doc["maxDt"]) limit=std::min(limit,doc["maxDt"].as<double>());
    if(!active.empty()){
        limit=std::min(limit,period);
        check(active.size()*std::ceil(duration/period)<=100000,"Regulation log budget exceeded");
    }
    constexpr int maxSteps=6000000;
    check(limit>0&&std::isfinite(limit)&&duration/limit<=maxSteps,"Time step budget exceeded");
    const int split=std::max(1,int(std::ceil(interval/limit-1.e-12)));
    const double h=interval/split;
    const int steps=split*count;
    check(steps<=maxSteps,"Time step budget exceeded");
    // The old paired direct sum remains bit-for-bit stable for its original
    // domain. For longer runs use a checked two-port block convolution.
    const bool compactPairs=paired&&(steps>20000||1LL*paired*steps*steps>500000000);
    const bool compactSingles=adaptive&&(steps>500000||duration>60.);
    if(singles||paired){
        const auto full=singles-(compactSingles?adaptive:0);
        const auto compact=singles-full;
        const auto fast=compactPairs?4*paired:0;
        const auto window=std::min<std::size_t>(steps,micro::compactLagLimit);
        const auto samples=std::bit_ceil(4u*static_cast<unsigned>(steps));
        // All accepted inputs are available when a later kernel grows. One
        // replacement may coexist with its predecessor, never one per beat.
        const auto histories=sizeof(double)*(std::size_t(steps)*(regulatedSingles-adaptiveY)+
            window*adaptiveY+2ULL*paired*(compactPairs?window:steps));
        const auto direct=compactPairs?0:sizeof(micro::Y<double>)*steps*(paired+(regulatedPairs?1ULL:0));
        const auto buffers=3ULL*sizeof(double)*((full+(full&&regulatedSingles?1ULL:0))*steps+
            (compact+fast+(fast&&regulatedPairs?4ULL:compact&&regulatedSingles?1ULL:0))*window);
        const auto shared=(full||fast||compact)?micro::SingleHistory::storageBytes(
            full?steps:std::min<std::size_t>(steps,micro::compactLagLimit+1),0):0;
        const auto scratch=sizeof(micro::Complex)*std::max<std::size_t>(
            (full||(paired&&!compactPairs))?samples*3ULL:0,
            (fast||compact||(regulatedSingles&&adaptive&&steps>32768))?12*micro::compactLagLimit:0);
        check(histories+direct+buffers+shared+scratch<=384ULL*1024*1024&&full*1ULL*samples<=16ULL*1024*1024,
              "Tree history budget exceeded; enable adaptive single-tree history or shorten duration");
    }
    std::unique_ptr<micro::Network> model;
    if(beds.size()) {
        plain.reset();
        cfg["microcirculation"]["beds"]=beds;
        cfg["microcirculation"]["steps"]=steps;
        cfg["microcirculation"]["dt"]=h;
        cfg["microcirculation"]["compactPairs"]=compactPairs;
        cfg["microcirculation"]["compactSingles"]=compactSingles;
        model=std::make_unique<micro::Network>(cfg);
    }
    std::vector<micro::RegulatedBoundary> controls;
    std::ofstream feedback;
    if(!active.empty()){
        controls.reserve(active.size());
        for(const auto& w:active){
            const auto id=w["node"].as<size_t>();
            auto it=std::find_if(ports.begin(),ports.end(),[id](const auto& p){return p.node==id;});
            check(it!=ports.end()&&it->end==End::outlet,"Regulation requires an outlet");
            controls.emplace_back(w,cfg,it-ports.begin(),model.get(),period,steps);
        }
        feedback.exceptions(std::ios::failbit|std::ios::badbit);
        feedback.open("regulation.csv");
        regulation::writeHeader(feedback);
    }
    if (singles) {
        std::ofstream audit("tree-history.csv");
        audit.exceptions(std::ios::badbit|std::ios::failbit);
        audit<<std::setprecision(17)<<"node,convolution,dt_s,steps,retained_lags,tail_dc_ratio\n";
        for(const auto& b:model->treeBeds()) if(const auto* k=b.singleKernelInfo())
            audit<<ports[b.artery].node<<','<<(k->impedance?"impedance":"admittance")<<','
                 <<h<<','<<steps<<','<<k->weights.size()-1<<','<<k->omitted<<'\n';
        audit.close();
    }
    std::ofstream out("ports.csv");
    out.exceptions(std::ios::badbit|std::ios::failbit);
    out<<std::setprecision(17)<<"start_s,end_s,volume_residual_m3";
    for(const auto& p:ports) {
        out<<",n"<<p.node<<"_Pa,n"<<p.node<<"_m3_s";
        out<<",n"<<p.node<<"_m_s";
    }
    out<<'\n';
    auto time=[&](int i){return duration*(double(i)/steps);};
    std::vector<PortCommand> commands;
    for(int i=0;i<count;++i) {
        double residual=0.;
        std::vector<double> pressure(ports.size()),volume(ports.size()),velocity(ports.size());
        for(int l=i*split;l<(i+1)*split;++l) {
            commands.clear();
            for(const auto& port:ports) {
                auto it=drivers.find(port.node);
                if(it==drivers.end())continue;
                auto& d=it->second;
                if(!d.times.empty()) {
                    d.target=d.mean(time(l),time(l+1))*(d.command.control==Control::outflow?axialSign(port.end):1.);
                    if(!d.velocity)d.command.value=d.target;
                }
                commands.push_back(d.command);
            }
            if(plain)check(h<=plain->maxDt(),"CFL exceeded; reduce maxDt");
            for(int iter=0;;++iter) {
                check(iter<=15,"Velocity boundary failed to converge");
                const auto r=model?model->trial(commands):plain->trialStep(h,commands);
                check(r.substeps==1,"Require one fixed CFL step");
                bool done=true;
                size_t k=0;
                for(size_t j=0;j<ports.size();++j) {
                    const auto& p=ports[j];
                    auto it=drivers.find(p.node);
                    if(it==drivers.end()) continue;
                    if(it->second.velocity) {
                        const auto& f=r.ports.at(j).fluxState;
                        const double u=f.outflow/f.area,diff=it->second.target-u;
                        if(std::abs(diff)>1.e-10) {
                            commands[k].value=f.outflow+diff*f.area*(1.-u/f.waveSpeed);done=false;
                        }
                        it->second.command.value=f.outflow;
                    }
                    ++k;
                }
                if(!done)continue;
                for(size_t j=0;j<ports.size();++j) {
                    const auto& a=r.ports.at(j);
                    check(a.node==ports[j].node,"Port order changed");
                    pressure[j]+=a.meanPressure*h;
                    volume[j]+=axialSign(ports[j].end)*a.outwardVolume;
                    velocity[j]+=axialSign(ports[j].end)*a.fluxState.outflow/a.fluxState.area*h;
                }
                residual+=r.volumeResidual;
                if(model)model->commit();else plain->commit();
                for(auto& c:controls){
                    auto it=drivers.find(c.node);
                    c.accept(model.get(),it==drivers.end()?nullptr:&it->second.command,r,l,steps,h,feedback);
                }
                break;
            }
        }
        out<<time(i*split)<<','<<time((i+1)*split)<<','<<residual;
        for(size_t j=0;j<ports.size();++j) {
            out<<','<<pressure[j]/interval<<','<<volume[j]/interval;
            out<<','<<velocity[j]/interval;
        }
        out<<'\n';
    }
    out.close();
    if(feedback.is_open())feedback.close();
}
}
int main() try {
    solve(YAML::LoadFile("waves.json"));
    return 0;
} catch(const std::exception& e) {
    std::cerr<<e.what()<<'\n';
    return 2;
}
