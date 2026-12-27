#include "studio_history.hpp"
#include "regulation/PeripheralRegulation.hpp"
#include <chrono>
#include <iostream>
#include <stdexcept>
using namespace eon::cardio::coupling::cq;
using Clock=std::chrono::steady_clock;
double ms(Clock::time_point t){return std::chrono::duration<double,std::milli>(Clock::now()-t).count();}
void check(bool ok){if(!ok)throw std::runtime_error("History regression");}

void split_publication(){
    using namespace eon::cardio1d::regulation;
    Parameters p;
    p.enabled=true;p.tau=3.;p.referenceFlow=1e-6;p.updateCycles=1;
    Controller c(p,1.);
    check(!c.observe(0.,.75,2e-6,100.));
    check(c.observe(.75,1.125,2e-6,100.)&&c.beat().updated);
    // The second accepted half of an adaptive macro step uses the old load.
    check(!c.observe(1.125,1.25,2e-6,100.));
    c.resetPressureSlope();
    check(!c.observe(1.25,1.5,-4e-6,150.));
    check(c.observe(1.5,2.,-4e-6,150.));
    check(c.beat().rpsi==0.&&std::abs(c.beat().meanAbsFlow-3.5e-6)<1.e-18);
    std::cout<<"interior hydraulic switch kept beat integral without a slope spike"<<std::endl;
}

void changed_radius(){
    Geometry g;
    g.cutoff=.0003;
    const Tree original(g);
    const Pair base{10500.,750.};
    constexpr double dt=.002;
    auto h=[](int k){return dt/(1+(k%4));};
    auto p=[&](int k){return Pair{base.a+1200.*std::sin(.047*k)+137.,base.v};};
    for(double r:{.93,1.08}){
        const Tree updated(g,std::nullopt,r);
        History old(original,base,dt,Transfer::admittance);
        History ref(updated,base,dt,Transfer::admittance);
        History y(updated,base,dt,Transfer::admittance);
        History z(updated,base,dt,Transfer::impedance);
        const double dc=(base.a-base.v)/updated.impedance(0.).real();
        for(int k=0;k<600;++k){
            old.advance(h(k),p(k));
            auto q=ref.advance(h(k),p(k));
            if(!k)check(std::abs(q.a-dc-(p(k).a-base.a)/updated.impedance(1./h(k)).real())<1e-14);
        }
        const bool transfer=y.inherit(old);
        check(!z.inherit(old));
        for(int k=0;k<600;++k){
            if(!transfer)y.advance(h(k),p(k));
            z.advance(h(k),p(k));
        }
        History sibling(updated,base,dt,Transfer::admittance);
        check(sibling.inherit(ref));
        double peak=0.,error=0.;
        for(int k=600;k<1400;++k){
            auto reject=y;
            reject.advance(dt,{17000.,base.v});
            auto expected=ref.advance(h(k),p(k));
            auto a=y.advance(h(k),p(k)),b=z.advance(h(k),p(k));
            auto inherited=sibling.advance(h(k),p(k));
            check(a.v==0.&&b.v==0.&&inherited.a==expected.a);
            peak=std::max(peak,std::abs(expected.a));
            error=std::max({error,std::abs(a.a-b.a),std::abs(a.a-expected.a)});
        }
        std::cout<<"single radius "<<r<<" inherited "<<transfer<<" variable Y/Z scaled "<<error/peak<<std::endl;
        check(error/peak<1.e-8);
    }
}
int main(){
    split_publication();
    changed_radius();
    const Tree tree(Geometry{});
    const Pair base{800.,400.};
    for(double h:{.002,.0004,.0001}){
        const int count=h==.002?4096:1024;
        auto start=Clock::now();
        History fast(tree,base,h);
        std::cout<<"dt "<<h<<" modes "<<fast.size()<<" history bytes "<<fast.bytes()<<" build_ms "<<ms(start)<<std::endl;
        const double h1=h*.75,h2=h*.125,d1=1./h1,d2=1./h2;
        const auto a=tree.paired(d1),b=tree.paired(d2);
        const auto steady=tree.paired(0.).aa.real()*400;
        auto trial=fast;
        trial.advance(h1,{900.,400.});
        auto variable=trial.advance(h2,{800.,450.});
        const double e1=steady+100*d2*(a.aa-b.aa).real()/(d2-d1)+50*b.av.real();
        const double e2=-steady+100*d2*(a.av-b.av).real()/(d2-d1)+50*b.vv.real();
        const double err=std::max(std::abs(variable.a-e1),std::abs(variable.v-e2));
        std::cout<<"analytic unequal steps abs "<<err<<std::endl;check(err<1e-15);
        // A rejected candidate does not mutate the original or a sibling.
        auto retry=fast;
        auto q=retry.advance(h1,{900.,400.});
        check(std::abs(q.a-steady-100*a.aa.real())<1e-15);
        auto pressure=[&](int i){return Pair{800.+70*std::sin(40*i*h)+5*(i%3),400.+60*std::cos(100*i*h)};};
        std::vector<Pair> ref(count);
        start=Clock::now();
        Bed old(0,1,tree,base,h,count);
        std::cout<<"direct build_ms "<<ms(start)<<std::endl;
        start=Clock::now();
        for(int i=0;i<count;i++){
            auto copy=old;
            const auto y=copy.current();const auto bias=copy.bias();const auto p=pressure(i);
            ref[i]={bias.a+y.aa*p.a+y.av*p.v,bias.v+y.av*p.a+y.vv*p.v};
            copy.record(p);old=std::move(copy);
        }
        const double direct=ms(start);
        double peak=0.,error=0.;
        start=Clock::now();
        for(int i=0;i<count;i++){
            auto copy=fast;
            const auto y=copy.advance(h,pressure(i));
            peak=std::max({peak,std::abs(ref[i].a),std::abs(ref[i].v)});
            error=std::max({error,std::abs(y.a-ref[i].a),std::abs(y.v-ref[i].v)});
            fast=std::move(copy);
        }
        std::cout<<count<<" steps direct_ms "<<direct<<" fast_ms "<<ms(start)<<" direct array bytes "<<count*(sizeof(Weight)+sizeof(Pair))
                 <<" max_abs "<<error<<" scaled "<<error/peak<<std::endl;
        check(error/peak<1.e-8);
    }
}
