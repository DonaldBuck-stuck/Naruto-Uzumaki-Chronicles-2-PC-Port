// Naruto: Uzumaki Chronicles 2 (Europe): choosing with the mouse in the game's menus and on its map.
// A menu asks for the buttons once per step and keeps the number of what is chosen. The mouse answers in place of the
// buttons until the number is the one it points at, so that the game does everything as it does with a gamepad.
#include "game_overrides.h"
#include "ps2_runtime.h"
#include "ps2_runtime_macros.h"
#include "runtime/host_keys.h"
#include "runtime/host_mouse.h"
#include "runtime/host_settings.h"

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <iterator>
#include <utility>

namespace
{
    constexpr uint32_t kReadPads = 0x1DB420, kPressed = 0x1DB2A0, kRepeated = 0x1DB120, kAction = 0x27EB80, kLanguagePads = 0x2C5240;
    constexpr uint32_t kRunning = 0x517BC8; // the task the game is running; what it works with lies 0x50 into its memory
    constexpr uint32_t kRunningSmall = 0x517BC4, kTitle = 0x1AAA90; // small tasks have a list of their own, among them the title

    // The game's own numbers for what a button means.
    enum Action { kStart = 0, kConfirm = 3, kBack = 4, kUp = 6, kDown = 7, kLeft = 8, kRight = 9, kPreviousPage = 10, kTurnLeft = 11, kNextPage = 12, kTurnRight = 13, kMapUp = 14, kNext = 22, kActions = 25 };

    PS2Runtime::RecompiledFunction readPads = nullptr, pressed = nullptr, repeated = nullptr, action = nullptr, languagePads = nullptr;

    struct Mouse
    {
        float x = 256.0f, y = 256.0f;           // in the game's picture, which is 512 units wide and high
        float clickX = 0.0f, clickY = 0.0f;
        int click = 0, back = 0;                // steps for which a click is still waiting for its menu
        int wheel = 0;                          // notches waiting, up is positive
        bool leads = false;                     // moved since a button was last used to choose
        uint32_t clicks = 0u, backs = 0u;
    } mouse;
    constexpr int kPatience = 30;

    // Something further away in a list that turns: it is gone to, and then it may be confirmed.
    struct Goal
    {
        uint32_t menu = 0u;
        int value = 0, steps = 0;
        bool more = false, confirm = false;
    } goal;

    uint32_t step = 0u;

    class Menu;
    bool eachAlone(void (*screen)(Menu &)); // a menu in which each player chooses for themselves

    class Menu
    {
    public:
        uint32_t function = 0u, data = 0u, planned = 0xFFFFFFFFu;
        uint8_t *rdram = nullptr;
        float x = 0.0f, y = 0.0f; // where the mouse points, or where it clicked
        float wideX = 0.0f;       // the same on the whole picture; x is as if the menu filled the old narrow one
        bool click = false;

        struct Number
        {
            uint32_t address;
            char size; // b, s or i
        };

        uint32_t word(uint32_t address) const
        {
            uint32_t value;
            std::memcpy(&value, getConstMemPtr(rdram, address), sizeof(value));
            return value;
        }
        int read(Number number) const
        {
            const uint32_t value = word(number.address & ~3u) >> ((number.address & 3u) * 8u);
            return number.size == 'b' ? static_cast<int8_t>(value) : number.size == 's' ? static_cast<int16_t>(value) : static_cast<int32_t>(value);
        }
        void write(Number number, int value) const
        {
            std::memcpy(getMemPtr(rdram, number.address), &value, number.size == 'b' ? 1u : number.size == 's' ? 2u : 4u);
        }
        Number i(uint32_t offset) const { return {data + offset, 'i'}; }
        Number s(uint32_t offset) const { return {data + offset, 's'}; }
        Number b(uint32_t offset) const { return {data + offset, 'b'}; }

        // What the menu is told when it asks. ends: this is all the click was for.
        void press(int which, bool ends = false)
        {
            m_pressed[which] = true;
            m_ends[which] = ends;
        }

        bool within(float left, float right, float top, float bottom) const
        {
            return x >= left && x <= right && y >= top && y <= bottom;
        }

        // A place to click on that stands for a button.
        void spot(float left, float right, float top, float bottom, int which)
        {
            if (click && within(left, right, top, bottom))
            {
                press(which, true);
                m_used = true;
            }
        }

        struct Rows
        {
            float left, right, first, apart; // the middle of the first one, and from one to the next
            int shown;
        };
        // Which of the rows is pointed at, -1 for none.
        int rowAt(const Rows &rows) const
        {
            const int row = static_cast<int>(std::floor((y - rows.first) / rows.apart + 0.5f));
            return x >= rows.left && x <= rows.right && row >= 0 && row < rows.shown ? row : -1;
        }

