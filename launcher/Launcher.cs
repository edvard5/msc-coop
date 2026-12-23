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

// ---------------- modern controls ----------------
static class Theme
{
    public static readonly Color Bg = Color.FromArgb(19, 20, 23), Card = Color.FromArgb(30, 31, 36), CardHi = Color.FromArgb(42, 43, 50),
        Accent = Color.FromArgb(255, 181, 56), AccentHi = Color.FromArgb(255, 201, 97), Text = Color.FromArgb(237, 237, 242), Muted = Color.FromArgb(150, 154, 166),
        Good = Color.FromArgb(92, 209, 120), Bad = Color.FromArgb(230, 82, 76);
    public static System.Drawing.Drawing2D.GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath(); float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure();
        return p;
    }
}

class Card : Panel
{
    public Card() { DoubleBuffered = true; BackColor = Theme.Bg; }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var b = new SolidBrush(Theme.Card)) using (var p = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 12)) e.Graphics.FillPath(b, p);
    }
}

class FlatButton : Control
{
    public Color Fill = Theme.CardHi, FillHover = Color.FromArgb(56, 57, 66), Fore = Theme.Text; bool hover, down;
    public FlatButton() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true); Cursor = Cursors.Hand; BackColor = Color.Transparent; Font = new Font("Segoe UI Semibold", 10f); }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        var c = !Enabled ? Color.FromArgb(48, 49, 55) : down ? ControlPaint.Dark(FillHover, 0.05f) : hover ? FillHover : Fill;
        using (var b = new SolidBrush(c)) using (var p = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 9)) g.FillPath(b, p);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, Enabled ? Fore : Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

class Slim : Control
{
    int value; public int Value { get { return value; } set { this.value = Math.Max(0, Math.Min(100, value)); Invalidate(); } }
    public Slim() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); BackColor = Theme.Card; }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var b = new SolidBrush(Theme.CardHi)) using (var p = Theme.Round(new RectangleF(0, 0, Width - 1, Height - 1), (Height - 1) / 2f)) g.FillPath(b, p);
        if (value > 0) using (var b = new SolidBrush(Theme.Accent)) using (var p = Theme.Round(new RectangleF(0, 0, Math.Max(Height, (Width - 1) * value / 100f), Height - 1), (Height - 1) / 2f)) g.FillPath(b, p);
    }
}

class LauncherForm : Form
{
    readonly Label status = new Label(), versions = new Label(), gamePath = new Label();
    readonly FlatButton play = new FlatButton(), check = new FlatButton(), folder = new FlatButton(), remove = new FlatButton();
    readonly Slim bar = new Slim();
    readonly RichTextBox log = new RichTextBox();
    readonly Panel dot = new Panel();
    string game;
    Release latest;
    readonly Version mine = Assembly.GetExecutingAssembly().GetName().Version;

    // Unity's "My Summer Car Configuration" window: pressed for you, so PLAY goes straight into the game
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    static async Task SkipConfigWindow()
    {
        for (int i = 0; i < 600; i++) // up to 60 s
        {
            var win = FindWindow(null, "My Summer Car Configuration");
            if (win != IntPtr.Zero)
            {
                var play = FindWindowEx(win, IntPtr.Zero, "Button", "Play!");
                if (play != IntPtr.Zero) { await Task.Delay(150); PostMessage(play, 0x00F5 /* BM_CLICK */, IntPtr.Zero, IntPtr.Zero); return; }
            }
            if (Process.GetProcessesByName("mysummercar").Length > 0 && i > 50 && FindWindow(null, "My Summer Car") != IntPtr.Zero) return; // already in the game
            await Task.Delay(100);
        }
    }

    [System.Runtime.InteropServices.DllImport("Gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, int w, int l);

    public LauncherForm(string[] args)
    {
        Text = "MSC Co-op " + mine.ToString(3);
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.CenterScreen; ClientSize = new Size(820, 480);
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = new Font("Segoe UI", 10f); DoubleBuffered = true;
        Region = Region.FromHrgn(CreateRoundRectRgn(0, 0, Width + 1, Height + 1, 18, 18));
        try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

        // header: drag the window by it
        var header = new Panel { Bounds = new Rectangle(0, 0, 820, 92), BackColor = Theme.Bg };
        header.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { ReleaseCapture(); SendMessage(Handle, 0xA1, 0x2, 0); } };
        var title = new Label { Text = "MSC CO-OP", Font = new Font("Segoe UI Black", 24f), AutoSize = true, Location = new Point(28, 18), ForeColor = Theme.Accent, BackColor = Theme.Bg };
        var sub = new Label { Text = "My Summer Car multiplayer  ·  launcher " + mine.ToString(3), AutoSize = true, Location = new Point(32, 62), ForeColor = Theme.Muted, BackColor = Theme.Bg };
        foreach (Control c in new Control[] { title, sub }) c.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) { ReleaseCapture(); SendMessage(Handle, 0xA1, 0x2, 0); } };
        var min = new FlatButton { Text = "–", Bounds = new Rectangle(724, 18, 36, 30), Fill = Theme.Bg, FillHover = Theme.CardHi };
        var close = new FlatButton { Text = "✕", Bounds = new Rectangle(766, 18, 36, 30), Fill = Theme.Bg, FillHover = Theme.Bad };
        min.Click += (s, e) => WindowState = FormWindowState.Minimized;
        close.Click += (s, e) => Close();
        header.Controls.AddRange(new Control[] { title, sub, min, close });

