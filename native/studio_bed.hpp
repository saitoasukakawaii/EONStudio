#pragma once
#include "studio_history.hpp"
#include <array>
#include <filesystem>
#include <fstream>
#include <iomanip>

namespace eon::cardio::coupling {
class StudioBed final : public Model {
public:
    struct Sample {double h; cq::Pair pressure;};
private:
    using Pair=cq::Pair;
    using Weight=cq::Weight;
    using WK=cq::PairedWK;
    // Small fixed jobs avoid constructing a long spectral expansion.
    // Keep the original samples until the first real change of interval.
    struct Short {
        std::shared_ptr<const cq::Tree> tree;
        std::shared_ptr<const std::vector<Weight>> weights;
        std::vector<Pair> pressure;
        double dc;
    };
    std::optional<Short> direct_;
    std::optional<cq::History> history_;
    std::optional<WK> wk_;
    std::optional<cq::Load> load_;
    std::optional<cq::Geometry> geometry_;
    cq::Transfer form_=cq::Transfer::paired;
    bool single_=false;
    double nominal_=0.,resistance_=0.,external_=0.;
    double dt_,initial_pc_=0.,inventory_=0.,clock_=0.;
    Pair base_,flow_{};
    Weight wk_y(double h,bool rebuild=false)const{
        const auto& w=*wk_;
        if(!rebuild&&h==w.h)return w.y;
        Weight z{w.rp+h/w.ct,h/w.ct,w.rv+h/w.ct};
        for(const auto& [s,b]:w.modes){
            double k=s.affine(h).first;
            z=z+Weight{k*b.a*b.a,k*b.a*b.v,k*b.v*b.v};
        }
        const double det=z.aa*z.vv-z.av*z.av;
        if(!cq::positive(det))throw TrialFailure("Singular variable WK");
        return {z.vv/det,-z.av/det,z.aa/det};
    }
    bool short_step(double h)const{
        return direct_&&std::abs(h-dt_)<=128*std::numeric_limits<double>::epsilon()*std::max(dt_,clock_)&&
            direct_->pressure.size()<direct_->weights->size();
    }
    void convert(){
        history_.emplace(*direct_->tree,base_,dt_);
        for(auto p:direct_->pressure)history_->advance(dt_,p);
        direct_.reset();
    }
public:
    StudioBed(const YAML::Node& b, const YAML::Node& s) {
        const auto ctl=s["periodic"];
        const auto phases=ctl?ctl["phases"].as<unsigned>():1u;
        const auto cycles=ctl?ctl["max_cycles"].as<unsigned>():1u;
        const double interval=ctl?60./s["hr"].as<double>()/phases:s["duration_s"].as<double>();
        const double windows=std::ceil(interval/s["macro_dt_s"].as<double>());
        const double count=windows*phases*cycles;
        if(!(windows>=1 && count>=1 && count<=200000))throw std::invalid_argument("Invalid bed grid");
        dt_=interval/windows;
        const auto kind=b["type"].as<std::string>();
        single_=kind!="pairedMultiWK"&&kind!="pairedTree";
        base_={kind=="R"?0.:b["Pa0"].as<double>(),b[single_?"Pout":"Pv0"].as<double>()};
        if(!std::isfinite(base_.a)||!std::isfinite(base_.v))throw std::invalid_argument("Invalid bed pressure");
        nominal_=s["adaptive"]?dt_/4:dt_;
        if(kind=="pairedMultiWK"){
            if(b["sections"].size()>64)throw std::invalid_argument("Too many bed modes");
            wk_.emplace(b,dt_);
            initial_pc_=wk_->pc;
            resistance_=wk_->rp+wk_->rv;
            for(const auto& [section,w]:wk_->modes)
                if(!section.parallel)resistance_+=section.R*(w.a-w.v)*(w.a-w.v);
        }else if(kind=="pairedTree"||kind=="singleTree"){
            YAML::Node cfg;
            cfg["blood"]["rho"]=s["rho"].as<double>();
            cfg["blood"]["mu"]=s["mu"].as<double>();
            geometry_=cq::geometry(cfg,b);
            auto tree=std::make_shared<cq::Tree>(*geometry_);
            if(single_){
                auto mode=b["convolution"].as<std::string>("admittance");
                if(mode!="admittance"&&mode!="impedance")throw std::invalid_argument("Unknown CQ form");
                form_=mode=="admittance"?cq::Transfer::admittance:cq::Transfer::impedance;
                resistance_=tree->impedance(0.).real();
            }else resistance_=1./tree->paired(0.).aa.real();
            if(!single_&&!s["adaptive"]&&count<=std::min(2048.,18./std::sqrt(dt_))){
                auto w=std::make_shared<const std::vector<Weight>>(cq::weights(*tree,true,dt_,std::size_t(count)));
                direct_=Short{tree,w,{},tree->paired(0.).aa.real()};
            }else history_.emplace(*tree,base_,nominal_,form_);
        }else if(kind=="R"||kind=="RC"||kind=="RCR"||kind=="RCRL"||kind=="multiWK"){
            const double rp=kind=="R"?b["R"].as<double>():kind=="RC"?0.:b["Rp"].as<double>();
            if(!std::isfinite(rp)||rp<0.)throw std::invalid_argument("Invalid proximal resistance");
            load_=cq::Load{0,rp,base_.v,{}};
            resistance_=rp;
            auto add=[&](double r,double c,double inertia){
                cq::Section section{r,c,inertia};
                section.affine(dt_);load_->sections.push_back(section);resistance_+=r;
            };
            if(kind=="multiWK"){
                if(!b["sections"].IsSequence()||!b["sections"].size()||b["sections"].size()>64)
                    throw std::invalid_argument("Invalid single WK sections");
                for(const auto& v:b["sections"])add(v["R"].as<double>(),v["C"].as<double>(),v["I"].as<double>(0.));
            }else if(kind!="R"){
                const double inertia=kind=="RCRL"?b["I"].as<double>():0.;
                if(kind=="RCRL"&&!cq::positive(inertia))throw std::invalid_argument("Invalid RCRL inertance");
                add(b["Rd"].as<double>(),b["C"].as<double>(),inertia);
            }
            for(auto& v:load_->sections){v.q=(base_.a-base_.v)/resistance_;v.p=v.R*v.q;}
        }else throw std::invalid_argument("Unknown vascular bed");
        if(!cq::positive(resistance_))throw std::invalid_argument("Invalid bed resistance");
    }
    std::size_t port_count()const noexcept override{return single_?1:2;}
    std::unique_ptr<Model> clone()const override{return std::make_unique<StudioBed>(*this);}
    double storage_change_m3()const{return inventory_;}
    double other_external_inward_m3()const{return external_;}
    double resistance()const{return resistance_;}
    double initial_flow()const{return load_&&load_->sections.empty()?0.:(base_.a-base_.v)/resistance_;}
    bool tracks_tree()const{return geometry_.has_value();}
    void start_regulation(std::vector<double>& reference){
        if(wk_){
            for(auto& [section,w]:wk_->modes)reference.push_back(section.R);
            if(!(resistance_>wk_->rp+wk_->rv))throw std::invalid_argument("Regulation needs a distal DC mode");
        }else if(load_){
            if(load_->sections.empty())reference.push_back(load_->Rp);
            for(auto& section:load_->sections)reference.push_back(section.R);
        }
    }
    void publish(double radius,double ratio,const std::vector<double>& original,const std::vector<Sample>& accepted){
        if(wk_){
            auto& w=*wk_;
            resistance_=w.rp+w.rv;
            for(std::size_t i=0;i<w.modes.size();++i){
                auto& [s,b]=w.modes[i];
                if(!s.parallel&&b.a!=b.v){
                    s.R=original.at(i)*ratio;
                    resistance_+=s.R*(b.a-b.v)*(b.a-b.v);
                }
            }
            w.y=wk_y(w.h,true);w.refresh();
        }else if(load_){
            if(load_->sections.empty())load_->Rp=original.at(0)*ratio;
            resistance_=load_->Rp;
            for(std::size_t i=0;i<load_->sections.size();++i){
                auto& s=load_->sections[i];
                s.R=original.at(i)*ratio;resistance_+=s.R;
            }
        }else{
            auto tree=std::make_shared<cq::Tree>(geometry_.value(),std::nullopt,radius);
            resistance_=single_?tree->impedance(0.).real():1./tree->paired(0.).aa.real();
            if(direct_){
                direct_->tree=tree;
                direct_->dc=1./resistance_;
                direct_->weights=std::make_shared<const std::vector<Weight>>(
                    cq::weights(*tree,true,dt_,direct_->weights->size()));
            }else{
                cq::History next(*tree,base_,nominal_,form_);
                if(!next.inherit(*history_))
                    for(const auto& sample:accepted)next.advance(sample.h,sample.pressure);
                history_=std::move(next);
            }
        }
        if(!cq::positive(resistance_))throw TrialFailure("Invalid regulated resistance");
    }
    Matrix volume_jacobian(double,double h,const PressureWaveform& wave)const override{
        if(wave.kind!=Waveform::held||(direct_&&!short_step(h)))return {};
        if(load_)return {{h/load_->command(0,h).impedance}};
        const auto y=wk_?wk_y(h):direct_?direct_->weights->front():history_->admittance(h);
        if(single_)return {{h*y.aa}};
        return {{h*y.aa,h*y.av},{h*y.av,h*y.vv}};
    }
    Vector advance(double t,double h,const Vector& pressure)override{
        if(t!=clock_||!cq::positive(h)||!(t+h>t))throw TrialFailure("Invalid bed time");
        const Pair p{pressure.at(0),single_?base_.v:pressure.at(1)};
        if(direct_&&!short_step(h))convert();
        if(load_){
            const auto cmd=load_->command(0,h);
            flow_={(p.a-cmd.value)/cmd.impedance,0.};
            for(auto& v:load_->sections)v.advance(h,flow_.a);
        }else if(wk_){
            auto& w=*wk_;
            w.y=wk_y(h);w.h=h;w.refresh();
            flow_={w.intercept.a+w.y.aa*p.a+w.y.av*p.v,w.intercept.v+w.y.av*p.a+w.y.vv*p.v};
            w.advance(flow_);inventory_=w.ct*(w.pc-initial_pc_);
        }else{
            if(direct_){
                auto& d=*direct_;
                d.pressure.push_back(p);
                const double steady=d.dc*(base_.a-base_.v);
                flow_={steady,-steady};
                for(std::size_t k=0;k<d.pressure.size();++k){
                    const auto u=d.pressure[d.pressure.size()-1-k];
                    const auto& y=(*d.weights)[k];
                    flow_.a+=y.aa*(u.a-base_.a)+y.av*(u.v-base_.v);
                    flow_.v+=y.av*(u.a-base_.a)+y.vv*(u.v-base_.v);
                }
            }else flow_=history_->advance(h,p);
            if(!single_)inventory_+=h*(flow_.a+flow_.v);
        }
        // A fixed distal pressure defines an open boundary. Its impedance
        // and internal storage are outside the closed-circuit inventory.
        if(single_)external_-=h*flow_.a;
        if(!std::isfinite(flow_.a)||!std::isfinite(flow_.v)||!std::isfinite(inventory_))throw TrialFailure("Invalid bed state");
        clock_=t+h;
        if(single_)return {h*flow_.a};
        return {h*flow_.a,h*flow_.v};
    }
    template<class F> void observe(F put)const{
        put("arterial_in","flow_m3_s",flow_.a);
        if(single_){
            if(load_){
                unsigned i=0;
                for(const auto& section:load_->sections){
                    auto key="section"+std::to_string(++i);
                    put(key+"_p","pressure_pa",section.p);
                    put(key+"_q","flow_m3_s",section.q);
                }
            }
            return;
        }
        put("venous_in","flow_m3_s",flow_.v);
        put("delta_v","volume_m3",inventory_);
        if(const auto& wk=wk_){
            put("pc","pressure_pa",wk->pc);
            unsigned k=0;
            for(const auto& m:wk->modes){
                const auto name="mode"+std::to_string(++k);
                put(name+"_p","pressure_pa",m.section.p);
                put(name+"_q","flow_m3_s",m.section.q);
            }
        }
    }
};

// A trial of width h is compared with two half steps in Coupler.
// Accepted intervals lie on the nominal window's dyadic grid. Always
// reach the requested observation time, including after a retry.
class StudioStepper {
    AdaptiveOptions a_;
    bool enabled_=false;
    int ticks_=32;
    std::ofstream trace_;
    std::size_t count_=0;
public:
    StudioStepper(const YAML::Node& settings,const std::filesystem::path& out){
        const auto node=settings["adaptive"];
        if(!node)return;
        enabled_=true;
        a_.pressure_abs_pa=node["pressure_abs_pa"].as<double>();
        a_.volume_abs_m3=node["volume_abs_m3"].as<double>();
        a_.pressure_rel=a_.volume_rel=node["relative"].as<double>();
        a_.max_retries=5;
        trace_.exceptions(std::ios::failbit|std::ios::badbit);
        trace_.open(out/"adaptive.csv");
        trace_<<std::setprecision(17)<<"t0_s,t1_s,dt_s,estimated_error,rejected_steps,newton_iterations\n";
    }
    StepReport step(Coupler& c,double stop,double nominal,const Options& o){
        const double left=stop-c.time_s();
        if(!enabled_)return c.step_with_retry(left,std::min(left,1e-9),o,18);
        if(++count_>200000)throw TrialFailure("Adaptive step budget");
        const double unit=nominal/32;
        const auto remaining=std::lround(left/unit);
        if(remaining<1||remaining>32)throw TrialFailure("Adaptive window misalignment");
        int ticks=ticks_;
        while(ticks>remaining)ticks/=2;
        const double h=ticks==remaining?left:unit*ticks;
        auto report=c.step_adaptive(h,h/ticks,o,a_);
        const auto width=report.end_s-report.start_s;
        const int used=int(std::lround(width/unit));
        if(used<1||used>ticks||report.end_s>stop)throw TrialFailure("Adaptive clock mismatch");
        ticks_=std::min(32,used*(report.estimated_interface_error<.25?2:1));
        trace_<<report.start_s<<','<<report.end_s<<','<<width<<','<<report.estimated_interface_error
              <<','<<report.rejected_steps<<','<<report.newton_iterations<<'\n';
        return report;
    }
    void finish(){if(enabled_)trace_.close();}
};
} // namespace eon::cardio::coupling
