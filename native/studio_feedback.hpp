#pragma once
#include "studio_bed.hpp"
#include "regulation/RegulationConfig.hpp"
#include <eoncardiocoupling/cardio0d_adapter.hpp>
#include <set>

namespace eon::cardio::coupling {
namespace slow = eon::cardio1d::regulation;

// Own the slow state outside the nonlinear solver. Only committed windows
// reach accept(), never Newton trials, rejected steps or coarse estimates.
class StudioFeedback {
    static constexpr double scale=pa_per_mmhg/m3_per_ml;
    struct Outlet {
        std::size_t model,port,junction,venous;
        slow::Controller controller;
        double initial,current;
        std::string branch;
        std::vector<double> original;
        bool tree;
        std::vector<StudioBed::Sample> history;
        double pressure=0.,volume=0.,mean_p=0.,mean_q=0.;
        std::uint64_t cycle=0;
        bool sample(double start,double end,double flow,const Vector& pressures){
            const double p=pressures.at(junction);
            if(tree)history.push_back({end-start,{p,venous==junction?0.:pressures.at(venous)}});
            const auto period=controller.period();
            // Matched controls only integrate the measured signals. They have
            // no active controller and never retain or rebuild a tree kernel.
            const auto boundary=(cycle+1.)*period;
            const bool complete=controller.parameters().enabled?controller.observe(start,end,flow,p):
                (end>=boundary-16.*std::numeric_limits<double>::epsilon()*boundary);
            if(!complete){
                pressure+=p*(end-start);volume+=flow*(end-start);
                return false;
            }
            ++cycle;
            const double t=std::clamp(boundary,start,end);
            mean_p=(pressure+p*(t-start))/period;
            mean_q=(volume+flow*(t-start))/period;
            pressure=p*(end-t);volume=flow*(end-t);
            return true;
        }
        void publish(Model& target){
            const auto& b=controller.beat();
            if(!b.updated)return;
            if(auto* bed=dynamic_cast<StudioBed*>(&target)){
                bed->publish(b.applied,b.resistanceRatio(),original,history);
                current=bed->resistance();
            }else{
                // RCR keeps Rp, C, stored volume and its downstream network.
                const double rd=original.at(1)*b.resistanceRatio();
                dynamic_cast<Cardio0DAdapter&>(target).studio_resistance(branch,rd);
                current=(original.at(0)+rd)*scale;
            }
            if(!cq::positive(current))throw TrialFailure("Bad regulation resistance");
            controller.resetPressureSlope();
        }
    };
    std::vector<Outlet> outlets_;
    std::ofstream log_,hemo_,cardiac_;
    std::vector<std::size_t> heart_domains_;
    bool monitor_=false;
    static void require(bool ok,const char* message){
        if(!ok)throw std::invalid_argument(message);
    }
    void monitor_heart(Coupler& c,const YAML::Node& domains,double period,double beats,const std::filesystem::path& out){
        std::vector<std::string> labels;
        // Resolve names against the native Config. Expanded RCR branches and
        // algebraic port nodes are not chamber or valve measurements.
        for(std::size_t m=0;m<domains.size();++m){
            auto* z=dynamic_cast<Cardio0DAdapter*>(c.models_[m].get());
            if(!z)continue;
            const auto modules=domains[m]["config"]["modules"];
            bool cardiac=false;
            for(const auto& block:modules)if(block["type"].as<std::string>()=="Chamber")cardiac=true;
            if(!cardiac)continue;
            auto& clock=z->studio_cardiac_;
            clock.period=period;
            heart_domains_.push_back(m);
            for(const auto& block:modules){
                const auto type=block["type"].as<std::string>();
                if(type!="Chamber"&&type!="C"&&type!="Valve")continue;
                const auto id=block["name"].as<std::string>();
                require(id.find_first_of(",\r\n")==std::string::npos,"Invalid cardiac label");
                auto add=[&](const auto& objects,char kind){
                    const auto it=std::find_if(objects.begin(),objects.end(),[&](const auto& obj){return obj.name==id;});
                    require(it!=objects.end(),"Missing 0D measurement");
                    labels.push_back("d"+std::to_string(m)+"_0d_"+id+"_"+kind);
                    clock.signals.push_back({std::size_t(it-objects.begin()),kind});
                };
                if(type=="Valve")add(z->cfg_.branches,'q');
                else {add(z->cfg_.nodes,'p');add(z->cfg_.nodes,'v');}
            }
        }
        if(labels.empty())return;
        require(labels.size()*beats<=2000000,"Too many regulated 0D samples");
        cardiac_.exceptions(std::ios::failbit|std::ios::badbit);
        cardiac_.open(out/"regulation_cardiac.csv");
        cardiac_<<std::setprecision(17)<<"time_s,cycle";
        for(const auto& label:labels)cardiac_<<','<<label;
        cardiac_<<'\n';
    }
    void write_heart(const Coupler& c,std::uint64_t cycle,double time){
        if(heart_domains_.empty())return;
        cardiac_<<time<<','<<cycle;
        for(auto m:heart_domains_){
            const auto& clock=dynamic_cast<const Cardio0DAdapter&>(c.model(m)).studio_cardiac_;
            require(clock.cycle==cycle,"0D and 1D beat times disagree");
            for(const auto& signal:clock.signals){
                const double mean=signal.last*(signal.kind=='p'?pa_per_mmhg:m3_per_ml);
                require(std::isfinite(mean),"Nonfinite 0D beat");
                cardiac_<<','<<mean;
            }
        }
        cardiac_<<'\n';
    }
    // Direct coupling to the upstream end of an R/RCR in a dynamic 0D
    // circuit. A shared pressure node would have an ambiguous net flux.
    static std::vector<double> resistors(const YAML::Node& d,std::size_t port,const std::string& name,
                                         const std::string& kind){
        auto from=d["ports"][port].as<std::string>();
        std::size_t count=0;
        std::vector<double> result;
        for(const auto& m:d["config"]["modules"]){
            if(!m["from"]||!m["to"])continue;
            if(m["from"].as<std::string>()==from||m["to"].as<std::string>()==from)++count;
            if(m["name"].as<std::string>()!=name)continue;
            require(m["type"].as<std::string>()==kind&&m["from"].as<std::string>()==from,
                    "Incorrect regulated 0D branch direction");
            if(kind=="R")result={0.,m["R"].as<double>()};
            if(kind=="RCR")result={m["Rp"].as<double>(),m["Rd"].as<double>()};
        }
        require(count==1&&result.size()==2&&result[0]>=0.&&cq::positive(result[1]),
                "Regulation requires a dedicated R or RCR at the 1D outlet");
        return result;
    }
public:
    StudioFeedback(Coupler& c,const YAML::Node& ds,const YAML::Node& s,
                   const YAML::Node& doc,const std::filesystem::path& out){
        monitor_=bool(doc["outlet_monitors"]);
        require(!monitor_||!doc["regulation"],"Conflicting regulation and control observation");
        const auto records=doc[monitor_?"outlet_monitors":"regulation"];
        if(!records)return;
        require(records.IsSequence()&&records.size()<=64,"Invalid regulation list");
        if(!records.size())return;
        const double period=60./s["hr"].as<double>();
        const double beats=s["periodic"]?s["periodic"]["max_cycles"].as<double>():
            std::ceil(s["duration_s"].as<double>()/period);
        require(cq::positive(period)&&s["macro_dt_s"].as<double>()<=period&&beats*records.size()<=100000,
                "Regulation requires dt <= cardiac period and <= 100000 outlet beats");
        std::set<std::size_t> used;
        std::set<std::string> names;
        for(const auto& r:records){
            const auto m=r["model"].as<std::size_t>(),p=r["port"].as<std::size_t>();
            const auto j=c.port_to_junction_.at(m).at(p);
            const auto& junction=c.junctions_.at(j);
            const auto name=r["name"].as<std::string>(),kind=r["kind"].as<std::string>();
            require(j+1==r["node"].as<std::size_t>()&&junction.ports.size()==2&&used.insert(j).second&&
                    names.insert(name).second&&ds[m]["ports"][p].as<std::string>()==junction.name,
                    "Duplicate, mismatched or shared regulation junction");
            const auto peer=junction.ports[junction.ports.front().model==m?1:0];
            const auto vessel=ds[peer.model];
            require(vessel["dimension"].as<std::string>()=="1d","Regulation must face a 1D vessel");
            const auto n=vessel["ports"][peer.port].as<std::size_t>();
            bool outlet=false;
            for(const auto& v:vessel["config"]["network"])
                if(v["tn"].as<std::size_t>()==n&&v["outletType"].as<std::string>("")=="external")outlet=true;
            require(outlet,"Regulation must face the distal end of a 1D vessel");
            const auto params=slow::settings(r["parameters"]);
            require(params.enabled!=monitor_,"Incorrect control or regulation flag");
            std::vector<double> original;
            double initial=0.,dc=0.;
            std::size_t venous=j;
            bool tree=false;
            std::string branch;
            if(auto* bed=dynamic_cast<StudioBed*>(c.models_.at(m).get())){
                const auto cfg=ds[m]["config"];
                require(!p&&cfg["name"].as<std::string>()==name&&cfg["type"].as<std::string>()==kind,
                        "Incorrect regulation bed or arterial port");
                if(!monitor_)bed->start_regulation(original);
                initial=bed->resistance();dc=bed->initial_flow();tree=!monitor_&&bed->tracks_tree();
                if(bed->port_count()==2)venous=c.port_to_junction_[m].at(1);
            }else{
                require(ds[m]["dimension"].as<std::string>()=="0d","Unknown regulation target");
                original=resistors(ds[m],p,name,kind);
                branch=kind=="RCR"?name+".out":name;
                initial=(original[0]+original[1])*scale;
            }
            require(cq::positive(initial),"Invalid initial DC resistance");
            outlets_.push_back({m,p,j,venous,slow::Controller(params,period,dc),initial,initial,
                                branch,std::move(original),tree,{}});
        }
        monitor_heart(c,ds,period,beats,out);
        if(!monitor_){
            log_.exceptions(std::ios::failbit|std::ios::badbit);
            log_.open(out/"regulation.csv");slow::writeHeader(log_);
        }
        hemo_.exceptions(std::ios::failbit|std::ios::badbit);
        hemo_.open(out/"regulation_hemodynamics.csv");
        hemo_<<std::setprecision(17)<<"time_s,node,cycle,accepted_s,mean_pressure_pa,mean_flow_m3_s\n";
    }
    bool active()const{return !outlets_.empty();}
    void accept(Coupler& c,const StepReport& r){
        for(auto& a:outlets_){
            const auto m=a.model,p=a.port;
            double start=r.start_s,v=r.inward_volume_m3.at(m).at(p);
            bool done=false;
            if(!r.studio_mid_pressure.empty()){
                const double first=r.studio_mid_volume.at(m).at(p);
                done=a.sample(start,r.studio_mid_s,first/(r.studio_mid_s-start),r.studio_mid_pressure);
                start=r.studio_mid_s;v-=first;
            }
            done=a.sample(start,r.end_s,v/(r.end_s-start),r.pressure_pa)||done;
            if(!done)continue;
            if(&a==&outlets_.front())write_heart(c,a.cycle,a.cycle*a.controller.period());
            if(!monitor_){
                a.publish(*c.models_[m]);
                slow::writeBeat(log_,a.junction+1,a.controller,a.current,a.initial);
            }
            hemo_<<a.cycle*a.controller.period()<<','<<a.junction+1<<','<<a.cycle<<','<<r.end_s<<','
                 <<a.mean_p<<','<<a.mean_q<<'\n';
        }
    }
    void finish(){
        if(active()){
            if(!monitor_)log_.close();
            if(!heart_domains_.empty())cardiac_.close();
            hemo_.close();
        }
    }
};
} // namespace eon::cardio::coupling