        // Things of which one is chosen by pointing and confirmed by a click.
        void choose(Number chosen, int value, int less, int more, bool confirm = true)
        {
            const int now = read(chosen);
            m_used = m_used || click;
            if (now != value)
            {
                if (mouse.leads || click)
                {
                    // Straight there, however far it is: the game itself takes only the last step.
                    if (std::abs(value - now) > 1)
                        write(chosen, value > now ? value - 1 : value + 1);
                    press(value > now ? more : less);
                }
            }
            else if (click && confirm)
                press(kConfirm, true);
            else
                mouse.click = 0;
        }
        void rows(Number chosen, const Rows &rows, int count, int first = 0, uint32_t confirmed = ~0u)
        {
            const int row = rowAt(rows);
            if (row >= 0 && first + row < count)
                choose(chosen, first + row, kUp, kDown, (confirmed >> std::min(first + row, 31) & 1u) != 0u);
        }
        // Two answers next to each other.
        void answer(Number chosen, int yes, int no, float middle, float height, float half = 75.0f, float around = 22.0f)
        {
            if (!within(middle - half, middle + half, height - around, height + around))
                return;
            const int value = x < middle ? yes : no, now = read(chosen);
            m_used = m_used || click;
            if (now != value)
            {
                if (mouse.leads || click)
                    press(x < middle ? kLeft : kRight);
            }
            else if (click)
                press(kConfirm, true);
        }

        // In a list that turns under a fixed place, pointing would never come to rest: it goes there by a click.
        void turnTo(Number chosen, int away, int count, bool confirm)
        {
            if (!click || count <= 0)
                return;
            m_used = true;
            if (away == 0)
            {
                if (confirm)
                    press(kConfirm, true);
                return;
            }
            goal = {function, ((read(chosen) + away) % count + count) % count, 90, away > 0, confirm};
            mouse.click = 0;
        }
        void goOn(Number chosen, int less, int more)
        {
            if (goal.menu != function || goal.steps <= 0)
                return;
            if (read(chosen) != goal.value)
                press(goal.more ? more : less);
            else
            {
                if (goal.confirm)
                    press(kConfirm);
                goal.steps = 0;
            }
        }

        void turnWheel(int up, int down)
        {
            if (mouse.wheel == 0)
                return;
            const int which = mouse.wheel > 0 ? up : down;
            press(which);
            m_wheel = which;
        }

        void plan(uint8_t *memory, uint32_t menu, void (*screen)(Menu &), bool pointer)
        {
            if (planned == step && function == menu)
                return;
            planned = step;
            function = menu;
            rdram = memory;
            data = menu == kTitle ? word(kRunningSmall) + 0x30u : word(word(kRunning) + 0xCu) + 0x50u;
            std::fill(std::begin(m_pressed), std::end(m_pressed), false);
            std::fill(std::begin(m_ends), std::end(m_ends), false);
            m_wheel = -1;
            m_used = false;
            click = mouse.click > 0;
            wideX = click ? mouse.clickX : mouse.x;
            y = click ? mouse.clickY : mouse.y;
            static const bool wide = HostSettings::Bool("widescreen", true);
            x = wide ? wideX : 256.0f + (wideX - 256.0f) * 0.75f;
            if (pointer)
                HostMouse::menuShown(eachAlone(screen));
            else
                clicksCount = 3;
            if (goal.menu != function)
                goal.steps = 0;
            screen(*this);
            if (mouse.back > 0)
                press(kBack, true);
            if (click && !m_used)
                mouse.click = 0;
        }

        // Whether the mouse stands for the button now.
        bool asked(int which)
        {
            if (which < 0 || which >= kActions || !m_pressed[which])
                return false;
            if (m_ends[which])
                mouse.click = mouse.back = 0;
            if (m_wheel == which)
            {
                mouse.wheel += mouse.wheel > 0 ? -1 : 1;
                m_wheel = -1;
            }
            return true;
        }

        void keepClick() { m_used = true; }
        int clicksCount = 0; // steps for which a click still belongs to a menu without a pointer

    private:
        bool m_pressed[kActions] = {}, m_ends[kActions] = {};
        int m_wheel = -1;
        bool m_used = false;
    } menu;

    // Without anything to point at: a click confirms, the wheel chooses.
    void plain(Menu &m)
    {
        if (m.click)
        {
            m.press(kConfirm, true);
            m.keepClick();
        }
        m.turnWheel(kUp, kDown);
    }

    void acknowledge(Menu &m)
    {
        m.spot(0.0f, 512.0f, 0.0f, 512.0f, kConfirm);
    }

    // Results and the like, which wait for Start; and notes that wait for any of the buttons that go on.
    void goOnWithStart(Menu &m)
    {
        m.spot(0.0f, 512.0f, 0.0f, 512.0f, kStart);
    }
    void goOnWithAny(Menu &m)
    {
        m.spot(0.0f, 512.0f, 0.0f, 512.0f, kNext);
    }

    void titleMenu(Menu &m)
    {
        m.rows(m.i(8), {325.0f, 490.0f, 297.0f, 45.7f, 3}, 3);
        m.turnWheel(kUp, kDown);
    }

