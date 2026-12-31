// Naruto: Uzumaki Chronicles 2 (Europe): the game's side of the page for testing: its scenes, jumping to them, and money.
#include "game_overrides.h"
#include "ps2_runtime.h"
#include "ps2_runtime_macros.h"
#include "runtime/host_test.h"

#include <chrono>
#include <cstdint>
#include <cstdlib>
#include <iostream>
#include <vector>

namespace
{
    constexpr uint32_t kReadPads = 0x1DB420;  // once a step
    constexpr uint32_t kPlace = 0x548B90;     // chapter and scene, two more numbers, and the same four for the next one
    constexpr uint32_t kNextPlace = 0x548BA0;
    constexpr uint32_t kMoney = 0x548CBC;
    constexpr uint32_t kStage = 0x5178C0;     // the object that changes the scenes

    // How many scenes each chapter has. The numbers between are not used.
    constexpr struct
    {
        int chapter, scenes;
    } kChapters[] = {{2, 12}, {10, 1}, {11, 8}, {12, 8}, {26, 1}, {27, 1}, {28, 1}, {29, 1}, {30, 1}, {31, 1}, {32, 1}, {33, 1},
                     {34, 1}, {35, 2}, {36, 1}, {37, 2}, {38, 1}, {39, 1}, {41, 4}, {42, 8}, {43, 7}, {44, 18}, {45, 8}, {46, 13}, {49, 8},
                     {50, 9}, {51, 25}, {52, 22}, {54, 10}, {55, 5}, {60, 4}, {61, 10}, {62, 10}, {63, 6}, {64, 5}, {65, 5}, {66, 3}, {67, 10},
                     {1, 5}}; // the arenas for two players: from there the game only goes back to choosing the fighters

    PS2Runtime::RecompiledFunction readPads = nullptr;

    // The game's own way of going on to another scene.
    void go(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime, uint32_t stage, HostTest::Place place)
    {
        std::cerr << "[test] going to scene " << place.chapter << "/" << place.scene << std::endl;
        WRITE8(stage + 0x78u, 0u);                                    // not to the map of the world
        WRITE16(stage + 0x7Eu, 0u);                                   // no title of a chapter before it
        WRITE8(stage + 0x84u, (READ8(stage + 0x84u) & ~0x20u) | 8u); // now, without asking whether to save
        WRITE8(stage + 0x87u, READ8(stage + 0x87u) & ~4u);
        WRITE32(kNextPlace, static_cast<uint32_t>(place.chapter));
        WRITE32(kNextPlace + 4u, static_cast<uint32_t>(place.scene));
        WRITE32(kNextPlace + 8u, 0u);
        WRITE16(kNextPlace + 12u, 0u);
    }

    std::vector<HostTest::Place> tour;

    // PS2X_TEST_TOUR=<seconds>[:<first>]: goes through all scenes by itself, so long in each.
    void goOn(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime, uint32_t stage)
    {
        using Clock = std::chrono::steady_clock;
        static const char *const wish = std::getenv("PS2X_TEST_TOUR");
        if (!wish || stage == 0u)
            return;
        static char *rest = nullptr;
        static const long seconds = std::strtol(wish, &rest, 10);
        static size_t next = *rest == ':' ? std::strtoul(rest + 1, nullptr, 10) : 0u;
        static Clock::time_point since = Clock::now();
        if (Clock::now() - since < std::chrono::seconds(seconds))
            return;
        since = Clock::now();
        if (next < tour.size())
        {
            std::cerr << "[test] tour " << next << " of " << tour.size() << std::endl;
            go(rdram, ctx, runtime, stage, tour[next++]);
        }
        else
            std::cerr << "[test] tour done" << std::endl;
    }

    void onReadPads(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
    {
        const uint32_t stage = READ32(kStage);
        if (int money = 0; HostTest::TakeMoney(money))
            WRITE32(kMoney, static_cast<uint32_t>(money));
        if (HostTest::Place place; stage != 0u && HostTest::TakeJump(place))
            go(rdram, ctx, runtime, stage, place);
        goOn(rdram, ctx, runtime, stage);
        HostTest::Now({static_cast<int>(READ32(kPlace)), static_cast<int>(READ32(kPlace + 4u))}, static_cast<int>(READ32(kMoney)), stage != 0u);
        readPads(rdram, ctx, runtime);
    }

    void apply(PS2Runtime &runtime)
    {
        if (!HostTest::On())
            return;
        std::vector<HostTest::Place> places;
        for (const auto &[chapter, scenes] : kChapters)
            for (int scene = 1; scene <= scenes; ++scene)
                places.push_back({chapter, scene});
        for (const HostTest::Place &place : places)
            if (place.chapter != 1 && !(place.chapter == 2 && place.scene == 11)) // from there it does not go on
                tour.push_back(place);
        HostTest::Offer(std::move(places));
        readPads = runtime.lookupFunction(kReadPads);
        (void)runtime.replaceFunction(kReadPads, onReadPads);
    }
}

PS2_REGISTER_GAME_OVERRIDE("Naruto UC2 test", "SLES_550.90", 0x100008, 0, apply)
