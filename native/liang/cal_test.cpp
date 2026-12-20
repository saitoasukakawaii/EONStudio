// Build this test against either EONCardio0D or EONCardio1D headers.
#include <eon/cuff.hpp>
#include <iostream>
#include <limits>
using namespace eon::cuff;

static void require(bool v) {
    if (!v) throw std::runtime_error("gas law test failed");
}
int main() {
    const FittedBladder original{LiangBladder::expansion(100.),4.,0.};
    const FittedBladder fitted{153.77,5.46,.4};
    const double nan=std::numeric_limits<double>::quiet_NaN();
    for(auto b:{FittedBladder{0.,4.,0.},FittedBladder{147.,.7,0.},
                FittedBladder{147.,4.,.4,100.,0.},FittedBladder{147.,4.,.4,-1.,10.},
                FittedBladder{147.,4.,0.,120.,5.},FittedBladder{147.,4.,.4,120.,nan},
                FittedBladder{147.,4.,-.01},FittedBladder{147.,nan,0.}}) {
        bool rejected=false;
        try {b.validate(true);} catch(const std::invalid_argument&) {rejected=true;}
        require(rejected);
    }
    double worst=0.,mass=0.;
    original.validate(true);
    fitted.validate(true);
    for(double width:{.1,7.,30.}){
        FittedBladder nl{153.77,5.46,.65,125.,width};
        nl.validate(true);
        require(nl.volume(0.)==0. && nl.compliance(125.)==.325);
        for(double p:{.1,30.,110.,124.9,125.,125.1,160.,220.}){
            const double h=1.e-5;
            const double slope=(nl.volume(p+h)-nl.volume(p-h))/(2*h);
            require(std::abs(slope-nl.compliance(p))<1.e-7);
            for(double dv:{-6.,-.25,.25,6.}){
                const double v=nl.solve(p,dv);
                require(v>0.);
                mass=std::max(mass,std::abs(nl.pump(v)-dv*(1.+v/760.)-nl.pump(p)));
            }
        }
    }
    for(double p:{1.e-10,1.e-5,.2,2.,35.,80.,120.,220.,300.}) {
        require(fitted.solve(0.,p)==0. && fitted.solve(p,0.)==p);
        double last=0.;
        for(int k=-100;k<=100;++k) {
            const double dv=.2*k;
            const double q=original.solve(p,dv);
            const double ref=LiangBladder::solve(LiangBladder::pump(p),dv);
            worst=std::max(worst,std::abs(q-ref));
            const double v=fitted.solve(p,dv);
            require(v>=last && std::isfinite(v));
            last=v;
            if(v>0.) mass=std::max(mass,std::abs(fitted.pump(v)-dv*(1.+v/760.)-fitted.pump(p)));
            else require(fitted.pump(p)+dv<=0.);
        }
    }
    std::cout<<"Table 2 equivalence [mmHg] "<<worst<<", gas law [ml] "<<mass<<"\n";
    require(worst<1.e-8 && mass<1.e-8);
}
