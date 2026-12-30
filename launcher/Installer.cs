// Installation from one file, and updates from the project's page. The launcher carries the project's files (project.zip);
// the game itself is built on the player's PC from the player's own disc.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

static class Installer
{
    public static readonly string Version = Text("version"), Repository = Text("repository"), GameId = Text("gameid");
    public const string Program = "Naruto UC2.exe";

    public static bool Available { get { return GameId != ""; } }

    static string Text(string name)
    {
        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            return stream == null ? "" : new StreamReader(stream, Encoding.UTF8).ReadToEnd().Trim();
    }

    // The game was built from other sources than this launcher carries.
    public static bool NeedsRebuild(string folder)
    {
        string built = Path.Combine(folder, "bin", "gameid.txt");
        return Available && File.Exists(built) && File.ReadAllText(built).Trim() != GameId;
    }

    // The fixed drive with the most free space.
    public static string DefaultFolder()
    {
        DriveInfo best = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).OrderByDescending(d => d.AvailableFreeSpace).First();
        return Path.Combine(best.RootDirectory.FullName, "Games", "Naruto UC2");
    }

    // disc is null when the game's files are already in the folder. tell(step, value): value is per mille of the step, or -1.
    public static void Run(string disc, string folder, bool upscalers, Action<string, int> tell, Func<bool> cancelled)
    {
        folder = Path.GetFullPath(folder).TrimEnd('\\');
        // The compiler and its tools do not handle other letters reliably, nor long paths.
        if (folder.Length > 60 || folder.Any(c => c > 126 || "&%!^'`$;".IndexOf(c) >= 0))
            throw new UserError(Lang.T("install.badfolder"));
        string game = Path.Combine(folder, "game"), source = Path.Combine(folder, "source"), log = Path.Combine(folder, "install.log");
        Directory.CreateDirectory(folder);
        const double GB = 1073741824.0;
        double free = new DriveInfo(Path.GetPathRoot(folder)).AvailableFreeSpace / GB, need = Disc.IsReady(game) ? 10 : 15;
        if (free < need)
            throw new UserError(Lang.T("disc.space", Path.GetPathRoot(folder), need, free));

        if (disc != null)
            Disc.Prepare(disc, game, delegate(long at, long total) { tell("copy", total == 0 ? 1000 : (int)(at * 1000 / total)); }, cancelled);
        tell("tools", -1);
        Unpack(source);

        ProcessStartInfo info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + Path.Combine(source, "setup.ps1") + "\" -Portable" + (upscalers ? " -Upscalers" : "") + " -Game \"" + game + "\" -Out \"" + folder + "\"")
        {
            WorkingDirectory = source, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        using (StreamWriter writer = new StreamWriter(log, false, new UTF8Encoding(false)) { AutoFlush = true })
        using (Process setup = new Process { StartInfo = info })
        {
            TextWriter shared = TextWriter.Synchronized(writer);
            string step = "tools";
            DataReceivedEventHandler read = delegate(object sender, DataReceivedEventArgs e)
            {
                if (e.Data == null)
                    return;
                Match at;
                if (e.Data.StartsWith("@step "))
                    tell(step = e.Data.Substring(6).Trim(), -1);
                else if (e.Data.StartsWith("@done "))
                    tell(step, int.Parse(e.Data.Substring(6)));
                else if ((at = Regex.Match(e.Data, @"^\[(\d+)/(\d+)\]")).Success && step == "build")
                    tell(step, (int)(long.Parse(at.Groups[1].Value) * 1000 / Math.Max(1, long.Parse(at.Groups[2].Value))));
                if (!e.Data.StartsWith("@done "))
                    shared.WriteLine(e.Data);
            };
            setup.OutputDataReceived += read;
            setup.ErrorDataReceived += read;
            setup.Start();
            try { setup.PriorityClass = ProcessPriorityClass.BelowNormal; } // the PC stays usable; the compilers inherit it
            catch (InvalidOperationException) { }
            setup.BeginOutputReadLine();
            setup.BeginErrorReadLine();
            while (!setup.WaitForExit(200))
                if (cancelled())
                {
                    // The compilers started by the script have to end too.
                    using (Process kill = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/T /F /PID " + setup.Id) { UseShellExecute = false, CreateNoWindow = true }))
                        kill.WaitForExit();
                    setup.WaitForExit();
                    throw new OperationCanceledException();
                }
            setup.WaitForExit(); // the rest of the output
            if (setup.ExitCode != 0)
                throw new UserError(Lang.T("install.failed", log));
        }

        string own = Assembly.GetExecutingAssembly().Location, target = Path.Combine(folder, Program);
        if (!own.Equals(target, StringComparison.OrdinalIgnoreCase))
        {
            // A running launcher cannot be overwritten, only renamed; it deletes the .old file at its next start.
            string old = target + ".old";
            if (File.Exists(target))
            {
                File.Delete(old);
                File.Move(target, old);
            }
            try { File.Copy(own, target, true); }
            catch { if (File.Exists(old)) { File.Delete(target); File.Move(old, target); } throw; }
            Release.Clean(target);
        }
        File.WriteAllText(Path.Combine(folder, "bin", "gameid.txt"), GameId); // last: the installation is complete
        try { TakePicture(Path.Combine(folder, "bin"), game, cancelled); }
        catch (Exception) { } // only an ornament; the game takes it itself when it is played
    }

    // The launcher shows the game's own title. The game goes there by itself, unseen and silent, takes the picture and ends.
    public static bool TakePicture(string bin, string game, Func<bool> cancelled)
    {
        if (Look.NextPicture(bin, null) != null)
            return true;
        string settings = Path.Combine(bin, "title.ini");
        File.WriteAllText(settings, "window_width=1280\r\nwindow_height=720\r\nresolution_scale=3\r\nfps_limit=60\r\ncheck_updates=0\r\n");
        try
        {
            ProcessStartInfo info = new ProcessStartInfo(Path.Combine(bin, "ps2EntryRunner.exe"), "\"" + Path.Combine(game, Disc.Elf) + "\"")
            {
                WorkingDirectory = bin, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
            };
            info.EnvironmentVariables["PS2X_TITLE_PICTURE"] = "1";
            info.EnvironmentVariables["PS2X_HEADLESS"] = "1";
            info.EnvironmentVariables["PS2X_NO_GAMEPAD"] = "1";
            info.EnvironmentVariables["PS2X_SETTINGS"] = settings;
            using (Process run = new Process { StartInfo = info })
            {
                run.OutputDataReceived += delegate { };
                run.ErrorDataReceived += delegate { };
                run.Start();
                run.BeginOutputReadLine();
                run.BeginErrorReadLine();
                Stopwatch since = Stopwatch.StartNew();
                while (!run.WaitForExit(200))
                    if (cancelled() || since.Elapsed.TotalSeconds > 80)
                    {
                        run.Kill();
                        run.WaitForExit(5000);
                        break;
                    }
            }
        }
        finally { File.Delete(settings); }
        return Look.PictureFile(bin) != null;
    }

    // Replaces the project's files. Downloaded tools and finished steps stay where they are.
    static void Unpack(string source)
    {
        string root = Path.GetFullPath(source).TrimEnd('\\') + "\\";
        using (ZipArchive zip = new ZipArchive(Assembly.GetExecutingAssembly().GetManifestResourceStream("project.zip")))
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                string to = Path.GetFullPath(root + entry.FullName.Replace('/', '\\'));
                if (!to.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                entry.ExtractToFile(to, true);
            }
    }

    public static void Shortcut(string folder)
    {
        string at = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Naruto UC2.lnk");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link = shell.CreateShortcut(at);
        link.TargetPath = Path.Combine(folder, Program);
        link.WorkingDirectory = folder;
        link.Save();
    }
}

