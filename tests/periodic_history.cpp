#include "history.hpp"
#include "step_team.hpp"

#include <bit>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <limits>
#include <random>
#include <string_view>
#include <vector>

using eon::studio::HistoryView;
using eon::studio::historyDot;
using eon::studio::StepTeam;

static void check(bool ok) {
    if (!ok) throw std::runtime_error("periodic history regression");
}

struct Data {
    std::vector<double> p, y;
    std::vector<HistoryView> views;
    Data(int count, int n) : p(count*n), y(count*n) {
        std::mt19937 gen(134);
        for (auto& x : p) x = double(gen()) / gen.max() - .5;
        for (auto& x : y) x = double(gen()) / gen.max() - .5;
        for (int i=0; i<count; ++i) views.push_back({p.data()+i*n, y.data()+i*n});
    }
};

template<int N>
static void checkRing(int n) {
    Data data(N,n);
    for (int step=1; step<=2*n+1; ++step) {
        const int slot = (step+1)%n;
        // Poison the current slot to catch accidental inclusion of lag zero.
        for (int i=0; i<N; ++i) data.p[i*n+slot] = std::numeric_limits<double>::quiet_NaN();
        const auto batch = historyDot<N>(data.views.data(),n,slot);
        for (int i=0; i<N; ++i) {
            double sum = 0.;
            for (int m=1; m<n; ++m) sum += data.p[i*n+(slot+n-m)%n] * data.y[i*n+m];
            check(std::bit_cast<std::uint64_t>(sum)==std::bit_cast<std::uint64_t>(batch[i]));
            data.p[i*n+slot] = double(i-step)/n;
        }
    }
}

static void checkTeam(int n) {
    StepTeam team(n);
    std::vector<int> visits(n);
    for (int t=1; t<=512; ++t) {
        team.run([&](int i){ ++visits[i]; });
        for (int x : visits) check(x==t);
    }
    bool caught = false;
    try {
        team.run([&](int i){ if (i==n-1) throw std::range_error("worker"); });
    } catch (const std::range_error&) { caught = true; }
    check(caught);
    team.run([&](int i){ ++visits[i]; });
    for (int x : visits) check(x==513);
}

// Excludes initialization and I/O. Use a complete set of 28 rings but
// sample 2048 slots straddling the wrap for short repeated timings.
static void benchmark() {
    constexpr int n=16384, count=28, slots=2048;
    Data data(count,n);
    std::vector<double> ref(count*slots), out(count*slots);
    StepTeam team(7);
    auto time = [&](std::string_view label, auto work) {
        const auto start = std::chrono::steady_clock::now();
        for (int i=0; i<slots; ++i) work(i,(i+n-slots/2)%n);
        const double seconds = std::chrono::duration<double>(std::chrono::steady_clock::now()-start).count();
        std::printf("%s %.6f s\n",label.data(),seconds);
    };
    auto batch = [&](int i, int slot, int group) {
        const auto y = historyDot<4>(data.views.data()+4*group,n,slot);
        std::copy(y.begin(), y.end(), out.begin()+i*count+4*group);
    };
    time("scalar",[&](int i,int slot){
        for (int j=0; j<count; ++j)
            ref[i*count+j] = historyDot<1>(data.views.data()+j,n,slot)[0];
    });
    time("batch",[&](int i,int slot){
        for (int j=0; j<count/4; ++j) batch(i,slot,j);
    });
    check(ref==out);
    std::fill(out.begin(),out.end(),0.);
    time("batch-7",[&](int i,int slot){
        team.run([&](int j){ batch(i,slot,j); });
    });
    check(ref==out);
}

int main(int argc, char** argv) {
    for (int n : {1,2,3,7,8,31,64,257}) {
        checkRing<1>(n);
        checkRing<2>(n);
        checkRing<3>(n);
        checkRing<4>(n);
    }
    for (int n : {1,2,7}) checkTeam(n);
    std::puts("periodic history, worker errors and reuse passed");
    if (argc==2 && std::string_view(argv[1])=="--benchmark") benchmark();
}
