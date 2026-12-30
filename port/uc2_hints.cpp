// Naruto: Uzumaki Chronicles 2 (Europe): the keys of the keyboard in place of the gamepad's buttons.
// The game shows its buttons as small pictures, in the menus, over a fight and in its texts. Who plays with the keyboard
// and the mouse sees there the keys that stand for them; each of the two players what they play with.
#include "game_overrides.h"
#include "ps2_runtime.h"
#include "ps2_runtime_macros.h"
#include "runtime/gs/gs_swap.h"
#include "runtime/host_keys.h"
#include "runtime/host_cover.h"
#include "runtime/host_settings.h"

#include <algorithm>
#include <array>
#include <bitset>
#include <cctype>
#include <cmath>
#include <iterator>
#include <string>
#include <utility>
#include <vector>

namespace
{
    enum What { kNothing, kL1, kR1, kL2, kR2, kTriangle, kCircle, kSquare, kCross, kPad, kUpright, kSideways, kStart, kEnglish, kFrench, kGerman, kSpanish, kItalian, kWhats };
    constexpr const char *kButtons[kWhats] = {"", "l1", "r1", "l2", "r2", "triangle", "circle", "square", "cross", "", "", "", "start", "start", "start", "start", "start", "start"};

    // What a picture looks like, roughly: which fields of a coarse grid are bright.
    constexpr int kAcross = 16, kDown = 8;
    using Look = std::bitset<kAcross * kDown>;

    struct Known
    {
        int width, height;
        const char *look; // in hexadecimal
        What what;
    };
    constexpr Known kKnown[] = {
        {24, 16, "000018301870183018301f3000000000", kL1},
        {24, 16, "00003e3036703e303630363000000000", kR1},
        {24, 16, "000010f810d8103010e01ff800000000", kL2},
        {24, 16, "00003ef836d83e3036e036f800000000", kR2},
        {16, 16, "0f0047800fc09ce038703ff800000000", kTriangle},
        {16, 16, "00005fe03030201030301fe000000000", kCircle},
        {16, 16, "00003ff02010201020103ff000000000", kSquare},
        {16, 16, "0c0070300cc083800cc0303800000000", kCross},
        {20, 20, "07000400701044404100060004000000", kPad},
        {8, 12, "0000fff0fff0fff0fff03fc000000000", kUpright},
        {8, 12, "0000fff0fff0fff03fc00f0000000000", kUpright},
        {12, 8, "0fe01fe03fe03fe01fe00fe000000000", kSideways},
        {12, 8, "1fc03fc0ffc0ffc03fc01fc000000000", kSideways},
        {32, 24, "18001fc01f00000029540bd440000000", kStart},
        {32, 24, "00001f001fc0100029040a546cc40000", kStart},
        {28, 24, "0000c0028c628c228c228f2200040000", kL1},
        {28, 24, "0000c0029e629e229222922200040000", kR1},
    };

    int brightness(uint32_t color)
    {
        const uint32_t covers = std::min(color >> 24, 128u);
        return static_cast<int>(std::max({color & 0xFFu, color >> 8 & 0xFFu, color >> 16 & 0xFFu}) * covers / 128u);
    }

    Look lookOf(const GSSwap::Picture &picture)
    {
        std::array<int, kAcross * kDown> fields{};
        int least = 255, most = 0;
        for (int i = 0; i < kAcross * kDown; ++i)
        {
            const int x0 = i % kAcross * picture.width / kAcross, x1 = std::max(x0 + 1, (i % kAcross + 1) * picture.width / kAcross);
            const int y0 = i / kAcross * picture.height / kDown, y1 = std::max(y0 + 1, (i / kAcross + 1) * picture.height / kDown);
            int sum = 0;
            for (int y = y0; y < y1; ++y)
                for (int x = x0; x < x1; ++x)
                    sum += brightness(picture.colors[y * picture.width + x]);
            fields[static_cast<size_t>(i)] = sum / ((x1 - x0) * (y1 - y0));
            least = std::min(least, fields[static_cast<size_t>(i)]);
            most = std::max(most, fields[static_cast<size_t>(i)]);
        }
        Look look;
        for (int i = 0; i < kAcross * kDown; ++i)
            look[static_cast<size_t>(i)] = fields[static_cast<size_t>(i)] > (least + most) / 2;
        return look;
    }

