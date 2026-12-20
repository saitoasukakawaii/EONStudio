// Standalone fixed-step 1D driver. State, convolution and the two-ended
// Newton solve belong to EONCardio1D. A velocity iteration never commits a trial.
#include <eoncardio1d/Microcirculation.hpp>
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
    std::vector<double> times,values;
    size_t right=1;
    // Integrate every linear piece, even when a knot falls inside a CFL step.
    double mean(double a,double b) {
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
    check(duration>0&&duration<=60&&count>=1&&count<=10000,"Invalid grid");
    check(cfg["solver"]["couplingConservativeJunctions"].as<bool>(),"Require conservative junctions");
    auto plain=std::make_unique<CoupledNetwork>(cfg);
    const auto ports=plain->ports();
    check(!ports.empty()&&ports.size()<=64&&ports.size()*count<=100000,"Port budget");
    std::map<size_t,Drive> drivers;
    std::set<size_t> used,returns;
    YAML::Node beds(YAML::NodeType::Sequence);
    int trees=0;
    for(const auto& w:doc["waves"]) {
        const auto id=w["node"].as<size_t>();
        auto kind=w["kind"].as<std::string>();
        check(used.insert(id).second,"Duplicate boundary");
        if(kind=="return")continue;
        const auto p=w["params"];
        Drive d{{id,Control::pressure,0.}};
        if(kind=="pressure"||kind=="flow"||kind=="velocity") {
            if(kind!="pressure") d.command.control=Control::outflow;
            d.velocity=kind=="velocity";
            for(const auto& pair:w["samples"]) {
                double x=pair[0].as<double>(),y=pair[1].as<double>();
                check(std::isfinite(y)&&std::isfinite(x)&&(d.times.empty()?x==0:x>d.times.back()),"Invalid wave");
                d.times.push_back(x);d.values.push_back(y);
            }
            check(d.times.size()>=2&&d.times.back()>=duration,"Incomplete wave");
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
            if(kind=="RC"||kind=="RCR") {
                YAML::Node section;
                section["R"]=p["Rd"].as<double>();
                section["C"]=p["C"].as<double>();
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
            if(kind=="singleTree"||kind=="pairedTree")++trees;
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
    check(limit>0&&std::isfinite(limit)&&duration/limit<=500000,"Time step budget exceeded");
    const int split=std::max(1,int(std::ceil(interval/limit-1.e-12)));
    const double h=interval/split;
    const int steps=split*count;
    check(steps<=500000,"Time step budget exceeded");
    check(!trees||(steps<=20000&&1LL*trees*steps*steps<=500000000),"Tree history budget exceeded; shorten duration or use multiWK");
    std::unique_ptr<micro::Network> model;
    if(beds.size()) {
        plain.reset();
        cfg["microcirculation"]["beds"]=beds;
        cfg["microcirculation"]["steps"]=steps;
        cfg["microcirculation"]["dt"]=h;
        model=std::make_unique<micro::Network>(cfg);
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
}
}
int main() try {
    solve(YAML::LoadFile("waves.json"));
    return 0;
} catch(const std::exception& e) {
    std::cerr<<e.what()<<'\n';
    return 2;
}
