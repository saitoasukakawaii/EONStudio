#include <eoncardio1d/CuffLaw.hpp>
#include <iostream>
#include <stdexcept>
#include <cmath>
#include <algorithm>

static void near(double x,double y,double tol,const char* what) {
    if(!(std::abs(x-y)<=tol*std::max(1.e-12,std::abs(y)))) {
        std::cerr<<what<<": "<<x<<" vs "<<y<<'\n';
        throw std::runtime_error(what);
    }
}
int main(){
    using eon::cuff::LiangBladder;
    constexpr double A0=7.55e-6, rho=1060;
    for(int k=0;k<6;k++) for(bool matched:{false,true}) {
        eon::cardio1d::CuffLaw law{{0.,0.,1.,{k,!matched,matched?1.6:0.,matched?1.1:1.}}};
        law.wall.validate();
        for(double p:{-250.,-100.,-35.,-1.,0.,.5,20.,50.,80.,130.,250.}) {
            const double a=law.area(p*133.322,A0),h=a*1.e-5;
            if(!(a>h))throw std::runtime_error("bad inverse");
            near(law.pressure(a,A0),p*133.322,1.e-8,"inverse");
            const double c=law.speed(a,A0,rho);
            auto diff=[&](auto f){return (f(a+h)-f(a-h))/(2*h);};
            near(diff([&](double b){return law.pressure(b,A0);}),c*c*rho/a,1.e-7,"wave speed");
            near(diff([&](double b){return law.phi(b,A0,rho);}),c*c,1.e-7,"momentum flux");
            near(diff([&](double b){return law.invariant(b,A0,rho);}),c/a,2.e-5,"invariant");
            near(diff([&](double b){return law.speed(b,A0,rho);}),law.dcda(a,A0,rho),2.e-6,"speed derivative");
        }
        if(matched) {
            const auto &w=law.wall.liang;
            near(w.pressure(1.6+1.e-10),w.pressure(1.6),1.e-8,"join pressure");
            near(w.derivative(1.6+1.e-10),w.derivative(1.6),1.e-8,"join derivative");
        }
    }
    for(double p:{.01,1.,50.,100.,160.,300.}){
        const double v=LiangBladder::pump(p);
        near(LiangBladder::solve(v,0.),p,1.e-9,"bladder");
        if(!(LiangBladder::solve(v,1.)>p && LiangBladder::solve(v,-1.)<p))
            throw std::runtime_error("bladder sign");
    }
    std::cout<<"Six wall levels, matched branches, characteristics and bladder passed.\n";
}
