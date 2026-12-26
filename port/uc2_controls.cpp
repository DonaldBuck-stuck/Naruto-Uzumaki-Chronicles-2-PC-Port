// Naruto: Uzumaki Chronicles 2 (Europe): running about with an analog stick, and the camera of skipped cutscenes.
#include "game_overrides.h"
#include "ps2_runtime.h"
#include "ps2_runtime_macros.h"
#include "runtime/host_settings.h"
#include "runtime/ps2_pad.h"

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace
{
    // Offsets in the game's camera object.
    constexpr uint32_t kView = 0xB0;     // the camera's matrix
    constexpr uint32_t kControl = 0xF0;  // the matrix the stick is turned by
    constexpr uint32_t kSwinging = 0x150; // steps left of the camera's swing behind the player
    constexpr uint32_t kControlInUse = 0x548C10;
    constexpr uint32_t kSetControl = 0x17FD50;
    // Turning by more than this in one step (1/30 s) is a cut to another view.
    constexpr float kPi = 3.14159265f;
    constexpr float kCut = 25.0f * kPi / 180.0f;
    // A thumb is never quite still; pointing elsewhere by less than this only steers.
    constexpr float kNewWay = 20.0f * kPi / 180.0f;
    constexpr uint32_t kPad = 0x557200; // the first gamepad as read: right stick at 4, left stick at 6
    constexpr int kDeadZone = 0x30;     // what the game takes off each direction of a stick, of 0x80

    struct Rows
    {
        float m[4][4];
    };

    Rows load(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime, uint32_t address)
    {
        Rows rows;
        for (uint32_t i = 0; i < 4u; ++i)
            _mm_storeu_si128(reinterpret_cast<__m128i *>(rows.m[i]), READ128(address + i * 16u));
        return rows;
    }

    float between(float from, float to)
    {
        return std::remainder(to - from, 2.0f * kPi);
    }

    // Which way a camera looks over the ground. Its sideways direction is always level, even when it looks down.
    float yawOf(const Rows &view)
    {
        return std::atan2(-view.m[0][2], view.m[0][0]);
    }

    // A direction of a stick as the game sees it, -1 to 1.
    float stickValue(uint8_t value)
    {
        const int v = value < 0x80 ? value - 0x80 : value - 0x7F;
        return static_cast<float>(v < 0 ? std::min(v + kDeadZone, 0) : std::max(v - kDeadZone, 0)) / static_cast<float>(0x80 - kDeadZone);
    }

    // The game fixes which way is forward when the player starts to run, and only looks at the camera again once the
    // stick points elsewhere. Here the player turns along with the camera. When the camera turns by itself, to get
    // behind the player, it does so only as far as the stick points ahead: running to the side would go in circles.
    void setControl(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
    {
        static float lastYaw = 0.0f, forward = 0.0f, chosen = 0.0f;
        static bool running = false;
        const uint32_t control = GPR_U32(ctx, 4), camera = control - kControl;
        const float yaw = yawOf(load(rdram, ctx, runtime, camera + kView));
        const uint32_t sticks = READ32(kPad + 4u);
        const bool connected = READ32(kPad + 0x44u) != 0u;
        const float x = connected ? stickValue(static_cast<uint8_t>(sticks >> 16)) : 0.0f, y = connected ? stickValue(static_cast<uint8_t>(sticks >> 24)) : 0.0f;
        const bool turning = connected && std::fabs(stickValue(static_cast<uint8_t>(sticks))) > 0.05f;
        const float way = std::atan2(x, -y);
        if (x == 0.0f && y == 0.0f)
        {
            running = false;
            forward = yaw;
        }
        else if (!running || std::fabs(between(chosen, way)) > kNewWay)
        {
            // A new way is meant as seen on the screen now.
            running = true;
            chosen = way;
            forward = yaw;
        }
        else
        {
            float turned = between(lastYaw, yaw);
            if (std::fabs(turned) > kCut || READ32(camera + kSwinging) != 0u)
                turned = 0.0f;
            const float ahead = std::max(0.0f, std::cos(way));
            forward += turning ? turned : turned * ahead * ahead;
            if (turning)
                forward += between(forward, yaw) * 0.15f;
            forward = std::remainder(forward, 2.0f * kPi);
        }
        lastYaw = yaw;
        const float s = std::sin(forward), c = std::cos(forward);
        const Rows used{{{c, 0.0f, -s, 0.0f}, {0.0f, 1.0f, 0.0f, 0.0f}, {s, 0.0f, c, 0.0f}, {0.0f, 0.0f, 0.0f, 1.0f}}};
        for (uint32_t i = 0; i < 4u; ++i)
        {
            const __m128i row = _mm_loadu_si128(reinterpret_cast<const __m128i *>(used.m[i]));
            WRITE128(control + i * 16u, row);
            WRITE128(kControlInUse + i * 16u, row);
        }

        static const bool log = std::getenv("PS2X_CONTROL_LOG") != nullptr;
        if (log)
        {
            const uint32_t player = READ32(0x517998u) & 0x1FFFFFFu;
            const Rows body = player != 0u ? load(rdram, ctx, runtime, player + 0x70u) : Rows{}; // place; the way it faces is 0x40 further
            const Rows faces = player != 0u ? load(rdram, ctx, runtime, player + 0xB0u) : Rows{};
            std::fprintf(stderr, "[control] view=%.1f used=%.1f way=%.1f turning=%d swing=%u at=%.1f,%.1f faces=%.1f\n", yaw * 57.29578f, forward * 57.29578f,
                         running ? way * 57.29578f : 0.0f, turning ? 1 : 0, READ32(camera + kSwinging), body.m[0][0], body.m[0][2],
                         std::atan2(faces.m[0][0], faces.m[0][2]) * 57.29578f);
        }
        ctx->pc = GPR_U32(ctx, 31);
    }

    // The camera of a cutscene follows one line of keys (a frame, marks, two places) and halts at the marked ones until
    // the scene tells it to go on. The game forgets to go on when the camera is not there yet, which happens when a line
    // is skipped: from then on the scene is seen from the wrong place, even from inside somebody's head. Here a camera
    // that is late because of a skipped line cuts to where the scene wants it.
    constexpr uint32_t kSceneCameraGoOn = 0x150210;
    constexpr uint32_t kSceneCamera = 0x5178F8;
    constexpr uint32_t kSceneFrame = 0x4, kSceneKeys = 0xC, kSceneHalted = 0x90;
    constexpr uint32_t kKeySize = 0x3C, kKeyMarks = 2;
    constexpr uint16_t kLastKey = 1, kHaltKey = 2 | 4;

    void sceneCameraGoOn(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
    {
        static uint32_t seenPresses = 0u;
        const uint32_t presses = PSPadBackend::skipPresses();
        const bool skipped = presses != seenPresses;
        const uint32_t scene = READ32(kSceneCamera);
        if (scene != 0u)
        {
            const int32_t frame = static_cast<int32_t>(READ32(scene + kSceneFrame));
            int32_t next = -1;
            bool halted = false;
            if (skipped && frame >= 0 && READ8(scene + kSceneHalted) == 0u && READ32(scene + kSceneKeys) != 0u)
            {
                uint32_t key = READ32(scene + kSceneKeys);
                for (uint32_t i = 0; i < 4096u && (READ16(key + kKeyMarks) & kLastKey) == 0u; ++i, key += kKeySize)
                {
                    if ((READ16(key + kKeyMarks) & kHaltKey) == 0u || static_cast<int32_t>(READ16(key)) <= frame)
                        continue;
                    next = static_cast<int32_t>(READ16(key)) + 1;
                    const uint32_t after = key + kKeySize;
                    halted = static_cast<int32_t>(READ16(after)) == next && (READ16(after + kKeyMarks) & kHaltKey) != 0u;
                    break;
                }
            }
            static const bool log = std::getenv("PS2X_CONTROL_LOG") != nullptr;
            if (log)
                std::fprintf(stderr, "[scene camera] go on at %d halted=%u skipped=%d -> %d\n", frame, static_cast<unsigned>(READ8(scene + kSceneHalted)), skipped ? 1 : 0, next);
            if (next >= 0)
                WRITE32(scene + kSceneFrame, static_cast<uint32_t>(next));
            WRITE8(scene + kSceneHalted, static_cast<uint8_t>(halted ? 1u : 0u));
        }
        seenPresses = presses;
        ctx->pc = GPR_U32(ctx, 31);
    }

    // How the world is laid out on the screen: angle of view, width, height, height of a point against its width, ...
    // What is out of view is left out by the same numbers, so the sides of a wide picture are complete.
    constexpr uint32_t kProjection = 0x342830;
    constexpr float kNarrower = (4.0f / 3.0f) / (16.0f / 9.0f);
    PS2Runtime::RecompiledFunction projection = nullptr;

    void wideProjection(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
    {
        ctx->f[15] *= kNarrower;
        static const bool log = std::getenv("PS2X_CONTROL_LOG") != nullptr;
        static float width = 0.0f, height = 0.0f;
        if (log && (width != ctx->f[13] || height != ctx->f[14]))
            std::fprintf(stderr, "[wide] the game draws %.0f x %.0f\n", width = ctx->f[13], height = ctx->f[14]);
        projection(rdram, ctx, runtime);
    }

    // Where a point of the world is on the screen, counted from the middle: for names, numbers of damage and the like.
    // Those are drawn with the interface, which is made narrower.
    template <int N>
    struct ScreenPlace
    {
        static inline PS2Runtime::RecompiledFunction original = nullptr;
        static inline uint32_t at = 0u; // the argument that names where the place goes
        static inline bool whole = false;

        static void call(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
        {
            const uint32_t to = GPR_U32(ctx, at), back = GPR_U32(ctx, 31);
            original(rdram, ctx, runtime);
            if (ctx->pc != back)
                return;
            const uint32_t bits = READ32(to);
            if (whole)
                WRITE32(to, static_cast<uint32_t>(static_cast<int32_t>(static_cast<float>(static_cast<int32_t>(bits)) / kNarrower)));
            else
            {
                float x;
                std::memcpy(&x, &bits, sizeof(x));
                x /= kNarrower;
                uint32_t moved;
                std::memcpy(&moved, &x, sizeof(moved));
                WRITE32(to, moved);
            }
        }

        static void replace(PS2Runtime &runtime, uint32_t address, uint32_t argument, bool integers)
        {
            original = runtime.lookupFunction(address);
            at = argument;
            whole = integers;
            (void)runtime.replaceFunction(address, call);
        }
    };

    void apply(PS2Runtime &runtime)
    {
        if (HostSettings::Bool("widescreen", true))
        {
            projection = runtime.lookupFunction(kProjection);
            (void)runtime.replaceFunction(kProjection, wideProjection);
            ScreenPlace<0>::replace(runtime, 0x1BAAC0, 5u, true);
            ScreenPlace<1>::replace(runtime, 0x23A1F0, 5u, true);
            ScreenPlace<2>::replace(runtime, 0x2C5E70, 4u, false);
            GS::SetWideScreen({kNarrower, 0x80u, 512.0f, 2147483647.0});
        }
        PSPadBackend::setGameDeadZone(kDeadZone);
        // PS2X_OLD_CONTROL=1 keeps the game's own way, to compare.
        if (std::getenv("PS2X_OLD_CONTROL") == nullptr)
            (void)runtime.replaceFunction(kSetControl, setControl);
        if (std::getenv("PS2X_OLD_SCENE_CAMERA") == nullptr)
            (void)runtime.replaceFunction(kSceneCameraGoOn, sceneCameraGoOn);
    }
}

PS2_REGISTER_GAME_OVERRIDE("Naruto UC2 controls", "SLES_550.90", 0x100008, 0, apply)
