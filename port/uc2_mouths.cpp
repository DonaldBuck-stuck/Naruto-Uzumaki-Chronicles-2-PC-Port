// Naruto: Uzumaki Chronicles 2 (Europe): the mouths of talking characters.
// The disc has one set of mouth movements, made for the English voices, and plays it with the Japanese ones too.
// With the Japanese voices the movement is made here from the spoken line itself.
#include "game_overrides.h"
#include "ps2_runtime.h"
#include "ps2_runtime_macros.h"
#include "runtime/ps2_disc_file.h"

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <string>
#include <vector>

namespace
{
    constexpr uint32_t kNextShape = 0x2E0710;  // which shape the mouth has in this step
    constexpr uint32_t kPictureRate = 0x1F6880; // only the movement of mouths asks for it
    constexpr uint32_t kVoice = 0x517C0C;      // 1 = Japanese
    constexpr uint32_t kTrackInLine = 0x80;    // where the state of the movement is in a line of a dialogue
    constexpr uint32_t kSpokenInLine = 6;      // the number of its recording
    constexpr float kStepsPerSecond = 30.0f;

    // The game's names of shapes: it draws a and e wide open, i and o half open, u and n nearly shut.
    enum Shape : uint8_t
    {
        kWide = 0,
        kHalf = 1,
        kSmall = 2,
        kShut = 7
    };

    uint32_t big(const uint8_t *at, int bytes)
    {
        uint32_t value = 0u;
        for (int i = 0; i < bytes; ++i)
            value = value << 8 | at[i];
        return value;
    }

    uint32_t little(const uint8_t *at)
    {
        uint32_t value;
        std::memcpy(&value, at, sizeof(value));
        return value;
    }

    // One recording of the disc (CRI ADX, one voice), as sound.
    std::vector<float> decode(const std::vector<uint8_t> &data, float &rate)
    {
        std::vector<float> sound;
        constexpr size_t kBlock = 18u;
        if (data.size() < 20u || big(data.data(), 2) != 0x8000u || data[4] != 3u || data[5] != kBlock || data[6] != 4u || data[7] != 1u || data[19] != 0u)
            return sound;
        rate = static_cast<float>(big(&data[8], 4));
        const size_t samples = big(&data[12], 4);
        if (rate < 4000.0f || samples > 48000u * 120u)
            return sound;
        const float a = std::sqrt(2.0f) - std::cos(2.0f * 3.14159265f * static_cast<float>(big(&data[16], 2)) / rate);
        const float b = std::sqrt(2.0f) - 1.0f;
        const float c = (a - std::sqrt((a + b) * (a - b))) / b;
        const int first = static_cast<int>(c * 8192.0f), second = static_cast<int>(c * c * -4096.0f);
        int before = 0, earlier = 0;
        sound.reserve(samples);
        for (size_t at = big(&data[2], 2) + 4u; at + kBlock <= data.size() && sound.size() < samples; at += kBlock)
        {
            const int scale = static_cast<int>(big(&data[at], 2)) + 1;
            for (int i = 0; i < 32 && sound.size() < samples; ++i)
            {
                int nibble = data[at + 2u + i / 2u] >> ((i & 1) ? 0 : 4) & 15;
                nibble -= nibble > 7 ? 16 : 0;
                const int value = std::clamp(((first * before + second * earlier) >> 12) + nibble * scale, -32768, 32767);
                earlier = before;
                before = value;
                sound.push_back(static_cast<float>(value));
            }
        }
        return sound;
    }

