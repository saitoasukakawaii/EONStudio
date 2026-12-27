#pragma once
#include "regulation/RegulationConfig.hpp"
#include "single_kernel.hpp"
#include <eoncardio1d/StudioOutlets.hpp>
#include <algorithm>
#include <optional>

namespace eon::cardio1d::micro {

// One fixed-step Studio outlet. The fluid integrator owns the actual loads.
// Keep indices, not references: Network swaps pending storage on each commit.
struct RegulatedBoundary {
    enum class Kind { resistance, wk, pairWK, tree, pairTree };
    Kind kind;
    size_t node,port,index=0;
    double initial=0.,current=0.,tolerance=0.;
    std::optional<regulation::Controller> controller;
    std::vector<double> original; // absolute R_j, never compound successive changes
    std::optional<Geometry> anatomy;
    std::vector<double> pressures;
    size_t pressureLimit=0,pressureStart=0;

    RegulatedBoundary(const YAML::Node& w,const YAML::Node& cfg,size_t pos,Network* network,
                      double period,size_t steps) :node(w["node"].as<size_t>()),port(pos) {
        const auto p=w["params"];
        const auto type=w["kind"].as<std::string>();
        const auto parameters=regulation::settings(p["regulation"]);
        double dc=0.;
        if(type=="R"){
            kind=Kind::resistance;
            initial=p["R"].as<double>();
        }else if(type=="RC"||type=="RCR"||type=="RCRL"||type=="multiWK"){
            kind=Kind::wk;
            if(!network)throw std::invalid_argument("Missing Windkessel network");
            const auto& loads=network->loads;
            while(index<loads.size()&&loads[index].port!=port)++index;
            const auto& load=loads.at(index);
            initial=load.Rp;
            for(const auto& s:load.sections){original.push_back(s.R);initial+=s.R;}
            dc=(p["Pa0"].as<double>()-load.Pout)/initial;
        }else {
            if(!network)throw std::invalid_argument("Missing microvascular bed");
            const auto& beds=network->beds;
            while(index<beds.size()&&beds[index].artery!=port)++index;
            const auto& bed=beds.at(index);
            if(type=="pairedMultiWK"){
                kind=Kind::pairWK;
                const auto& reduced=bed.reduced.value();
                initial=reduced.rp+reduced.rv;
                for(const auto& [s,wgt]:reduced.modes){
                    original.push_back(s.R);
                    const auto drop=wgt.a-wgt.v;
                    if(!s.parallel)initial+=s.R*drop*drop;
                }
                if(!(initial>reduced.rp+reduced.rv))throw std::invalid_argument("Regulation requires a distal DC mode");
                dc=(p["Pa0"].as<double>()-p["Pv0"].as<double>())/initial;
            }else if(type=="singleTree"||type=="pairedTree"){
                kind=type=="singleTree"?Kind::tree:Kind::pairTree;
                YAML::Node data=YAML::Clone(p);
                data["type"]=type;
                anatomy=geometry(cfg,data);
                const Tree tree(*anatomy);
                initial=kind==Kind::tree?tree.impedance(0.).real():1./tree.paired(0.).aa.real();
                dc=bed.steady;
                if(kind==Kind::tree){
                    tolerance=p["tailTolerance"].as<double>(0.);
                    // Every future compact Y kernel is bounded by the same
                    // maximum. Inverse Z replay needs the full causal prefix.
                    const bool capped=tolerance>0.&&steps>32768&&!bed.single->coefficients().impedance;
                    pressureLimit=capped?std::min(steps,compactLagLimit):steps;
                    pressures.reserve(pressureLimit);
                }
            }else throw std::invalid_argument("Unsupported regulated boundary");
        }
        if(!positive(initial))throw std::invalid_argument("Invalid initial outlet resistance");
        current=initial;
        controller.emplace(parameters,period,dc);
    }

    void updateWK(Network& network,double ratio){
        auto& load=network.loads.at(index);
        current=load.Rp;
        for(size_t i=0;i<original.size();++i){
            auto& s=load.sections[i];
            s.R=original[i]*ratio;
            current+=s.R;
        }
    }

