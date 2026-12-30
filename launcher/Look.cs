// The look of the launcher: paper on a blue background, the player's picture as a photograph, and the controls.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

static class Look
{
    public static readonly Color Paper = Color.FromArgb(239, 233, 218), Cell = Color.FromArgb(255, 248, 232), Edge = Color.FromArgb(183, 155, 116),
                                 Ink = Color.FromArgb(42, 32, 24), Dim = Color.FromArgb(108, 88, 66), Accent = Color.FromArgb(244, 122, 20),
                                 Title = Color.FromArgb(188, 62, 10), Gold = Color.FromArgb(255, 210, 31), Good = Color.FromArgb(52, 140, 70);

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        GraphicsPath path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void Box(Graphics g, Rectangle bounds, Color fill, Color edge, float width, float scale)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        RectangleF r = new RectangleF(bounds.X + width / 2, bounds.Y + width / 2, bounds.Width - width - 1, bounds.Height - width - 1);
        using (GraphicsPath path = Round(r, 5 * scale))
        using (SolidBrush brush = new SolidBrush(fill))
        using (Pen pen = new Pen(edge, width))
        {
            g.FillPath(brush, path);
            g.DrawPath(pen, path);
        }
    }

    // A kunai with its point in the corner; size is the side of the square it fills.
    public static void Kunai(Graphics g, float size)
    {
        GraphicsState before = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(size / 63, size / 63);
        Color dark = Color.FromArgb(10, 14, 12);
        using (Pen outline = new Pen(dark, 2.6f) { LineJoin = LineJoin.Round })
        using (GraphicsPath cloth = new GraphicsPath())
        {
            cloth.AddBezier(50, 44, 56, 38, 61, 43, 57, 47);
            cloth.AddBezier(57, 47, 62, 47, 62, 53, 57, 53);
            cloth.CloseFigure();
            g.FillPath(Brushes.WhiteSmoke, cloth);
            using (Pen thin = new Pen(dark, 1.6f))
                g.DrawPath(thin, cloth);
            PointF[] blade = { new PointF(1.5f, 1.5f), new PointF(22, 9), new PointF(30, 26), new PointF(26, 30), new PointF(9, 22) };
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(60, 74, 67)))
                g.FillPolygon(brush, blade);
            g.DrawPolygon(outline, blade);
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(127, 145, 135)))
                g.FillPolygon(brush, new[] { blade[0], blade[1], blade[2], new PointF(28, 28) });
        }
        Line(g, Color.FromArgb(201, 214, 204), 1, 3, 3, 28, 28);
        Line(g, dark, 9.6f, 28, 28, 46, 46);
        Line(g, Color.FromArgb(201, 85, 31), 6, 28, 28, 46, 46);
        for (int i = 0; i < 4; ++i)
            Line(g, Color.FromArgb(122, 42, 11), 1.7f, 29.5f + 4 * i, 33.5f + 4 * i, 33.5f + 4 * i, 29.5f + 4 * i);
        using (Pen pen = new Pen(dark, 6))
            g.DrawEllipse(pen, 45.1f, 45.1f, 10.8f, 10.8f);
        using (Pen pen = new Pen(Color.FromArgb(174, 187, 178), 2.8f))
            g.DrawEllipse(pen, 45.1f, 45.1f, 10.8f, 10.8f);
        g.Restore(before);
    }

    static void Line(Graphics g, Color color, float width, float x1, float y1, float x2, float y2)
    {
        using (Pen pen = new Pen(color, width))
            g.DrawLine(pen, x1, y1, x2, y2);
    }

    // Shown until the player chooses a picture: a spiral and a kunai.
    public static Bitmap Drawing()
    {
        const int w = 600, h = 800;
        Bitmap image = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        using (Graphics g = Graphics.FromImage(image))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.FromArgb(5, 15, 61));
            using (GraphicsPath glow = new GraphicsPath())
            {
                glow.AddEllipse(-250, -150, 1100, 1100);
                using (PathGradientBrush brush = new PathGradientBrush(glow) { CenterColor = Color.FromArgb(38, 160, 232), SurroundColors = new[] { Color.FromArgb(5, 15, 61) } })
                    g.FillPath(brush, glow);
            }
            PointF[] spiral = new PointF[240];
            for (int i = 0; i < spiral.Length; ++i)
            {
                double turn = i * Math.PI * 7 / spiral.Length, r = 10 + 245.0 * i / spiral.Length;
                spiral[i] = new PointF((float)(w / 2 + r * Math.Cos(turn)), (float)(h / 2 + r * Math.Sin(turn)));
            }
            using (Pen pen = new Pen(Color.FromArgb(120, 50, 4), 46) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawCurve(pen, spiral);
            using (Pen pen = new Pen(Accent, 34) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawCurve(pen, spiral);
            g.TranslateTransform(62, 162);
            Kunai(g, 480);
        }
        return image;
    }

    static readonly string[] kinds = { ".png", ".jpg" };

    public static string PictureFile(string folder)
    {
        foreach (string kind in kinds)
            if (File.Exists(Path.Combine(folder, "cover" + kind)))
                return Path.Combine(folder, "cover" + kind);
        // The game takes one of its title, for who has not chosen any.
        string title = Path.Combine(folder, "title.png");
        return File.Exists(title) ? title : null;
    }

    // The scenes of the story that the game has taken pictures of, the newest one last.
    public static string[] Scenes(string folder)
    {
        string scenes = Path.Combine(folder, "scenes");
        if (!Directory.Exists(scenes))
            return new string[0];
        string[] files = Directory.GetFiles(scenes, "scene-*.png");
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    static readonly Random any = new Random();

    // Another one than was shown, unless the player has chosen one.
    public static string NextPicture(string folder, string shown)
    {
        string first = PictureFile(folder);
        if (IsOwn(first))
            return first;
        List<string> all = new List<string>(Scenes(folder));
        if (first != null)
            all.Add(first);
        if (all.Count > 1)
            all.Remove(shown);
        return all.Count == 0 ? null : all[any.Next(all.Count)];
    }

    public static bool IsOwn(string file)
    {
        return file != null && Path.GetFileNameWithoutExtension(file) == "cover";
    }

    // The wide pictures of scenes are shown without their sides.
    static Bitmap Middle(Image image)
    {
        int width = Math.Min(image.Width, image.Height * 4 / 3);
        Bitmap middle = new Bitmap(width, image.Height);
        using (Graphics g = Graphics.FromImage(middle))
            g.DrawImage(image, new Rectangle(0, 0, width, image.Height), new Rectangle((image.Width - width) / 2, 0, width, image.Height), GraphicsUnit.Pixel);
        return middle;
    }

    public static Bitmap Picture(string file)
    {
        try
        {
            if (file != null)
                using (MemoryStream bytes = new MemoryStream(File.ReadAllBytes(file))) // the file stays free
                using (Image image = Image.FromStream(bytes))
                    return Path.GetFileName(file).StartsWith("scene-") ? Middle(image) : new Bitmap(image);
        }
        catch (ArgumentException) { } // not a picture
        catch (IOException) { }
        return Drawing();
    }

    public static void Choose(string file, string folder)
    {
        using (Image image = Image.FromFile(file))
        using (Bitmap small = Fit(image, 1200))
        {
            string to = Path.Combine(folder, "cover.jpg");
            small.Save(to + ".new", ImageFormat.Jpeg);
            foreach (string kind in kinds)
                File.Delete(Path.Combine(folder, "cover" + kind));
            File.Move(to + ".new", to);
        }
    }

    static Bitmap Fit(Image image, int most)
    {
        double by = Math.Min(1, (double)most / Math.Max(image.Width, image.Height));
        Bitmap result = new Bitmap(Math.Max(1, (int)(image.Width * by)), Math.Max(1, (int)(image.Height * by)), PixelFormat.Format24bppRgb);
        using (Graphics g = Graphics.FromImage(result))
        {
            g.Clear(Color.White);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(image, 0, 0, result.Width, result.Height);
        }
        return result;
    }

    // The blurred picture with the sheet of paper on it.
    public static Bitmap Background(Bitmap picture, Size size, Rectangle paper)
    {
        Bitmap result = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
        using (Bitmap tiny = new Bitmap(64, 36, PixelFormat.Format24bppRgb))
        using (Graphics g = Graphics.FromImage(result))
        {
            using (Graphics small = Graphics.FromImage(tiny))
            {
                small.InterpolationMode = InterpolationMode.HighQualityBicubic;
                float height = picture.Width * 36f / 64f, top = Math.Max(0, picture.Height * 0.5f - height / 2);
                small.DrawImage(picture, new RectangleF(-1, -1, 66, 38), new RectangleF(0, top, picture.Width, height), GraphicsUnit.Pixel);
            }
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(tiny, new Rectangle(-size.Width / 20, -size.Height / 20, size.Width * 11 / 10, size.Height * 11 / 10));
            using (SolidBrush shade = new SolidBrush(Color.FromArgb(105, 4, 12, 60)))
                g.FillRectangle(shade, 0, 0, size.Width, size.Height);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float[,] corners = { {0, .012f}, {.3f, 0}, {.64f, .014f}, {1, .003f}, {.994f, .48f}, {1, .992f}, {.58f, 1}, {.22f, .989f}, {.004f, 1}, {.007f, .4f} };
            PointF[] sheet = new PointF[corners.GetLength(0)];
            for (int i = 0; i < sheet.Length; ++i)
                sheet[i] = new PointF(paper.X + paper.Width * corners[i, 0], paper.Y + paper.Height * corners[i, 1]);
            using (SolidBrush brush = new SolidBrush(Paper))
                g.FillPolygon(brush, sheet);
        }
        return result;
    }

    // The picture as a photograph laid a little askew.
    public static void Photo(Graphics g, Bitmap picture, Rectangle area)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float border = area.Height * 0.014f, by = Math.Min(area.Width * 0.90f / picture.Width, area.Height * 0.92f / picture.Height);
        float w = picture.Width * by, h = picture.Height * by;
        g.TranslateTransform(area.X + area.Width / 2f, area.Y + area.Height / 2f);
        g.RotateTransform(2.5f);
        for (int i = 5; i > 0; --i)
            using (SolidBrush shadow = new SolidBrush(Color.FromArgb(14, 0, 0, 0)))
                g.FillRectangle(shadow, -w / 2 - border - i + 2, -h / 2 - border - i + 5, w + 2 * border + 2 * i, h + 2 * border + 2 * i);
        g.FillRectangle(Brushes.White, -w / 2 - border, -h / 2 - border, w + 2 * border, h + 2 * border);
        g.DrawImage(picture, -w / 2, -h / 2, w, h);
        g.ResetTransform();
    }

    public static void Gamepad(Graphics g, Rectangle area, Color color, Color details)
    {
        GraphicsState before = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float by = Math.Min(area.Width / 48f, area.Height / 38f);
        g.TranslateTransform(area.X, area.Y);
        g.ScaleTransform(by, by);
        using (GraphicsPath body = new GraphicsPath())
        using (SolidBrush fill = new SolidBrush(color), dark = new SolidBrush(details))
        {
            body.AddBezier(12, 6, 5, 6, 1, 18, 2, 28);
            body.AddBezier(2, 28, 2.6f, 34, 9, 35, 13, 29);
            body.AddLine(13, 29, 16, 25);
            body.AddLine(16, 25, 32, 25);
            body.AddLine(32, 25, 35, 29);
            body.AddBezier(35, 29, 39, 35, 45.4f, 34, 46, 28);
            body.AddBezier(46, 28, 47, 18, 43, 6, 36, 6);
            body.CloseFigure();
            g.FillPath(fill, body);
            g.FillRectangle(dark, 11.2f, 11, 2.6f, 8);
            g.FillRectangle(dark, 8.5f, 13.7f, 8, 2.6f);
            foreach (PointF p in new[] { new PointF(35.5f, 11), new PointF(35.5f, 19), new PointF(31.5f, 15), new PointF(39.5f, 15) })
                g.FillEllipse(dark, p.X - 1.9f, p.Y - 1.9f, 3.8f, 3.8f);
            g.FillEllipse(dark, 16, 18, 6, 6);
            g.FillEllipse(dark, 26, 18, 6, 6);
        }
        g.Restore(before);
    }
}

