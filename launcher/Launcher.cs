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
        // For automated checks: --prepare <iso or folder> <target>, --shot <tab> <png> [language].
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
            if (args.Length > 3)
                Lang.Use(args[3]);
            using (MainForm form = new MainForm(true))
            {
                form.Show();
                form.SelectTab(int.Parse(args[1]));
                Application.DoEvents();
                using (Bitmap image = new Bitmap(form.ClientSize.Width, form.ClientSize.Height))
                {
                    form.DrawToBitmapClient(image);
                    image.Save(args[2]);
                }
            }
            return 0;
        }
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
            // Memory cards belong to whoever plays from that folder.
            if (relative.StartsWith("mc0\\", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("mc1\\", StringComparison.OrdinalIgnoreCase))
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
            // F1, F3, F5, F6, F7, F11 and F12 have a meaning of their own in the game.
            {0x3C, 291}, {0x3E, 293}, {0x42, 297}, {0x43, 298}, {0x44, 299} };
        for (int i = 0; i < others.GetLength(0); ++i)
            map[others[i, 0]] = others[i, 1];
        return map;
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
            return "";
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
    // Indexed by the game's (raylib's) button number.
    public static string[] Names { get { return Lang.Table(ref namesNow, ref namesFor, delegate { return new[] {
        "", Lang.T("key.up"), Lang.T("key.right"), Lang.T("key.down"), Lang.T("key.left"), Lang.T("button.triangle") + " (Y)", Lang.T("button.circle") + " (B)", Lang.T("button.cross") + " (A)", Lang.T("button.square") + " (X)",
        "L1 (LB)", "L2 (LT)", "R1 (RB)", "R2 (RT)", "Create / Select (View)", "PS / Xbox", "Options / Start (Menu)", Lang.T("button.l3"), Lang.T("button.r3") }; }); } }
    static string[] namesNow;
    static string namesFor;
}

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
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern void SDL_GameControllerUpdate();
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern byte SDL_GameControllerGetButton(IntPtr pad, int button);
    [DllImport(Sdl, CallingConvention = CallingConvention.Cdecl)] static extern short SDL_GameControllerGetAxis(IntPtr pad, int axis);

    // SDL's button order: A B X Y back guide start leftstick rightstick leftshoulder rightshoulder up down left right
    static readonly int[] toGame = { 7, 6, 8, 5, 13, 14, 15, 16, 17, 9, 11, 1, 3, 4, 2 };
    static bool ready;
    static IntPtr pad;

    public static void Start(string folder)
    {
        try
        {
            if (LoadLibraryW(Path.Combine(folder, Sdl)) == IntPtr.Zero)
                return;
            SDL_SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1");
            SDL_SetHint("SDL_JOYSTICK_THREAD", "1");
            ready = SDL_Init(0x2000) == 0; // game controllers
        }
        catch (Exception e)
        {
            Debug.WriteLine(e.Message); // no SDL: buttons can still be chosen from the list
        }
    }

    // The name of the connected controller, or null.
    public static string Poll()
    {
        if (!ready)
            return null;
        SDL_GameControllerUpdate();
        if (pad != IntPtr.Zero && SDL_GameControllerGetAttached(pad) == 0)
        {
            SDL_GameControllerClose(pad);
            pad = IntPtr.Zero;
        }
        for (int i = 0; pad == IntPtr.Zero && i < SDL_NumJoysticks(); ++i)
            if (SDL_IsGameController(i) != 0)
                pad = SDL_GameControllerOpen(i);
        if (pad == IntPtr.Zero)
            return null;
        string name = Marshal.PtrToStringAnsi(SDL_GameControllerName(pad));
        return string.IsNullOrEmpty(name) ? Lang.T("pad.unnamed") : name;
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
}

// One row of the controls page. The defaults repeat kDefaults in ps2_pad.cpp.
class Binding
{
    public string Name, Label;
    public int DefaultPad, DefaultKey, DefaultOther;
    public int PadButton, Key, Other;
    public Button KeyCell, PadCell;