    // Shapes for each step: how open the mouth is follows the loudness; dull vowels (u, o) are smaller than bright ones,
    // hissing consonants and the dips between syllables shut it.
    std::vector<uint8_t> shapesOf(const std::vector<float> &sound, float rate)
    {
        const float step = rate / kStepsPerSecond;
        const size_t steps = static_cast<size_t>(static_cast<float>(sound.size()) / step);
        std::vector<float> loud(steps), bright(steps);
        for (size_t i = 0; i < steps; ++i)
        {
            const size_t from = static_cast<size_t>(static_cast<float>(i) * step), to = std::min(sound.size(), static_cast<size_t>(static_cast<float>(i + 1u) * step));
            double sum = 0.0, changes = 0.0;
            for (size_t j = std::max<size_t>(from, 1u); j < to; ++j)
            {
                sum += static_cast<double>(sound[j]) * sound[j];
                changes += static_cast<double>(sound[j] - sound[j - 1u]) * (sound[j] - sound[j - 1u]);
            }
            loud[i] = static_cast<float>(std::sqrt(sum / std::max<size_t>(to - from, 1u)));
            // As it would be at 48 kHz, whatever the rate of the recording.
            bright[i] = sum > 0.0 ? static_cast<float>(std::sqrt(changes / sum)) * rate / 48000.0f : 0.0f;
        }
        std::vector<float> sorted(loud);
        std::sort(sorted.begin(), sorted.end());
        const float full = steps != 0u ? std::max(sorted[steps * 9u / 10u], 300.0f) : 1.0f;

        std::vector<uint8_t> shapes(steps, kShut);
        size_t since = 0u; // the step in which the present shape began
        for (size_t i = 0; i < steps; ++i)
        {
            const float level = loud[i] / full;
            // A dip: clearly quieter than shortly before and after.
            const float earlier = std::max(i >= 1u ? loud[i - 1u] : 0.0f, i >= 2u ? loud[i - 2u] : 0.0f);
            const float later = std::max(i + 1u < steps ? loud[i + 1u] : 0.0f, i + 2u < steps ? loud[i + 2u] : 0.0f);
            const bool dip = loud[i] < 0.75f * std::min(earlier, later);
            uint8_t shape;
            if (level < 0.12f || bright[i] > 0.3f || dip)
                shape = kShut;
            else if (level < 0.35f)
                shape = kSmall;
            else if (bright[i] < 0.062f)
                shape = level > 0.7f ? kHalf : kSmall;
            else if (bright[i] < 0.12f)
                shape = level > 0.6f ? kWide : kHalf;
            else
                shape = level > 0.9f ? kWide : kHalf;
            // The mouth isn't quicker than about ten shapes a second.
            if (i != 0u && shape != shapes[i - 1u] && i - since < 3u)
                shape = shapes[i - 1u];
            if (i == 0u || shape != shapes[i - 1u])
                since = i;
            shapes[i] = shape;
        }
        return shapes;
    }

    // The movement for a recording of the Japanese voices; empty when it can't be read.
    const std::vector<uint8_t> &movement(int recording)
    {
        static int last = -1;
        static std::vector<uint8_t> shapes;
        if (recording == last)
            return shapes;
        last = recording;
        shapes.clear();
        const std::string file = "\\XAJP\\XAVOICE.AFS;1";
        uint8_t head[8], place[8];
        if (!ps2_stubs::readCdFile(file, 0u, head, sizeof(head)) || std::memcmp(head, "AFS", 4u) != 0 || static_cast<uint32_t>(recording) >= little(head + 4) ||
            !ps2_stubs::readCdFile(file, 8u + static_cast<uint64_t>(recording) * 8u, place, sizeof(place)))
            return shapes;
        const uint32_t size = little(place + 4);
        if (size == 0u || size > 8u * 1024u * 1024u)
            return shapes;
        std::vector<uint8_t> data(size);
        if (!ps2_stubs::readCdFile(file, little(place), data.data(), data.size()))
            return shapes;
        float rate = 0.0f;
        const std::vector<float> sound = decode(data, rate);
        if (!sound.empty())
            shapes = shapesOf(sound, rate);
        return shapes;
    }

    PS2Runtime::RecompiledFunction nextShape = nullptr;

    void onNextShape(uint8_t *rdram, R5900Context *ctx, PS2Runtime *runtime)
    {
        const uint32_t track = GPR_U32(ctx, 4);
        if (READ32(kVoice) == 1u && track != 0u && READ32(track) != 0u)
        {
            const int16_t recording = static_cast<int16_t>(READ16(track - kTrackInLine + kSpokenInLine));
            if (recording >= 0)
                if (const std::vector<uint8_t> &shapes = movement(recording); !shapes.empty())
                {
                    const uint32_t at = READ32(track + 8u); // the game counts the steps here as well
                    WRITE32(track + 8u, at + 1u);
                    SET_GPR_S32(ctx, 2, at < shapes.size() ? shapes[at] : kShut);
                    ctx->pc = GPR_U32(ctx, 31);
                    return;
                }
        }
        nextShape(rdram, ctx, runtime);
    }

    // The European game expects 50 pictures a second and hurries the mouths to keep up with the voice. Here it runs at 60.
    void onPictureRate(uint8_t *, R5900Context *ctx, PS2Runtime *)
    {
        SET_GPR_S32(ctx, 2, 60);
        ctx->pc = GPR_U32(ctx, 31);
    }

    void apply(PS2Runtime &runtime)
    {
        nextShape = runtime.lookupFunction(kNextShape);
        (void)runtime.replaceFunction(kNextShape, onNextShape);
        (void)runtime.replaceFunction(kPictureRate, onPictureRate);
    }
}

PS2_REGISTER_GAME_OVERRIDE("Naruto UC2 mouths", "SLES_550.90", 0x100008, 0, apply)