    void mainMenu(Menu &m)
    {
        const Menu::Number chosen{m.word(m.data + 0xCu) + 8u, 'i'};
        constexpr float kHeights[] = {149.0f, 192.0f, 242.0f, 291.0f, 333.0f};
        if (m.x >= 60.0f && m.x <= 275.0f)
            for (int i = 0; i < 5; ++i)
                if (std::fabs(m.y - kHeights[i]) <= 21.0f)
                    m.turnTo(chosen, i - 2, 11, true);
        m.goOn(chosen, kUp, kDown);
        m.turnWheel(kUp, kDown);
    }

    void leaveQuestion(Menu &m)
    {
        if (m.read(m.b(0xC)) == 0)
            goOnWithAny(m); // nothing to answer
        else
            m.answer(m.b(0xD), 1, 0, 258.0f, 267.0f);
        m.turnWheel(kLeft, kRight);
    }

    void saveSlots(Menu &m)
    {
        m.rows(m.i(0x32C), {122.0f, 393.0f, 134.0f, 121.4f, 3}, 10, m.read(m.i(0x330)));
        m.turnWheel(kUp, kDown);
    }

    void saveQuestion(Menu &m)
    {
        m.answer(m.i(0x328), 0, 1, 257.0f, 280.0f, 110.0f, 45.0f);
        m.turnWheel(kLeft, kRight);
    }

    // The same for loading.
    void loadSlots(Menu &m)
    {
        m.rows(m.i(0x19C), {122.0f, 393.0f, 134.0f, 121.4f, 3}, 10, m.read(m.i(0x1A0)));
        m.turnWheel(kUp, kDown);
    }

    void loadQuestion(Menu &m)
    {
        m.answer(m.i(0x194), 0, 1, 257.0f, 280.0f, 110.0f, 45.0f);
        m.turnWheel(kLeft, kRight);
    }

    void options(Menu &m)
    {
        m.rows(m.i(0xC), {118.0f, 400.0f, 208.0f, 31.6f, 4}, 4);
        m.turnWheel(kUp, kDown);
    }

    void settings(Menu &m)
    {
        const Menu::Rows rows{117.0f, 395.0f, 159.0f, 32.0f, 7};
        m.rows(m.i(0x10), rows, 7, 0, 0x60u);
        if (const int row = m.rowAt(rows); m.click && row >= 0 && row < 5 && row == m.read(m.i(0x10)))
        {
            m.spot(285.0f, 335.0f, 0.0f, 512.0f, kLeft);
            m.spot(335.0f, 395.0f, 0.0f, 512.0f, kRight);
        }
        m.turnWheel(kUp, kDown);
    }

    void sound(Menu &m)
    {
        const Menu::Rows rows{117.0f, 395.0f, 191.5f, 32.0f, 5};
        const int row = m.rowAt(rows), now = m.read(m.i(0x14));
        m.rows(m.i(0x14), rows, 5, 0, 0x18u);
        if (row == 0 && now == 0)
        {
            m.spot(270.0f, 322.0f, 0.0f, 512.0f, kLeft);
            m.spot(322.0f, 395.0f, 0.0f, 512.0f, kRight);
        }
        // The volume goes to where the button is held.
        if (HostMouse::leftHeld() && (row == 1 || row == 2) && now == row)
        {
            const float at = std::clamp((m.x - 272.0f) / 98.0f, 0.0f, 1.0f) * 128.0f;
            const float volume = static_cast<float>(m.read(m.i(row == 1 ? 0x18 : 0x1C)));
            if (m.x > 262.0f && std::fabs(at - volume) > 4.0f)
                m.press(at > volume ? kRight : kLeft);
        }
        m.turnWheel(kUp, kDown);
    }

    void buttons(Menu &m)
    {
        m.rows(m.i(0x28), {117.0f, 395.0f, 110.0f, 32.0f, 10}, 10, 0, 0x300u);
        m.turnWheel(kUp, kDown);
    }

    void pauseMenu(Menu &m)
    {
        switch (m.read(m.s(6)))
        {
        case 0:
            m.rows(m.s(0x16), {75.0f, 228.0f, 95.0f, 54.5f, 5}, m.read(m.s(0x1E)));
            m.turnWheel(kUp, kDown);
            break;
        case 1:
            for (int tab = 0; tab < 2; ++tab)
                if (m.read(m.s(0x22)) != tab)
                    m.spot(76.0f + 80.0f * tab, 152.0f + 80.0f * tab, 103.0f, 132.0f, tab == 0 ? kLeft : kRight);
            m.rows(m.s(0x26), {78.0f, 229.0f, 177.3f, 27.3f, 7}, m.read(m.s(0x2A)), m.read(m.s(0x1C)));
            m.turnWheel(kUp, kDown);
            break;
        case 2:
            m.rows(m.s(0x16), {240.0f, 436.0f, 74.0f, 110.0f, 3}, m.read(m.s(0x1E)));
            m.turnWheel(kUp, kDown);
            break;
        case 3:
            m.spot(0.0f, 130.0f, 0.0f, 512.0f, kLeft);
            m.spot(382.0f, 512.0f, 0.0f, 512.0f, kRight);
            m.turnWheel(kLeft, kRight);
            break;
        case 4:
        case 5:
            m.answer(m.s(0x16), 1, 0, m.read(m.s(6)) == 4 ? 334.0f : 254.0f, 375.0f); // "Give up?", then whether that is meant
            m.turnWheel(kLeft, kRight);
            break;
        default:
            break;
        }
    }

