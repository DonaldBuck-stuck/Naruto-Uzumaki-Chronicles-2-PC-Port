// Launcher: prepares the game's files from an ISO or an unpacked disc, edits settings.ini and starts the game.
// Built by build-launcher.ps1 with the C# compiler that comes with Windows (C# 5).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

static class Program
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    [STAThread]
    static int Main(string[] args)
    {
        Lang.Use(new Settings(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "settings.ini")).Get("language"));
        // For automated checks: --prepare <iso or folder> <target>, --shot <tab, 3 for the second player's controls> <png> [language].
        if (args.Length == 3 && args[0] == "--prepare")
        {
            string log = args[2].TrimEnd('\\') + ".log";
            try
            {
                Disc.Prepare(args[1], args[2], null, delegate { return false; });
                File.WriteAllText(log, "OK");
                return 0;
            }
            catch (Exception e)
            {
                File.WriteAllText(log, e.Message, Encoding.UTF8);
                return 1;
            }
        }
        // --install <iso or folder> <target>: the whole installation without the window; steps go to <target>.steps.log.
        if (args.Length == 3 && args[0] == "--install")
        {
            string log = args[2].TrimEnd('\\') + ".steps.log", last = "";
            Action<string> write = delegate(string line) { File.AppendAllText(log, DateTime.Now.ToString("HH:mm:ss ") + line + "\r\n", Encoding.UTF8); };
            try
            {
                Installer.Run(args[1], args[2], true, delegate(string step, int at) { if (step != last) write(last = step); }, delegate { return false; });
                write("OK");
                return 0;
            }
            catch (Exception e)
            {
                write(e.Message);
                return 1;
            }
        }
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length >= 3 && args[0] == "--shot")
        {
            // An error must end the check, not open a window.
            Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e) { Console.Error.WriteLine(e.Exception); Environment.Exit(1); };
            if (args.Length > 3)
                Lang.Use(args[3]);
            using (MainForm form = new MainForm(true))
            {
                form.Show();
                int tab = int.Parse(args[1]);
                form.SelectTab(Math.Min(tab, 2));
                if (tab == 3)
                    form.SetPlayer(1);
                Application.DoEvents();
                using (Bitmap image = new Bitmap(form.ClientSize.Width, form.ClientSize.Height))
                {
                    form.DrawToBitmapClient(image);
                    image.Save(args[2]);
                }
            }
            return 0;
        }
        // --picture <bin> <game>: only the picture of the title.
        if (args.Length == 3 && args[0] == "--picture")
            return Installer.TakePicture(args[1], args[2], delegate { return false; }) ? 0 : 1;
        // --play starts the game straight away, without the window.
        bool direct = args.Length == 1 && args[0] == "--play";
        MainForm window = new MainForm(direct);
        if (direct)
            window.Shown += delegate { window.PlayOnce(); };
        Application.Run(window);
        return 0;
    }
}

// ---------------------------------------------------------------- languages

// Texts by name, from lang\*.txt inside the program: "name=text", \n starts a new line. The first line names the language.
static class Lang
{
    static readonly SortedDictionary<string, Dictionary<string, string>> languages = Load();
    static Dictionary<string, string> texts = languages["en"];

    public static string Code { get; private set; }

    public static Choice[] All
    {
        get { return languages.OrderBy(l => l.Key == "en" ? "" : l.Value["name"], StringComparer.InvariantCulture).Select(l => new Choice(l.Value["name"], l.Key)).ToArray(); }
    }

    static SortedDictionary<string, Dictionary<string, string>> Load()
    {
        SortedDictionary<string, Dictionary<string, string>> all = new SortedDictionary<string, Dictionary<string, string>>();
        System.Reflection.Assembly program = typeof(Lang).Assembly;
        foreach (string resource in program.GetManifestResourceNames().Where(n => n.StartsWith("lang.")))
        {
            Dictionary<string, string> read = new Dictionary<string, string>();
            using (StreamReader reader = new StreamReader(program.GetManifestResourceStream(resource), Encoding.UTF8))
                for (string line = reader.ReadLine(); line != null; line = reader.ReadLine())
                {
                    int equals = line.IndexOf('=');
                    if (equals > 0)
                        read[line.Substring(0, equals)] = line.Substring(equals + 1).Replace("\\n", "\n");
                }
            all[resource.Substring(5)] = read;
        }
        return all;
    }

    // null: the language of Windows if there is one, otherwise English.
    public static void Use(string code)
    {
        if (code == null || !languages.ContainsKey(code))
            code = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        Code = languages.ContainsKey(code) ? code : "en";
        texts = languages[Code];
    }

    public static string T(string name, params object[] values)
    {
        string text;
        if (!texts.TryGetValue(name, out text) && !languages["en"].TryGetValue(name, out text))
            return name;
        return values.Length == 0 ? text : string.Format(text, values);
    }

    // A table of texts, made again after the language changes.
    public static TTable Table<TTable>(ref TTable now, ref string language, Func<TTable> make)
    {
        if (language != Code)
        {
            now = make();
            language = Code;
        }
        return now;
    }
}

class UserError : Exception
{
    public UserError(string message) : base(message) { }
}

// ---------------------------------------------------------------- the disc

class DiscFile
{
    public string Path;      // relative, with backslashes
    public long Size;
    public Func<Stream> Open;
}

static class Disc
{
    public const string Elf = "SLES_550.90";
    const string ElfHash = "A37D6664F7CB7DBFFB9CD58EA7C290E86AC344CE3041824FD52E3586258A3AC6";

    public static bool IsReady(string folder)
    {
        // The program file is written last, so its presence means the rest is complete.
        return !string.IsNullOrEmpty(folder) && File.Exists(Path.Combine(folder, Elf)) && File.Exists(Path.Combine(folder, "CFC.DIG")) &&
               Directory.Exists(Path.Combine(folder, "MV"));
    }

