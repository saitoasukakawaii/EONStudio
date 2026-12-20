#include "studio_history.hpp"
#include <chrono>
#include <iostream>
#include <stdexcept>
using namespace eon::cardio::coupling::cq;
using Clock=std::chrono::steady_clock;
double ms(Clock::time_point t){return std::chrono::duration<double,std::milli>(Clock::now()-t).count();}
void check(bool ok){if(!ok)throw std::runtime_error("History regression");}
int main(){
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
