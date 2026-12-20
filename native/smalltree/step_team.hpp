#pragma once
#include <algorithm>
#include <charconv>
#include <condition_variable>
#include <cstdlib>
#include <exception>
#include <mutex>
#include <stdexcept>
#include <string_view>
#include <thread>
#include <vector>

namespace eon::studio {

// A single caller owns the team. Each stage completes before its captures
// leave scope or another stage can read its results.
class StepTeam {
    std::vector<std::thread> workers;
    std::vector<std::exception_ptr> errors;
    std::mutex mutex;
    std::condition_variable ready, done;
    unsigned generation = 0, pending = 0;
    bool stopping = false;
    void* task = nullptr;
    void (*invoke)(void*, int) = nullptr;

    void execute(int i) noexcept {
        try { invoke(task, i); }
        catch (...) { errors[i] = std::current_exception(); }
    }

    void worker(int i) {
        unsigned seen = 0;
        std::unique_lock lock(mutex);
        for (;;) {
            ready.wait(lock, [&]{ return stopping || generation != seen; });
            if (stopping) return;
            seen = generation;
            lock.unlock();
            execute(i);
            lock.lock();
            if (--pending == 0) done.notify_one();
        }
    }

    void stop() {
        {
            std::lock_guard lock(mutex);
            stopping = true;
        }
        ready.notify_all();
        for (auto& worker : workers) worker.join();
    }

public:
    static int count(std::size_t vessels) {
#if defined(_OPENMP) || defined(USE_TRANSPORT)
        return 1; // do not nest runtimes or parallelize transport expressions
#else
        unsigned limit = 8;
        if (const char* setting = std::getenv("EON_1D_THREADS")) {
            const std::string_view text(setting);
            const auto end = setting + text.size();
            const auto result = std::from_chars(setting, end, limit);
            if (result.ec != std::errc{} || result.ptr != end || !limit || limit > 64)
                throw std::invalid_argument("EON_1D_THREADS must be between 1 and 64");
        }
        return int(std::max<std::size_t>(1, std::min<std::size_t>(vessels / 4,
            std::min(limit, std::thread::hardware_concurrency()))));
#endif
    }

    explicit StepTeam(int n) {
        if (n < 1) throw std::invalid_argument("Invalid step team size");
        errors.resize(n);
        try {
            workers.reserve(n-1);
            for (int i=1; i<n; ++i)
                workers.emplace_back([this,i]{ worker(i); });
        } catch (...) {
            stop();
            throw;
        }
    }
    ~StepTeam() { stop(); }
    int size() const { return int(workers.size()) + 1; }

    template<class Work>
    void run(Work work) {
        if (workers.empty()) return work(0);
        {
            std::lock_guard lock(mutex);
            task = &work;
            invoke = [](void* p, int i){ (*static_cast<Work*>(p))(i); };
            pending = unsigned(workers.size());
            ++generation;
        }
        ready.notify_all();
        execute(0);
        std::unique_lock lock(mutex);
        done.wait(lock, [&]{ return pending == 0; });
        std::exception_ptr first;
        for (auto& e : errors) {
            if (!first && e) first = e;
            e = nullptr;
        }
        if (first) std::rethrow_exception(first);
    }
};
} // namespace eon::studio