    public Binding(string name, string label, int pad, int key, int other)
    {
        Name = name; Label = label; DefaultPad = pad; DefaultKey = key; DefaultOther = other;
    }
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
    static readonly Color Back = Color.FromArgb(24, 26, 32), Panel1 = Color.FromArgb(34, 37, 46), Cell = Color.FromArgb(48, 52, 64),
                          Accent = Color.FromArgb(240, 120, 20), Fore = Color.FromArgb(236, 236, 240), Dim = Color.FromArgb(160, 165, 178);

    readonly string bin, exe;
    readonly Settings settings;
    readonly bool offscreen;
    readonly List<Button> tabs = new List<Button>();
    readonly List<Panel> pages = new List<Panel>();
    readonly List<Action> loaders = new List<Action>(); // put the stored settings into the controls
    readonly System.Windows.Forms.Timer padTimer = new System.Windows.Forms.Timer();
    Label status, padStatus, work;
    Button play, fromIso, fromFolder, cancel, updateButton;
    Label updateText;
    CheckBox shortcut, upscalers;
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
        new Binding("cross", Lang.T("button.cross"), 7, 88, 32), new Binding("circle", Lang.T("button.circle"), 6, 67, 256), new Binding("square", Lang.T("button.square"), 8, 90, 320),
        new Binding("triangle", Lang.T("button.triangle"), 5, 86, 321), new Binding("l1", "L1", 9, 81, 0), new Binding("r1", "R1", 11, 69, 0),
        new Binding("l2", "L2", 10, 49, 340), new Binding("r2", "R2", 12, 51, 344), new Binding("l3", "L3", 16, 0, 0), new Binding("r3", "R3", 17, 0, 0),
        new Binding("start", "Start", 15, 257, 0), new Binding("select", "Select", 13, 258, 0),
        new Binding("up", Lang.T("key.up"), 1, 265, 0), new Binding("down", Lang.T("key.down"), 3, 264, 0), new Binding("left", Lang.T("key.left"), 4, 263, 0),
        new Binding("right", Lang.T("key.right"), 2, 262, 0),
        new Binding("move_up", Lang.T("move.up"), -1, 87, 0), new Binding("move_down", Lang.T("move.down"), -1, 83, 0), new Binding("move_left", Lang.T("move.left"), -1, 65, 0),
        new Binding("move_right", Lang.T("move.right"), -1, 68, 0),
        new Binding("camera_up", Lang.T("camera.up"), -1, 73, 0), new Binding("camera_down", Lang.T("camera.down"), -1, 75, 0),
        new Binding("camera_left", Lang.T("camera.left"), -1, 74, 0), new Binding("camera_right", Lang.T("camera.right"), -1, 76, 0) };
    }

    protected override bool ShowWithoutActivation { get { return offscreen; } }

    ComboBox language;

    public MainForm(bool offscreen)
    {
        this.offscreen = offscreen;
        bin = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin");
        exe = Path.Combine(bin, "ps2EntryRunner.exe");
        settings = new Settings(Path.Combine(bin, "settings.ini"));
        installFolder = Directory.Exists(Path.Combine(home, "source")) ? home.TrimEnd('\\') : Installer.DefaultFolder();
        settings.Set("camera_mirror_x", null); // replaced by invert_x / invert_y
        settings.Set("camera_mirror_y", null);

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(860, 640);
        Text = "Naruto: Uzumaki Chronicles 2";
        using (Stream icon = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("icon"))
            if (icon != null)
                Icon = new Icon(icon);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        BackColor = Back;
        ForeColor = Fore;
        Font = new Font("Segoe UI", 10f);
        StartPosition = offscreen ? FormStartPosition.Manual : FormStartPosition.CenterScreen;
        if (offscreen)
        {
            Location = new Point(-20000, -20000);
            ShowInTaskbar = false;
        }

        Controls.Add(new Label { Text = "NARUTO", Font = new Font("Segoe UI", 24f, FontStyle.Bold), ForeColor = Accent, AutoSize = true, Location = new Point(24, 14) });
        Controls.Add(new Label { Text = "Uzumaki Chronicles 2", Font = new Font("Segoe UI", 12f), ForeColor = Dim, AutoSize = true, Location = new Point(30, 62) });
        AddPages();
        SelectTab(0);
        ResumeLayout();

        LoadAll();
        RefreshGame();
        Pad.Start(bin);
        padTimer.Interval = 100;
        padTimer.Tick += delegate { ShowPad(Pad.Poll()); };
        padTimer.Start();
        if (!offscreen)
        {
            Release.Clean(Application.ExecutablePath);
            Shown += delegate { LookForUpdate(); };
        }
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
        AddPage(Lang.T("tab.states"), BuildStatesPage);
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
        Button tab = MakeButton(title, 312 + index * 132, 34, 126, 40);
        tab.Click += delegate { SelectTab(index); };
        Controls.Add(tab);
        tabs.Add(tab);
        Panel page = new Panel { Location = new Point(24, 100), Size = new Size(812, 516), BackColor = Panel1 };
        build(page);
        Controls.Add(page);
        pages.Add(page);
    }

    public void SelectTab(int index)
    {
        for (int i = 0; i < pages.Count; ++i)
        {
            pages[i].Visible = i == index;
            tabs[i].BackColor = i == index ? Accent : Cell;
        }
    }

    static Button MakeButton(string text, int x, int y, int width, int height)
    {
        Button button = new Button { Text = text, Location = new Point(x, y), Size = new Size(width, height), FlatStyle = FlatStyle.Flat, BackColor = Cell, ForeColor = Fore };
        button.FlatAppearance.BorderSize = 0;
        return button;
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
        CheckBox box = new CheckBox { Text = text, Location = new Point(x, y), Size = new Size(370, 28) };
        box.CheckedChanged += delegate { Store(key, box.Checked ? "1" : "0"); };
        page.Controls.Add(box);
        loaders.Add(delegate { box.Checked = settings.Int(key, standard ? 1 : 0) != 0; });
    }

    static ComboBox MakeChoice(int x, int y, int width)
    {
        ComboBox box = new ComboBox { Location = new Point(x, y), Size = new Size(width, 28), DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Cell, ForeColor = Fore };
        box.DrawMode = DrawMode.OwnerDrawFixed;
        box.ItemHeight = 22;
        box.DrawItem += delegate(object sender, DrawItemEventArgs e)
        {
            bool hot = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
            using (SolidBrush brush = new SolidBrush(hot ? Accent : Cell))
                e.Graphics.FillRectangle(brush, e.Bounds);
            if (e.Index >= 0)
                TextRenderer.DrawText(e.Graphics, box.Items[e.Index].ToString(), box.Font, e.Bounds, Fore, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        };
        return box;
    }

    ComboBox AddChoice(Panel page, int y, string text, Choice[] choices, Func<string> read, Action<string> write)
    {
        page.Controls.Add(MakeLabel(text, 28, y, 236, Fore));
        ComboBox box = MakeChoice(270, y, 420);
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
        return box;
    }

    void AddSlider(Panel page, int x, int y, string text, string key, int max, int standard)
    {
        page.Controls.Add(MakeLabel(text, x, y, 150, Fore));
        TrackBar bar = new TrackBar { Location = new Point(x + 150, y - 4), Size = new Size(170, 40), Maximum = max, TickStyle = TickStyle.None, BackColor = Panel1 };
        Label value = MakeLabel("", x + 324, y, 60, Dim);
        bar.ValueChanged += delegate
        {
            value.Text = bar.Value + " %";
            Store(key, bar.Value.ToString());
        };
        page.Controls.Add(bar);
        page.Controls.Add(value);
        loaders.Add(delegate
        {
            bar.Value = Math.Max(0, Math.Min(max, settings.Int(key, standard)));
            value.Text = bar.Value + " %";
        });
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
        status = new Label { Location = new Point(28, 24), Size = new Size(756, 60), ForeColor = Fore, Font = new Font("Segoe UI", 12f) };
        play = MakeButton(Lang.T("play"), 28, 96, 300, 80);
        play.Font = new Font("Segoe UI", 20f, FontStyle.Bold);
        play.BackColor = Accent;
        play.Click += delegate { Play(); };
        page.Controls.Add(status);
        page.Controls.Add(play);
        page.Controls.Add(MakeLabel(Lang.Code == "en" ? "Language" : Lang.T("language") + " / Language", 492, 96, 220, Dim));
        language = MakeChoice(492, 122, 220);
        language.Items.AddRange(Lang.All);
        language.SelectedItem = language.Items.Cast<Choice>().First(c => c.Value == Lang.Code);
        language.SelectionChangeCommitted += delegate
        {
            Lang.Use(((Choice)language.SelectedItem).Value);
            Store("language", Lang.Code);
            BeginInvoke((Action)Relabel); // not from inside the list that goes away
        };
        page.Controls.Add(language);

        updateText = MakeLabel("", 28, 184, 456, Fore);
        updateButton = MakeButton("", 492, 180, 220, 32);
        updateButton.BackColor = Accent;
        updateButton.Click += delegate { if (update != null) GetUpdate(); else Install(null, home); };
        page.Controls.Add(updateText);
        page.Controls.Add(updateButton);

        page.Controls.Add(new Label { Text = Lang.T(Installing ? "install.title" : "prepare.title"), Location = new Point(28, Installing ? 196 : 220), Size = new Size(756, 30), Font = new Font("Segoe UI", 13f, FontStyle.Bold), ForeColor = Accent });
        page.Controls.Add(new Label
        {
            Text = Lang.T(Installing ? "install.text" : "prepare.text"),
            Location = new Point(28, Installing ? 230 : 254), Size = new Size(756, Installing ? 76 : 48), ForeColor = Dim
        });
        fromIso = MakeButton(Lang.T("prepare.iso"), 28, 312, 220, 44);
        fromFolder = MakeButton(Lang.T("prepare.folder"), 260, 312, 220, 44);
        Button existing = MakeButton(Lang.T("prepare.existing"), 492, 312, 220, 44);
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
                Store("game_folder", folder);
            RefreshGame();
        };
        progress = new ProgressBar { Location = new Point(28, 384), Size = new Size(560, 24), Maximum = 1000, Visible = false };
        cancel = MakeButton(Lang.T("cancel"), 604, 378, 108, 36);
        cancel.Visible = false;
        cancel.Click += delegate { cancelWork = true; };
        work = MakeLabel("", 28, 416, 684, Dim);
        page.Controls.AddRange(new Control[] { fromIso, fromFolder, existing, progress, cancel, work });
        if (!Installing)
        {
            page.Controls.Add(MakeLabel(Lang.T("game.keys"), 28, 474, 756, Dim));
            return;
        }
        existing.Visible = false;
        shortcut = new CheckBox { Text = Lang.T("install.shortcut"), Location = new Point(28, 476), Size = new Size(320, 28), Checked = true };
        upscalers = new CheckBox { Text = "DLSS + FSR (+750 MB)", Location = new Point(360, 476), Size = new Size(352, 28), Checked = true };
        Label folderText = MakeLabel(Lang.T("install.folder", installFolder), 28, 446, 560, Fore);
        Button change = MakeButton(Lang.T("install.change"), 604, 442, 108, 32);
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
        play.BackColor = play.Enabled ? Accent : Cell;
        language.Enabled = fromIso.Enabled = fromFolder.Enabled = !working;
        progress.Visible = cancel.Visible = working;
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

    void Play()
    {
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
                    padTimer.Start();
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

    // ---- save states

    void BuildStatesPage(Panel page)
    {
        page.Controls.Add(MakeLabel(Lang.T("states.intro"), 28, 20, 756, Fore));
        int y = 56;
        AddKeys(page, ref y, "F5", Lang.T("states.f5"));
        AddKeys(page, ref y, "F6", Lang.T("states.f6"));
        AddKeys(page, ref y, "F7", Lang.T("states.f7"));
        page.Controls.Add(new Label { Text = Lang.T("states.menu"), Font = new Font("Segoe UI", 12f, FontStyle.Bold), ForeColor = Accent, AutoSize = true, Location = new Point(28, y + 12) });
        y += 48;
        AddKeys(page, ref y, Lang.T("states.arrows.keys"), Lang.T("states.arrows"));
        AddKeys(page, ref y, "F5", Lang.T("states.menu.f5"));
        AddKeys(page, ref y, "Enter", Lang.T("states.menu.enter"));
        AddKeys(page, ref y, Lang.T("states.back.keys"), Lang.T("states.back"));
        page.Controls.Add(MakeLabel(Lang.T("states.note1"), 28, y + 10, 756, Dim));
        page.Controls.Add(MakeLabel(Lang.T("states.note2"), 28, y + 36, 756, Dim));
        page.Controls.Add(MakeLabel(Lang.T("states.note3"), 28, y + 62, 756, Dim));
        Button folder = MakeButton(Lang.T("states.folder"), 28, 462, 220, 36);
        folder.Click += delegate
        {
            string states = GameFolder() == null ? null : Path.Combine(GameFolder(), "savestates");
            if (states != null && Directory.Exists(states))
                Process.Start("explorer.exe", "\"" + states + "\"");
            else
                Tell(Lang.T("states.none"));
        };
        page.Controls.Add(folder);
    }

    static void AddKeys(Panel page, ref int y, string keys, string meaning)
    {
        page.Controls.Add(new Label { Text = keys, Location = new Point(28, y), Size = new Size(130, 30), BackColor = Cell, ForeColor = Fore, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 10f, FontStyle.Bold) });
        page.Controls.Add(new Label { Text = meaning, Location = new Point(176, y), Size = new Size(608, 30), ForeColor = Fore, TextAlign = ContentAlignment.MiddleLeft });
        y += 36;
    }

    // ---- picture and sound

    // Named after the screens they are made for. Inside, the game draws whole multiples of the PS2's 512 × 448 points,
    // at least as many lines as the screen has.
    static Choice[] Resolutions(Rectangle screen)
    {
        return new[] {
            new Choice(Lang.T("scale.auto", screen.Width + " × " + screen.Height), "0"), new Choice("PS2 (512 × 448)", "1"), new Choice("HD", "2"),
            new Choice("Full HD", "3"), new Choice("1440p", "4"), new Choice("4K", "5"), new Choice("4K+", "6") };
    }

    void BuildPicturePage(Panel page)
    {
        Rectangle screen = Screen.PrimaryScreen.Bounds;
        AddCheck(page, 28, 24, Lang.T("picture.fullscreen"), "fullscreen", false);
        AddCheck(page, 420, 24, Lang.T("picture.fps"), "show_fps", false);
        AddCheck(page, 28, 58, Lang.T("picture.cutscenes"), "cutscenes_30fps", true);
        AddChoice(page, 94, Lang.T("shape"), new[] {
            new Choice(Lang.T("shape.wide"), "wide"), new Choice(Lang.T("shape.original"), "original"), new Choice(Lang.T("shape.stretch"), "stretch") },
            delegate { return settings.Int("widescreen", 1) != 0 ? "wide" : settings.Int("stretch", 0) != 0 ? "stretch" : "original"; },
            delegate(string value)
            {
                Store("widescreen", value == "wide" ? "1" : "0");
                Store("stretch", value == "stretch" ? "1" : "0");
            });

        AddChoice(page, 132, Lang.T("window.size"), new[] {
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
        AddChoice(page, 180, Lang.T("scale"), Resolutions(screen),
            delegate { return settings.Int("resolution_scale", 0).ToString(); }, delegate(string value) { Store("resolution_scale", value); });
        AddChoice(page, 244, Lang.T("smooth"), new[] {
            new Choice(Lang.T("smooth.monitor"), "0"), new Choice("60 fps", "60"), new Choice(Lang.T("smooth.free"), "1000"),
            new Choice(Lang.T("smooth.30"), "off") },
            delegate { return settings.Int("smooth", 1) == 0 ? "off" : settings.Int("fps_limit", 0).ToString(); },
            delegate(string value)
            {
                Store("smooth", value == "off" ? "0" : "1");
                Store("fps_limit", value == "off" ? null : value);
            });
        page.Controls.Add(MakeLabel(Lang.T("smooth.note"), 270, 274, 514, Dim));
        AddSlider(page, 28, 306, Lang.T("volume"), "volume", 100, 100);

        page.Controls.Add(new Label { Text = Lang.T("upscaler.title"), Location = new Point(28, 344), Size = new Size(756, 30), Font = new Font("Segoe UI", 13f, FontStyle.Bold), ForeColor = Accent });
        AddChoice(page, 380, Lang.T("upscaler"), new[] {
            new Choice(Lang.T("upscaler.off"), "off"), new Choice(Lang.T("upscaler.fsr"), "fsr"), new Choice(Lang.T("upscaler.dlss"), "dlss") },
            delegate { return settings.Get("upscaler") ?? "off"; }, delegate(string value) { Store("upscaler", value == "off" ? null : value); });
        AddChoice(page, 418, Lang.T("quality"), new[] {
            new Choice(Lang.T("quality.quality"), "quality"), new Choice(Lang.T("quality.balanced"), "balanced"), new Choice(Lang.T("quality.performance"), "performance") },
            delegate { return settings.Get("upscaler_quality") ?? "performance"; }, delegate(string value) { Store("upscaler_quality", value); });
        Label note = MakeLabel(Lang.T("upscaler.note"), 270, 446, 526, Dim);
        note.Height = 40;
        page.Controls.Add(note);
        page.Controls.Add(MakeLabel(Lang.T("picture.restart"), 28, 488, 756, Dim));
    }

    // ---- controls

    void BuildControlsPage(Panel page)
    {
        padStatus = MakeLabel(Lang.T("pad.status", Lang.T("pad.none")), 28, 10, 480, Dim);
        page.Controls.Add(padStatus);
        Button reset = MakeButton(Lang.T("controls.reset"), 634, 8, 150, 30);
        reset.Click += delegate
        {
            foreach (Binding b in bindings)
            {
                settings.Set("key_" + b.Name, null);
                Store("pad_" + b.Name, null);
            }
            LoadAll();
        };
        page.Controls.Add(reset);
        for (int column = 0; column < 2; ++column)
        {
            int x = column == 0 ? 28 : 414;
            page.Controls.Add(MakeLabel(Lang.T("controls.button"), x, 42, 110, Dim));
            page.Controls.Add(MakeLabel(Lang.T("keyboard"), x + 112, 42, 110, Dim));
            page.Controls.Add(MakeLabel(Lang.T("pad"), x + 238, 42, 110, Dim));
        }
        for (int i = 0; i < bindings.Length; ++i)
        {
            Binding b = bindings[i];
            int x = i < 12 ? 28 : 414, y = 68 + i % 12 * 29;
            page.Controls.Add(MakeLabel(b.Label, x, y, 112, Fore));
            b.KeyCell = MakeButton("", x + 112, y, 122, 26);
            b.KeyCell.Font = new Font("Segoe UI", 8.5f);
            b.KeyCell.Click += delegate { AskKey(b); };
            page.Controls.Add(b.KeyCell);
            if (b.DefaultPad < 0)
            {
                page.Controls.Add(MakeLabel(b.Name.StartsWith("move") ? Lang.T("controls.left") : Lang.T("controls.right"), x + 242, y, 122, Dim));
            }
            else
            {
                b.PadCell = MakeButton("", x + 238, y, 132, 26);
                b.PadCell.Font = new Font("Segoe UI", 8.5f);
                b.PadCell.Click += delegate { AskPad(b); };
                page.Controls.Add(b.PadCell);
            }
        }
        loaders.Add(delegate
        {
            foreach (Binding b in bindings)
            {
                b.Key = settings.Int("key_" + b.Name, b.DefaultKey);
                b.Other = settings.Get("key_" + b.Name) == null ? b.DefaultOther : 0;
                b.PadButton = settings.Int("pad_" + b.Name, b.DefaultPad);
            }
            ShowBindings();
        });
        AddCheck(page, 28, 430, Lang.T("controls.invertx"), "invert_x", false);
        AddCheck(page, 28, 462, Lang.T("controls.inverty"), "invert_y", false);
        AddSlider(page, 414, 434, Lang.T("controls.deadzone"), "dead_zone", 50, 8);
        page.Controls.Add(MakeLabel(Lang.T("controls.hint"), 414, 474, 380, Dim));
    }

    void ShowPad(string name)
    {
        padStatus.Text = Lang.T("pad.status", name ?? Lang.T("pad.none"));
        padStatus.ForeColor = name == null ? Dim : Accent;
    }

    void ShowBindings()
    {
        foreach (Binding b in bindings)
        {
            b.KeyCell.Text = b.Key == 0 ? "–" : b.Other == 0 ? Keys2.Name(b.Key) : Keys2.Name(b.Key) + " / " + Keys2.Name(b.Other);
            if (b.PadCell != null)
                b.PadCell.Text = b.PadButton > 0 && b.PadButton < PadButtons.Names.Length ? PadButtons.Names[b.PadButton] : "–";
        }
    }

    void AskKey(Binding wanted)
    {
        using (AskForm ask = new AskForm(Lang.T("ask.key", wanted.Label), false))
        {
            if (ask.ShowDialog(this) != DialogResult.OK)
                return;
            foreach (Binding b in bindings)
            {
                // One key does one thing. Writing key_... also drops the built-in second key.
                bool main = b.Key == ask.Result, other = b.Other == ask.Result && b.Other != 0;
                if (b != wanted && ask.Result != 0 && (main || other))
                    Store("key_" + b.Name, (main ? b.Other : b.Key).ToString());
            }
            Store("key_" + wanted.Name, ask.Result.ToString());
        }
        LoadAll();
    }

    void AskPad(Binding wanted)
    {
        padTimer.Stop();
        using (AskForm ask = new AskForm(Lang.T("ask.pad", wanted.Label), true))
            if (ask.ShowDialog(this) == DialogResult.OK)
            {
                foreach (Binding b in bindings)
                    if (b != wanted && ask.Result != 0 && b.PadButton == ask.Result)
                        Store("pad_" + b.Name, wanted.PadButton.ToString()); // they trade places
                Store("pad_" + wanted.Name, ask.Result.ToString());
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
        ClientSize = new Size(440, forPad ? 190 : 140);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        Text = forPad ? Lang.T("pad") : Lang.T("keyboard");
        BackColor = Color.FromArgb(34, 37, 46);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10f);
        Controls.Add(new Label { Text = text, Location = new Point(20, 20), Size = new Size(400, 30), Font = new Font("Segoe UI", 12f) });
        if (forPad)
        {
            Controls.Add(new Label { Text = Lang.T("ask.choose"), Location = new Point(20, 70), Size = new Size(100, 26) });
            ComboBox list = new ComboBox { Location = new Point(124, 68), Size = new Size(296, 28), DropDownStyle = ComboBoxStyle.DropDownList };
            for (int i = 1; i < PadButtons.Names.Length; ++i)
                list.Items.Add(PadButtons.Names[i]);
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
        AddButton(Lang.T("ask.unused"), 200, delegate { Finish(0); });
        AddButton(Lang.T("cancel"), 316, delegate { DialogResult = DialogResult.Cancel; });
    }

    void AddButton(string text, int x, EventHandler click)
    {
        Button button = new Button { Text = text, Location = new Point(x, ClientSize.Height - 46), Size = new Size(108, 32), FlatStyle = FlatStyle.Flat, TabStop = false };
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