    std::string written(const Look &look)
    {
        std::string text;
        for (size_t i = 0; i < look.size(); i += 4)
            text += "0123456789abcdef"[look[i] * 8 + look[i + 1] * 4 + look[i + 2] * 2 + look[i + 3]];
        return text;
    }

    // "Press start" of the title, in one picture or in two. By their sizes they can be told apart, all but two.
    struct Line
    {
        int width, height;
        What what;
    };
    constexpr Line kLines[] = {{244, 32, kEnglish}, {208, 32, kFrench}, {188, 32, kFrench}, {248, 32, kGerman}, {248, 30, kSpanish}};

    const Line *lineOf(int width, int height)
    {
        const auto line = std::find_if(std::begin(kLines), std::end(kLines), [&](const Line &one) { return one.width == width && one.height == height; });
        return line != std::end(kLines) ? line : nullptr;
    }

    bool wanted(int width, int height)
    {
        constexpr std::pair<int, int> kSizes[] = {{24, 16}, {16, 16}, {20, 20}, {20, 16}, {8, 12}, {12, 8}, {32, 24}, {28, 24}};
        if (lineOf(width, height) != nullptr)
            return true;
        return std::any_of(std::begin(kSizes), std::end(kSizes), [&](const auto &size) { return size.first == width && size.second == height; });
    }

    int know(const GSSwap::Picture &picture)
    {
        if (const Line *const line = lineOf(picture.width, picture.height); line != nullptr)
            return line->what == kGerman && lookOf(picture).test(0) ? kItalian : line->what; // the Italian one begins further up
        const Look look = lookOf(picture);
        const std::string text = written(look);
        int best = 9; // fields that may differ
        What what = kNothing;
        for (const Known &known : kKnown)
        {
            if (known.width != picture.width || known.height != picture.height)
                continue;
            int differ = 0;
            for (size_t i = 0; i < text.size(); ++i)
            {
                const auto value = [](char c) { return static_cast<unsigned>(c <= '9' ? c - '0' : c - 'a' + 10); };
                differ += static_cast<int>(std::bitset<4>(value(text[i]) ^ value(known.look[i])).count());
            }
            if (differ < best)
            {
                best = differ;
                what = known.what;
            }
        }
        return what;
    }

    // Draws in units of the picture's height; across they are narrower, by how much depends on the shape of the screen.
    class Pen
    {
    public:
        Pen(std::vector<GSSwap::Piece> &pieces, float middleX, float middleY) : m_pieces(pieces), m_x(middleX), m_y(middleY)
        {
            static const bool wide = HostSettings::Bool("widescreen", true);
            m_across = wide ? 9.0f / 16.0f : 3.0f / 4.0f;
        }
        using Color = GSSwap::Color;
        float across() const { return m_across; }
        void move(float x) { m_x += x * m_across; }

        void quad(const float (&x)[4], const float (&y)[4], Color c)
        {
            GSSwap::Piece piece{};
            for (int i = 0; i < 4; ++i)
            {
                piece.x[i] = m_x + x[i] * m_across;
                piece.y[i] = m_y + y[i];
                piece.colors[i] = m_shade != nullptr ? m_shade(y[i]) : c;
            }
            piece.layer = m_layer;
            m_pieces.push_back(piece);
        }
        // From now on: which layer the pieces belong to, and their colour by the height instead of the given one.
        using Shade = Color (*)(float y);
        void layer(int number, Shade shade = nullptr)
        {
            m_layer = number;
            m_shade = shade;
        }
        // A rectangle with its corners cut off, by its middle.
        void plate(float x, float y, float width, float height, float corner, Color c)
        {
            const float l = x - width * 0.5f, r = x + width * 0.5f, t = y - height * 0.5f, b = y + height * 0.5f;
            quad({l + corner, r - corner, r, l}, {t, t, t + corner, t + corner}, c);
            quad({l, r, r, l}, {t + corner, t + corner, b - corner, b - corner}, c);
            quad({l, r, r - corner, l + corner}, {b - corner, b - corner, b, b}, c);
        }
        void dot(float x, float y, float radius, Color c)
        {
            constexpr int kCorners = 20;
            constexpr float kTurn = 6.2831853f / kCorners;
            const auto at = [&](int i, float &px, float &py)
            {
                px = x + std::cos(static_cast<float>(i) * kTurn) * radius;
                py = y + std::sin(static_cast<float>(i) * kTurn) * radius;
            };
            for (int i = 0; i < kCorners / 2 - 1; ++i)
            {
                float px[4], py[4];
                at(i, px[0], py[0]);
                at(i + 1, px[1], py[1]);
                at(kCorners - i - 1 - 0, px[3], py[3]);
                at(kCorners - i - 2, px[2], py[2]);
                quad(px, py, c);
            }
        }
        void line(float x0, float y0, float x1, float y1, float thick, Color c, bool beyond = true)
        {
            const float dx = x1 - x0, dy = y1 - y0, length = std::max(std::hypot(dx, dy), 0.001f);
            const float ax = dx / length * thick * 0.5f, ay = dy / length * thick * 0.5f, ex = beyond ? ax : 0.0f, ey = beyond ? ay : 0.0f;
            quad({x0 - ex - ay, x1 + ex - ay, x1 + ex + ay, x0 - ex + ay}, {y0 - ey + ax, y1 + ey + ax, y1 + ey - ax, y0 - ey - ax}, c);
        }

