#pragma once
#include "studio_history.hpp"
#include <filesystem>
#include <fstream>
#include <iomanip>

namespace eon::cardio::coupling {
class StudioBed final : public Model {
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
    double dt_,initial_pc_=0.,inventory_=0.,clock_=0.;
    Pair base_,flow_{};
    Weight wk_y(double h)const{
        const auto& w=*wk_;
        if(h==w.h)return w.y;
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
        base_={b["Pa0"].as<double>(),b["Pv0"].as<double>()};
        if(kind=="pairedMultiWK"){
            if(b["sections"].size()>64)throw std::invalid_argument("Too many bed modes");
            wk_.emplace(b,dt_);
            initial_pc_=wk_->pc;
        }else if(kind=="pairedTree"){
            YAML::Node cfg;
            cfg["blood"]["rho"]=s["rho"].as<double>();
            cfg["blood"]["mu"]=s["mu"].as<double>();
            auto tree=std::make_shared<cq::Tree>(cq::geometry(cfg,b));
            if(!s["adaptive"]&&count<=std::min(2048.,18./std::sqrt(dt_))){
                auto w=std::make_shared<const std::vector<Weight>>(cq::weights(*tree,true,dt_,std::size_t(count)));
                direct_=Short{tree,w,{},tree->paired(0.).aa.real()};
            }else history_.emplace(*tree,base_,s["adaptive"]?dt_/4:dt_);
        }else throw std::invalid_argument("Unknown paired bed");
    }
    std::size_t port_count()const noexcept override{return 2;}
    std::unique_ptr<Model> clone()const override{return std::make_unique<StudioBed>(*this);}
    double storage_change_m3()const{return inventory_;}
    Matrix volume_jacobian(double,double h,const PressureWaveform& wave)const override{
        if(wave.kind!=Waveform::held||(direct_&&!short_step(h)))return {};
        const auto y=wk_?wk_y(h):direct_?direct_->weights->front():history_->admittance(h);
        return {{h*y.aa,h*y.av},{h*y.av,h*y.vv}};
    }
    Vector advance(double t,double h,const Vector& pressure)override{
        if(t!=clock_||!cq::positive(h)||!(t+h>t))throw TrialFailure("Invalid bed time");
        const Pair p{pressure.at(0),pressure.at(1)};
        if(direct_&&!short_step(h))convert();
        if(wk_){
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
            inventory_+=h*(flow_.a+flow_.v);
        }
        if(!std::isfinite(flow_.a)||!std::isfinite(flow_.v)||!std::isfinite(inventory_))throw TrialFailure("Invalid bed state");
        clock_=t+h;
        return {h*flow_.a,h*flow_.v};
    }
    template<class F> void observe(F put)const{
        put("arterial_in","flow_m3_s",flow_.a);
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
