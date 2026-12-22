using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

// MSC Co-op launcher: keeps itself and the mod up to date from GitHub releases, then starts
// My Summer Car through Steam with the mod's loader switched on for that session only.
static class Program
{
    public const string Repo = "edvard5/msc-coop";
    public const string ModAsset = "msc-coop.zip", LauncherAsset = "MSCCoop-Launcher.exe";

    [STAThread]
    static void Main(string[] args)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        Application.EnableVisualStyles();
        Application.Run(new LauncherForm(args));
    }
}

class Release
{
    public Version Version; public string Tag, Notes;
    public Dictionary<string, string> Assets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public static Release Latest()
    {
        using (var wc = new WebClient())
        {
            wc.Headers[HttpRequestHeader.UserAgent] = "msc-coop-launcher";
            wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
            var json = wc.DownloadString("https://api.github.com/repos/" + Program.Repo + "/releases/latest");
            var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
            var r = new Release { Tag = (string)d["tag_name"], Notes = d.ContainsKey("body") ? d["body"] as string : "" };
            r.Version = Game.ParseVersion(r.Tag);
            foreach (Dictionary<string, object> a in (object[])d["assets"])
                r.Assets[(string)a["name"]] = (string)a["browser_download_url"];
            return r;
        }
    }

    public static byte[] Download(string url, Action<int> progress)
    {
        using (var wc = new WebClient())
        {
            wc.Headers[HttpRequestHeader.UserAgent] = "msc-coop-launcher";
            if (progress != null) wc.DownloadProgressChanged += (s, e) => progress(e.ProgressPercentage);
            return wc.DownloadDataTaskAsync(url).GetAwaiter().GetResult();
        }
    }
}

static class Game
{
    public const string AppId = "516750";
    public const string Ini = "doorstop_config.ini", IniBackup = "doorstop_config.ini.msccoop-bak", Marker = "MSCCoop.Loader";
    public const string VersionFile = @"mysummercar_Data\Managed\MSCCoop.version";
    const string IniText =
        "[UnityDoorstop]\r\nenabled=true\r\ntargetAssembly=mysummercar_Data\\Managed\\MSCCoop.Loader.dll\r\nredirectOutputLog=false\r\nignoreDisableSwitch=false\r\n\r\n" +
        "[General]\r\nenabled = true\r\ntarget_assembly = mysummercar_Data\\Managed\\MSCCoop.Loader.dll\r\nredirect_output_log = false\r\nignore_disable_switch = false\r\n";

    public static Version ParseVersion(string s)
    {
        var m = Regex.Match(s ?? "", @"\d+(\.\d+){1,3}");
        Version v; return m.Success && Version.TryParse(m.Value, out v) ? v : new Version(0, 0);
    }

