// Prescribed 1D ports are excluded from the unknown vector. Unforced ports
// still participate in the same coupled Newton solve at every accepted step.
Vector Cardio1DAdapter::advance_driven(double start,double h,const PressureWaveform& wave){
    using namespace eon::cardio1d;
    const auto& ports=net_->ports();
    const double end=start+h;
    auto trial=net_->cloneCommitted();
    Vector volume(port_count()),work(port_count());
    std::size_t steps=0;
    double external=studio_external_;
    while(trial->time()<end){
        const double t=trial->time();
        const double dt=study_substeps_?
            (steps+1==study_substeps_?end:start+h*(double(steps+1)/study_substeps_))-t:
            std::min(end-t,.9*cfl_*trial->maxDt());
        if(study_substeps_&&(steps>=study_substeps_||dt>cfl_*trial->maxDt()))
            throw TrialFailure("Study grid exceeds 1D CFL limit");
        if(++steps>max_substeps_||!(t+dt>t))throw TrialFailure("Driven CFL substep limit");
        std::vector<PortCommand> commands;
        Vector velocities(ports.size());
        std::vector<bool> velocity(ports.size());
        std::size_t k=0;
        for(size_t j=0;j<ports.size();++j){
            const auto& p=ports[j];
            auto it=std::find_if(drivers_->begin(),drivers_->end(),[&](auto& d){return d.node==p.node;});
            if(it==drivers_->end()){
                const double w=wave.kind==Waveform::held?1.:(t-start+.5*dt)/h;
                commands.push_back({p.node,Control::pressure,std::lerp(wave.start_pa.at(k),wave.end_pa.at(k),w)});
                ++k;
            }else{
                const double target=it->mean(t,t+dt);
                velocity[j]=it->kind=="velocity";
                velocities[j]=target*axialSign(p.end);
                commands.push_back({p.node,it->kind=="pressure"?Control::pressure:Control::outflow,
                    it->kind=="pressure"?target:velocity[j]?0.:velocities[j]});
            }
        }
        if(k!=volume.size())throw std::invalid_argument("Invalid driven port map");
        for(int iter=0;;++iter){
            if(iter>15)throw TrialFailure("Driven velocity iteration failed");
            const auto result=trial->trialStep(dt,commands);
            bool done=true;
            for(size_t j=0;j<ports.size();++j)if(velocity[j]){
                const auto& f=result.ports.at(j).fluxState;
                double u=f.outflow/f.area,err=velocities[j]-u;
                if(std::abs(err)>1.e-10){commands[j].value=f.outflow+err*f.area*(1.-u/f.waveSpeed);done=false;}
            }
            if(!done)continue;
            if(!std::isfinite(result.volumeResidual)||std::abs(result.volumeResidual)>1.e-16+1.e-10*result.volumeBefore)
                throw TrialFailure("Driven network volume imbalance");
            k=0;
            for(auto& p:result.ports){
                if(std::any_of(drivers_->begin(),drivers_->end(),[&](auto& d){return d.node==p.node;}))external-=p.outwardVolume;
                else {volume.at(k)-=p.outwardVolume;work.at(k)-=p.outwardPressureWork;++k;}
            }
            trial->commit();break;
        }
    }
    if(trial->time()!=end||!std::isfinite(external))throw TrialFailure("Invalid driven network clock or inventory");
    net_.swap(trial);last_substeps_=steps;last_work_.swap(work);trial_jacobian_.clear();
    studio_external_=external;
    return volume;
}
