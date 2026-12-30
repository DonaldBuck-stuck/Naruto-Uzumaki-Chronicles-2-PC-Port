// Naruto: Uzumaki Chronicles 2 (Europe): tells when a scene of the story is played, for the launcher's pictures.
#include "game_overrides.h"
#include "ps2_runtime.h"
#include "ps2_runtime_macros.h"
#include "runtime/host_cover.h"

#include <cstdint>

namespace
{
    constexpr uint32_t kReadPads = 0x1DB420;    // once a step
    constexpr uint32_t kSceneCamera = 0x5178F8; // the camera of the scene that is played, or 0

    PS2Runtime::RecompiledFunction readPads = nullptr;

    void onReadPads(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
    {
        if (READ32(kSceneCamera) != 0u)
            HostCover::InScene();
        readPads(rdram, ctx, runtime);
    }

    void apply(PS2Runtime &runtime)
    {
        readPads = runtime.lookupFunction(kReadPads);
        (void)runtime.replaceFunction(kReadPads, onReadPads);
    }
}

PS2_REGISTER_GAME_OVERRIDE("Naruto UC2 scenes", "SLES_550.90", 0x100008, 0, apply)