    private:
        std::vector<GSSwap::Piece> &m_pieces;
        float m_x, m_y, m_across;
        int m_layer = 0;
        Shade m_shade = nullptr;
    };

    constexpr Pen::Color kEdge{14, 14, 18}, kFace{70, 72, 82}, kLip{118, 121, 134}, kInk{250, 250, 252}, kMark{255, 176, 40};

    constexpr char kUmlaut = '\x01'; // U with two dots, which have no place in the plain alphabet
    // The letters are lines between the points of a grid, 4 wide and 6 high; a point is two digits.
    const char *strokes(char letter)
    {
        switch (letter)
        {
        case 'A': return "06 01 10 30 41 46,03 43";
        case 'B': return "00 06 36 45 44 33 03,33 42 41 30 00";
        case 'C': return "41 30 10 01 05 16 36 45";
        case 'D': return "00 06 26 44 42 20 00";
        case 'E': return "40 00 06 46,03 33";
        case 'F': return "40 00 06,03 33";
        case 'G': return "41 30 10 01 05 16 36 45 43 23";
        case 'H': return "00 06,40 46,03 43";
        case 'I': return "20 26,10 30,16 36";
        case 'J': return "40 45 36 16 05";
        case 'K': return "00 06,40 03 46";
        case 'L': return "00 06 46";
        case 'M': return "06 00 23 40 46";
        case 'N': return "06 00 46 40";
        case '0':
        case 'O': return "10 30 41 45 36 16 05 01 10";
        case 'P': return "06 00 30 41 42 33 03";
        case 'Q': return "10 30 41 45 36 16 05 01 10,24 46";
        case 'R': return "06 00 30 41 42 33 03,23 46";
        case 'S': return "41 30 10 01 02 13 33 44 45 36 16 05";
        case 'T': return "00 40,20 26";
        case 'U': return "00 05 16 36 45 40";
        case kUmlaut: return "00 05 16 36 45 40,1: 3:";
        case 'V': return "00 26 40";
        case 'W': return "00 16 22 36 40";
        case 'X': return "00 46,40 06";
        case 'Y': return "00 23 40,23 26";
        case 'Z': return "00 40 06 46";
        case '1': return "11 20 26,16 36";
        case '2': return "01 10 30 41 42 06 46";
        case '3': return "00 40 23 33 44 45 36 16 05";
        case '4': return "36 30 04 44";
        case '5': return "40 00 02 32 43 45 36 06";
        case '6': return "30 10 01 05 16 36 45 44 33 03";
        case '7': return "00 40 16";
        case '8': return "10 30 41 42 33 13 02 01 10,13 04 05 16 36 45 44 33";
        case '9': return "43 13 02 01 10 30 41 45 36 16";
        case '-': return "13 33";
        case '=': return "12 32,14 34";
        case '+': return "03 43,21 25";
        case ',': return "25 16";
        case '.': return "25 26";
        case '/': return "40 06";
        case '\\': return "00 46";
        case '[': return "30 10 16 36";
        case ']': return "10 30 36 16";
        case ';': return "22 23,25 16";
        case '\'': return "20 22";
        case '`': return "10 21";
        case '^': return "03 20 43,20 26"; // the arrows of the keyboard
        case '_': return "03 26 43,20 26";
        case '<': return "20 03 26,03 43";
        case '>': return "20 43 26,03 43";
        default: return "";
        }
    }

