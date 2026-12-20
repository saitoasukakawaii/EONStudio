// Check accepted state reuse and restart on the same loaded, viscoelastic artery.
// Pass a loop_quick.json as the first argument. Only its 1D domain is used.
#include <eoncardiocoupling/cardio1d_adapter.hpp>
#include <yaml-cpp/yaml.h>
#include <cmath>
#include <iostream>
#include <stdexcept>
#include <string>

using namespace eon::cardio::coupling;
using Network=eon::cardio1d::CoupledNetwork;
static void require(bool ok,const char* message){
    if(!ok)throw std::runtime_error(message);
}
int main(int argc,char**argv) try {
    require(argc==2,"expected a mixed manifest");
    auto config=YAML::LoadFile(argv[1])["domains"][1]["config"];
    auto protocol=config["Cuff"];
    protocol["start_s"]=.002;
    protocol["inflate_s"]=.10;
    protocol["hold_s"]=.030;
    protocol["deflate_s"]=.12;
    protocol["peak_mmhg"]=140.;
    auto make=[&]{return Cardio1DAdapter(std::make_unique<Network>(config),.45);};
    auto a=make();
    const Vector p{10000.,9600.};
    double peak=0.,low=10.;
    for(int i=0;i<270;++i){
        const double t=a.network().time(),dt=.001;
        const auto state=a.checkpoint();
        // Throw away several divergent accepted trials, forcing mesh reuse.
        for(int j=0;j<3;++j){
            auto trial=a.clone();
            trial->advance(t,dt,{10010.+20*j,9500.-30*j});
        }
        require(a.checkpoint()==state,"trial changed parent");
        auto replay=a.clone();
        auto v=replay->advance(t,dt,p);
        auto accepted=a.advance(t,dt,p);
        require(v==accepted && replay->checkpoint()==a.checkpoint(),"mesh reuse changed trajectory");
        if(i%15==0){
            auto fresh=make();
            fresh.restore_checkpoint(state);
            auto restored=fresh.advance(t,dt,p);
            require(restored==accepted && fresh.checkpoint()==a.checkpoint(),"restart mismatch");
            require(fresh.cuff_pressure_mmhg()==a.cuff_pressure_mmhg(),"pressure mismatch");
        }
        peak=std::max(peak,a.cuff_pressure_mmhg());
        low=std::min(low,a.cuff_window().segments.at(0).ratio);
    }
    require(peak>100. && low<1. && a.cuff_pressure_mmhg()==0.,"missing compression");
    std::cout<<"Cuff clone and restart passed, peak "<<peak<<" mmHg, min area ratio "<<low<<'\n';
    return 0;
} catch(const std::exception& ex){std::cerr<<ex.what()<<'\n';return 1;}