        // left: status and actions
        var left = new Card { Bounds = new Rectangle(24, 100, 400, 352) };
        var stTitle = new Label { Text = "STATUS", Font = new Font("Segoe UI Semibold", 8.5f), ForeColor = Theme.Muted, BackColor = Theme.Card, Bounds = new Rectangle(22, 18, 200, 18) };
        dot.Bounds = new Rectangle(22, 48, 10, 10); dot.BackColor = Theme.Muted;
        dot.Paint += (s, e) => { e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; using (var b = new SolidBrush(dot.Tag is Color ? (Color)dot.Tag : Theme.Muted)) e.Graphics.FillEllipse(b, 0, 0, 9, 9); };
        dot.BackColor = Theme.Card;
        status.Bounds = new Rectangle(40, 40, 340, 46); status.Font = new Font("Segoe UI Semibold", 11.5f); status.ForeColor = Theme.Text; status.BackColor = Theme.Card;
        versions.Bounds = new Rectangle(22, 92, 356, 22); versions.ForeColor = Theme.Muted; versions.BackColor = Theme.Card;
        gamePath.Bounds = new Rectangle(22, 114, 356, 22); gamePath.ForeColor = Theme.Muted; gamePath.BackColor = Theme.Card; gamePath.AutoEllipsis = true;
        bar.Bounds = new Rectangle(22, 146, 356, 8);
        play.Text = "PLAY"; play.Bounds = new Rectangle(22, 172, 356, 64); play.Font = new Font("Segoe UI Black", 18f); play.Fill = Theme.Accent; play.FillHover = Theme.AccentHi; play.Fore = Color.FromArgb(30, 20, 5); play.Enabled = false;
        check.Text = "Check for updates"; check.Bounds = new Rectangle(22, 250, 174, 40);
        folder.Text = "Game folder"; folder.Bounds = new Rectangle(204, 250, 174, 40);
        remove.Text = "Remove mod"; remove.Bounds = new Rectangle(22, 298, 356, 34); remove.Fill = Theme.Card; remove.FillHover = Color.FromArgb(70, 32, 32); remove.Fore = Theme.Muted;
        left.Controls.AddRange(new Control[] { stTitle, dot, status, versions, gamePath, bar, play, check, folder, remove });

        // right: what's new and activity
        var right = new Card { Bounds = new Rectangle(440, 100, 356, 352) };
        var rTitle = new Label { Text = "WHAT'S NEW  ·  ACTIVITY", Font = new Font("Segoe UI Semibold", 8.5f), ForeColor = Theme.Muted, BackColor = Theme.Card, Bounds = new Rectangle(22, 18, 300, 18) };
        log.Bounds = new Rectangle(22, 44, 314, 290); log.ReadOnly = true; log.BorderStyle = BorderStyle.None; log.BackColor = Theme.Card; log.ForeColor = Theme.Text; log.Font = new Font("Segoe UI", 9.5f); log.ScrollBars = RichTextBoxScrollBars.Vertical;
        right.Controls.AddRange(new Control[] { rTitle, log });

        Controls.AddRange(new Control[] { header, left, right });
        play.Click += async (s, e) => await Play();
        check.Click += async (s, e) => await Prepare(true);
        folder.Click += (s, e) => { if (game != null) Process.Start("explorer.exe", "\"" + game + "\""); };
        remove.Click += (s, e) => RemoveMod();
        Shown += async (s, e) => await Prepare(false);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using (var p = new Pen(Color.FromArgb(40, 255, 255, 255))) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
    }

    void Say(string s)
    {
        status.Text = s;
        var c = s.StartsWith("Ready") || s.StartsWith("Up to date") || s.StartsWith("Playing") ? Theme.Good : s.StartsWith("Error") || s.Contains("not ") && !s.StartsWith("Installing") ? Theme.Bad : Theme.Accent;
        dot.Tag = c; dot.Invalidate();
        log.SelectionColor = Theme.Muted; log.AppendText(DateTime.Now.ToString("HH:mm  "));
        log.SelectionColor = Theme.Text; log.AppendText(s + "\n");
        log.ScrollToCaret();
        if (game != null) gamePath.Text = game;
    }

    void ShowNotes(Release r)
    {
        if (r == null || string.IsNullOrEmpty(r.Notes)) return;
        log.SelectionFont = new Font("Segoe UI Semibold", 10.5f); log.SelectionColor = Theme.Accent; log.AppendText(r.Tag + "\n");
        log.SelectionFont = log.Font; log.SelectionColor = Theme.Text; log.AppendText(r.Notes.Replace("\r", "").Trim() + "\n\n");
    }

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
            try { latest = await Task.Run(() => Release.Latest()); if (!manual) ShowNotes(latest); }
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
            }
            versions.Text = "Mod " + (inst != null ? inst.ToString() : "not installed") + "   ·   latest " + (latest != null ? latest.Tag : "?");
            gamePath.Text = game;
            bar.Value = 0;
            if (inst == null) { Say("The mod is not installed and could not be downloaded."); return; }
            if (!Game.Running()) Game.EnableLoader(game); // stays on, so Steam invites start the game with the mod
            Say(manual ? "Up to date." : "Ready to play");
            if (!manual) { log.SelectionColor = Theme.Muted; log.AppendText("In the game, F9 opens the co-op window.\n"); }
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
            var skip = SkipConfigWindow();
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