    constexpr float kLetter = 4.0f, kApart = 1.9f; // widths, in fields of the grid

    void write(Pen &pen, const std::string &text, float x, float y, float width, float height)
    {
        const float fields = static_cast<float>(text.size()) * (kLetter + kApart) - kApart;
        const float fieldY = height / 6.0f, fieldX = std::min(fieldY, width / fields), thick = std::min(fieldX * 1.35f, fieldY * 1.2f);
        float left = x - fields * fieldX * 0.5f;
        for (const char letter : text)
        {
            float beforeX = 0.0f, beforeY = 0.0f;
            bool going = false;
            for (const char *at = strokes(letter); *at != '\0'; ++at)
            {
                if (*at == ',')
                    going = false;
                if (!std::isdigit(static_cast<unsigned char>(*at)))
                    continue;
                const float nextX = left + static_cast<float>(at[0] - '0') * fieldX, nextY = y - height * 0.5f + static_cast<float>(at[1] - '0') * fieldY;
                ++at;
                if (going)
                    pen.line(beforeX, beforeY, nextX, nextY, thick, kInk);
                beforeX = nextX;
                beforeY = nextY;
                going = true;
            }
            left += (kLetter + kApart) * fieldX;
        }
    }

    void drawKey(Pen &pen, const std::string &text, float height, float widest, float room)
    {
        const float inner = height * 0.52f, fields = static_cast<float>(text.size()) * (kLetter + kApart) - kApart;
        const float width = std::clamp(fields * inner / 6.0f + height * 0.42f, height, std::max(widest, height));
        if (room > 0.0f)
            pen.move(-std::max(0.0f, (width - room) * 0.5f));
        const float edge = height * 0.075f, corner = height * 0.16f;
        pen.plate(0.0f, 0.0f, width, height, corner, kEdge);
        pen.plate(0.0f, 0.0f, width - edge * 2.0f, height - edge * 2.0f, corner * 0.7f, kLip);
        pen.plate(0.0f, height * 0.035f, width - edge * 3.2f, height - edge * 3.4f, corner * 0.5f, kFace);
        write(pen, text, 0.0f, height * 0.035f, width - height * 0.42f, inner);
    }

    void drawMouse(Pen &pen, int button, float height)
    {
        const float width = height * 0.74f, edge = height * 0.08f, corner = height * 0.22f;
        pen.plate(0.0f, 0.0f, width, height, corner, kEdge);
        const float w = width - edge * 2.0f, h = height - edge * 2.0f, inner = corner * 0.75f, top = -h * 0.5f, split = -h * 0.06f, gap = edge * 0.4f;
        // The body, and above it the two buttons with the wheel between them.
        pen.quad({-w * 0.5f, w * 0.5f, w * 0.5f, -w * 0.5f}, {split + gap, split + gap, h * 0.5f - inner, h * 0.5f - inner}, kFace);
        pen.quad({-w * 0.5f, w * 0.5f, w * 0.5f - inner, -w * 0.5f + inner}, {h * 0.5f - inner, h * 0.5f - inner, h * 0.5f, h * 0.5f}, kFace);
        for (const float side : {-1.0f, 1.0f})
        {
            const Pen::Color color = (side < 0.0f ? button == 1 : button == 2) ? kMark : kLip;
            pen.quad({side * gap, side * (w * 0.5f - inner), side * w * 0.5f, side * gap}, {top, top, top + inner, top + inner}, color);
            pen.quad({side * gap, side * w * 0.5f, side * w * 0.5f, side * gap}, {top + inner, top + inner, split - gap, split - gap}, color);
        }
        if (button == 3)
        {
            pen.plate(0.0f, (top + split) * 0.5f, w * 0.40f, h * 0.36f, w * 0.1f, kEdge);
            pen.plate(0.0f, (top + split) * 0.5f, w * 0.26f, h * 0.29f, w * 0.08f, kMark);
        }
    }

    // Lines like those of the title: fat and round, from violet to blue, with a light border.
    constexpr float kTitleTall = 23.0f, kTitleThick = 5.2f;