// A button on paper. BackColor is its colour; Hot lights it up.
class PaperButton : Button
{
    bool over;
    bool hot;
    public bool Main; // the big one
    public bool Hot { get { return hot; } set { if (hot != value) { hot = value; Invalidate(); } } }

    public PaperButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        FlatStyle = FlatStyle.Flat;
    }

    protected override void OnMouseEnter(EventArgs e) { over = true; base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { over = false; base.OnMouseLeave(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent.BackColor);
        float scale = g.DpiX / 96;
        bool lit = hot || (Main && Enabled);
        Color fill = lit ? Look.Accent : BackColor;
        if (over && Enabled)
            fill = ControlPaint.Light(fill, lit ? 0.25f : 0.6f);
        bool marked = over || Focused && ShowFocusCues;
        Look.Box(g, ClientRectangle, fill, lit ? Look.Gold : marked && Enabled ? Look.Accent : Look.Edge, (Main ? 3 : 1) * scale, scale);
        TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        if (Main && Enabled)
            TextRenderer.DrawText(g, Text, Font, new Rectangle(0, (int)(2 * scale), Width, Height), Color.FromArgb(150, 52, 6), flags);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, !Enabled ? Look.Edge : lit ? Color.White : ForeColor, flags);
    }
}

// The name of a page, straight on the background.
class TabButton : Button
{
    bool chosen;
    public bool Chosen { get { return chosen; } set { chosen = value; Invalidate(); } }