    void missions(Menu &m)
    {
        constexpr float kEdges[] = {90.0f, 160.0f, 215.0f, 254.0f, 293.0f, 333.0f, 372.0f, 416.0f};
        const Menu::Number tab = m.i(0x1C);
        if (m.y >= 74.0f && m.y <= 108.0f)
            for (int i = 0; i < 7; ++i)
                if (m.x >= kEdges[i] && m.x < kEdges[i + 1])
                    m.turnTo(tab, i - m.read(tab), 7, false);
        m.goOn(tab, kLeft, kRight);
        m.rows(m.s(10), {100.0f, 412.0f, 171.0f, 118.5f, 3}, m.read(m.s(0xE)), m.read(m.s(8)));
        m.turnWheel(kUp, kDown);
    }

    void missionQuestion(Menu &m)
    {
        m.answer(m.b(0x19), 1, 0, 349.0f, 375.0f);
        m.turnWheel(kLeft, kRight);
    }

    // One person at a time, the others behind.
    void survivor(Menu &m)
    {
        m.spot(0.0f, 165.0f, 0.0f, 512.0f, kLeft);
        m.spot(347.0f, 512.0f, 0.0f, 512.0f, kRight);
        m.spot(165.0f, 347.0f, 0.0f, 512.0f, kConfirm);
        m.turnWheel(kLeft, kRight);
    }

    void survivalStages(Menu &m)
    {
        const Menu::Number chosen = m.i(0x28);
        if (const int row = m.rowAt({203.0f, 437.0f, 121.0f, 106.5f, 3}); row >= 0)
            m.turnTo(chosen, row - 1, m.read(m.i(0x30)), true);
        m.goOn(chosen, kUp, kDown);
        m.turnWheel(kUp, kDown);
    }

    void pauseOfThree(Menu &m)
    {
        m.rows(m.s(8), {100.0f, 412.0f, 213.0f, 41.2f, 3}, 3);
        m.turnWheel(kUp, kDown);
    }

    void levels(Menu &m)
    {
        m.spot(65.0f, 105.0f, 10.0f, 45.0f, kLeft);
        m.spot(407.0f, 447.0f, 10.0f, 45.0f, kRight);
        m.rows(m.i(0x18), {240.0f, 436.0f, 180.0f, 25.4f, 6}, m.read(m.i(0x20)));
        m.turnWheel(kUp, kDown);
    }

    void levelAmount(Menu &m)
    {
        m.spot(70.0f, 185.0f, 325.0f, 400.0f, kLeft);
        m.spot(365.0f, 445.0f, 325.0f, 400.0f, kRight);
        m.spot(185.0f, 365.0f, 325.0f, 400.0f, kConfirm);
        m.spot(240.0f, 436.0f, 165.0f, 320.0f, kConfirm);
        m.turnWheel(kRight, kLeft);
    }

    void levelQuestion(Menu &m)
    {
        m.answer(m.b(0x4D), 1, 0, 256.0f, 440.0f, 130.0f, 40.0f);
        m.turnWheel(kLeft, kRight);
    }

    // The board at a village's gate. Of its five planks only those are there that the place has.
    void gate(Menu &m)
    {
        int planks[5], count = 0;
        for (int i = 0; i < 5; ++i)
            if (m.read(m.b(0x34u + 0x20u * static_cast<uint32_t>(i))) != 0)
                planks[count++] = i;
        if (const int row = m.rowAt({72.0f, 250.0f, 104.3f, 45.5f, count}); row >= 0)
            m.choose(m.i(8), planks[row], kUp, kDown);
        m.turnWheel(kUp, kDown);
    }

    void shop(Menu &m)
    {
        m.rows(m.s(8), {75.0f, 250.0f, 123.0f, 55.0f, 5}, 5);
        m.turnWheel(kUp, kDown);
    }

    constexpr Menu::Rows kGoods{224.0f, 434.0f, 131.0f, 27.3f, 7};

    void goods(Menu &m)
    {
        m.rows(m.s(0xC), kGoods, m.read(m.s(0x12)), m.read(m.s(0x10)));
        m.turnWheel(kUp, kDown);
    }

