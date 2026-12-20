// Native balancing and collapsed-interface test on the actual artery solver.
// Input: one full 55-segment manifest with a fitted Liang vessel.
#include "VesselPlan.h"
#include "eoncardio1d/CuffDriver.hpp"
#include <iostream>
#include <iomanip>
#include <stdexcept>
#include <cmath>
using namespace eon::cardio1d;
constexpr double mm=eon::cuff::pa_per_mmhg;
void check(bool ok,const char* reason){if(!ok)throw std::runtime_error(reason);}
void trial(YAML::Node cfg,int level,double pc){
    cfg["network"][0]["liang_level"]=level;
    VesselPlan plan(cfg);
    CuffDriver driver(cfg,plan.view());
    auto& v=*plan.view()[0];auto& mesh=v.cuffMesh;
    const auto& law=v.cuff.wall.liang;Workspace work(v.M);
    double width=0;
    for(int i=0;i<v.M;++i)width+=mesh.weight[i]*mesh.width[i];
    check(std::abs(width-.16)<2.e-14,"external pressure integral");
    const auto load=[&](double jump){
        for(int i=0;i<v.M;++i){
            double p=80.-driver.wallLoad(pc)*mesh.weight[i]+(i<v.M/2?.5:-.5)*jump;
            v.Aold[i]=v.A0[i]*law.ratio(p);
            v.Qold[i]=0.;
            v.cuffMemory[i]=mm*(1-law.gain())*p;
        }
        driver.load(pc);
        v.Q0Star=v.QMStar=0.;
        v.A0Star=v.A0Interface.front()*law.ratio(80.+.5*jump);
        v.AMStar=v.A0Interface.back()*law.ratio(80.-.5*jump);
    };
    load(0);
    double pError=0.,qError=0.,fluxError=0.;
    const double before=driver.displacement();
    const double dt=mesh.minWidth*.2/30.;
    for(int k=0;k<400;++k){
        driver.load(pc);
        v.reconstructCellBoundaryValue(v.Qold,v.Aold,dt,work.reconstruction);
        v.solverEuler(dt,work.euler);
        for(int i=0;i<v.M;++i){
            pError=std::max(pError,std::abs(v.pressureAt(i,dt)/mm-80));
            qError=std::max(qError,std::abs(v.Qold[i])*1e6);
            fluxError=std::max(fluxError,std::abs(work.euler.fluxA[i])*1e6);
            check(std::isfinite(v.Qold[i])&&v.Aold[i]>0.,"invalid equilibrium state");
        }
    }
    const double dv=std::abs(driver.displacement()-before);
    check(pError<1.e-6 && qError<1.e-6 && fluxError<1.e-6 && dv<1.e-8,"unbalanced equilibrium");
    // A small pressure jump straddling two collapsed, zero-velocity cells.
    // Compare with the exact series resistance of the two half cells.
    const int j=v.M/2;
    const double jump=.001;
    load(jump);
    v.reconstructCellBoundaryValue(v.Qold,v.Aold,dt,work.reconstruction);
    v.solverEuler(dt,work.euler);
    const double forward=v.cuffSample.flux;
    const auto half=[&](int i){
        const double a=v.A0[i]*law.ratio(80-driver.wallLoad(pc)+(i<j?.5:-.5)*jump);
        return -.5*v.rho*mesh.width[i]*v.Cf*std::max(1.,v.A0[i]/a)/(a*a);
    };
    const double darcy=jump*mm/(half(j-1)+half(j));
    load(-jump);
    v.reconstructCellBoundaryValue(v.Qold,v.Aold,dt,work.reconstruction);
    v.solverEuler(dt,work.euler);
    check(forward>0 && std::abs(v.cuffSample.flux+forward)<1.e-4*forward,"flux sign reversal");
    if(pc>=180 && level==0 && mesh.resistive)
        check(std::abs(forward/darcy-1)<.15,"stiff resistance limit");
    std::cout<<"check,"<<v.M<<","<<mesh.resistive<<","<<level<<","<<pc<<","<<pError<<","<<qError<<","
             <<fluxError<<","<<dv<<","<<forward*1e6<<","<<darcy*1e6<<","<<forward/darcy<<"\n";
}
int main(int argc,char**argv)try{
    std::cout<<std::setprecision(13);
    for(TissueTransfer t: {TissueTransfer{.94,.81,120.},TissueTransfer{.6,.98,80.}}){
        t.validate();
        for(double p:{0.,30.,80.,120.,180.,250.}){
            const double dp=.001;
            const double fd=(t.stress(p+dp)-t.stress(p-dp))/(2*dp);
            check(t.tangent(p)>0. && t.tangent(p)<=1. && std::abs(fd-t.tangent(p))<1.e-9,"stress derivative");
        }
    }
    check(argc==2,"supply full manifest");
    auto cfg=YAML::LoadFile(argv[1])["domains"][1]["config"];
    auto v=YAML::Clone(cfg["network"][20]);
    v["sn"]=1;v["tn"]=2;
    cfg.remove("network");cfg["network"].push_back(v);
    for(auto mode:{"balanced","balanced_hll"}){
        cfg["network"][0]["cuff_scheme"]=mode;
        for(int level=0;level<=5;++level)for(double load:{0.,80.,180.,220.})trial(cfg,level,load);
    }
    return 0;
}catch(const std::exception& e){std::cerr<<e.what()<<'\n';return 1;}
