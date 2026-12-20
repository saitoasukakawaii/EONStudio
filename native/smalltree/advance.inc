    // The node plan accounts for the extra dot product after one full
    // period. Each outlet owns one pressure ring and accumulates it in
    // increasing lag order. No parallel reduction across time samples.
    template<class Team>
    void advanceStudio(Team& team, const TimeInfo& clock, std::vector<NetNode>& nodes) {
        if (team.size() == 1) return advanceOneStep(clock, nodes);
        const auto jobs = nodePlan.prepare(nodes, clock, bins);
        team.run([&](int g){ reconstruct(g, clock.dt); });
        if (jobs.empty()) {
            solveNodesInTeam(vessels.data(), nodes, clock, {}, true);
        } else {
            team.run([&](int g){
                solveNodesInTeam(vessels.data(), nodes, clock, jobs.subspan(g, 1));
            });
        }
        team.run([&](int g){ advance(g, clock.dt); });
        validateState(clock);
    }