    public static string Find()
    {
        var roots = new List<string>();
        foreach (var (hive, key, val) in new[] {
            (Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            (Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath") })
            try { using (var k = hive.OpenSubKey(key)) { var v = k?.GetValue(val) as string; if (!string.IsNullOrEmpty(v)) roots.Add(v.Replace('/', '\\')); } } catch { }
        roots.Add(@"C:\Program Files (x86)\Steam");
        var libs = new List<string>();
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            libs.Add(root);
            var vdf = Path.Combine(root, @"steamapps\libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\"")) libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
        }
        foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var p = Path.Combine(lib, @"steamapps\common\My Summer Car");
            if (File.Exists(Path.Combine(p, "mysummercar.exe"))) return p;
        }
        return null;
    }

    public static Version Installed(string dir)
    {
        var f = Path.Combine(dir, VersionFile);
        // all three files must be there; a game reinstall or another mod's uninstall can take the loader away
        bool complete = File.Exists(f) && File.Exists(Path.Combine(dir, @"mysummercar_Data\Managed\MSCCoop.dll")) &&
                        File.Exists(Path.Combine(dir, @"mysummercar_Data\Managed\MSCCoop.Loader.dll")) && File.Exists(Path.Combine(dir, "winhttp.dll"));
        return complete ? ParseVersion(File.ReadAllText(f)) : null;
    }

    // Zip layout = game folder layout. winhttp.dll (UnityDoorstop) is only written when the game has none,
    // so another mod's copy of the same loader is left alone.
    public static void InstallZip(string dir, byte[] zip, string version)
    {
        using (var z = new ZipArchive(new MemoryStream(zip)))
            foreach (var e in z.Entries)
            {
                if (e.FullName.EndsWith("/")) continue;
                var rel = e.FullName.Replace('/', '\\');
                var dest = Path.GetFullPath(Path.Combine(dir, rel));
                if (!dest.StartsWith(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase)) continue;
                if (rel.Equals("winhttp.dll", StringComparison.OrdinalIgnoreCase) && File.Exists(dest)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                using (var s = e.Open()) using (var o = File.Create(dest)) s.CopyTo(o);
            }
        File.WriteAllText(Path.Combine(dir, VersionFile), version);
    }

    public static bool Running() { return Process.GetProcessesByName("mysummercar").Length > 0; }

    public static void EnableLoader(string dir)
    {
        var ini = Path.Combine(dir, Ini); var bak = Path.Combine(dir, IniBackup);
        if (File.Exists(ini) && !File.ReadAllText(ini).Contains(Marker) && !File.Exists(bak)) File.Copy(ini, bak);
        File.WriteAllText(ini, IniText);
    }

    // put back whatever loader config was there before (another mod's, or none)
    public static void RestoreLoader(string dir)
    {
        var ini = Path.Combine(dir, Ini); var bak = Path.Combine(dir, IniBackup);
        if (File.Exists(ini) && File.ReadAllText(ini).Contains(Marker)) File.Delete(ini);
        if (File.Exists(bak)) { if (!File.Exists(ini)) File.Move(bak, ini); else File.Delete(bak); }
    }
}

class LauncherForm : Form
{
    readonly Label status = new Label(), versions = new Label();
    readonly Button play = new Button(), check = new Button();
    readonly ProgressBar bar = new ProgressBar();
    readonly TextBox log = new TextBox();
    string game;
    Release latest;
    readonly Version mine = Assembly.GetExecutingAssembly().GetName().Version;

    public LauncherForm(string[] args)
    {
        Text = "MSC Co-op Launcher " + mine.ToString(3);
        ClientSize = new Size(520, 360); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(32, 30, 28); ForeColor = Color.Gainsboro; Font = new Font("Segoe UI", 9.5f);
        var title = new Label { Text = "MY SUMMER CAR  ·  CO-OP", Font = new Font("Segoe UI Semibold", 18f), AutoSize = true, Location = new Point(18, 14), ForeColor = Color.FromArgb(255, 196, 80) };
        status.SetBounds(20, 60, 480, 22); versions.SetBounds(20, 84, 480, 22); versions.ForeColor = Color.DarkGray;
        bar.SetBounds(20, 112, 480, 14);
        play.Text = "PLAY"; play.SetBounds(20, 136, 330, 48); play.Font = new Font("Segoe UI Semibold", 14f); play.FlatStyle = FlatStyle.Flat; play.BackColor = Color.FromArgb(60, 110, 60); play.Enabled = false;
        check.Text = "Check for updates"; check.SetBounds(360, 136, 140, 48); check.FlatStyle = FlatStyle.Flat;
        log.SetBounds(20, 196, 480, 148); log.Multiline = true; log.ReadOnly = true; log.ScrollBars = ScrollBars.Vertical; log.BackColor = Color.FromArgb(20, 20, 20); log.ForeColor = Color.Silver; log.BorderStyle = BorderStyle.None;
        var remove = new LinkLabel { Text = "Remove mod", AutoSize = true, Location = new Point(430, 22), LinkColor = Color.DarkGray };
        remove.Click += (s, e) => RemoveMod();
        Controls.AddRange(new Control[] { title, status, versions, bar, play, check, log, remove });
        play.Click += async (s, e) => await Play();
        check.Click += async (s, e) => await Prepare(true);
        Shown += async (s, e) => await Prepare(false);

    }

    void Say(string s) { log.AppendText(s + "\r\n"); status.Text = s; }

    async Task Prepare(bool manual)
    {
        play.Enabled = check.Enabled = false;
        try
        {
            CleanupOldLauncher();
            game = Game.Find();
            if (game == null)
            {
                using (var d = new FolderBrowserDialog { Description = "Pick the My Summer Car folder (the one with mysummercar.exe)" })
                    if (d.ShowDialog(this) == DialogResult.OK && File.Exists(Path.Combine(d.SelectedPath, "mysummercar.exe"))) game = d.SelectedPath;
                if (game == null) { Say("My Summer Car not found."); return; }
            }
            Say("Checking for updates...");
            try { latest = await Task.Run(() => Release.Latest()); }
            catch (Exception e) { latest = null; Say("Could not reach GitHub (" + e.Message + ")"); }

            if (latest != null && latest.Version > mine && latest.Assets.ContainsKey(Program.LauncherAsset))
            {
                Say("Updating the launcher to " + latest.Tag + "...");
                var bytes = await Task.Run(() => Release.Download(latest.Assets[Program.LauncherAsset], p => BeginInvoke((Action)(() => bar.Value = p))));
                var self = Assembly.GetExecutingAssembly().Location;
                var old = self + ".old";
                if (File.Exists(old)) File.Delete(old);
                File.Move(self, old);
                File.WriteAllBytes(self, bytes);
                Process.Start(self);
                Close();
                return;
            }

            var inst = Game.Installed(game);
            if (latest != null && (inst == null || latest.Version > inst || manual && Game.Installed(game) == null) && latest.Assets.ContainsKey(Program.ModAsset))
            {
                if (Game.Running()) { Say("Close My Summer Car to install the update."); return; }
                Say((inst == null ? "Installing" : "Updating") + " the mod " + latest.Tag + "...");
                var zip = await Task.Run(() => Release.Download(latest.Assets[Program.ModAsset], p => BeginInvoke((Action)(() => bar.Value = p))));
                await Task.Run(() => Game.InstallZip(game, zip, latest.Tag));
                inst = Game.Installed(game);
                if (!string.IsNullOrEmpty(latest.Notes)) Say("What's new: " + latest.Notes.Replace("\r", "").Replace("\n", "  "));
            }
            versions.Text = "Mod " + (inst != null ? inst.ToString() : "not installed") + "   ·   latest " + (latest != null ? latest.Tag : "?") + "   ·   " + game;
            bar.Value = 0;
            if (inst == null) { Say("The mod is not installed and could not be downloaded."); return; }
            if (!Game.Running()) Game.EnableLoader(game); // stays on, so Steam invites start the game with the mod
            Say(manual ? "Up to date." : "Ready. Press PLAY. F9 in game opens the co-op window.");
            play.Enabled = true;
        }
        catch (Exception e) { Say("Error: " + e.Message); }
        finally { check.Enabled = true; }
    }

    async Task Play()
    {
        if (Game.Running()) { Say("My Summer Car is already running."); return; }
        play.Enabled = check.Enabled = false;
        try
        {
            if (!File.Exists(Path.Combine(game, "winhttp.dll"))) { Say("The loader (winhttp.dll) is missing; press Check for updates."); return; }
            Game.EnableLoader(game);
            Say("Starting My Summer Car through Steam...");
            Process.Start(new ProcessStartInfo("steam://rungameid/" + Game.AppId) { UseShellExecute = true });
            Process proc = null;
            for (int i = 0; i < 1800 && proc == null; i++) { proc = Process.GetProcessesByName("mysummercar").FirstOrDefault(); if (proc == null) await Task.Delay(100); }
            if (proc == null) { Say("The game did not start within 3 minutes."); return; }
            Say("Playing. You can close the launcher.");
            WindowState = FormWindowState.Minimized;
            await Task.Run(() => proc.WaitForExit());
            WindowState = FormWindowState.Normal;
            Say("Game closed.");
        }
        catch (Exception e) { Say("Error: " + e.Message); }
        finally { play.Enabled = check.Enabled = true; }
    }

    void RemoveMod()
    {
        if (game == null || Game.Running()) { Say("Close My Summer Car first."); return; }
        if (MessageBox.Show(this, "Remove MSC Co-op from the game? Your saves stay.", "Remove", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        Game.RestoreLoader(game);
        foreach (var f in new[] { @"mysummercar_Data\Managed\MSCCoop.dll", @"mysummercar_Data\Managed\MSCCoop.Loader.dll", Game.VersionFile })
        { var p = Path.Combine(game, f); if (File.Exists(p)) File.Delete(p); }
        Say("Removed. winhttp.dll (the loader) stays; it does nothing without the mod. PLAY installs the mod again.");
        play.Enabled = false;
    }

    static void CleanupOldLauncher()
    {
        try { var old = Assembly.GetExecutingAssembly().Location + ".old"; if (File.Exists(old)) File.Delete(old); } catch { }
    }
}