    GSSwap::Color titleShade(float y)
    {
        constexpr struct
        {
            float at;
            uint8_t r, g, b;
        } kSteps[] = {{0.0f, 92, 26, 190}, {0.2f, 78, 34, 172}, {0.5f, 48, 58, 138}, {0.75f, 36, 116, 166}, {1.0f, 118, 176, 196}};
        const float at = std::clamp(y / kTitleTall + 0.5f, 0.0f, 1.0f);
        size_t i = 1;
        while (i + 1 < std::size(kSteps) && at > kSteps[i].at)
            ++i;
        const float part = (at - kSteps[i - 1].at) / (kSteps[i].at - kSteps[i - 1].at);
        const auto mix = [part](uint8_t a, uint8_t b) { return static_cast<uint8_t>(static_cast<float>(a) + (static_cast<float>(b) - static_cast<float>(a)) * part); };
        return {mix(kSteps[i - 1].r, kSteps[i].r), mix(kSteps[i - 1].g, kSteps[i].g), mix(kSteps[i - 1].b, kSteps[i].b)};
    }

    void writeTitle(Pen &pen, const std::string &text)
    {
        constexpr float kFieldY = (kTitleTall - kTitleThick) / 6.0f, kWidest = 286.0f, kFull = 3.0f, kGap = 7.6f / kFull, kSpace = 2.6f;
        const auto wide = [](char letter) { return letter == ' ' ? kSpace : kLetter + kGap; };
        float fields = -kGap;
        for (const char letter : text)
            fields += wide(letter);
        const float fieldX = std::min(kFull, kWidest / fields), thick = kTitleThick * std::min(1.0f, 0.4f + 0.6f * fieldX / kFull);
        struct Point
        {
            float x, y;
        };
        std::vector<std::vector<Point>> lines;
        float left = -fields * fieldX * 0.5f;
        for (const char letter : text)
        {
            if (letter != ' ')
                for (const char *at = strokes(letter); *at != '\0'; ++at)
                {
                    if (at == strokes(letter) || *at == ',')
                        lines.emplace_back();
                    if (*at < '0' || *at > ':')
                        continue;
                    // A colon stands for a place above the letter.
                    lines.back().push_back({left + static_cast<float>(at[0] - '0') * fieldX, (at[1] == ':' ? -1.7f : static_cast<float>(at[1] - '0')) * kFieldY - kFieldY * 3.0f});
                    ++at;
                }
            left += wide(letter) * fieldX;
        }
        // Corners become bows. Those of straight letters are hidden within the width of the line.
        for (std::vector<Point> &line : lines)
        {
            std::vector<Point> bows;
            for (size_t i = 0; i < line.size(); ++i)
            {
                if (i == 0 || i + 1 == line.size())
                {
                    bows.push_back(line[i]);
                    continue;
                }
                const auto towards = [&](const Point &other)
                {
                    const float length = std::max(std::hypot(other.x - line[i].x, other.y - line[i].y), 0.01f), part = std::min(0.5f, 1.8f / length);
                    return Point{line[i].x + (other.x - line[i].x) * part, line[i].y + (other.y - line[i].y) * part};
                };
                const Point a = towards(line[i - 1]), b = towards(line[i + 1]);
                for (int k = 0; k <= 4; ++k)
                {
                    const float t = static_cast<float>(k) / 4.0f, u = 1.0f - t;
                    bows.push_back({a.x * u * u + line[i].x * 2.0f * u * t + b.x * t * t, a.y * u * u + line[i].y * 2.0f * u * t + b.y * t * t});
                }
            }
            line = std::move(bows);
        }
        const auto paint = [&](float width, GSSwap::Color color)
        {
            for (const std::vector<Point> &line : lines)
                for (size_t i = 0; i < line.size(); ++i)
                {
                    pen.dot(line[i].x, line[i].y, width * 0.5f, color);
                    if (i != 0)
                        pen.line(line[i - 1].x, line[i - 1].y, line[i].x, line[i].y, width, color, false);
                }
        };
        pen.layer(3, titleShade);
        paint(thick, {});
        pen.layer(2);
        paint(thick + 3.0f, {188, 198, 222, 122});
        pen.layer(1); // a soft edge
        paint(thick + 4.2f, {188, 198, 222, 52});
        pen.layer(0);
    }

    // The keys the letters above can write, the others with their shorter names.
    std::string titleName(const std::string &name)
    {
        std::string text = name;
        std::transform(text.begin(), text.end(), text.begin(), [](unsigned char c) { return static_cast<char>(std::toupper(c)); });
        return text;
    }