    void howMany(Menu &m)
    {
        m.spot(300.0f, 325.0f, 318.0f, 354.0f, kLeft);
        m.spot(333.0f, 358.0f, 318.0f, 354.0f, kRight);
        m.spot(224.0f, 300.0f, 318.0f, 390.0f, kConfirm);
        m.spot(358.0f, 434.0f, 318.0f, 390.0f, kConfirm);
        m.spot(224.0f, 434.0f, 110.0f, 312.0f, kConfirm);
        m.turnWheel(kRight, kLeft);
    }

    void shopQuestion(Menu &m)
    {
        m.answer(m.s(0x3A), 1, 0, 145.0f, 349.0f, 62.0f);
        m.turnWheel(kLeft, kRight);
    }

    void chipGoods(Menu &m)
    {
        m.rows(m.s(0x1C), kGoods, m.read(m.s(0x22)), m.read(m.s(0x20)));
        m.turnWheel(kUp, kDown);
    }

    void largerPlates(Menu &m)
    {
        m.spot(200.0f, 236.0f, 88.0f, 128.0f, kLeft);
        m.spot(420.0f, 456.0f, 88.0f, 128.0f, kRight);
        m.spot(224.0f, 440.0f, 132.0f, 460.0f, kConfirm);
        m.turnWheel(kLeft, kRight);
    }

    void chips(Menu &m)
    {
        m.spot(196.0f, 240.0f, 6.0f, 38.0f, kPreviousPage);
        m.spot(394.0f, 444.0f, 6.0f, 38.0f, kNextPage);
        const Menu::Number kind = m.s(0x18);
        if (m.click && m.within(83.0f, 226.0f, 152.0f, 180.0f))
            m.turnTo(kind, std::clamp(static_cast<int>((m.x - 83.0f) / 20.4f), 0, 6) - m.read(kind), 7, false);
        m.goOn(kind, kLeft, kRight);
        m.rows(m.s(0xA), {76.0f, 238.0f, 201.0f, 27.3f, 7}, m.read(m.s(0x10)), m.read(m.s(0xE)));
        m.turnWheel(kUp, kDown);
    }

    // The board has 32 by 30 fields. The game compares the place before and after it asked for the directions.
    void board(Menu &m)
    {
        if (m.click && m.within(243.0f, 437.0f, 123.0f, 398.0f))
        {
            m.press(kConfirm, true);
            m.keepClick();
        }
        m.turnWheel(kTurnLeft, kTurnRight);
    }
    void onBoard(Menu &m, int which)
    {
        if (!mouse.leads || !m.within(243.0f, 437.0f, 123.0f, 398.0f))
            return;
        if (which == kUp)
            m.write(m.s(0x14), std::clamp(static_cast<int>((m.y - 123.0f) / 9.17f), 0, 29));
        else if (which == kLeft)
            m.write(m.s(0x12), std::clamp(static_cast<int>((m.x - 243.0f) / 6.06f), 0, 31));
    }

    void duellist(Menu &m)
    {
        // The second player's list is on the right, and what is known about it lies behind the first one's.
        const bool second = HostKeys::owner() == 1;
        const uint32_t own = second ? 0x30u : 0u;
        const Menu::Number chosen = m.i(own + 0xCu);
        if (const int row = m.rowAt({second ? 342.0f : 72.0f, second ? 440.0f : 170.0f, 123.0f, 41.1f, 7}); row >= 0)
            m.turnTo(chosen, row - 3, m.read(m.i(own + 0x18u)), true);
        m.goOn(chosen, kUp, kDown);
        m.spot(262.0f, 332.0f, 474.0f, 506.0f, kStart);
        m.turnWheel(kUp, kDown);
    }

    bool eachAlone(void (*screen)(Menu &)) { return screen == duellist; }

    // Where the duel is: the chosen place stays in the middle, a neighbour is above and below it.
    void duelPlace(Menu &m)
    {
        const Menu::Number chosen = m.i(0x6C);
        if (const int row = m.rowAt({208.0f, 304.0f, 128.0f, 146.0f, 3}); row >= 0)
            m.turnTo(chosen, row - 1, m.read(m.i(0x78)), true);
        m.goOn(chosen, kUp, kDown);
        m.turnWheel(kUp, kDown);
    }

    // After a lost fight: try again above, back to the title below. Some fights offer nothing to choose.
    void gameOver(Menu &m)
    {
        if (m.read(m.b(0x15)) == 0)
        {
            m.spot(0.0f, 512.0f, 0.0f, 512.0f, kStart);
            return;
        }
        if (const int row = m.rowAt({165.0f, 347.0f, 334.0f, 50.0f, 2}); row >= 0)
            m.choose(m.b(0x14), 1 - row, kDown, kUp);
        m.turnWheel(kUp, kDown);
    }

    // Who goes along: a band of faces that turns, the chosen one stays in its place.
    void team(Menu &m)
    {
        const Menu::Number chosen = m.s(0xA);
        if (const int row = m.rowAt({360.0f, 424.0f, 60.0f, 117.0f, 4}); row >= 0)
            m.turnTo(chosen, row - 1, m.read(m.s(0xE)), true);
        m.goOn(chosen, kUp, kDown);
        m.spot(262.0f, 332.0f, 474.0f, 506.0f, kStart);
        m.turnWheel(kUp, kDown);
    }

