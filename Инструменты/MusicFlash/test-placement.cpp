// Build from a VS x64 shell with the patched tools/ and SDK headers on INCLUDE.
#include "lopata-placement.h"
using namespace flash_placement;

static bool check(const char * name, size_t budget, Reading card, bool score,
                  const char * expected, bool sequential) {
    Choice choice;
    if (choice.name || choice.status() != no_gpu) return false;
    choice.consider("CUDA0", available(budget, card), score, false);
    choice.consider("Vulkan0", available(budget, card), score, false);
    if (choice.sequential == sequential &&
        (expected ? choice.status() == 0 && !strcmp(choice.name, expected)
                  : choice.status() == low_memory && !choice.name && choice.max_free == available(budget, card))) return true;
    fprintf(stderr, "%s: got %s sequential=%d\n", name, choice.name ? choice.name : "rejected", int(choice.sequential));
    return false;
}

int main(int argc, char ** argv) {
    const size_t budget = 24154996736ULL; // 0.10.111-dev, same budget on both paths
    auto measured = [](size_t b) { return Reading{b, "NVML"}; };
    if (!check("idle", budget, measured(18182*mib), false, "CUDA0", false) ||
        !check("game", budget, measured(9679*mib), false, "CUDA0", true) ||
        !check("8 GiB", budget, measured(8192*mib), false, "CUDA0", true) ||
        !check("resident", budget, measured(14336*mib), false, "CUDA0", false) ||
        !check("below resident", budget, measured(14336*mib-1), false, "CUDA0", true) ||
        !check("sequential", budget, measured(6400*mib), false, "CUDA0", true) ||
        !check("below sequential", budget, measured(6400*mib-1), false, nullptr, false) ||
        !check("exhausted", budget, measured(0), false, nullptr, false) ||
        !check("missing counter", budget, {}, false, "CUDA0", false) ||
        !check("budget binds", 7000*mib, measured(budget), false, "CUDA0", true) ||
        !check("score", budget, measured(4800*mib), true, "CUDA0", false) ||
        !check("below score", budget, measured(4800*mib-1), true, nullptr, false)) return 1;
    Choice choice;
    if (choice.name || choice.status() != no_gpu) return 8;
    choice.consider("Vulkan0", budget, false, true); // shared RAM of an integrated device
    choice.consider("CUDA1", 8000*mib, false, false);
    if (!choice.sequential || strcmp(choice.name, "CUDA1")) return 2;
    choice.consider("Vulkan2", budget, false, false);
    if (choice.sequential || strcmp(choice.name, "Vulkan2")) return 3;
    Choice reserve;
    reserve.consider("CUDA0", 4096*mib, false, false);
    reserve.consider("Vulkan0", 4096*mib, false, false);
    if (reserve.status() != low_memory || reserve.max_free != 4096*mib) return 9;
    reserve.consider("Vulkan1", 6400*mib, false, false);
    if (reserve.status() || strcmp(reserve.name, "Vulkan1") || !reserve.sequential) return 10;
    Choice portable;
    portable.consider("Vulkan3", 7200*mib, false, false);
    if (!portable.sequential || strcmp(portable.name, "Vulkan3")) return 6;
    Choice plan;
    plan.consider("Vulkan3", 7200*mib, true, false);
    if (plan.sequential || strcmp(plan.name, "Vulkan3")) return 7;
    if (windows_dedicated("").source || Nvml().read(nullptr).source) return 4;
    puts("PASS: Flash placement, thresholds, missing/zero, multiple adapters");
    if (argc == 3) {
        auto n = Nvml().read(argv[1]);
        auto w = windows_dedicated(argv[2]);
        printf("NVML=%s %zu MiB; Windows=%s %zu MiB\n", n.source ? "yes" : "no", n.free/mib,
               w.source ? "yes" : "no", w.free/mib);
        if (!n.source || !w.source) return 5;
    }
    return 0;
}