    // Copies the disc into target. progress(done, total) counts bytes. Existing saves in target are never touched.
    public static void Prepare(string source, string target, Action<long, long> progress, Func<bool> cancelled)
    {
        IsoImage iso = null;
        try
        {
            List<DiscFile> files;
            if (Directory.Exists(source))
            {
                files = ReadFolder(FindDiscFolder(source));
            }
            else
            {
                iso = new IsoImage(source);
                files = iso.Files;
            }
            CheckVersion(files);

            target = Path.GetFullPath(target);
            Directory.CreateDirectory(target);
            string root = target.TrimEnd('\\') + "\\";
            List<DiscFile> missing = new List<DiscFile>();
            foreach (DiscFile file in files)
            {
                string to = Path.GetFullPath(root + file.Path);
                if (!to.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new UserError(Lang.T("disc.badname", file.Path));
                if (!File.Exists(to) || new FileInfo(to).Length != file.Size)
                    missing.Add(file);
            }
            long total = missing.Sum(f => f.Size), done = 0;
            long free = new DriveInfo(Path.GetPathRoot(target)).AvailableFreeSpace;
            if (free < total + (200L << 20))
                throw new UserError(Lang.T("disc.space", Path.GetPathRoot(target), total / 1073741824.0, free / 1073741824.0));

            byte[] buffer = new byte[4 << 20];
            foreach (DiscFile file in missing.OrderBy(f => f.Path.Equals(Elf, StringComparison.OrdinalIgnoreCase) ? 1 : 0))
            {
                string to = root + file.Path, part = to + ".part";
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                try
                {
                    using (Stream from = file.Open())
                    using (FileStream output = new FileStream(part, FileMode.Create, FileAccess.Write))
                    {
                        long left = file.Size;
                        while (left > 0)
                        {
                            if (cancelled())
                                throw new OperationCanceledException();
                            int got = from.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                            if (got <= 0)
                                throw new UserError(Lang.T("disc.incomplete", file.Path));
                            output.Write(buffer, 0, got);
                            left -= got;
                            done += got;
                            if (progress != null)
                                progress(done, total);
                        }
                    }
                    if (File.Exists(to))
                        File.Delete(to); // same name but a different size: an unfinished or foreign copy
                    File.Move(part, to);
                }
                finally
                {
                    if (File.Exists(part))
                        File.Delete(part);
                }
            }
        }
        finally
        {
            if (iso != null)
                iso.Dispose();
        }
    }

    static void CheckVersion(List<DiscFile> files)
    {
        DiscFile elf = files.FirstOrDefault(f => f.Path.Equals(Elf, StringComparison.OrdinalIgnoreCase));
        if (elf == null)
        {
            if (files.Any(f => f.Path.Equals("SLUS_215.94", StringComparison.OrdinalIgnoreCase)))
                throw new UserError(Lang.T("disc.usa"));
            throw new UserError(Lang.T("disc.other"));
        }
        using (Stream stream = elf.Open())
        using (SHA256 sha = SHA256.Create())
            if (BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") != ElfHash)
                throw new UserError(Lang.T("disc.changed"));
    }

    static string FindDiscFolder(string folder)
    {
        if (File.Exists(Path.Combine(folder, "SYSTEM.CNF")))
            return folder;
        foreach (string inner in Directory.GetDirectories(folder))
            if (File.Exists(Path.Combine(inner, "SYSTEM.CNF")))
                return inner;
        throw new UserError(Lang.T("disc.nofolder"));
    }

    static List<DiscFile> ReadFolder(string folder)
    {
        string root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        List<DiscFile> files = new List<DiscFile>();
        foreach (string path in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            string relative = path.Substring(root.Length);
            // Memory cards and tests belong to whoever plays from that folder.
            if (relative.StartsWith("test\\", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("mc0\\", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("mc1\\", StringComparison.OrdinalIgnoreCase))
                continue;
            string full = path;
            files.Add(new DiscFile { Path = relative, Size = new FileInfo(path).Length, Open = delegate { return new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read); } });
        }
        return files;
    }
}

// Reads ISO 9660 images with 2048-byte sectors.
class IsoImage : IDisposable
{
    const int Sector = 2048;
    readonly FileStream image;
    public readonly List<DiscFile> Files = new List<DiscFile>();

    public IsoImage(string path)
    {
        image = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            byte[] volume = image.Length >= 17L * Sector ? Read(16, Sector) : new byte[Sector];
            if (volume[0] != 1 || Encoding.ASCII.GetString(volume, 1, 5) != "CD001")
                throw new UserError(Lang.T("disc.notiso"));
            ReadDirectory(BitConverter.ToUInt32(volume, 156 + 2), BitConverter.ToUInt32(volume, 156 + 10), "", 0);
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    public void Dispose() { image.Dispose(); }

    byte[] Read(long sector, int size)
    {
        byte[] data = new byte[size];
        image.Position = sector * Sector;
        for (int at = 0; at < size;)
        {
            int got = image.Read(data, at, size - at);
            if (got <= 0)
                throw new UserError(Lang.T("disc.short"));
            at += got;
        }
        return data;
    }

    void ReadDirectory(long sector, long size, string prefix, int depth)
    {
        if (depth > 16 || size > (16 << 20))
            throw new UserError(Lang.T("disc.damaged"));
        byte[] data = Read(sector, (int)((size + Sector - 1) / Sector * Sector));
        for (int at = 0; at < size;)
        {
            int length = data[at];
            if (length == 0) // records do not cross sectors
            {
                at = (at / Sector + 1) * Sector;
                continue;
            }
            if (length < 34 || at + length > data.Length || 33 + data[at + 32] > length)
                throw new UserError(Lang.T("disc.damaged"));
            long start = BitConverter.ToUInt32(data, at + 2), bytes = BitConverter.ToUInt32(data, at + 10);
            byte flags = data[at + 25];
            string name = Encoding.ASCII.GetString(data, at + 33, data[at + 32]);
            at += length;
            if (name == "\0" || name == "\x01")
                continue;
            int version = name.IndexOf(';');
            if (version >= 0)
                name = name.Substring(0, version);
            name = name.TrimEnd('.');
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new UserError(Lang.T("disc.badname", name));
            if ((flags & 0x80) != 0)
                throw new UserError(Lang.T("disc.kind"));
            if ((flags & 2) != 0)
                ReadDirectory(start, bytes, prefix + name + "\\", depth + 1);
            else
                Files.Add(new DiscFile { Path = prefix + name, Size = bytes, Open = delegate { return new Section(image, start * Sector, bytes); } });
        }
    }

    // A read-only piece of the image. Only one is in use at a time.
    class Section : Stream
    {
        readonly Stream source;
        readonly long start, length;
        long at;
        public Section(Stream source, long start, long length) { this.source = source; this.start = start; this.length = length; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            count = (int)Math.Min(count, length - at);
            if (count <= 0)
                return 0;
            source.Position = start + at;
            int got = source.Read(buffer, offset, count);
            at += got;
            return got;
        }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { return length; } }
        public override long Position { get { return at; } set { throw new NotSupportedException(); } }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    }
}

// ---------------------------------------------------------------- settings.ini

class Settings
{
    readonly string path;
    readonly List<string> lines = new List<string>();

    public Settings(string path)
    {
        this.path = path;
        if (File.Exists(path))
            lines.AddRange(File.ReadAllLines(path, Encoding.UTF8));
    }

    // The game writes the same file.
    public void Reload()
    {
        if (!File.Exists(path))
            return;
        string[] now = File.ReadAllLines(path, Encoding.UTF8);
        lines.Clear();
        lines.AddRange(now);
    }

    static string KeyOf(string line)
    {
        line = line.Trim();
        int equals = line.IndexOf('=');
        return equals <= 0 || line[0] == '#' || line[0] == ';' ? null : line.Substring(0, equals).Trim();
    }

    public string Get(string key)
    {
        string line = lines.LastOrDefault(l => KeyOf(l) == key);
        return line == null ? null : line.Substring(line.IndexOf('=') + 1).Trim();
    }

    public int Int(string key, int fallback)
    {
        int value;
        return int.TryParse(Get(key), out value) ? value : fallback;
    }

    // null removes the key, so the game's own default applies.
    public void Set(string key, string value)
    {
        int at = lines.FindIndex(l => KeyOf(l) == key);
        lines.RemoveAll(l => KeyOf(l) == key);
        if (value != null)
            lines.Insert(at < 0 ? lines.Count : at, key + "=" + value);
    }

    public void Save()
    {
        File.WriteAllLines(path + ".new", lines, new UTF8Encoding(false));
        if (File.Exists(path))
            File.Replace(path + ".new", path, null);
        else
            File.Move(path + ".new", path);
    }
}

// ---------------------------------------------------------------- keys and gamepad buttons

static class Keys2
{
    // Windows scan code -> the key number the game uses (GLFW). Scan codes, because the game goes by the place of a
    // key on the keyboard, not by what the current layout prints on it.
    static readonly Dictionary<int, int> fromScan = Build();

    static Dictionary<int, int> Build()
    {
        Dictionary<int, int> map = new Dictionary<int, int>();
        string letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        int[] letterScans = { 0x1E, 0x30, 0x2E, 0x20, 0x12, 0x21, 0x22, 0x23, 0x17, 0x24, 0x25, 0x26, 0x32, 0x31, 0x18, 0x19, 0x10, 0x13, 0x1F, 0x14, 0x16, 0x2F, 0x11, 0x2D, 0x15, 0x2C };
        for (int i = 0; i < 26; ++i)
            map[letterScans[i]] = letters[i];
        for (int i = 1; i <= 9; ++i)
            map[1 + i] = '0' + i;
        int[,] others = {
            {0x0B, 48}, {0x28, 39}, {0x2B, 92}, {0x33, 44}, {0x0D, 61}, {0x29, 96}, {0x1A, 91}, {0x0C, 45}, {0x34, 46}, {0x1B, 93}, {0x27, 59}, {0x35, 47},
            {0x56, 162}, {0x0E, 259}, {0x153, 261}, {0x14F, 269}, {0x1C, 257}, {0x01, 256}, {0x147, 268}, {0x152, 260}, {0x15D, 348}, {0x151, 267},
            {0x149, 266}, {0x39, 32}, {0x0F, 258}, {0x3A, 280}, {0x145, 282}, {0x46, 281}, {0x38, 342}, {0x1D, 341}, {0x2A, 340}, {0x138, 346},
            {0x11D, 345}, {0x36, 344}, {0x150, 264}, {0x14B, 263}, {0x14D, 262}, {0x148, 265}, {0x52, 320}, {0x4F, 321}, {0x50, 322}, {0x51, 323},
            {0x4B, 324}, {0x4C, 325}, {0x4D, 326}, {0x47, 327}, {0x48, 328}, {0x49, 329}, {0x4E, 334}, {0x53, 330}, {0x135, 331}, {0x11C, 335},
            {0x37, 332}, {0x4A, 333},
            // F1, F3, F11 and F12 have a meaning of their own in the game.
            {0x3C, 291}, {0x3E, 293}, {0x3F, 294}, {0x40, 295}, {0x41, 296}, {0x42, 297}, {0x43, 298}, {0x44, 299} };
        for (int i = 0; i < others.GetLength(0); ++i)
            map[others[i, 0]] = others[i, 1];
        return map;
    }

    // Mouse buttons follow the keys: 1001 left, 1002 right, 1003 middle, 1004 and 1005 on the side.
    public const int Mouse = 1000;
    static readonly string[] MouseNames = { "mouse.left", "mouse.right", "mouse.middle", "mouse.back", "mouse.forward" };

    public static int FromMouse(MouseButtons button)
    {
        return button == MouseButtons.Left ? 1001 : button == MouseButtons.Right ? 1002 : button == MouseButtons.Middle ? 1003 : button == MouseButtons.XButton1 ? 1004 : button == MouseButtons.XButton2 ? 1005 : 0;
    }

    public static int FromScan(int scan)
    {
        int key;
        return fromScan.TryGetValue(scan, out key) ? key : 0;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetKeyNameTextW(int lParam, StringBuilder text, int size);

    static Dictionary<int, string> names { get { return Lang.Table(ref namesNow, ref namesFor, delegate { return new Dictionary<int, string> {
        {262, Lang.T("key.right")}, {263, Lang.T("key.left")}, {264, Lang.T("key.down")}, {265, Lang.T("key.up")}, {32, Lang.T("key.space")}, {257, "Enter"}, {256, "Esc"},
        {340, Lang.T("key.lshift")}, {344, Lang.T("key.rshift")}, {341, Lang.T("key.lctrl")}, {345, Lang.T("key.rctrl")}, {342, Lang.T("key.lalt")}, {346, Lang.T("key.ralt")}, {258, "Tab"}, {259, "Backspace"} }; }); } }
    static Dictionary<int, string> namesNow;
    static string namesFor;

    public static string Name(int key)
    {
        if (key == 0)
            return "–";
        if (key > Mouse && key <= Mouse + MouseNames.Length)
            return Lang.T(MouseNames[key - Mouse - 1]);
        string name;
        if (names.TryGetValue(key, out name))
            return name;
        foreach (KeyValuePair<int, int> pair in fromScan)
            if (pair.Value == key)
            {
                StringBuilder text = new StringBuilder(64);
                if (GetKeyNameTextW((pair.Key & 0xFF) << 16 | (pair.Key >> 8) << 24, text, 64) > 0)
                    return text.ToString();
            }
        return Lang.T("key.other", key);
    }
}

static class PadButtons
{
    // Indexed by the game's (raylib's) button number; the names are those printed on the connected gamepad.
    public static string[] Names
    {
        get
        {
            string cross = Lang.T("button.cross"), circle = Lang.T("button.circle"), square = Lang.T("button.square"), triangle = Lang.T("button.triangle"), l3 = Lang.T("button.l3"), r3 = Lang.T("button.r3");
            string[] rest =
                Pad.Brand == PadBrand.Xbox ? new[] { "Y", "B", "A", "X", "LB", "LT", "RB", "RT", "View", "Xbox", "Menu", l3, r3 } :
                Pad.Brand == PadBrand.PlayStation ? new[] { triangle, circle, cross, square, "L1", "L2", "R1", "R2", "Create / Share", "PS", "Options", l3, r3 } :
                Pad.Brand == PadBrand.Nintendo ? new[] { "X", "A", "B", "Y", "L", "ZL", "R", "ZR", "–", "Home", "+", l3, r3 } :
                new[] { triangle + " (Y)", circle + " (B)", cross + " (A)", square + " (X)", "L1 (LB)", "L2 (LT)", "R1 (RB)", "R2 (RT)", "Select (View)", "PS / Xbox", "Start (Menu)", l3, r3 };
            return new[] { "", Lang.T("key.up"), Lang.T("key.right"), Lang.T("key.down"), Lang.T("key.left") }.Concat(rest).ToArray();
        }
    }
}

enum PadBrand { Unknown, Xbox, PlayStation, Nintendo }

// Reads the connected controllers through SDL, which the game folder already contains.
static class Pad
{
    const string Sdl = "SDL2.dll";
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadLibraryW(string path);
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern int SDL_SetHint(string name, string value);
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern int SDL_Init(uint flags);
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern int SDL_NumJoysticks();
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern int SDL_IsGameController(int index);
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SDL_GameControllerOpen(int index);
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern void SDL_GameControllerClose(IntPtr pad);
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern int SDL_GameControllerGetAttached(IntPtr pad);
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SDL_GameControllerName(IntPtr pad);
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SDL_GameControllerPath(IntPtr pad);
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern int SDL_JoystickGetDeviceInstanceID(int index);
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SDL_GameControllerFromInstanceID(int id);
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern int SDL_GameControllerGetType(IntPtr pad);
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern void SDL_GameControllerUpdate();
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern byte SDL_GameControllerGetButton(IntPtr pad, int button);
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern short SDL_GameControllerGetAxis(IntPtr pad, int axis);

    // SDL's button order: A B X Y back guide start leftstick rightstick leftshoulder rightshoulder up down left right
    static readonly int[] toGame = { 7, 6, 8, 5, 13, 14, 15, 16, 17, 9, 11, 1, 3, 4, 2 };
    static bool ready;
    static readonly List<IntPtr> pads = new List<IntPtr>();
    static readonly IntPtr[] seats = new IntPtr[2]; // the players' controllers
    public static int Player; // the one being set up
    static IntPtr pad { get { return seats[Player]; } }

    // SDL's path of the first player's controller, "none" when a single one belongs to the second player.
    public static string First = "";
    public static bool Two { get { return seats[0] != IntPtr.Zero && seats[1] != IntPtr.Zero; } }
    public static bool Any { get { return pads.Count != 0; } }
    public static PadBrand Brand { get; private set; }

    public static void Start(string folder)
    {
        try
        {
            if (LoadLibraryW(Path.Combine(folder, Sdl)) == IntPtr.Zero)
                return;
            SDL_SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1");
            SDL_SetHint("SDL_JOYSTICK_THREAD", "1");
            SDL_SetHint("SDL_GAMECONTROLLER_USE_BUTTON_LABELS", "0"); // by place, so the lower button is the cross on every gamepad
            ready = SDL_Init(0x2000) == 0; // game controllers
        }
        catch (Exception e)
        {
            Debug.WriteLine(e.Message); // no SDL: buttons can still be chosen from the list
        }
    }

    static string PathOf(IntPtr which)
    {
        try
        {
            return which == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(SDL_GameControllerPath(which)) ?? "";
        }
        catch (EntryPointNotFoundException)
        {
            return ""; // an older SDL
        }
    }

    // The first one connected is the first player's. The game does the same in host_gamepad.cpp.
    static void Seat(IntPtr which)
    {
        if (First != "" && First == PathOf(which) && seats[0] != IntPtr.Zero)
        {
            if (seats[1] == IntPtr.Zero)
                seats[1] = seats[0];
            seats[0] = which;
        }
        else if (First == "none" && seats[1] == IntPtr.Zero)
            seats[1] = which;
        else if (seats[0] == IntPtr.Zero)
            seats[0] = which;
        else if (seats[1] == IntPtr.Zero)
            seats[1] = which;
    }

    // The players trade controllers.
    public static void Swap()
    {
        IntPtr first = seats[0];
        seats[0] = seats[1];
        seats[1] = first;
        Remember();
    }

    // As the game left it: it can trade them too.
    public static void Reseat(string first)
    {
        First = first;
        bool alone = seats[0] == IntPtr.Zero || seats[1] == IntPtr.Zero;
        if (alone ? Any && (first == "none") != (seats[0] == IntPtr.Zero) : first != "" && first == PathOf(seats[1]))
            Swap();
    }

    static void Remember()
    {
        First = seats[0] != IntPtr.Zero ? PathOf(seats[0]) : seats[1] != IntPtr.Zero ? "none" : First;
    }

    // The name of a player's controller, or null.
    public static string Name(int player)
    {
        if (seats[player] == IntPtr.Zero)
            return null;
        string name = Marshal.PtrToStringAnsi(SDL_GameControllerName(seats[player]));
        return string.IsNullOrEmpty(name) ? Lang.T("pad.unnamed") : name;
    }

    public static void Poll()
    {
        if (!ready)
            return;
        SDL_GameControllerUpdate();
        foreach (IntPtr gone in pads.Where(p => SDL_GameControllerGetAttached(p) == 0).ToArray())
        {
            for (int i = 0; i < 2; ++i)
                if (seats[i] == gone)
                    seats[i] = IntPtr.Zero;
            pads.Remove(gone);
            SDL_GameControllerClose(gone);
        }
        for (int i = 0; i < SDL_NumJoysticks(); ++i)
            if (SDL_IsGameController(i) != 0 && SDL_GameControllerFromInstanceID(SDL_JoystickGetDeviceInstanceID(i)) == IntPtr.Zero)
            {
                IntPtr found = SDL_GameControllerOpen(i);
                if (found == IntPtr.Zero)
                    continue;
                pads.Add(found);
                Seat(found);
                if (Two)
                    Remember(); // so that the game gives them out the same way
            }
        if (pad == IntPtr.Zero)
        {
            Brand = PadBrand.Unknown;
            return;
        }
        int type = SDL_GameControllerGetType(pad);
        Brand = type == 1 || type == 2 ? PadBrand.Xbox : type == 3 || type == 4 || type == 7 ? PadBrand.PlayStation : type == 5 || type >= 11 && type <= 13 ? PadBrand.Nintendo : PadBrand.Unknown;
    }

    // The game's number of a pressed button, 0 when none is.
    public static int Pressed()
    {
        if (pad == IntPtr.Zero)
            return 0;
        for (int i = 0; i < toGame.Length; ++i)
            if (SDL_GameControllerGetButton(pad, i) != 0)
                return toGame[i];
        if (SDL_GameControllerGetAxis(pad, 4) > 16000)
            return 10;
        return SDL_GameControllerGetAxis(pad, 5) > 16000 ? 12 : 0;
    }

    public static bool Holds(int button)
    {
        if (pad == IntPtr.Zero || button <= 0)
            return false;
        if (button == 10 || button == 12)
            return SDL_GameControllerGetAxis(pad, button == 10 ? 4 : 5) > 16000;
        int at = Array.IndexOf(toGame, button);
        return at >= 0 && SDL_GameControllerGetButton(pad, at) != 0;
    }
}

// One row of the controls page. The defaults repeat kDefaults in ps2_pad.cpp.
class Binding
{
    public string Name, Label;
    public int DefaultPad;
    public readonly int[] DefaultKeys, Keys = new int[2]; // the main one and the second one
    public int PadButton;
    public readonly PaperButton[] KeyCells = new PaperButton[2];
    public Label Title;
    public PaperButton PadCell;

    public Binding(string name, string label, int pad, int main, int second)
    {
        Name = name; Label = label; DefaultPad = pad; DefaultKeys = new[] { main, second };
    }

    public static string Setting(int column) { return column == 0 ? "key_" : "key2_"; }
}

// ---------------------------------------------------------------- the window

class Choice
{
    public readonly string Text, Value;
    public Choice(string text, string value) { Text = text; Value = value; }
    public override string ToString() { return Text; }
}

class MainForm : Form
{
    static readonly Color Cell = Look.Cell, Accent = Look.Accent, Title = Look.Title, Fore = Look.Ink, Dim = Look.Dim;
    static readonly Rectangle Sheet = new Rectangle(30, 74, 1140, 590); // the paper, in points of a 96 dpi screen
    static Size Room = Screen.PrimaryScreen.WorkingArea.Size;
    float scale = 1, fit = 1;
    Bitmap picture, background;
    string pictureFile, newestScene;
    PaperButton dropPicture;
    Control[] preparing = new Control[0], whenReady = new Control[0]; // what is there until the game is ready, and after that
    Label[] overview;
    bool prepareAgain;

    readonly string bin, exe;
    readonly Settings settings;
    readonly bool offscreen;
    readonly List<TabButton> tabs = new List<TabButton>();
    readonly List<Panel> pages = new List<Panel>();
    readonly List<Action> loaders = new List<Action>(); // put the stored settings into the controls
    readonly System.Windows.Forms.Timer padTimer = new System.Windows.Forms.Timer();
    Label status, work;
    readonly List<PadCard> padCards = new List<PadCard>();
    PaperButton play, fromIso, fromFolder, cancel, updateButton;
    Label updateText;
    PaperCheck shortcut, upscalers;
    Release update;
    string installFolder;
    readonly string home = AppDomain.CurrentDomain.BaseDirectory;
    ProgressBar progress;
    volatile bool cancelWork;
    bool working, loading;
    Process game;

    Binding[] bindings = Bindings();

    static Binding[] Bindings()
    {
        return new[] {
        // Named as in the game's own options.
        new Binding("square", Lang.T("do.weak"), 8, 1001, 90), new Binding("triangle", Lang.T("do.strong"), 5, 1002, 86), new Binding("circle", Lang.T("do.item"), 6, 67, 0),
        new Binding("cross", Lang.T("do.jump"), 7, 32, 88), new Binding("r1", Lang.T("do.ninjutsu", 1), 11, 69, 0), new Binding("r2", Lang.T("do.ninjutsu", 2), 12, 70, 51),
        new Binding("l1", Lang.T("do.lock"), 9, 81, 1003), new Binding("l2", Lang.T("do.switch"), 10, 340, 49),
        new Binding("start", "Start", 15, 257, 256), new Binding("select", "Select", 13, 258, 0), new Binding("l3", "L3", 16, 0, 0), new Binding("r3", "R3", 17, 0, 0),
        new Binding("save_state", Lang.T("do.save"), 0, 294, 0), new Binding("load_state", Lang.T("do.load"), 0, 295, 0), new Binding("list_states", Lang.T("do.states"), 0, 296, 0),
        new Binding("open_settings", Lang.T("do.settings"), 0, 297, 0),
        new Binding("move_up", Lang.T("move.up"), -1, 87, 0), new Binding("move_down", Lang.T("move.down"), -1, 83, 0), new Binding("move_left", Lang.T("move.left"), -1, 65, 0),
        new Binding("move_right", Lang.T("move.right"), -1, 68, 0),
        new Binding("camera_up", Lang.T("camera.up"), -1, 73, 0), new Binding("camera_down", Lang.T("camera.down"), -1, 75, 0),
        new Binding("camera_left", Lang.T("camera.left"), -1, 74, 0), new Binding("camera_right", Lang.T("camera.right"), -1, 76, 0),
        new Binding("up", Lang.T("key.up"), 1, 265, 0), new Binding("down", Lang.T("key.down"), 3, 264, 0), new Binding("left", Lang.T("key.left"), 4, 263, 0),
        new Binding("right", Lang.T("key.right"), 2, 262, 0) };
    }

    protected override bool ShowWithoutActivation { get { return offscreen; } }

    PaperChoice language;

    public MainForm(bool offscreen)
    {
        this.offscreen = offscreen;
        bin = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin");
        exe = Path.Combine(bin, "ps2EntryRunner.exe");
        settings = new Settings(Path.Combine(bin, "settings.ini"));
        installFolder = Directory.Exists(Path.Combine(home, "source")) ? home.TrimEnd('\\') : Installer.DefaultFolder();
        settings.Set("camera_mirror_x", null); // replaced by invert_x / invert_y
        settings.Set("camera_mirror_y", null);
        settings.Set("volume", null); // the game has its own

        SuspendLayout();
        AutoScaleMode = AutoScaleMode.None; // Place does it, for pages added later too
        DoubleBuffered = true;
        Text = "Naruto: Uzumaki Chronicles 2";
        using (Stream icon = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("icon"))
            if (icon != null)
                Icon = new Icon(icon);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        ForeColor = Fore;
        // On a small screen everything is a little smaller, so the window still fits.
        using (Graphics g = CreateGraphics())
            scale = g.DpiX / 96;
        fit = Math.Min(1, Math.Min(Room.Width / (1210 * scale), Room.Height / (722 * scale)));
        scale *= fit;
        Font = new Font("Segoe UI", 10f * fit);
        ClientSize = new Size((int)(1200 * scale), (int)(680 * scale));
        StartPosition = offscreen ? FormStartPosition.Manual : FormStartPosition.CenterScreen;
        if (offscreen)
        {
            Location = new Point(-20000, -20000);
            ShowInTaskbar = false;
        }

        LoadPicture(null);
        AddPages();
        SelectTab(0);
        ResumeLayout();

        LoadAll();
        RefreshGame();
        Pad.First = settings.Get("player1_pad") ?? "";
        if (!offscreen)
            Pad.Start(bin); // checks must not touch the gamepad of somebody who is playing
        padTimer.Interval = 50;
        padTimer.Tick += delegate { ShowPad(); };
        padTimer.Start();
        ShowPad();
        if (!offscreen)
        {
            Release.Clean(Application.ExecutablePath);
            Shown += delegate { LookForUpdate(); MakeTextures(); };
        }
        // The game may have taken a picture meanwhile.
        Activated += delegate { RenewPicture(); };
        FormClosed += delegate { StopTextures(); };
        FormClosing += delegate(object sender, FormClosingEventArgs e)
        {
            if (!working)
                return;
            e.Cancel = true;
            cancelWork = true;
        };
    }

    void AddPages()
    {
        AddPage(Lang.T("tab.game"), BuildGamePage);
        AddPage(Lang.T("tab.picture"), BuildPicturePage);
        AddPage(Lang.T("tab.controls"), BuildControlsPage);
    }

    void RenewPicture()
    {
        string own = Look.PictureFile(bin);
        bool gone = pictureFile != null && !File.Exists(pictureFile), first = pictureFile == null && own != null;
        if (Look.IsOwn(own) ? own == pictureFile : !gone && !first && NewestScene() == newestScene)
            return;
        // What the game has just taken is shown first.
        LoadPicture(Look.IsOwn(own) || NewestScene() == newestScene ? null : NewestScene());
        Invalidate(true);
    }

    string NewestScene() { return Look.Scenes(bin).LastOrDefault(); }

    // To the bin of the desktop: it can be taken back from there.
    void DropPicture()
    {
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(pictureFile, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        catch (Exception e)
        {
            Tell(Lang.T("work.failed", e.Message));
            return;
        }
        LoadPicture(null);
        Invalidate(true);
    }

    // null: any of them.
    void LoadPicture(string file)
    {
        if (picture != null)
        {
            picture.Dispose();
            background.Dispose();
        }
        pictureFile = file ?? Look.NextPicture(bin, pictureFile);
        newestScene = NewestScene();
        picture = Look.Picture(pictureFile);
        if (dropPicture != null)
            dropPicture.Visible = CanDrop();
        background = Look.Background(picture, ClientSize, new Rectangle((int)(Sheet.X * scale), (int)(Sheet.Y * scale), (int)(Sheet.Width * scale), (int)(Sheet.Height * scale)));
        BackgroundImage = background;
        BackgroundImageLayout = ImageLayout.None;
    }

    // From points of a 96 dpi screen to this one. Letters grow with the screen by themselves.
    void Place(Control control)
    {
        control.Scale(new SizeF(scale, scale));
        if (fit < 1)
            Shrink(control);
        Controls.Add(control);
    }

    void Shrink(Control control)
    {
        foreach (Control inner in control.Controls)
            Shrink(inner);
        if (control.Tag as string == "font")
            control.Font = new Font(control.Font.FontFamily, control.Font.Size * fit, control.Font.Style);
    }

    static T Letters<T>(T control, float size, FontStyle style) where T : Control
    {
        control.Font = new Font("Segoe UI", size, style);
        control.Tag = "font";
        return control;
    }

    // Builds the pages again, in another language.
    void Relabel()
    {
        SuspendLayout();
        foreach (Control old in tabs.Cast<Control>().Concat(pages).ToArray())
        {
            Controls.Remove(old);
            old.Dispose();
        }
        tabs.Clear();
        pages.Clear();
        loaders.Clear();
        padCards.Clear();
        bindings = Bindings();
        AddPages();
        SelectTab(0);
        ResumeLayout();
        LoadAll();
        RefreshGame();
    }

    public void DrawToBitmapClient(Bitmap image)
    {
        using (Bitmap whole = new Bitmap(Width, Height))
        using (Graphics g = Graphics.FromImage(image))
        {
            DrawToBitmap(whole, new Rectangle(0, 0, Width, Height));
            Point client = PointToScreen(Point.Empty);
            g.DrawImage(whole, Left - client.X, Top - client.Y);
        }
    }

    // ---- building blocks

    void AddPage(string title, Action<Panel> build)
    {
        int index = pages.Count;
        TabButton tab = Letters(new TabButton { Text = title }, 12f, FontStyle.Bold);
        int width = TextRenderer.MeasureText(title, new Font("Segoe UI", 12f, FontStyle.Bold)).Width * 96 / (int)Math.Round(96 * scale / fit) + 36;
        tab.Location = new Point(index == 0 ? Sheet.X : (int)Math.Round(tabs[index - 1].Right / scale) + 6, 20);
        tab.Size = new Size(width, 42);
        tab.Click += delegate { SelectTab(index); };
        Place(tab);
        tabs.Add(tab);
        Panel page = new PaperPage { Visible = false, Location = new Point(Sheet.X + 20, Sheet.Y + 16), Size = new Size(1100, 560), BackColor = Look.Paper };
        build(page);
        Place(page);
        pages.Add(page);
    }

    public void SelectTab(int index)
    {
        // The new page first, so that the background never shows between the two.
        if (index == 0)
            RefreshOverview();
        else if (prepareAgain && !working)
        {
            prepareAgain = false; // changed their mind
            RefreshGame();
        }
        pages[index].BringToFront();
        pages[index].Visible = true;
        pages[index].Update();
        for (int i = 0; i < pages.Count; ++i)
        {
            pages[i].Visible = i == index;
            tabs[i].Chosen = i == index;
        }
    }

    static PaperButton MakeButton(string text, int x, int y, int width, int height)
    {
        return new PaperButton { Text = text, Location = new Point(x, y), Size = new Size(width, height), BackColor = Cell, ForeColor = Fore };
    }

    static Label MakeTitle(string text, int x, int y, int width)
    {
        return Letters(new Label { Text = text, Location = new Point(x, y), Size = new Size(width, 30), ForeColor = Title }, 13f, FontStyle.Bold);
    }

    PadCard AddPadCard(Panel page, int x, int y, int width, int height, string missing)
    {
        PadCard card = new PadCard { Location = new Point(x, y), Size = new Size(width, height), Missing = Lang.T(missing), Connected = Lang.T("pad.connected") };
        page.Controls.Add(card);
        padCards.Add(card);
        return card;
    }

    static Label MakeLabel(string text, int x, int y, int width, Color color)
    {
        return new Label { Text = text, Location = new Point(x, y), Size = new Size(width, 24), ForeColor = color, TextAlign = ContentAlignment.MiddleLeft };
    }

    void Store(string key, string value)
    {
        if (loading)
            return;
        settings.Set(key, value);
        if (!Directory.Exists(bin))
            return; // not installed yet: Install passes the settings on
        try
        {
            settings.Save();
        }
        catch (Exception e)
        {
            Tell(Lang.T("error.settings", e.Message));
        }
    }

    void AddCheck(Panel page, int x, int y, string text, string key, bool standard)
    {
        PaperCheck box = new PaperCheck { Text = text, Location = new Point(x, y), Size = new Size(400, 28) };
        box.CheckedChanged += delegate { Store(Own(key), box.Checked ? "1" : "0"); };
        page.Controls.Add(box);
        loaders.Add(delegate { box.Checked = settings.Int(Own(key), standard ? 1 : 0) != 0; });
    }

    static PaperChoice MakeChoice(int x, int y, int width)
    {
        return new PaperChoice { Location = new Point(x, y), Size = new Size(width, 30) };
    }

    void AddChoice(Panel page, int y, string text, Choice[] choices, Func<string> read, Action<string> write)
    {
        page.Controls.Add(MakeLabel(text, 28, y + 3, 260, Fore));
        PaperChoice box = MakeChoice(300, y, 560);
        box.Items.AddRange(choices);
        box.SelectedIndexChanged += delegate { if (!loading) write(((Choice)box.SelectedItem).Value); };
        page.Controls.Add(box);
        loaders.Add(delegate
        {
            string value = read();
            Choice found = box.Items.Cast<Choice>().FirstOrDefault(c => c.Value == value);
            if (found == null)
            {
                found = new Choice(Lang.T("custom", value), value);
                box.Items.Add(found);
            }
            box.SelectedItem = found;
        });
    }

    Control[] AddSlider(Panel page, int x, int y, string text, string key, int max, int standard)
    {
        Label title = MakeLabel(text, x, y, 190, Fore);
        page.Controls.Add(title);
        PaperSlider bar = new PaperSlider { Location = new Point(x + 190, y), Size = new Size(260, 24), Maximum = max, AccessibleName = text };
        Label value = MakeLabel("", x + 460, y, 60, Dim);
        bar.ValueChanged += delegate
        {
            value.Text = bar.Value + " %";
            Store(Own(key), bar.Value.ToString());
        };
        page.Controls.Add(bar);
        page.Controls.Add(value);
        loaders.Add(delegate
        {
            bar.Value = settings.Int(Own(key), standard);
            value.Text = bar.Value + " %";
        });
        return new Control[] { title, bar, value };
    }

    void LoadAll()
    {
        loading = true;
        foreach (Action load in loaders)
            load();
        loading = false;
    }

    void Tell(string message)
    {
        if (!offscreen)
            MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // ---- the game page

    void BuildGamePage(Panel page)
    {
        status = Letters(new Label { Location = new Point(28, 12), Size = new Size(570, 54), ForeColor = Fore, AutoEllipsis = true }, 12f, FontStyle.Regular);
        play = Letters(MakeButton(Lang.T("play"), 28, 74, 350, 84), 22f, FontStyle.Bold | FontStyle.Italic);
        play.Main = true;
        play.Click += delegate { Play(); };
        page.Controls.Add(status);
        page.Controls.Add(play);
        page.Controls.Add(MakeLabel(Lang.Code == "en" ? "Language" : Lang.T("language") + " / Language", 400, 76, 198, Dim));
        language = MakeChoice(400, 104, 198);
        language.Items.AddRange(Lang.All);
        language.SelectedItem = language.Items.Cast<Choice>().First(c => c.Value == Lang.Code);
        language.SelectionChangeCommitted += delegate
        {
            Lang.Use(((Choice)language.SelectedItem).Value);
            Store("language", Lang.Code);
            BeginInvoke((Action)Relabel); // not from inside the list that goes away
        };
        page.Controls.Add(language);

        updateText = MakeLabel("", 28, 174, 336, Fore);
        updateButton = MakeButton("", 378, 170, 220, 34);
        updateButton.Hot = true;
        updateButton.Click += delegate { if (update != null) GetUpdate(); else Install(null, home); };
        page.Controls.Add(updateText);
        page.Controls.Add(updateButton);

        Label prepareTitle = MakeTitle(Lang.T(Installing ? "install.title" : "prepare.title"), 28, 218, 570);
        Label prepareText = new Label { Text = Lang.T(Installing ? "install.text" : "prepare.text"), Location = new Point(28, 250), Size = new Size(576, 86), ForeColor = Dim };
        page.Controls.Add(prepareTitle);
        page.Controls.Add(prepareText);
        fromIso = MakeButton(Lang.T("prepare.iso"), 28, 344, 182, 42);
        fromFolder = MakeButton(Lang.T("prepare.folder"), 222, 344, 182, 42);
        PaperButton existing = MakeButton(Lang.T("prepare.existing"), 416, 344, 182, 42);
        Panel photo = new Panel { Location = new Point(640, 0), Size = new Size(440, 526), BackColor = Look.Paper };
        photo.Paint += delegate(object sender, PaintEventArgs e) { Look.Photo(e.Graphics, picture, photo.ClientRectangle); };
        page.Controls.Add(photo);
        if (!Installing)
        {
            PaperButton choose = MakeButton(Lang.T("picture.choose"), 680, 528, 180, 30);
            choose.Click += delegate { ChoosePicture(photo); };
            page.Controls.Add(choose);
            dropPicture = MakeButton(Lang.T("picture.drop"), 870, 528, 170, 30);
            dropPicture.Click += delegate { DropPicture(); };
            dropPicture.Visible = CanDrop();
            page.Controls.Add(dropPicture);
        }
        fromIso.Click += delegate
        {
            using (OpenFileDialog dialog = new OpenFileDialog { Title = Lang.T("pick.iso"), Filter = Lang.T("pick.filter") + " (*.iso)|*.iso|" + Lang.T("pick.all") + "|*.*" })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    Begin(dialog.FileName);
        };
        fromFolder.Click += delegate
        {
            string folder = PickFolder(Lang.T("pick.folder"), null);
            if (folder != null)
                Begin(folder);
        };
        existing.Click += delegate
        {
            string folder = PickFolder(Lang.T("pick.existing"), GameFolder());
            if (folder == null)
                return;
            if (!Disc.IsReady(folder))
                Tell(Lang.T("pick.notready"));
            else
            {
                prepareAgain = false;
                Store("game_folder", folder);
            }
            RefreshGame();
        };
        progress = new ProgressBar { Location = new Point(28, 404), Size = new Size(446, 22), Maximum = 1000, Visible = false };
        cancel = MakeButton(Lang.T("cancel"), 490, 398, 108, 34);
        cancel.Visible = false;
        cancel.Click += delegate { cancelWork = true; };
        work = MakeLabel("", 28, 432, 570, Dim);
        page.Controls.AddRange(new Control[] { fromIso, fromFolder, existing, progress, cancel, work });
        preparing = new Control[] { prepareTitle, prepareText, fromIso, fromFolder, existing };
        if (!Installing)
        {
            BuildOverview(page);
            AddPadCard(page, 28, 466, 570, 54, "pad.missing");
            page.Controls.Add(MakeLabel(Lang.T("game.keys"), 28, 530, 570, Dim));
            return;
        }
        existing.Visible = false;
        shortcut = new PaperCheck { Text = Lang.T("install.shortcut"), Location = new Point(28, 508), Size = new Size(280, 28), Checked = true };
        upscalers = new PaperCheck { Text = "DLSS + FSR (+750 MB)", Location = new Point(320, 508), Size = new Size(278, 28), Checked = true };
        Label folderText = MakeLabel(Lang.T("install.folder", installFolder), 28, 470, 450, Fore);
        PaperButton change = MakeButton(Lang.T("install.change"), 490, 466, 108, 32);
        change.Click += delegate
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog { SelectedPath = Path.GetPathRoot(installFolder), ShowNewFolderButton = true })
                if (!working && dialog.ShowDialog(this) == DialogResult.OK)
                {
                    installFolder = Path.GetFileName(dialog.SelectedPath) == "Naruto UC2" ? dialog.SelectedPath : Path.Combine(dialog.SelectedPath, "Naruto UC2");
                    folderText.Text = Lang.T("install.folder", installFolder);
                }
        };
        page.Controls.AddRange(new Control[] { shortcut, upscalers, folderText, change });
    }

    // Once the game is ready: how it is going to run, and the way back to preparing it.
    void BuildOverview(Panel page)
    {
        List<Control> all = new List<Control>();
        all.Add(MakeTitle(Lang.T("ready.title"), 28, 218, 570));
        string[] names = { "scale", "upscaler", "generation", "smooth" };
        overview = new Label[names.Length];
        for (int i = 0; i < names.Length; ++i)
        {
            all.Add(MakeLabel(Lang.T(names[i]), 28, 256 + i * 30, 230, Dim));
            all.Add(overview[i] = MakeLabel("", 262, 256 + i * 30, 340, Fore));
        }
        PaperButton change = MakeButton(Lang.T("ready.change"), 28, 390, 230, 36), again = MakeButton(Lang.T("ready.again"), 270, 390, 230, 36);
        change.Click += delegate { SelectTab(1); };
        again.Click += delegate { prepareAgain = true; RefreshGame(); };
        all.Add(change);
        all.Add(again);
        whenReady = all.ToArray();
        page.Controls.AddRange(whenReady);
    }

    static string Short(string text) { return text.Split(new[] { " – " }, StringSplitOptions.None)[0]; }

    void RefreshOverview()
    {
        if (overview == null)
            return;
        Rectangle screen = Screen.PrimaryScreen.Bounds;
        string size = settings.Int("resolution_scale", 0).ToString(), upscaler = (settings.Get("upscaler") ?? "off").ToUpperInvariant();
        Choice drawn = Resolutions(screen).FirstOrDefault(c => c.Value == size);
        overview[0].Text = size == "0" ? screen.Width + " × " + screen.Height : drawn != null ? drawn.Text : size;
        bool smooth = settings.Int("smooth", 1) != 0, upscales = smooth && upscaler != "OFF";
        overview[1].Text = upscales ? upscaler + ", " + Short(Lang.T("quality." + (settings.Get("upscaler_quality") ?? "performance"))) : Lang.T("upscaler.off");
        string generation = (settings.Get("frame_generation") ?? "off").ToUpperInvariant();
        overview[2].Text = upscales && generation != "OFF" ? generation : Lang.T("upscaler.off");
        int limit = settings.Int("fps_limit", 0);
        overview[3].Text = !smooth ? "30 fps" : limit <= 0 ? Short(Lang.T("smooth.monitor")) : limit >= 1000 ? Lang.T("smooth.free") : limit + " fps";
    }

    void ChoosePicture(Control photo)
    {
        using (OpenFileDialog dialog = new OpenFileDialog { Title = Lang.T("picture.choose"), Filter = "PNG, JPG, BMP|*.png;*.jpg;*.jpeg;*.bmp" })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;
            try { Look.Choose(dialog.FileName, bin); }
            catch (Exception e)
            {
                Tell(Lang.T("work.failed", e.Message));
                return;
            }
        }
        LoadPicture(null);
        photo.Invalidate();
    }

    // The picture of the title comes back by itself; it can only make room for others.
    bool CanDrop() { return Look.IsOwn(pictureFile) || pictureFile != null && Look.Scenes(bin).Length > 0; }

    string PickFolder(string text, string start)
    {
        using (FolderBrowserDialog dialog = new FolderBrowserDialog { Description = text, SelectedPath = start ?? "", ShowNewFolderButton = false })
            return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
    }

    string GameFolder() { return settings.Get("game_folder"); }

    void RefreshGame()
    {
        string folder = GameFolder();
        bool ready = Disc.IsReady(folder), program = File.Exists(exe);
        status.Text = Installing ? Lang.T("install.status") : !program ? Lang.T("status.missing") : ready ? Lang.T("status.ready") + "\n" + folder : Lang.T("status.first");
        play.Enabled = ready && program && !working;
        language.Enabled = fromIso.Enabled = fromFolder.Enabled = !working;
        progress.Visible = cancel.Visible = working;
        if (!Installing)
        {
            bool prepare = !ready || prepareAgain;
            foreach (Control control in preparing)
                control.Visible = prepare;
            foreach (Control control in whenReady)
                control.Visible = !prepare && !working;
            RefreshOverview();
        }
        bool rebuild = update == null && program && Installer.NeedsRebuild(home) && Disc.IsReady(Path.Combine(home, "game"));
        updateText.Visible = updateButton.Visible = update != null || rebuild;
        updateButton.Enabled = !working;
        updateText.Text = update != null ? Lang.T("update.available", update.Version) : Lang.T("update.rebuild");
        updateButton.Text = Lang.T(update != null ? "update.get" : "update.finish");
    }

    // The launcher alone, without the game next to it, offers the installation.
    bool Installing { get { return !File.Exists(exe) && Installer.Available; } }

    void Begin(string source)
    {
        if (Installing)
            Install(source, installFolder);
        else
            Prepare(source);
    }

    // Runs work outside the window's thread and shows how it goes. done: afterwards, in the window's thread.
    void Work(Action<Action<string, int>> work, Action done)
    {
        working = true;
        cancelWork = false;
        progress.Value = 0;
        this.work.Text = Lang.T("work.checking");
        RefreshGame();
        Thread thread = new Thread(delegate()
        {
            string failure = null;
            Stopwatch shown = Stopwatch.StartNew();
            string last = null;
            try
            {
                work(delegate(string step, int at)
                {
                    if (step == last && shown.ElapsedMilliseconds < 100)
                        return;
                    last = step;
                    shown.Restart();
                    BeginInvoke((Action)delegate
                    {
                        progress.Style = at < 0 ? ProgressBarStyle.Marquee : ProgressBarStyle.Blocks;
                        progress.Value = Math.Max(0, Math.Min(1000, at));
                        this.work.Text = Lang.T("install.step." + step) + (at < 0 ? "" : " " + at / 10 + " %");
                    });
                });
            }
            catch (OperationCanceledException) { failure = Lang.T("work.cancelled"); }
            catch (Exception e) { failure = e is UserError ? e.Message : Lang.T("work.failed", e.Message); }
            BeginInvoke((Action)delegate
            {
                working = false;
                progress.Style = ProgressBarStyle.Blocks;
                this.work.Text = "";
                RefreshGame();
                if (failure != null)
                    Tell(failure);
                else
                    done();
            });
        });
        thread.IsBackground = true;
        thread.Start();
    }

    // disc is null when only the program is built again, after an update.
    void Install(string disc, string folder)
    {
        // An update keeps what the installation had.
        bool more = upscalers != null ? upscalers.Checked : Directory.Exists(Path.Combine(folder, "source", "sdk"));
        Work(delegate(Action<string, int> tell) { Installer.Run(disc, folder, more, tell, delegate { return cancelWork; }); }, delegate
        {
            if (disc == null)
            {
                RefreshGame();
                RenewPicture();
                work.Text = Lang.T("work.done");
                return;
            }
            Settings kept = new Settings(Path.Combine(folder, "bin", "settings.ini"));
            kept.Set("game_folder", Path.Combine(folder, "game"));
            kept.Set("language", Lang.Code);
            kept.Save();
            try
            {
                if (shortcut != null && shortcut.Checked)
                    Installer.Shortcut(folder);
            }
            catch (Exception) { } // the game works without it
            string installed = Path.Combine(folder, Installer.Program);
            if (installed.Equals(Application.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                Application.Restart();
                return;
            }
            Process.Start(new ProcessStartInfo(installed) { WorkingDirectory = folder, UseShellExecute = false });
            Close();
        });
    }

    void LookForUpdate()
    {
        if (Installing || settings.Int("check_updates", 1) == 0)
            return;
        ThreadPool.QueueUserWorkItem(delegate
        {
            Release found;
            try { found = Release.Find(); }
            catch (Exception) { return; } // offline: next time
            if (found != null && IsHandleCreated)
                BeginInvoke((Action)delegate { update = found; RefreshGame(); });
        });
    }

    void GetUpdate()
    {
        Work(delegate(Action<string, int> tell)
        {
            update.Install(Application.ExecutablePath, delegate(int at)
            {
                if (cancelWork)
                    throw new OperationCanceledException();
                tell("update", at);
            });
        }, delegate { Application.Restart(); });
    }

    void Prepare(string source)
    {
        string before = GameFolder();
        string target = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "game");
        working = true;
        cancelWork = false;
        progress.Value = 0;
        work.Text = Lang.T("work.checking");
        RefreshGame();
        Thread thread = new Thread(delegate()
        {
            string message;
            bool done = false;
            try
            {
                Stopwatch shown = Stopwatch.StartNew();
                Disc.Prepare(source, target, delegate(long at, long total)
                {
                    if (shown.ElapsedMilliseconds < 100 && at != total)
                        return;
                    shown.Restart();
                    BeginInvoke((Action)delegate
                    {
                        progress.Value = total == 0 ? 1000 : (int)(at * 1000 / total);
                        work.Text = Lang.T("work.copying", at / 1073741824.0, total / 1073741824.0);
                    });
                }, delegate { return cancelWork; });
                CopySaves(before, target);
                done = true;
                message = Lang.T("work.done");
            }
            catch (OperationCanceledException)
            {
                message = Lang.T("work.cancelled");
            }
            catch (Exception e)
            {
                message = e is UserError ? e.Message : Lang.T("work.failed", e.Message);
            }
            BeginInvoke((Action)delegate
            {
                working = false;
                work.Text = done ? message : "";
                prepareAgain = false;
                if (done)
                    Store("game_folder", target);
                RefreshGame();
                if (!done)
                    Tell(message);
            });
        });
        thread.IsBackground = true;
        thread.Start();
    }

    // Takes the saves along when the game moves to another folder. Saves already there stay.
    static void CopySaves(string from, string to)
    {
        if (string.IsNullOrEmpty(from) || string.Equals(Path.GetFullPath(from).TrimEnd('\\'), Path.GetFullPath(to).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return;
        foreach (string card in new[] { "mc0", "mc1" })
        {
            string source = Path.Combine(from, card), target = Path.Combine(to, card);
            if (!Directory.Exists(source) || (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()))
                continue;
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                string copy = target + file.Substring(source.Length);
                Directory.CreateDirectory(Path.GetDirectoryName(copy));
                File.Copy(file, copy);
            }
        }
    }

    public void PlayOnce()
    {
        if (play.Enabled)
            Play();
        else
            Close();
    }

    volatile bool stopTextures;
    Thread texturesThread;

    // What the game has shown for the first time is made larger while the launcher is open and no game runs.
    void MakeTextures()
    {
        if (Installing || working || texturesThread != null || settings.Int("sharp_textures", 0) == 0)
            return;
        string game = GameFolder();
        stopTextures = false;
        texturesThread = new Thread(delegate()
        {
            try
            {
                Sharpener.Make(bin, game, delegate(int done, int all)
                {
                    if (all > 0 && IsHandleCreated)
                        BeginInvoke((Action)delegate { if (!working) work.Text = done == all ? Lang.T("textures.done") : Lang.T("textures.making", done, all); });
                }, delegate { return stopTextures; });
            }
            catch (IOException) { } // next time
            catch (UnauthorizedAccessException) { }
            catch (System.ComponentModel.Win32Exception) { }
            catch (InvalidOperationException) { } // the window has closed
        });
        texturesThread.IsBackground = true;
        texturesThread.Start();
    }

    // Returns when nothing of it runs any more: the graphics card belongs to the game.
    void StopTextures()
    {
        stopTextures = true;
        if (texturesThread != null)
            texturesThread.Join(5000);
        texturesThread = null;
        if (!working)
            work.Text = "";
    }

    void Play()
    {
        StopTextures();
        string log = Path.Combine(bin, "log.txt");
        ProcessStartInfo info = new ProcessStartInfo(exe, "\"" + Path.Combine(GameFolder(), Disc.Elf) + "\"")
        {
            WorkingDirectory = bin, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        try
        {
            StreamWriter writer = new StreamWriter(log, false, new UTF8Encoding(false)) { AutoFlush = true };
            TextWriter shared = TextWriter.Synchronized(writer);
            game = new Process { StartInfo = info, EnableRaisingEvents = true };
            DataReceivedEventHandler write = delegate(object sender, DataReceivedEventArgs e) { if (e.Data != null) shared.WriteLine(e.Data); };
            game.OutputDataReceived += write;
            game.ErrorDataReceived += write;
            Process started = game;
            started.Exited += delegate
            {
                started.WaitForExit(); // the rest of the log
                shared.Dispose();
                int code = started.ExitCode;
                BeginInvoke((Action)delegate
                {
                    if (offscreen)
                    {
                        Close();
                        return;
                    }
                    Show();
                    WindowState = FormWindowState.Normal;
                    try
                    {
                        settings.Reload(); // the controls can be changed in the game too
                    }
                    catch (IOException) { }
                    Pad.Reseat(settings.Get("player1_pad") ?? "");
                    LoadAll();
                    padTimer.Start();
                    MakeTextures();
                    if (code != 0)
                        Tell(Lang.T("error.crash", log));
                });
            };
            started.Start();
            // Programs working in the background must not take the game's time.
            try { started.PriorityClass = ProcessPriorityClass.AboveNormal; }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            started.BeginOutputReadLine();
            started.BeginErrorReadLine();
            padTimer.Stop();
            Hide();
        }
        catch (Exception e)
        {
            Tell(Lang.T("error.start", e.Message));
            if (offscreen)
                Close();
        }
    }

    // ---- picture

    // Named after the screens they are made for. Inside, the game draws whole multiples of the PS2's 512 × 448 points,
    // at least as many lines as the screen has.
    static Choice[] Resolutions(Rectangle screen)
    {
        return new[] {
            new Choice(Lang.T("scale.auto", screen.Width + " × " + screen.Height), "0"), new Choice("PS2 (512 × 448)", "1"), new Choice("HD", "2"),
            new Choice("Full HD", "3"), new Choice("1440p", "4"), new Choice("4K", "5"), new Choice("4K+", "6") };
    }

    bool gettingSharpener;

    // Low: as the game has them. High: larger ones; the first time that has to download the program that makes them.
    void AddTextures(Panel page, int x, int y)
    {
        page.Controls.Add(MakeLabel(Lang.T("textures"), x, y + 3, 100, Fore));
        PaperChoice box = MakeChoice(x + 110, y, 290);
        page.Controls.Add(box);
        Action<int> show = delegate(int chosen)
        {
            bool was = loading;
            loading = true;
            box.Items.Clear();
            box.Items.Add(new Choice(Lang.T("textures.low"), "0"));
            box.Items.Add(new Choice(Lang.T(Sharpener.There(bin) ? "textures.high" : "textures.get"), "1"));
            box.SelectedIndex = chosen;
            loading = was;
        };
        loaders.Add(delegate
        {
            if (!gettingSharpener)
                show(settings.Int("sharp_textures", 0) != 0 && Sharpener.There(bin) ? 1 : 0);
        });
        box.SelectedIndexChanged += delegate
        {
            if (loading || gettingSharpener)
                return;
            if (box.SelectedIndex == 0 || Sharpener.There(bin))
            {
                Store("sharp_textures", box.SelectedIndex.ToString());
                return;
            }
            gettingSharpener = true;
            box.Enabled = false;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Exception wrong = null;
                int shown = -1;
                try
                {
                    Sharpener.Get(bin, delegate(int at)
                    {
                        if (at / 10 == shown || !IsHandleCreated)
                            return;
                        shown = at / 10;
                        int percent = shown;
                        BeginInvoke((Action)delegate
                        {
                            box.Items[1] = new Choice(Lang.T("textures.getting", percent), "1");
                            box.Invalidate();
                        });
                    });
                }
                catch (Exception e) { wrong = e; }
                if (!IsHandleCreated)
                    return;
                BeginInvoke((Action)delegate
                {
                    gettingSharpener = false;
                    box.Enabled = true;
                    show(wrong == null ? 1 : 0);
                    if (wrong == null)
                        Store("sharp_textures", "1");
                    else
                        Tell(Lang.T("textures.failed", wrong.Message));
                });
            });
        };
    }

    void BuildPicturePage(Panel page)
    {
        Rectangle screen = Screen.PrimaryScreen.Bounds;
        AddCheck(page, 28, 20, Lang.T("picture.fullscreen"), "fullscreen", false);
        AddCheck(page, 460, 20, Lang.T("picture.fps"), "show_fps", false);
        AddCheck(page, 28, 54, Lang.T("picture.cutscenes"), "cutscenes_30fps", true);
        AddTextures(page, 460, 53);
        AddChoice(page, 100, Lang.T("shape"), new[] {
            new Choice(Lang.T("shape.wide"), "wide"), new Choice(Lang.T("shape.original"), "original"), new Choice(Lang.T("shape.stretch"), "stretch") },
            delegate { return settings.Int("widescreen", 1) != 0 ? "wide" : settings.Int("stretch", 0) != 0 ? "stretch" : "original"; },
            delegate(string value)
            {
                Store("widescreen", value == "wide" ? "1" : "0");
                Store("stretch", value == "stretch" ? "1" : "0");
            });

        AddChoice(page, 142, Lang.T("window.size"), new[] {
            new Choice(Lang.T("window.auto"), ""), new Choice("1280 × 720", "1280x720"), new Choice("1600 × 900", "1600x900"),
            new Choice("1920 × 1080", "1920x1080"), new Choice("960 × 720", "960x720"), new Choice("1280 × 960", "1280x960"),
            new Choice("1440 × 1080", "1440x1080"), new Choice("1600 × 1200", "1600x1200") },
            delegate { string w = settings.Get("window_width"), h = settings.Get("window_height"); return w == null || h == null ? "" : w + "x" + h; },
            delegate(string value)
            {
                string[] size = value.Split('x');
                Store("window_width", size.Length == 2 ? size[0] : null);
                Store("window_height", size.Length == 2 ? size[1] : null);
            });
        AddChoice(page, 184, Lang.T("scale"), Resolutions(screen),
            delegate { return settings.Int("resolution_scale", 0).ToString(); }, delegate(string value) { Store("resolution_scale", value); });
        AddChoice(page, 226, Lang.T("smooth"), new[] {
            new Choice(Lang.T("smooth.monitor"), "0"), new Choice("60 fps", "60"), new Choice(Lang.T("smooth.free"), "1000"),
            new Choice(Lang.T("smooth.30"), "off") },
            delegate { return settings.Int("smooth", 1) == 0 ? "off" : settings.Int("fps_limit", 0).ToString(); },
            delegate(string value)
            {
                Store("smooth", value == "off" ? "0" : "1");
                Store("fps_limit", value == "off" ? null : value);
            });
        page.Controls.Add(MakeLabel(Lang.T("smooth.note"), 300, 260, 760, Dim));

        page.Controls.Add(MakeTitle(Lang.T("upscaler.title"), 28, 296, 260));
        AddChoice(page, 336, Lang.T("upscaler"), new[] {
            new Choice(Lang.T("upscaler.off"), "off"), new Choice(Lang.T("upscaler.fsr"), "fsr"), new Choice(Lang.T("upscaler.dlss"), "dlss") },
            delegate { return settings.Get("upscaler") ?? "off"; }, delegate(string value) { Store("upscaler", value == "off" ? null : value); });
        AddChoice(page, 376, Lang.T("quality"), new[] {
            new Choice(Lang.T("quality.quality"), "quality"), new Choice(Lang.T("quality.balanced"), "balanced"), new Choice(Lang.T("quality.performance"), "performance") },
            delegate { return settings.Get("upscaler_quality") ?? "performance"; }, delegate(string value) { Store("upscaler_quality", value); });
        AddChoice(page, 416, Lang.T("preset"), new[] {
            new Choice(Lang.T("preset.default"), ""), new Choice(Lang.T("preset.j"), "j"), new Choice(Lang.T("preset.k"), "k"),
            new Choice(Lang.T("preset.l"), "l"), new Choice(Lang.T("preset.m"), "m") },
            delegate { return settings.Get("upscaler_preset") ?? ""; }, delegate(string value) { Store("upscaler_preset", value == "" ? null : value); });
        page.Controls.Add(MakeLabel(Lang.T("preset.note"), 870, 419, 200, Dim));
        Label note = MakeLabel(Lang.T("upscaler.note"), 300, 452, 740, Dim);
        note.Height = 44;
        page.Controls.Add(note);
        AddChoice(page, 500, Lang.T("generation"), new[] {
            new Choice(Lang.T("upscaler.off"), "off"), new Choice(Lang.T("generation.fsr"), "fsr"), new Choice(Lang.T("generation.dlss"), "dlss") },
            delegate { return settings.Get("frame_generation") ?? "off"; }, delegate(string value) { Store("frame_generation", value == "off" ? null : value); });
        Label more = MakeLabel(Lang.T("generation.note"), 300, 536, 740, Dim);
        page.Controls.Add(more);
        page.Controls.Add(MakeLabel(Lang.T("picture.restart"), 300, 302, 760, Dim));
    }

    // ---- controls

    void BuildControlsPage(Panel page)
    {
        firstOnly.Clear();
        for (int i = 0; i < 2; ++i)
        {
            int player = i;
            players[i] = MakeButton(Lang.T("controls.player", i + 1), 20 + i * 112, 6, 106, 34);
            players[i].Click += delegate { SetPlayer(player); };
            page.Controls.Add(players[i]);
        }
        ownPad = AddPadCard(page, 250, 0, 298, 46, "pad.none");
        hint = MakeLabel(Lang.T("controls.hint"), 570, 10, 350, Dim);
        page.Controls.Add(hint);
        swap = MakeButton("", 558, 6, 178, 34);
        swap.Visible = swapShown = false;
        swap.Click += delegate
        {
            Pad.Swap();
            if (Pad.Name(0) == null && KeyboardOwner == 1)
                Store("keyboard_player", null); // or the first player would be left with nothing
            LoadAll();
            ShowPad();
        };
        page.Controls.Add(swap);
        keyboard = MakeButton("", 742, 6, 182, 34);
        keyboard.Visible = false;
        keyboard.Click += delegate
        {
            int to = 1 - KeyboardOwner;
            if (to == 1 && Pad.Name(0) == null)
                Pad.Swap(); // the first player has to have something to play with
            Store("keyboard_player", to == 1 ? "2" : null);
            SetPlayer(to);
        };
        page.Controls.Add(keyboard);
        PaperButton reset = MakeButton(Lang.T("controls.reset"), 930, 6, 154, 34);
        reset.Click += delegate
        {
            foreach (Binding b in bindings)
            {
                if (Pad.Player != 0 && OfWindow(b.Name))
                    continue;
                settings.Set(Own("key_" + b.Name), null);
                settings.Set(Own("key2_" + b.Name), null);
                Store(Own("pad_" + b.Name), null);
            }
            LoadAll();
        };
        page.Controls.Add(reset);
        for (int side = 0; side < 2; ++side)
        {
            int x = side == 0 ? 20 : 556;
            page.Controls.Add(MakeLabel(Lang.T("controls.main"), x + 152, 52, 122, Dim));
            page.Controls.Add(MakeLabel(Lang.T("controls.second"), x + 278, 52, 122, Dim));
            page.Controls.Add(MakeLabel(Lang.T("pad"), x + 404, 52, 122, Dim));
        }
        for (int i = 0; i < bindings.Length; ++i)
        {
            Binding b = bindings[i];
            int x = i < 16 ? 20 : 556, y = 78 + i % 16 * 29;
            b.Title = MakeLabel(b.Label, x, y + 2, 150, Fore);
            page.Controls.Add(b.Title);
            for (int column = 0; column < 2; ++column)
            {
                int which = column;
                b.KeyCells[column] = Letters(MakeButton("", x + 152 + column * 126, y, 122, 27), 9f, FontStyle.Regular);
                b.KeyCells[column].Click += delegate { AskKey(b, which); };
                page.Controls.Add(b.KeyCells[column]);
            }
            if (b.DefaultPad < 0)
            {
                page.Controls.Add(MakeLabel(b.Name.StartsWith("move") ? Lang.T("controls.left") : Lang.T("controls.right"), x + 408, y + 2, 118, Dim));
                continue;
            }
            b.PadCell = Letters(MakeButton("", x + 404, y, 122, 27), 9f, FontStyle.Regular);
            b.PadCell.Click += delegate { AskPad(b); };
            page.Controls.Add(b.PadCell);
            if (OfWindow(b.Name))
                firstOnly.AddRange(new Control[] { b.Title, b.KeyCells[0], b.KeyCells[1], b.PadCell });
        }
        loaders.Add(delegate
        {
            foreach (Binding b in bindings)
            {
                KeysOf(b, Pad.Player).CopyTo(b.Keys, 0);
                b.PadButton = settings.Int(Own("pad_" + b.Name), b.DefaultPad);
            }
            for (int i = 0; i < 2; ++i)
                players[i].Hot = i == Pad.Player;
            foreach (Control control in firstOnly)
                control.Visible = Pad.Player == 0;
            foreach (Control control in ownerOnly)
                control.Visible = Pad.Player == KeyboardOwner;
            ShowBindings();
        });
        ownerOnly = AddSlider(page, 556, 451, Lang.T("controls.mouse"), "mouse_speed", 300, 100);
        AddSlider(page, 556, 476, Lang.T("controls.deadzone"), "dead_zone", 50, 8);
        AddCheck(page, 556, 501, Lang.T("controls.invertx"), "invert_x", false);
        AddCheck(page, 556, 526, Lang.T("controls.inverty"), "invert_y", false);
    }

    readonly PaperButton[] players = new PaperButton[2];
    readonly List<Control> firstOnly = new List<Control>(); // what only the first player has
    Control[] ownerOnly = new Control[0]; // what goes with the mouse
    PadCard ownPad;
    Label hint;
    PaperButton swap, keyboard;
    bool swapShown;
    string shownPad = "?";

    // Whose the keyboard and the mouse are. That player's keys have the plain names, the other one's start with "p2_"; gamepad
    // buttons and sticks go by the player.
    int KeyboardOwner { get { return settings.Int("keyboard_player", 1) == 2 ? 1 : 0; } }

    string KeySet(int player) { return player == KeyboardOwner ? "" : "p2_"; }

    // Keys of the program itself, not of a player.
    static bool OfWindow(string name) { return name.EndsWith("_state") || name.EndsWith("_states") || name == "open_settings"; }

    // The name of a setting of the player being set up.
    string Own(string key)
    {
        if (OfWindow(key))
            return key;
        return Regex.IsMatch(key, "^key2?_") ? KeySet(Pad.Player) + key : Pad.Player == 1 && Regex.IsMatch(key, "^(pad_|dead_zone$|invert_)") ? "p2_" + key : key;
    }

    public void SetPlayer(int player)
    {
        Pad.Player = player;
        LoadAll();
        ShowPad();
    }

    // The keys the game uses for a row. The player without the keyboard has none until some are chosen.
    int[] KeysOf(Binding b, int player)
    {
        string prefix = OfWindow(b.Name) ? "" : KeySet(player);
        bool own = prefix != "" || settings.Get("key_" + b.Name) != null; // choosing the main key alone drops the standard second one
        return new[] { settings.Int(prefix + "key_" + b.Name, prefix != "" ? 0 : b.DefaultKeys[0]), settings.Int(prefix + "key2_" + b.Name, own ? 0 : b.DefaultKeys[1]) };
    }

    void ShowPad()
    {
        Pad.Poll();
        if (Pad.Any && Pad.First != (settings.Get("player1_pad") ?? ""))
            Store("player1_pad", Pad.First);
        string name = Pad.Name(Pad.Player), now = Pad.Brand + name;
        if (now != shownPad)
        {
            shownPad = now;
            ShowBindings(); // the names on the buttons differ
        }
        foreach (PadCard card in padCards)
            card.PadName = card == ownPad ? name : Pad.Name(0);
        foreach (Binding b in bindings)
            if (b.PadCell != null)
                b.PadCell.Hot = Pad.Holds(b.PadButton);
        swap.Text = Pad.Two ? Lang.T("controls.swap") : Lang.T("controls.give", Pad.Name(0) == null ? 1 : 2);
        keyboard.Text = Lang.T("controls.givekeys", 2 - KeyboardOwner);
        if (swapShown != Pad.Any)
        {
            swapShown = Pad.Any;
            swap.Visible = Pad.Any;
        }
        keyboard.Visible = Pad.Any || KeyboardOwner == 1;
        hint.Visible = !Pad.Any && KeyboardOwner == 0;
    }

    void ShowBindings()
    {
        string[] names = PadButtons.Names;
        foreach (Binding b in bindings)
        {
            for (int i = 0; i < 2; ++i)
                b.KeyCells[i].Text = Keys2.Name(b.Keys[i]);
            if (b.PadCell != null)
                b.PadCell.Text = b.PadButton > 0 && b.PadButton < names.Length ? names[b.PadButton] : "–";
        }
    }

    void AskKey(Binding wanted, int column)
    {
        using (AskForm ask = new AskForm(wanted.Label, false))
            if (ask.ShowDialog(this) == DialogResult.OK)
                Assign(wanted, column, ask.Result);
    }

    void Assign(Binding wanted, int column, int key)
    {
        foreach (Binding b in bindings)
        {
            // One key does one thing.
            bool changed = b == wanted;
            for (int i = 0; i < 2; ++i)
                if (key != 0 && b.Keys[i] == key)
                {
                    b.Keys[i] = 0;
                    changed = true;
                }
            if (b == wanted)
                b.Keys[column] = key;
            if (!changed)
                continue;
            settings.Set(Own("key_" + b.Name), b.Keys[0].ToString());
            Store(Own("key2_" + b.Name), b.Keys[1].ToString());
        }
        // The other player gives the key up too.
        int other = 1 - Pad.Player;
        foreach (Binding b in bindings)
        {
            int[] keys = KeysOf(b, other);
            if (OfWindow(b.Name) || key == 0 || Array.IndexOf(keys, key) < 0)
                continue;
            string prefix = KeySet(other);
            settings.Set(prefix + "key_" + b.Name, (keys[0] == key ? 0 : keys[0]).ToString());
            Store(prefix + "key2_" + b.Name, (keys[1] == key ? 0 : keys[1]).ToString());
        }
        LoadAll();
    }

    void AskPad(Binding wanted)
    {
        padTimer.Stop();
        using (AskForm ask = new AskForm(wanted.Label, true))
            if (ask.ShowDialog(this) == DialogResult.OK)
            {
                foreach (Binding b in bindings)
                    if (b != wanted && ask.Result != 0 && b.PadButton == ask.Result)
                        Store(Own("pad_" + b.Name), wanted.PadButton.ToString()); // they trade places
                Store(Own("pad_" + wanted.Name), ask.Result.ToString());
            }
        padTimer.Start();
        LoadAll();
    }
}

// Waits for a key or a gamepad button.
class AskForm : Form
{
    public int Result { get; private set; }
    readonly bool forPad;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    bool released;

    public AskForm(string text, bool forPad)
    {
        this.forPad = forPad;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(480, 200);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        Text = forPad ? Lang.T("pad") : Lang.T("ask.keyboard");
        BackColor = Look.Paper;
        ForeColor = Look.Ink;
        Font = new Font("Segoe UI", 10f);
        Label title = new Label { Text = text, Location = new Point(20, 18), Size = new Size(440, 30), Font = new Font("Segoe UI", 14f, FontStyle.Bold), ForeColor = Look.Title };
        Label hint = new Label { Text = Lang.T(forPad ? "ask.pad" : "ask.key"), Location = new Point(20, 54), Size = new Size(440, 26) };
        Controls.Add(title);
        Controls.Add(hint);
        if (!forPad)
            foreach (Control area in new Control[] { this, title, hint })
                area.MouseDown += delegate(object sender, MouseEventArgs e) { int button = Keys2.FromMouse(e.Button); if (button != 0) Finish(button); };
        if (forPad)
        {
            Controls.Add(new Label { Text = Lang.T("ask.choose"), Location = new Point(20, 98), Size = new Size(110, 26) });
            PaperChoice list = new PaperChoice { Location = new Point(134, 94), Size = new Size(326, 30) };
            list.Items.AddRange(PadButtons.Names.Skip(1).ToArray());
            list.SelectionChangeCommitted += delegate { Finish(list.SelectedIndex + 1); };
            Controls.Add(list);
            timer.Interval = 30;
            timer.Tick += delegate
            {
                Pad.Poll();
                int button = Pad.Pressed();
                if (button == 0)
                    released = true; // ignore a button still held from before
                else if (released)
                    Finish(button);
            };
            timer.Start();
        }
        AddButton(Lang.T("ask.unused"), 216, delegate { Finish(0); });
        AddButton(Lang.T("cancel"), 342, delegate { DialogResult = DialogResult.Cancel; });
    }

    void AddButton(string text, int x, EventHandler click)
    {
        PaperButton button = new PaperButton { Text = text, Location = new Point(x, 150), Size = new Size(118, 34), BackColor = Look.Cell, ForeColor = Look.Ink, TabStop = false };
        button.Click += click;
        Controls.Add(button);
    }

    void Finish(int result)
    {
        Result = result;
        DialogResult = DialogResult.OK;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        timer.Dispose();
        base.OnFormClosed(e);
    }

    // Every key arrives here first, including Tab, arrows, Enter and Escape.
    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (forPad)
            return base.ProcessCmdKey(ref message, keys);
        if (message.Msg == 0x100 || message.Msg == 0x104)
        {
            long bits = message.LParam.ToInt64();
            int key = Keys2.FromScan((int)((bits >> 16) & 0x1FF));
            if (key != 0)
                Finish(key);
        }
        return true;
    }
}