// A newer version on the project's page.
class Release
{
    public string Version, Url, Hash;

#if TEST
    static readonly string Api = Environment.GetEnvironmentVariable("UC2_TEST_RELEASE");
#else
    static readonly string Api = Installer.Repository == "" ? null : "https://api.github.com/repos/" + Installer.Repository + "/releases/latest";
#endif

    static WebClient Client()
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        WebClient client = new WebClient { Encoding = Encoding.UTF8 };
        client.Headers[HttpRequestHeader.UserAgent] = "NarutoUC2-Launcher"; // GitHub wants a name
        return client;
    }

    // null: nothing newer.
    public static Release Find()
    {
        if (string.IsNullOrEmpty(Api) || Installer.Version == "")
            return null;
        using (WebClient client = Client())
            return Read(client.DownloadString(Api));
    }

    static Release Read(string answer)
    {
        Dictionary<string, object> release = (Dictionary<string, object>)new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 16 << 20 }.DeserializeObject(answer);
        System.Version now, latest;
        string tag = ((string)release["tag_name"]).TrimStart('v');
        if (!System.Version.TryParse(tag, out latest) || !System.Version.TryParse(Installer.Version, out now) || latest <= now)
            return null;
        foreach (Dictionary<string, object> file in ((object[])release["assets"]).Cast<Dictionary<string, object>>())
        {
            object hash;
            // GitHub stores spaces in names as dots.
            if (((string)file["name"]).Replace('.', ' ') == Installer.Program.Replace('.', ' ') && file.TryGetValue("digest", out hash) && hash is string && ((string)hash).StartsWith("sha256:"))
                return new Release { Version = tag, Url = (string)file["browser_download_url"], Hash = ((string)hash).Substring(7) };
        }
        return null;
    }

    // Swaps the running program for the new one; the caller then starts it. The old one stays as .old until the next start.
    public void Install(string program, Action<int> progress)
    {
        string fresh = program + ".new", old = program + ".old";
        try
        {
            using (WebClient client = Client())
            using (Stream from = client.OpenRead(Url))
            using (FileStream to = new FileStream(fresh, FileMode.Create, FileAccess.Write))
            {
                long total, done = 0;
                long.TryParse(client.ResponseHeaders[HttpResponseHeader.ContentLength], out total);
                byte[] buffer = new byte[1 << 16];
                for (int got = from.Read(buffer, 0, buffer.Length); got > 0; got = from.Read(buffer, 0, buffer.Length))
                {
                    to.Write(buffer, 0, got);
                    done += got;
                    if (total > 0)
                        progress((int)(done * 1000 / total));
                }
            }
            using (FileStream file = File.OpenRead(fresh))
            using (SHA256 sha = SHA256.Create())
                if (!BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").Equals(Hash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-256");
            File.Delete(old);
            File.Move(program, old);
            try { File.Move(fresh, program); }
            catch { File.Move(old, program); throw; }
        }
        finally
        {
            File.Delete(fresh);
        }
    }

    public static void Clean(string program)
    {
        string bin = Path.Combine(Path.GetDirectoryName(program), "bin");
        foreach (string old in (Directory.Exists(bin) ? Directory.GetFiles(bin, "*.old") : new string[0]).Concat(new[] { program + ".old" }))
            try { File.Delete(old); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
    }
}