    public TabButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        ForeColor = Color.White;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        InvokePaintBackground(this, e);
        float scale = e.Graphics.DpiX / 96;
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, chosen ? Color.White : Color.FromArgb(205, 216, 240), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        if (chosen || Focused && ShowFocusCues)
            using (SolidBrush line = new SolidBrush(chosen ? Look.Accent : Color.White))
                e.Graphics.FillRectangle(line, 6 * scale, Height - 4 * scale, Width - 12 * scale, 3 * scale);
    }
}

class PaperCheck : CheckBox
{
    public PaperCheck()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent.BackColor);
        float scale = g.DpiX / 96;
        int side = (int)(18 * scale);
        Rectangle box = new Rectangle(0, (Height - side) / 2, side, side);
        Look.Box(g, box, Checked ? Look.Accent : Look.Cell, Focused && ShowFocusCues ? Look.Ink : Checked ? Look.Accent : Look.Edge, scale, scale * 0.6f);
        if (Checked)
            using (Pen pen = new Pen(Color.White, 2.2f * scale))
                g.DrawLines(pen, new[] { new PointF(4 * scale, box.Y + 9 * scale), new PointF(7.5f * scale, box.Y + 12.5f * scale), new PointF(13.5f * scale, box.Y + 5.5f * scale) });
        TextRenderer.DrawText(g, Text, Font, new Rectangle(side + (int)(8 * scale), 0, Width - side - (int)(8 * scale), Height), ForeColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

// A drop-down list without the system's white frame.
class PaperChoice : ComboBox
{
    public PaperChoice()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        DrawMode = DrawMode.OwnerDrawFixed;
        BackColor = Look.Cell;
        ForeColor = Look.Ink;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if ((e.State & DrawItemState.ComboBoxEdit) != 0)
        {
            Invalidate(); // the closed list is drawn below
            return;
        }
        bool hot = (e.State & DrawItemState.Selected) != 0;
        using (SolidBrush brush = new SolidBrush(hot ? Look.Accent : Look.Cell))
            e.Graphics.FillRectangle(brush, e.Bounds);
        if (e.Index >= 0)
            TextRenderer.DrawText(e.Graphics, Items[e.Index].ToString(), Font, e.Bounds, hot ? Color.White : Look.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnPaint(PaintEventArgs e) { Draw(e.Graphics); }

    void Draw(Graphics g)
    {
        float scale = g.DpiX / 96;
        using (SolidBrush paper = new SolidBrush(Parent.BackColor))
            g.FillRectangle(paper, ClientRectangle);
        Look.Box(g, ClientRectangle, Look.Cell, Focused ? Look.Accent : Look.Edge, scale, scale);
        int arrow = (int)(26 * scale);
        TextRenderer.DrawText(g, Text, Font, new Rectangle((int)(6 * scale), 0, Width - arrow - (int)(6 * scale), Height), Enabled ? Look.Ink : Look.Edge, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        float x = Width - arrow / 2f, y = Height / 2f;
        using (SolidBrush brush = new SolidBrush(Look.Title))
            g.FillPolygon(brush, new[] { new PointF(x - 5 * scale, y - 2.5f * scale), new PointF(x + 5 * scale, y - 2.5f * scale), new PointF(x, y + 3.5f * scale) });
    }
}

// A slider; arrows move it too.
class PaperSlider : Control
{
    int value;
    public int Maximum = 100;
    public event EventHandler ValueChanged;
    public int Value
    {
        get { return value; }
        set
        {
            int next = Math.Max(0, Math.Min(Maximum, value));
            if (next == this.value)
                return;
            this.value = next;
            Invalidate();
            if (ValueChanged != null)
                ValueChanged(this, EventArgs.Empty);
        }
    }

    public PaperSlider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.Slider;
    }

    float Knob { get { return Height * 0.32f; } }

    void Slide(int x) { Value = (int)Math.Round((x - Knob) / (Width - 2 * Knob) * Maximum); }

    protected override void OnMouseDown(MouseEventArgs e) { Focus(); if (e.Button == MouseButtons.Left) Slide(e.X); base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Slide(e.X); base.OnMouseMove(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override bool IsInputKey(Keys key) { return key == Keys.Left || key == Keys.Right || base.IsInputKey(key); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)
            Value += e.KeyCode == Keys.Left ? -1 : 1;
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float knob = Knob, x = knob + (Width - 2 * knob) * value / Maximum, y = Height / 2f, line = Height * 0.08f;
        using (SolidBrush rest = new SolidBrush(Look.Edge), done = new SolidBrush(Look.Accent), dot = new SolidBrush(Look.Title))
        {
            g.FillRectangle(rest, knob, y - line, Width - 2 * knob, line * 2);
            g.FillRectangle(done, knob, y - line, x - knob, line * 2);
            g.FillEllipse(Focused ? done : dot, x - knob, y - knob, knob * 2, knob * 2);
        }
    }
}

// A page that appears at once, with everything on it.
class PaperPage : Panel
{
    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams result = base.CreateParams;
            result.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
            return result;
        }
    }
}

// The connected gamepad: its picture, name and state.
class PadCard : Control
{
    string name;
    public string Missing = "", Connected = "";
    public string PadName { get { return name; } set { if (name != value) { name = value; AccessibleName = value ?? Missing; Invalidate(); } } }

    public PadCard()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent.BackColor);
        float scale = g.DpiX / 96;
        Look.Box(g, ClientRectangle, Look.Cell, Look.Edge, scale, scale);
        int icon = (int)(Height * 0.62f), left = (int)(14 * scale) + icon * 48 / 38 + (int)(12 * scale);
        Look.Gamepad(g, new Rectangle((int)(14 * scale), (Height - icon) / 2, icon * 48 / 38, icon), name == null ? Look.Edge : Look.Ink, Look.Cell);
        TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        if (name == null)
        {
            TextRenderer.DrawText(g, Missing, Font, new Rectangle(left, 0, Width - left - 6, Height), Look.Dim, flags);
            return;
        }
        int half = Height / 2, dot = (int)(9 * scale);
        using (Font bold = new Font(Font, FontStyle.Bold))
            TextRenderer.DrawText(g, name, bold, new Rectangle(left, (int)(2 * scale), Width - left - 6, half), Look.Ink, flags);
        using (SolidBrush brush = new SolidBrush(Look.Good))
            g.FillEllipse(brush, left + 3 * scale, half + (half - dot) / 2f - scale, dot, dot);
        TextRenderer.DrawText(g, Connected, Font, new Rectangle(left + dot + (int)(9 * scale), half - (int)(2 * scale), Width - left - 40, half), Look.Dim, flags);
    }
}
