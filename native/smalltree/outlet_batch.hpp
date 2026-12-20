#pragma once
#include "history.hpp"
#include "ArteryNode.h"

namespace eon::studio {

// Only the ordinary, unmasked node loop dispatches batches. During the
// startup period all history terms are zero and the scalar path suffices.
template<class SolveOne>
inline void solveNodeBatch(Artery** vessels, const std::vector<NetNode>& nodes,
                           const TimeInfo& clock, const NodePlan::Bin& bin, SolveOne solveOne) {
    if (clock.step <= static_cast<std::uint64_t>(clock.tmstps)) {
        for (auto id : bin) solveOne(id);
        return;
    }
    constexpr std::size_t width = 4;
    std::array<HistoryView, width> inputs;
    std::array<std::size_t, width> ids;
    std::size_t used = 0;
    auto outlet = [&](std::size_t id) { return vessels[nodes[id].fatherArteries[0]]; };
    auto flush = [&]<std::size_t N>() {
        const auto sums = historyDot<N>(inputs.data(), clock.tmstps, clock.stSlot());
        for (std::size_t j=0; j<N; ++j)
            solveOutletSSTPrepared(*outlet(ids[j]), clock, int(ids[j]+1), sums[j]);
        used = 0;
    };
    for (auto id : bin) {
        const auto& node = nodes[id];
        if (node.nodeType != NodeBase::OUTLET || node.boundaryType != NodeBase::STRUCTURETREE) {
            solveOne(id);
            continue;
        }
        const auto& tree = *outlet(id)->tree;
        inputs[used] = {tree.pL.data(), tree.yy.data()};
        ids[used++] = id;
        if (used == width) flush.template operator()<width>();
    }
    if (used == 3) flush.template operator()<3>();
    if (used == 2) flush.template operator()<2>();
    if (used == 1) solveOne(ids[0]);
}
} // namespace eon::studio
