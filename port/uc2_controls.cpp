// Naruto: Uzumaki Chronicles 2 (Europe): running about with an analog stick, turning the camera by the mouse, and the camera of skipped cutscenes.
#include "game_overrides.h"
#include "ps2_runtime.h"
#include "ps2_runtime_macros.h"
#include "runtime/gs/gs_marks.h"
#include "runtime/gs/gs_smooth.h"
#include "runtime/host_keys.h"
#include "runtime/host_mouse.h"
#include "runtime/host_settings.h"
#include "runtime/ps2_pad.h"

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <iterator>
#include <utility>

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

    // The mouse turns the camera by as much as it moved, not by a speed like the right stick does. The game keeps
    // three places for a camera: where it should be, that place after walls, height and the stick, and where it is, which
    // follows a good part later. All are turned here, so that the picture answers at once. Walls stay the game's
    // work, and the mouse turns nothing when the game would not listen to the stick.
    namespace mouse
    {
        constexpr uint32_t kTarget = 0x0, kLookedAt = 0x60, kWanted = 0x30, kAllowed = 0x40, kIs = 0x50, kFrom = 0x140, kTargetBefore = 0x10, kSteady = 0x17D;
        constexpr uint32_t kUpdateTarget = 0x179100, kStickX = 0x17EC10, kStickY = 0x17EA80, kReadStickX = 0x1DB050, kKeepOutOfWalls = 0x178950;
        // Who asks for the stick: the two cameras that listen to it, and a check whether the player leaves the camera alone.
        constexpr uint32_t kTurnsA = 0x17B554, kTurnsB = 0x179F08, kLeftAlone = 0x17C7A0;
        constexpr float kPerCount = 0.05f * kPi / 180.0f; // at 100 %
        constexpr float kLowest = -40.0f * kPi / 180.0f, kHighest = 50.0f * kPi / 180.0f;

        PS2Runtime::RecompiledFunction updateTarget = nullptr, stickX = nullptr, stickY = nullptr, readStickX = nullptr, keepOutOfWalls = nullptr;
        float speedX = 0.0f, speedY = 0.0f;
        uint32_t camera = 0u;
        bool listens = false; // in the last step the game took the stick for this camera
        bool stickRead = false;
        bool steers = false; // the mouse turned the camera last, not the stick
        bool turned = false, tilted = false; // in this step
        float height = 0.0f;                 // how far the mouse has tilted the camera; the game's own height goes on beneath
        float more = 0.0f;                   // of it, new in this step

        struct Vec
        {
            float x, y, z;
        };

        Vec get(uint8_t *rdram, uint32_t address)
        {
            Vec v;
            std::memcpy(&v, getConstMemPtr(rdram, address), sizeof(v));
            return v;
        }

        void put(uint8_t *rdram, uint32_t address, const Vec &v)
        {
            std::memcpy(getMemPtr(rdram, address), &v, sizeof(v));
        }

        Vec minus(const Vec &a, const Vec &b) { return {a.x - b.x, a.y - b.y, a.z - b.z}; }
        Vec plus(const Vec &a, const Vec &b) { return {a.x + b.x, a.y + b.y, a.z + b.z}; }
        float length(const Vec &v) { return std::sqrt(v.x * v.x + v.y * v.y + v.z * v.z); }

        Vec turn(const Vec &v, float angle)
        {
            const float s = std::sin(angle), c = std::cos(angle);
            return {v.x * c + v.z * s, v.y, v.z * c - v.x * s};
        }

        // How high above the looked at point a camera is, as an angle. Up is towards smaller y.
        float heightOf(const Vec &v)
        {
            return std::atan2(-v.y, std::sqrt(v.x * v.x + v.z * v.z));
        }

        Vec atHeight(const Vec &v, float angle)
        {
            const float flat = std::sqrt(v.x * v.x + v.z * v.z), whole = length(v);
            if (flat < 0.001f)
                return v;
            const float scale = whole * std::cos(angle) / flat;
            return {v.x * scale, -whole * std::sin(angle), v.z * scale};
        }

        // The first thing a camera does in a step: find what it looks at.
        void onTarget(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
        {
            const uint32_t back = GPR_U32(ctx, 31), at = GPR_U32(ctx, 4) & 0x1FFFFFFu;
            const Vec wantedBefore = get(rdram, at + kWanted);
            updateTarget(rdram, ctx, runtime);
            if (at != camera)
            {
                camera = at;
                listens = steers = false;
                height = 0.0f;
            }
            const bool may = listens && ctx->pc == back;
            listens = turned = tilted = false;
            more = 0.0f;
            if (READ32(at + kSwinging) != 0u)
            {
                height = 0.0f; // the player had it brought back behind them
                steers = false;
            }
            float x, y;
            if (!may || !HostMouse::take(x, y) || READ32(at + kSwinging) != 0u)
                return;
            more = y * speedY;
            tilted = more != 0.0f;
            // While an enemy is locked on, the game itself has just turned the camera towards them.
            const Vec wanted = get(rdram, at + kWanted);
            if (length(minus(wanted, wantedBefore)) > 0.001f)
                return;
            const float angle = std::remainder(x * speedX, 2.0f * kPi);
            turned = angle != 0.0f;
            steers = steers || turned;
            const Vec target = get(rdram, at + kTarget), lookedAt = get(rdram, at + kLookedAt);
            if (steers && READ8(at + kSteady) == 0u)
            {
                // The game leaves the camera standing when the player runs to the side, so it swings round behind them.
                // Whoever steers by the mouse wants it to keep looking where they turned it: it moves along.
                Vec step = minus(target, get(rdram, at + kTargetBefore)), arm = get(rdram, at + kFrom);
                step.y = arm.y = 0.0f;
                const float flat = length(arm);
                if (flat > 0.001f && length(step) < 30.0f)
                {
                    const float along = (step.x * arm.x + step.z * arm.z) / (flat * flat);
                    put(rdram, at + kWanted, plus(wanted, {step.x - arm.x * along, 0.0f, step.z - arm.z * along}));
                }
            }
            if (!turned)
                return;
            GSSmooth::CameraTurns();
            put(rdram, at + kWanted, plus(target, turn(minus(get(rdram, at + kWanted), target), angle)));
            put(rdram, at + kIs, plus(lookedAt, turn(minus(get(rdram, at + kIs), lookedAt), angle)));
            put(rdram, at + kFrom, turn(get(rdram, at + kFrom), angle));
        }

        // The settings can change while the game runs.
        void readSettings()
        {
            static unsigned version = ~0u;
            if (const unsigned now = HostSettings::Version(); std::exchange(version, now) == now)
                return;
            const float speed = kPerCount * static_cast<float>(std::clamp(HostSettings::Int("mouse_speed", 100), 0, 1000)) / 100.0f;
            const bool second = HostKeys::owner() == 1; // the mouse is theirs
            speedX = HostSettings::Bool(second ? "p2_invert_x" : "invert_x", false) ? -speed : speed;
            speedY = HostSettings::Bool(second ? "p2_invert_y" : "invert_y", false) ? -speed : speed;
        }

        void onReadStickX(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
        {
            stickRead = true;
            readStickX(rdram, ctx, runtime);
        }

        void onStickX(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
        {
            const uint32_t back = GPR_U32(ctx, 31);
            stickRead = false;
            stickX(rdram, ctx, runtime);
            if (ctx->pc != back)
                return;
            if (back == kTurnsA || back == kTurnsB)
            {
                if (GPR_S32(ctx, 2) != 0)
                    steers = false;
                readSettings();
                if (stickRead && !listens && speedX != 0.0f)
                {
                    listens = true;
                    if (!HostMouse::steersCamera())
                    {
                        float x, y;
                        (void)HostMouse::take(x, y); // from now on it counts
                    }
                }
            }
            else if (back == kLeftAlone && (turned || height != 0.0f) && GPR_U32(ctx, 2) == 0u)
                SET_GPR_S32(ctx, 2, 1);
        }

        // Asked for last, when the camera has its place but for the height.
        void onStickY(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
        {
            const uint32_t back = GPR_U32(ctx, 31);
            stickY(rdram, ctx, runtime);
            if (ctx->pc != back || camera == 0u || (height == 0.0f && more == 0.0f))
                return;
            const Vec target = get(rdram, camera + kTarget), arm = minus(get(rdram, camera + kAllowed), target);
            const float own = heightOf(arm), before = height;
            height += more;
            height = height > 0.0f ? std::min(height, std::max(0.0f, kHighest - own)) : std::max(height, std::min(0.0f, kLowest - own));
            put(rdram, camera + kAllowed, plus(target, atHeight(arm, own + height)));
            if (tilted)
            {
                const Vec lookedAt = get(rdram, camera + kLookedAt), is = minus(get(rdram, camera + kIs), lookedAt);
                put(rdram, camera + kIs, plus(lookedAt, atHeight(is, std::clamp(heightOf(is) + height - before, -1.4f, 1.4f))));
            }
            if (GPR_S32(ctx, 2) != 0)
                height *= 0.8f; // the stick takes over
        }

        // Walls and the ground bring the camera nearer. It eases in there by itself, but the mouse is faster than that.
        void onWalls(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
        {
            const uint32_t back = GPR_U32(ctx, 31), at = GPR_U32(ctx, 4) & 0x1FFFFFFu;
            const float before = length(minus(get(rdram, at + kAllowed), get(rdram, at + kTarget)));
            keepOutOfWalls(rdram, ctx, runtime);
            if (ctx->pc != back || at != camera || !(turned || tilted))
                return;
            const Vec target = get(rdram, at + kTarget), is = minus(get(rdram, at + kIs), target);
            const float after = length(minus(get(rdram, at + kAllowed), target)), now = length(is);
            if (after < before - 0.05f && now > after)
                put(rdram, at + kIs, plus(target, {is.x * after / now, is.y * after / now, is.z * after / now}));
        }

        void apply(PS2Runtime &runtime)
        {
            const auto replace = [&runtime](uint32_t address, PS2Runtime::RecompiledFunction &original, PS2Runtime::RecompiledFunction ours)
            {
                original = runtime.lookupFunction(address);
                (void)runtime.replaceFunction(address, ours);
            };
            replace(kUpdateTarget, updateTarget, onTarget);
            replace(kStickX, stickX, onStickX);
            replace(kStickY, stickY, onStickY);
            replace(kReadStickX, readStickX, onReadStickX);
            replace(kKeepOutOfWalls, keepOutOfWalls, onWalls);
        }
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
        const bool byMouse = mouse::turned && (camera & 0x1FFFFFFu) == mouse::camera;
        const bool turning = byMouse || (connected && std::fabs(stickValue(static_cast<uint8_t>(sticks))) > 0.05f);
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
            if ((std::fabs(turned) > kCut && !byMouse) || READ32(camera + kSwinging) != 0u)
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
            const mouse::Vec is = mouse::minus(mouse::get(rdram, camera + mouse::kIs), mouse::get(rdram, camera + mouse::kLookedAt));
            std::fprintf(stderr, "[control] view=%.1f used=%.1f way=%.1f turning=%d swing=%u at=%.1f,%.1f faces=%.1f high=%.1f mouse=%.1f far=%.1f\n", yaw * 57.29578f, forward * 57.29578f,
                         running ? way * 57.29578f : 0.0f, turning ? 1 : 0, READ32(camera + kSwinging), body.m[0][0], body.m[0][2],
                         std::atan2(faces.m[0][0], faces.m[0][2]) * 57.29578f,
                         mouse::heightOf(is) * 57.29578f, mouse::height * 57.29578f, mouse::length(is));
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

    // The game cuts everything off exactly at the edge of the picture. For the pictures made in between that leaves nothing
    // to show there when the camera moves, and what is cut has another shape each time. So it cuts a little further out:
    // the world is made smaller where it is cut, and larger again by as much where it goes to the screen.
    float beyond()
    {
        static const float part = [] { const char *const text = std::getenv("PS2X_BEYOND"); return text != nullptr ? static_cast<float>(std::atof(text)) : 0.125f; }();
        return part;
    }
    void scaleMatrix(uint8_t *rdram, uint32_t matrix, float by)
    {
        for (const uint32_t at : {matrix, matrix + 20u})
        {
            float value;
            std::memcpy(&value, getMemPtr(rdram, at), sizeof(value));
            value *= by;
            std::memcpy(getMemPtr(rdram, at), &value, sizeof(value));
        }
    }

    // The matrices are kept until the angle of view changes, so a saved state brings those it was saved with.
    void keepBeyond(uint8_t *rdram)
    {
        constexpr uint32_t kCutting = 0x552B00, kShowing = 0x552AC0;
        // One saved before the picture was wide, or with the other shape chosen, shows the world of that shape.
        static const bool wide = HostSettings::Bool("widescreen", true);
        float across, down;
        std::memcpy(&across, getMemPtr(rdram, kCutting), sizeof(across));
        std::memcpy(&down, getMemPtr(rdram, kCutting + 20u), sizeof(down));
        constexpr float kPlain = 0.76923f; // of the first to the second, on a 4:3 screen
        if (const float is = down > 0.0f ? across / down : 0.0f; std::fabs(is - (wide ? kPlain : kPlain * kNarrower)) < 0.002f)
        {
            across = down * (wide ? kPlain * kNarrower : kPlain);
            std::memcpy(getMemPtr(rdram, kCutting), &across, sizeof(across));
        }
        float half;
        std::memcpy(&half, getMemPtr(rdram, kShowing), sizeof(half));
        if (half != 256.0f || beyond() == 0.0f)
            return;
        scaleMatrix(rdram, kCutting, 1.0f / (1.0f + beyond()));
        scaleMatrix(rdram, kShowing, 1.0f + beyond());
    }

    void worldProjection(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
    {
        const uint32_t cutting = GPR_U32(ctx, 4), showing = GPR_U32(ctx, 5), back = GPR_U32(ctx, 31);
        static const bool wide = HostSettings::Bool("widescreen", true);
        if (wide)
            ctx->f[15] *= kNarrower;
        static const bool log = std::getenv("PS2X_CONTROL_LOG") != nullptr;
        static float width = 0.0f, height = 0.0f;
        if (log && (width != ctx->f[13] || height != ctx->f[14]))
            std::fprintf(stderr, "[wide] the game draws %.0f x %.0f\n", width = ctx->f[13], height = ctx->f[14]);
        projection(rdram, ctx, runtime);
        if (ctx->pc != back)
            return;
        scaleMatrix(rdram, cutting, 1.0f / (1.0f + beyond()));
        scaleMatrix(rdram, showing, 1.0f + beyond());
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

    // The left button goes on in scenes, videos and messages, and where the game waits for Start. In menus it does
    // nothing yet: without a pointer it would choose whatever happens to be selected.
    namespace click
    {
        constexpr uint32_t kReadPads = 0x1DB420, kPressed = 0x1DB2A0, kAction = 0x27EB80;
        constexpr uint32_t kStart = 0x8, kCross = 0x2000, kTriangle = 0x4000; // as those two answer
        // Who asks for a button.
        constexpr uint32_t kFight = 0x17F5DC, kLogos = 0x1EB624, kVideo = 0x131AD8, kOpening = 0x1AA73C, kPressStart = 0x1AAD8C, kScene = 0x256ADC;
        constexpr uint32_t kText = 0x15A738; // the action "confirm" of a line of a dialogue or a message
        // Texts in scenes that wait for a button by themselves; one of them for the one that goes back.
        constexpr uint32_t kWaits[][2] = {{0x15D9E0, 0x15DB00}, {0x15E120, 0x15E320}, {0x15EED0, 0x15EFB0}, {0x160860, 0x160980}, {0x160FE0, 0x161090}, {0x1621F0, 0x1622A0}};
        // A fight often ends in a scene while the button is still being hammered.
        constexpr int kCalmSteps = 20;

        PS2Runtime::RecompiledFunction readPads = nullptr, pressed = nullptr, action = nullptr;
        uint32_t seen = 0u;
        bool clicked = false;
        int calm = 0; // steps since the last one of a fight

        void onReadPads(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
        {
            const uint32_t clicks = HostMouse::clicks();
            calm = std::min(calm + 1, kCalmSteps);
            clicked = clicks != seen && calm >= kCalmSteps;
            seen = clicks;
            readPads(rdram, ctx, runtime);
        }

        void onPressed(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
        {
            const uint32_t back = GPR_U32(ctx, 31);
            pressed(rdram, ctx, runtime);
            if (ctx->pc != back)
                return;
            if (back == kFight)
            {
                calm = 0;
                HostMouse::playing();
            }
            if (back == kFight || back == kVideo || back == kScene)
                HostMouse::inUse();
            if (!clicked)
                return;
            if (back == kLogos || back == kOpening || back == kPressStart)
                SET_GPR_U32(ctx, 2, GPR_U32(ctx, 2) | kStart);
            else if (back == kVideo)
                SET_GPR_U32(ctx, 2, GPR_U32(ctx, 2) | kCross);
            else if (std::any_of(std::begin(kWaits), std::end(kWaits), [back](const auto &wait) { return back >= wait[0] && back < wait[1]; }))
                SET_GPR_U32(ctx, 2, GPR_U32(ctx, 2) | kCross | kTriangle);
        }

        void onAction(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
        {
            const uint32_t back = GPR_U32(ctx, 31);
            action(rdram, ctx, runtime);
            if (ctx->pc != back || back != kText)
                return;
            HostMouse::inUse();
            if (clicked)
                SET_GPR_U32(ctx, 2, 1u);
        }

        void apply(PS2Runtime &runtime)
        {
            const auto replace = [&runtime](uint32_t address, PS2Runtime::RecompiledFunction &original, PS2Runtime::RecompiledFunction ours)
            {
                original = runtime.lookupFunction(address);
                (void)runtime.replaceFunction(address, ours);
            };
            replace(kReadPads, readPads, onReadPads);
            replace(kPressed, pressed, onPressed);
            replace(kAction, action, onAction);
        }
    }

    // The map of the world. On a wide screen the land reaches from side to side; what stands on it keeps its shape and
    // its place on the land.
    namespace map
    {
        constexpr float kWidth = 512.0f;
        constexpr uint32_t kLand = 0x274590, kMission = 0x275F80;

        bool isFigure(uint32_t function) // Naruto and the others are models: the shadow and the body
        {
            return function == 0x2752F0u || function == 0x275140u || function == 0x276B30u || function == 0x276980u;
        }

        bool place(const GSMarks::Shape &shape, float &left, float &right)
        {
            struct Thing
            {
                uint32_t object = 0u;
                float middle = 0.0f;
            };
            static Thing thing;
            const float width = shape.right - shape.left;
            if (shape.function == kLand)
            {
                thing.object = 0u;
                return shape.flat;
            }
            if (isFigure(shape.function))
                return true; // narrow like all of the world, and moved as a whole to its place on the land by the game itself
            const bool standing = shape.function == 0x274690u || shape.function == 0x274790u || shape.function == 0x275730u || shape.function == 0x275830u;
            if (!shape.flat || (!standing && shape.function != kMission))
                return false;
            if (shape.function == kMission)
            {
                if (width >= kWidth || shape.top < 1.0f || shape.bottom > 511.0f)
                    return true; // the green bars
                if (shape.left > 1.0f)
                    return false;
                left = 0.0f; // the paper comes from the side
                right = kWidth * 0.5f + (shape.right - kWidth * 0.5f) * kNarrower;
                return true;
            }
            // The pieces of one place stay together. The dots of a road are drawn as one thing too, but each has its own
            // place on the land.
            constexpr uint32_t kRoad = 0x275730;
            const float middle = (shape.left + shape.right) * 0.5f;
            if (shape.function == kRoad || thing.object != shape.object || std::fabs(middle - thing.middle) > 60.0f)
                thing = {shape.object, middle};
            left = thing.middle + (shape.left - thing.middle) * kNarrower;
            right = left + width * kNarrower;
            return true;
        }

    }

    // The main menu: its pattern and the bar behind what is chosen came in from beyond the left side.
    namespace hub
    {
        constexpr uint32_t kDraw = 0x1A8990;
        std::atomic<int> shown{0}; // for so many pictures from now on; the graphics part looks at it from its own thread
        PS2Runtime::RecompiledFunction draw = nullptr;

        bool place(const GSMarks::Shape &shape, float &left, float &right)
        {
            const float width = shape.right - shape.left, height = shape.bottom - shape.top;
            if (!shape.flat)
                return false;
            if (std::fabs(width - 256.0f) < 0.5f && std::fabs(height - 146.3f) < 1.0f)
                return true; // a piece of the pattern
            if (shape.left > 0.0f || shape.right < 200.0f || shape.right > 260.0f || shape.top < 190.0f || shape.bottom > 300.0f)
                return false;
            left = 0.0f;
            right = 256.0f + (shape.right - 256.0f) * kNarrower;
            return true;
        }

        void onDraw(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
        {
            shown = 3;
            draw(rdram, ctx, runtime);
        }

        void apply(PS2Runtime &runtime)
        {
            draw = runtime.lookupFunction(kDraw);
            (void)runtime.replaceFunction(kDraw, onDraw);
        }
    }

    // The game keeps a list of what it will draw, sorted into layers. A mark goes in front of everything of the interface,
    // so that the graphics part knows what it is drawing.
    namespace marks
    {
        constexpr uint32_t kPresent = 0x1C46B0, kMark = 0x1AA508; // the second one is empty space between two functions
        constexpr uint32_t kLayers = 0x54EEE0, kNodesUsed = 0x517A68, kNodes = 0x517A6C, kMostNodes = 0x800;
        constexpr uint32_t kPictureBreaks = 0x2458A0; // the picture itself in pieces, on the way into a fight
        constexpr uint32_t kShop = 0x2B3C30;
        constexpr uint32_t kLayerCount = 0x65F, kInterface = 0x638; // layers from here on lie over the world
        PS2Runtime::RecompiledFunction present = nullptr;

        uint32_t word(uint8_t *rdram, uint32_t address)
        {
            uint32_t value;
            std::memcpy(&value, getMemPtr(rdram, address), sizeof(value));
            return value;
        }
        void setWord(uint8_t *rdram, uint32_t address, uint32_t value)
        {
            std::memcpy(getMemPtr(rdram, address), &value, sizeof(value));
        }

        // One of the drawing functions: given where the commands go and an entry of the list, it returns where they end.
        void mark(uint8_t *rdram, R5900Context *ctx, PS2Runtime *)
        {
            const uint32_t at = GPR_U32(ctx, 4), next = GPR_U32(ctx, 5);
            const uint64_t value = next == 0u ? GSMarks::value(0u, 0u) : GSMarks::value(word(rdram, next + 4u), word(rdram, next + 8u));
            const uint32_t commands[12] = {0x10000002u, 0u, 0u, 0x50000002u, 0x00008001u, 0x10000000u, 0xEu, 0u,
                                           static_cast<uint32_t>(value), static_cast<uint32_t>(value >> 32), 0x62u, 0u};
            std::memcpy(getMemPtr(rdram, at), commands, sizeof(commands));
            SET_GPR_U32(ctx, 2, at + sizeof(commands));
            ctx->pc = GPR_U32(ctx, 31);
        }

        bool mapFunction(uint32_t function)
        {
            return function >= 0x274590u && function <= 0x276B30u;
        }

        // Where on a wide screen everything goes that is not simply narrowed.
        bool place(const GSMarks::Shape &shape, float &left, float &right)
        {
            if (mapFunction(shape.function))
                return map::place(shape, left, right);
            if (shape.function == kPictureBreaks)
                return true;
            if (shape.function == kShop)
            {
                // The board at the top and the shade over the room reach from side to side; what is written stays in shape.
                const float width = shape.right - shape.left, height = shape.bottom - shape.top;
                if (shape.flat && ((shape.top <= 0.0f && shape.bottom <= 90.0f && width == 256.0f) || (std::fabs(width - 128.0f) < 0.5f && (std::fabs(height - 146.3f) < 1.0f || shape.bottom >= 511.0f))))
                    return true;
                // The round sign that turns behind the list grows until it is larger than the picture, and stays round.
                constexpr float kSign = 100.0f, kMiddle = 256.0f;
                if (!shape.flat || width < kSign || height < kSign)
                    return false;
                left = kMiddle + (shape.left - kMiddle) * kNarrower;
                right = kMiddle + (shape.right - kMiddle) * kNarrower;
                return true;
            }
            return hub::shown > 0 && hub::place(shape, left, right);
        }

        void onPresent(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
        {
            keepBeyond(rdram);
            uint32_t used = word(rdram, kNodesUsed);
            const uint32_t nodes = word(rdram, kNodes);
            const auto add = [&](uint32_t next, uint32_t object)
            {
                const uint32_t node = nodes + used++ * 12u;
                setWord(rdram, node, next);
                setWord(rdram, node + 4u, kMark);
                setWord(rdram, node + 8u, object);
                return node;
            };
            for (uint32_t layer = 0u; layer < kLayerCount && nodes != 0u; ++layer)
            {
                const uint32_t head = kLayers + layer * 8u;
                uint32_t before = head, node = word(rdram, head);
                bool marked = false;
                while (node != 0u && used + 2u < kMostNodes)
                {
                    const uint32_t function = word(rdram, node + 4u);
                    const bool map = mapFunction(function);
                    if (map || layer >= kInterface)
                    {
                        setWord(rdram, before, add(node, node));
                        marked = true;
                    }
                    before = node;
                    node = word(rdram, node);
                }
                if (marked && node == 0u)
                {
                    const uint32_t end = add(0u, 0u);
                    setWord(rdram, before, end);
                    setWord(rdram, head + 4u, end);
                }
            }
            setWord(rdram, kNodesUsed, used);
            hub::shown = std::max(hub::shown.load() - 1, 0);
            static const bool wide = HostSettings::Bool("widescreen", true);
            if (wide)
                GSMarks::useLayout(place, 3);
            present(rdram, ctx, runtime);
        }

        void apply(PS2Runtime &runtime)
        {
            (void)runtime.replaceFunction(kMark, mark);
            present = runtime.lookupFunction(kPresent);
            (void)runtime.replaceFunction(kPresent, onPresent);
        }
    }

    // The title picture is made of pieces: a moving sky, the people, the name of the game and the menu. On a wide screen
    // the sky covers all of it and the people stand further apart, each in their own shape. The one at the right is cut
    // off by the edge of the picture and stays there.
    namespace title
    {
        // The screen's states, one of which runs in every step: coming, "press start", the menu, going.
        constexpr uint32_t kStates[] = {0x1AAE30, 0x1AADD0, 0x1AAD00, 0x1AACC0, 0x1AAC40, 0x1AAA90, 0x1AAA20, 0x1AA970, 0x1AA720};
        constexpr float kWidth = 512.0f;
        PS2Runtime::RecompiledFunction states[std::size(kStates)]{};

        constexpr GS::FlatBox kFirst{150, 208, 238, 469}; // Choji, who is drawn before all the others

        bool place(const GS::FlatBox &box, float &left, float &right)
        {
            static bool people = false; // the sky and its sparks come first
            static bool elsewhere = false; // the menu after it begins before this is over, and has larger papers than anything here
            const float width = box.right - box.left;
            if (box.left <= 0.5f && box.left >= -0.5f && box.top <= 0.5f && box.top >= -0.5f && box.right <= 257.0f && box.bottom > 250.0f)
                people = elsewhere = false;
            elsewhere = elsewhere || width > 560.0f;
            if (elsewhere)
                return false;
            const auto near = [](float a, float b) { return std::fabs(a - b) < 2.0f; };
            people = people || (near(box.left, kFirst.left) && near(box.top, kFirst.top) && near(box.right, kFirst.right) && near(box.bottom, kFirst.bottom));
            if (!people || width > 500.0f)
                return true; // across the whole width, as it is
            // The people stay together as they were drawn, at the right side, which cuts Naruto. The name and the rights go left.
            constexpr float kMargin = 12.0f;
            const bool ofLeft = box.top > 450.0f || box.bottom < 200.0f;
            left = ofLeft ? kMargin + box.left * kNarrower : kWidth - (kWidth - box.left) * kNarrower;
            right = left + width * kNarrower;
            return true;
        }

        template <size_t N>
        void onState(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
        {
            GS::UseFlatLayout(place, 3);
            states[N](rdram, ctx, runtime);
        }

        template <size_t... N>
        void replace(PS2Runtime &runtime, std::index_sequence<N...>)
        {
            ((states[N] = runtime.lookupFunction(kStates[N]), (void)runtime.replaceFunction(kStates[N], onState<N>)), ...);
        }

        void apply(PS2Runtime &runtime)
        {
            replace(runtime, std::make_index_sequence<std::size(kStates)>{});
        }
    }

    // Two of the C library's functions, here with a double in a whole register. The arrow on the small map is turned by
    // them; the runtime's own ones expect a float and left it pointing only up or to the side.
    template <uint64_t (*Work)(uint64_t)>
    void onDouble(uint8_t *, R5900Context *ctx, PS2Runtime *)
    {
        SET_GPR_U64(ctx, 2, Work(GPR_U64(ctx, 4)));
        ctx->pc = GPR_U32(ctx, 31);
    }
    uint64_t arcTangent(uint64_t bits)
    {
        double value;
        std::memcpy(&value, &bits, sizeof(value));
        value = std::atan(value);
        std::memcpy(&bits, &value, sizeof(bits));
        return bits;
    }
    uint64_t withoutSign(uint64_t bits)
    {
        return bits & 0x7FFFFFFFFFFFFFFFull;
    }

    void apply(PS2Runtime &runtime)
    {
        (void)runtime.replaceFunction(0x116510u, onDouble<arcTangent>);
        (void)runtime.replaceFunction(0x116A20u, onDouble<withoutSign>);
        mouse::apply(runtime);
        click::apply(runtime);
        marks::apply(runtime);
        projection = runtime.lookupFunction(kProjection);
        (void)runtime.replaceFunction(kProjection, worldProjection);
        GSSmooth::SetBeyond(beyond());
        if (HostSettings::Bool("widescreen", true))
        {
            ScreenPlace<0>::replace(runtime, 0x1BAAC0, 5u, true);
            ScreenPlace<1>::replace(runtime, 0x23A1F0, 5u, true);
            ScreenPlace<2>::replace(runtime, 0x2C5E70, 4u, false);
            GS::SetWideScreen({kNarrower, 0x80u, 512.0f, 2147483647.0});
            title::apply(runtime);
            hub::apply(runtime);
        }
        else
            GS::SetWideScreen({1.0f, 0x80u, 512.0f, 2147483647.0});
        PSPadBackend::setGameDeadZone(kDeadZone);
        // PS2X_OLD_CONTROL=1 keeps the game's own way, to compare.
        if (std::getenv("PS2X_OLD_CONTROL") == nullptr)
            (void)runtime.replaceFunction(kSetControl, setControl);
        if (std::getenv("PS2X_OLD_SCENE_CAMERA") == nullptr)
            (void)runtime.replaceFunction(kSceneCameraGoOn, sceneCameraGoOn);
    }
}

PS2_REGISTER_GAME_OVERRIDE("Naruto UC2 controls", "SLES_550.90", 0x100008, 0, apply)