    std::string titleText(int language, const std::string &key)
    {
        switch (language)
        {
        case kFrench: return "APPUYER SUR " + key;
        case kGerman: return key + " DR" + kUmlaut + "CKEN";
        case kSpanish: return "PULSA " + key;
        case kItalian: return "PREMI " + key;
        default: return "PRESS " + key;
        }
    }

    // As it fits on a key.
    std::string shortName(std::string name)
    {
        constexpr std::pair<const char *, const char *> kShort[] = {{"Backspace", "BKSP"}, {"Insert", "INS"}, {"Delete", "DEL"}, {"Page Up", "PGUP"}, {"Page Down", "PGDN"},
                                                                   {"Up", "^"}, {"Down", "_"}, {"Left", "<"}, {"Right", ">"}, {"Mouse 4", "M4"}, {"Mouse 5", "M5"}};
        for (const auto &[whole, shorter] : kShort)
            if (name == whole)
                return shorter;
        std::transform(name.begin(), name.end(), name.begin(), [](unsigned char c) { return static_cast<char>(std::toupper(c)); });
        return name;
    }

    // room: how wide it may be before it moves to the left, away from the text behind it; 0 for any.
    void drawButton(Pen &pen, const std::string &name, float height, float widest, float room = 0.0f)
    {
        if (name == "Mouse 1" || name == "Mouse 2" || name == "Mouse 3")
            drawMouse(pen, name.back() - '0', height * 1.2f);
        else
            drawKey(pen, shortName(name), height, widest, room);
    }

    bool draw(int what, const GSSwap::Place &place, std::vector<GSSwap::Piece> &pieces)
    {
        const GSMarks::Shape &shape = place.shape;
        const float x = (shape.left + shape.right) * 0.5f, y = (shape.top + shape.bottom) * 0.5f;
        // Over a fight the second player's are on the right; the only Start there invites the second one.
        constexpr uint32_t kTitle = 0x25E9D0u;
        constexpr float kMiddleY = 374.5f;
        const bool title = what >= kEnglish && shape.function == kTitle && shape.left >= 200.0f && std::fabs(y - kMiddleY) <= 4.0f;
        if (title && HostCover::Prompt())
            return true;
        static const bool hints = HostSettings::Bool("key_hints", true);
        if (!hints)
            return false;
        constexpr uint32_t kFight = 0x268860u, kDuel = 0x2BB240u; // draw what stands over a fight
        const bool fight = shape.function == kFight || shape.function == kDuel || shape.function == 0u;
        const int player = fight && x > 256.0f ? 1 : 0;
        if (!HostKeys::lead(player))
            return false;
        Pen pen(pieces, x, y);
        static float padX = 0.0f, padY = 0.0f; // where the cross with the directions was drawn last
        if (what == kPad)
        {
            padX = x;
            padY = y;
            return !HostKeys::of(player, "up").empty();
        }
        if (what == kUpright || what == kSideways)
        {
            // The yellow arrows on it become the keys themselves.
            const std::string name = HostKeys::of(player, what == kUpright ? (y < padY ? "up" : "down") : x < padX ? "left" : "right");
            if (name.empty())
                return false;
            drawButton(pen, name, 13.0f, 13.0f);
            return true;
        }
        const std::string name = HostKeys::of(player, kButtons[what]);
        if (name.empty())
            return false;
        if (what >= kEnglish)
        {
            const float middleX = pen.across() < 0.6f ? 410.0f : 376.0f;
            if (!title)
                return false;
            if (shape.left <= middleX && middleX < shape.right)
            {
                pen.move((middleX - x) / pen.across());
                writeTitle(pen, titleText(what, titleName(name)));
            }
            return true; // of two pictures the other one just goes
        }
        constexpr float kHintLine = 440.0f; // what the buttons do stands at the bottom, each behind its button
        drawButton(pen, name, 21.0f, what == kStart ? 56.0f : 44.0f, shape.top > kHintLine ? 28.0f : 0.0f);
        return true;
    }

    void apply(PS2Runtime &)
    {
        if (HostSettings::Bool("key_hints", true) || HostCover::Missing())
            GSSwap::use(wanted, know, draw);
    }
}

PS2_REGISTER_GAME_OVERRIDE("Naruto UC2 hints", "SLES_550.90", 0x100008, 0, apply)