    void teamQuestion(Menu &m)
    {
        m.answer(m.b(0x5C), 1, 0, 256.0f, 389.0f);
        m.turnWheel(kLeft, kRight);
    }

    // The map has a cursor of its own, a ring that the stick moves. The mouse moves the same one, as far as it goes itself.
    void worldMap(Menu &m)
    {
        if (!m.click)
            return;
        m.keepClick();
        // As with the button: once the game has found the place under the ring and drawn the way there.
        const bool here = m.read(m.i(8)) == m.read(m.i(0xC)), way = m.read(m.b(0x42)) != 0 && m.read(m.b(0x45)) == 0;
        if (m.read(m.b(0x40)) != 0 && (here || way))
            m.press(kConfirm, true);
    }
    // The game compares the place before and after it asked for the directions, so it is moved in between.
    void onMap(Menu &m, int which)
    {
        static float restX = 0.0f, restY = 0.0f; // less than one unit
        if (which != kMapUp)
            return;
        float x, y, width, height;
        HostMouse::pictureSize(width, height);
        if (!HostMouse::take(x, y) || (x == 0.0f && y == 0.0f))
            return;
        restX += x * 512.0f / width;
        restY += y * 512.0f / height;
        m.write(m.i(0x24), m.read(m.i(0x24)) + static_cast<int>(restX));
        m.write(m.i(0x28), m.read(m.i(0x28)) + static_cast<int>(restY));
        restX -= std::trunc(restX);
        restY -= std::trunc(restY);
    }

    // The functions of the game that ask for buttons, by where they lie.
    struct Asker
    {
        uint32_t from, to;
        void (*screen)(Menu &);
        void (*asked)(Menu &, int action) = nullptr;
        bool pointer = true; // whether the mouse's own pointer is seen
    };
    constexpr Asker kAskers[] = {
        {0x15CBC0, 0x15CE00, gameOver}, {0x16FE50, 0x16FEA0, acknowledge}, {0x16FFC0, 0x170160, loadQuestion}, {0x1701B0, 0x170380, loadSlots},
        {0x170490, 0x170530, acknowledge}, {0x170570, 0x1705C0, acknowledge}, {0x1707A0, 0x170820, acknowledge}, {0x170870, 0x1708D0, acknowledge},
        {0x1A4EC0, 0x1A5440, saveQuestion}, {0x1A5490, 0x1A54F0, acknowledge},
        {0x1A5890, 0x1A58E0, acknowledge}, {0x1A5950, 0x1A5AF0, saveQuestion}, {0x1A5B40, 0x1A5D00, saveSlots},
        {0x1A5D00, 0x1A5D50, acknowledge}, {0x1A5E40, 0x1A5EE0, acknowledge}, {0x1A5F20, 0x1A5F70, acknowledge},
        {0x1A6100, 0x1A61A0, acknowledge}, {0x1A6230, 0x1A6380, saveQuestion}, {0x1A6640, 0x1A6770, saveQuestion},
        {0x1AAA90, 0x1AAC40, titleMenu}, {0x1AFCB0, 0x1B0210, options}, {0x1B04E0, 0x1B0800, settings},
        {0x1B0800, 0x1B0D60, sound}, {0x1B0D60, 0x1B0FF0, buttons}, {0x1F4270, 0x1F4D70, pauseMenu},
        {0x23B0A0, 0x23B800, worldMap, onMap, false}, {0x23DA40, 0x23DD90, gate}, {0x23F760, 0x23FD40, missions},
        {0x23FFF0, 0x240240, missionQuestion}, {0x242BE0, 0x242CA0, goOnWithAny}, {0x243400, 0x2434F0, goOnWithStart}, {0x2435F0, 0x243680, goOnWithStart},
        {0x25C680, 0x25CFB0, duellist}, {0x25CFB0, 0x25D1C0, duelPlace},
        {0x27F620, 0x27FA30, levels}, {0x27FB50, 0x27FFF0, levelAmount}, {0x2800B0, 0x280370, levelQuestion},
        {0x281150, 0x281310, shop}, {0x281440, 0x2816A0, goods}, {0x281870, 0x2819B0, howMany},
        {0x281B10, 0x281C60, shopQuestion}, {0x281FE0, 0x282330, chipGoods}, {0x282520, 0x282790, shopQuestion},
        {0x2829F0, 0x282C40, largerPlates}, {0x282FC0, 0x283150, shopQuestion}, {0x285210, 0x285A10, team},
        {0x286010, 0x286630, teamQuestion}, {0x291FE0, 0x2926C0, chips}, {0x2926C0, 0x292B00, board, onBoard},
        {0x2A8A00, 0x2A8AF0, goOnWithStart}, {0x2ACDB0, 0x2AD040, survivor}, {0x2AD220, 0x2AD450, survivalStages}, {0x2BCEE0, 0x2BD090, goOnWithStart}, {0x2BD090, 0x2BD140, goOnWithStart}, {0x2BDDB0, 0x2BDFD0, pauseOfThree},
        {0x2BEB00, 0x2BEBE0, goOnWithStart}, {0x2BECE0, 0x2BED70, goOnWithStart},
        {0x2BFF10, 0x2C00B0, pauseOfThree}, {0x2C3E40, 0x2C4030, leaveQuestion}, {0x2FC8C0, 0x2FCCE0, mainMenu}};