    void updatePair(PairedWK& wk,double ratio){
        // Keep the common pressure, capacitive pressures and inertial flows.
        const double h=wk.h;
        Y<double> z{wk.rp+h/wk.ct,h/wk.ct,wk.rv+h/wk.ct};
        current=wk.rp+wk.rv;
        for(size_t i=0;i<original.size();++i){
            auto& [s,w]=wk.modes[i];
            if(!s.parallel && w.a!=w.v){
                s.R=original[i]*ratio;
                current+=s.R*(w.a-w.v)*(w.a-w.v);
            }
            const double k=s.affine(h).first;
            z=z+Y<double>{k*w.a*w.a,k*w.a*w.v,k*w.v*w.v};
        }
        const double det=z.aa*z.vv-z.av*z.av;
        if(!positive(det))throw std::runtime_error("Singular regulated paired WK");
        wk.y={z.vv/det,-z.av/det,z.aa/det};
        wk.refresh();
    }

    void updateTree(Bed& bed,double h,size_t steps,double radius){
        const Tree tree(anatomy.value(),std::nullopt,radius);
        if(kind==Kind::tree){
            const bool z=bed.single->coefficients().impedance;
            const auto k=singleKernel(tree,h,steps,z,tolerance,steps>32768);
            current=tree.impedance(0.).real();
            const double steady=(bed.initial.a-bed.initial.v)/current;
            const double y=z?1./k->weights.front():k->weights.front();
            if(!positive(current)||!positive(y)||!std::isfinite(steady))
                throw std::runtime_error("Invalid regulated tree response");
            // The 1D reference model keeps pressure history across a radius
            // change. In Z form the stored flow memory is kernel-dependent.
            // Recover equivalent deviations from p'=Z0*q'+bias, in time
            // order, so the Y and Z representations switch to the same load.
            SingleHistory history(k,bed.single->workspace());
            const auto lags=z?pressures.size():std::min(pressures.size(),k->weights.size()-1);
            for(size_t j=pressures.size()-lags;j<pressures.size();++j){
                const auto pressure=pressures[(pressureStart+j)%pressures.size()];
                const auto value=z?y*(pressure-history.bias()):pressure;
                if(!std::isfinite(value))throw std::runtime_error("Invalid tree memory after regulation");
                history.record(value);
            }
            bed.kernel[0]={y,0.,0.};
            bed.steady=steady;
            bed.single=std::move(history);
        }else{
            current=1./tree.paired(0.).aa.real();
            if(bed.pairHistory){
                PairedHistory next(tree,h,steps,bed.pairHistory->workspace());
                const auto lags=std::min(bed.history.size(),next.lags());
                for(size_t j=bed.history.size()-lags;j<bed.history.size();++j){
                    const auto& p=bed.history[(bed.pairStart+j)%bed.history.size()];
                    next.record(p.a,p.v);
                }
                bed.kernel[0]=next.first();
                bed.pairHistory=std::move(next);
            }else bed.kernel=weights(tree,true,h,steps);
            if(!positive(current)||!positive(bed.kernel.front().aa))throw std::runtime_error("Invalid paired tree response");
            bed.steady=(bed.initial.a-bed.initial.v)/current;
            // The paired driver retains every lag a replacement may require.
        }
    }

    // Called only after the velocity iteration and FV transaction have committed.
    // No rejected stage can affect the beat clock or trigger a spectral solve.
    void accept(Network* network,PortCommand* drive,const StepResult& step,size_t tick,
                size_t steps,double h,std::ostream& log){
        const auto& f=step.ports.at(port).fluxState;
        if(kind==Kind::tree){
            const double deviation=f.pressure-network->beds.at(index).initial.a;
            if(pressures.size()<pressureLimit)pressures.push_back(deviation);
            else{
                pressures[pressureStart]=deviation;
                if(++pressureStart==pressureLimit)pressureStart=0;
            }
        }
        if(!controller->observe(tick*h,(tick+1)*h,f.outflow,f.pressure))return;
        const auto& b=controller->beat();
        if(b.updated){
            switch(kind){
                case Kind::resistance: current=drive->impedance=initial*b.resistanceRatio();break;
                case Kind::wk: updateWK(*network,b.resistanceRatio());break;
                case Kind::pairWK: updatePair(network->beds.at(index).reduced.value(),b.resistanceRatio());break;
                case Kind::tree: case Kind::pairTree:
                    updateTree(network->beds.at(index),h,steps,b.applied);break;
            }
            if(!positive(current))throw std::runtime_error("Invalid regulated DC resistance");
        }
        regulation::writeBeat(log,node,*controller,current,initial);
    }
};
} // namespace eon::cardio1d::micro