    const Asker *askerAt(uint32_t address)
    {
        const auto after = std::upper_bound(std::begin(kAskers), std::end(kAskers), address, [](uint32_t a, const Asker &asker) { return a < asker.from; });
        return after != std::begin(kAskers) && address < std::prev(after)->to ? std::prev(after) : nullptr;
    }

    bool isDirection(int which)
    {
        return (which >= kUp && which <= kRight) || (which >= kMapUp && which <= kMapUp + 3);
    }

    void onReadPads(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
    {
        ++step;
        mouse.click = std::max(mouse.click - 1, 0);
        mouse.back = std::max(mouse.back - 1, 0);
        goal.steps = std::max(goal.steps - 1, 0);
        // The clicks first: the place that is read after them is not older than they are.
        const uint32_t clicks = HostMouse::clicks(), backs = HostMouse::rightClicks();
        float x, y;
        HostMouse::pointer(x, y);
        x *= 512.0f;
        y *= 512.0f;
        menu.clicksCount = std::max(menu.clicksCount - 1, 0);
        const bool shown = HostMouse::pointing() || menu.clicksCount > 0;
        if (std::hypot(x - mouse.x, y - mouse.y) >= 1.5f)
        {
            mouse.x = x;
            mouse.y = y;
            mouse.leads = shown;
        }
        const int wheel = HostMouse::takeWheel();
        if (shown)
        {
            if (clicks != mouse.clicks)
            {
                mouse.click = kPatience;
                mouse.clickX = x;
                mouse.clickY = y;
                goal.steps = 0;
            }
            if (backs != mouse.backs)
                mouse.back = kPatience;
            if (wheel != 0)
            {
                mouse.wheel = std::clamp(mouse.wheel + wheel, -5, 5);
                mouse.leads = false; // the list moves under the pointer
            }
        }
        else
            mouse.click = mouse.back = mouse.wheel = 0;
        mouse.clicks = clicks;
        mouse.backs = backs;
        readPads(rdram, ctx, runtime);
    }

    void onAction(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
    {
        const uint32_t back = GPR_U32(ctx, 31);
        const int which = static_cast<int>(GPR_U32(ctx, 4)), pad = static_cast<int>(GPR_U32(ctx, 6));
        action(rdram, ctx, runtime);
        const Asker *const asker = askerAt(back);
        if (ctx->pc != back || asker == nullptr || (eachAlone(asker->screen) ? pad >= 0 && pad != HostKeys::owner() : pad > 0))
            return;
        menu.plan(rdram, asker->from, asker->screen, asker->pointer);
        if (GPR_U32(ctx, 2) != 0u)
        {
            if (isDirection(which))
                mouse.leads = false;
            return;
        }
        if (asker->asked != nullptr)
            asker->asked(menu, which);
        if (menu.asked(which))
            SET_GPR_U32(ctx, 2, 1u);
    }

    void onRaw(PS2Runtime::RecompiledFunction original, uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
    {
        const uint32_t back = GPR_U32(ctx, 31);
        original(rdram, ctx, runtime);
        const Asker *const asker = askerAt(back);
        if (ctx->pc != back || asker == nullptr)
            return;
        menu.plan(rdram, asker->from, asker->screen, asker->pointer);
        const uint32_t held = GPR_U32(ctx, 2);
        if ((held & 0xF00F0u) != 0u)
        {
            mouse.leads = false;
            return;
        }
        // Which of the buttons this one is about is not told, so they are given one after the other.
        constexpr std::pair<int, uint32_t> kButtons[] = {{kUp, 0x10u}, {kDown, 0x40u}, {kLeft, 0x80u}, {kRight, 0x20u}, {kConfirm, 0x2000u}, {kBack, 0x4000u}};
        for (const auto &[which, button] : kButtons)
            if (menu.asked(which))
            {
                SET_GPR_U32(ctx, 2, held | button);
                return;
            }
    }
    void onPressed(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime) { onRaw(pressed, rdram, ctx, runtime); }
    void onRepeated(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime) { onRaw(repeated, rdram, ctx, runtime); }

    // The choice of the languages comes before everything else and reads the gamepad by itself, in every picture. What is chosen
    // it keeps in registers: the page, the voice, the language and the buttons of the picture before.
    void onLanguagePads(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
    {
        constexpr int kPage = 17, kVoice = 18, kLanguage = 19, kBefore = 22;
        constexpr uint32_t kPadConfirm = 0x40u, kPadBack = 0x10u;
        const uint32_t back = GPR_U32(ctx, 31);
        languagePads(rdram, ctx, runtime);
        if (ctx->pc != back)
            return;
        HostMouse::menuShown();
        const uint32_t clicks = HostMouse::clicks(), backs = HostMouse::rightClicks();
        float x, y;
        HostMouse::pointer(x, y);
        x *= 512.0f;
        y *= 512.0f;
        const bool click = clicks != mouse.clicks, moved = std::hypot(x - mouse.x, y - mouse.y) >= 1.5f;
        const bool voices = GPR_U32(ctx, kPage) == 1u;
        const int row = static_cast<int>(std::floor((y - (voices ? 239.0f : 197.0f)) / 47.4f + 0.5f));
        const bool onRow = x >= 165.0f && x <= 347.0f && row >= 0 && row < (voices ? 2 : 5);
        if (onRow && (moved || click))
            SET_GPR_U32(ctx, voices ? kVoice : kLanguage, static_cast<uint32_t>(row));
        uint32_t pressedNow = 0u;
        if (onRow && click)
            pressedNow = kPadConfirm;
        else if (voices && backs != mouse.backs)
            pressedNow = kPadBack;
        if (pressedNow != 0u && (GPR_U32(ctx, kBefore) & pressedNow) == 0u)
            SET_GPR_U32(ctx, 2, GPR_U32(ctx, 2) | pressedNow);
        if (moved)
        {
            mouse.x = x;
            mouse.y = y;
        }
        mouse.clicks = clicks;
        mouse.backs = backs;
        (void)HostMouse::takeWheel();
    }

    // The pointer is a kunai, tip to the upper left: a blade with an edge along its middle, a wrapped handle and a ring.
    uint32_t kunaiAt(float along, float across)
    {
        const auto color = [](int r, int g, int b) { return 0xFF000000u | static_cast<uint32_t>(b) << 16 | static_cast<uint32_t>(g) << 8 | static_cast<uint32_t>(r); };
        const float side = std::fabs(across);
        const auto part = [&](float grow) -> int
        {
            const float widest = 0.36f;
            const float blade = along < widest ? along / widest * 0.115f : 0.115f - (along - widest) / 0.17f * 0.085f;
            if (along >= -grow && along <= 0.53f && side <= blade + grow)
                return 1;
            if (along >= 0.52f && along <= 0.80f + grow && side <= 0.030f + grow)
                return 2;
            const float ring = std::hypot(along - 0.885f, across);
            return ring <= 0.092f + grow && ring >= 0.050f - grow ? 3 : 0;
        };
        switch (part(0.0f))
        {
        case 1:
            if (side < 0.010f)
                return color(236, 240, 246);
            return across < 0.0f ? color(150, 160, 176) : color(84, 92, 108);
        case 2:
            return std::fmod(along * 22.0f + across * 9.0f + 10.0f, 1.0f) < 0.24f ? color(150, 132, 104) : color(238, 226, 200);
        case 3:
            return std::hypot(along - 0.885f, across) > 0.071f ? color(96, 104, 120) : color(150, 160, 176);
        default:
            return part(0.017f) != 0 ? color(16, 18, 26) : 0u;
        }
    }
    void drawKunai(int size, uint8_t *rgba)
    {
        constexpr int kFine = 4;
        constexpr float kLean = 0.7071068f;
        for (int py = 0; py < size; ++py)
            for (int px = 0; px < size; ++px)
            {
                uint32_t sums[4] = {};
                for (int k = 0; k < kFine * kFine; ++k)
                {
                    const float x = (static_cast<float>(px) + (static_cast<float>(k % kFine) + 0.5f) / kFine) / static_cast<float>(size) - 0.02f;
                    const float y = (static_cast<float>(py) + (static_cast<float>(k / kFine) + 0.5f) / kFine) / static_cast<float>(size) - 0.02f;
                    constexpr float kLength = 0.80f; // of the kunai along the diagonal
                    const uint32_t c = kunaiAt((x + y) * kLean * kLength, (x - y) * kLean * kLength);
                    if (c != 0u)
                        for (int i = 0; i < 4; ++i)
                            sums[i] += c >> (i * 8) & 0xFFu;
                }
                uint8_t *const out = rgba + (py * size + px) * 4;
                const uint32_t covered = sums[3] / 255u;
                for (int i = 0; i < 3; ++i)
                    out[i] = static_cast<uint8_t>(covered != 0u ? sums[i] / covered : 0u);
                out[3] = static_cast<uint8_t>(sums[3] / (kFine * kFine));
            }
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
        replace(kRepeated, repeated, onRepeated);
        replace(kAction, action, onAction);
        replace(kLanguagePads, languagePads, onLanguagePads);
        HostMouse::usePointer(drawKunai);
    }
}

PS2_REGISTER_GAME_OVERRIDE("Naruto UC2 pointer", "SLES_550.90", 0x100008, 0, apply)
