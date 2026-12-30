// SysWidget - self-test: "SysWidget.exe --selftest [report.txt]" builds the widget off screen and runs it through
// every mode, look, size and language. It checks the layout rules (text inside the panel and not overlapping,
// island cards inside their window and the screen, a clean close) and times the drawing and the animations.
// Your settings are read but never written, nothing appears on screen or in the tray, and the running widget's
// FPS session is left alone. Exit code = number of failed checks. tools\test.ps1 builds and runs it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using SysWidget.Plugins;

sealed partial class WidgetForm
{
    internal static bool selfTesting;
    static List<KeyValuePair<string, RectangleF>> textLog; // every text drawn while a check listens (see Txt)

    sealed class TestLog
    {
        public readonly StringBuilder Text = new StringBuilder();
        public int Fails, Checks, Warnings;
        public void Check(bool ok, string what) { Checks++; if (!ok) { Fails++; Text.AppendLine("FAIL  " + what); } }
        public void Warn(string what) { Warnings++; Text.AppendLine("WARN  " + what); }
        public void Line(string s) { Text.AppendLine(s); }
    }

    public static int RunSelfTest(string report)
    {
        selfTesting = true;
        var log = new TestLog();
        log.Line("SysWidget " + VersionText + " self-test, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        try
        {
            using (var w = new WidgetForm())
            {
                var h = w.Handle; // a window to draw into; it's never shown
                w.RunTests(log);
            }
        }
        catch (Exception ex) { log.Fails++; log.Line("CRASH " + ex); }
        log.Line("");
        log.Line(string.Format(CultureInfo.InvariantCulture, "{0} checks, {1} failed, {2} warnings", log.Checks, log.Fails, log.Warnings));
        try { File.WriteAllText(report, log.Text.ToString(), new UTF8Encoding(true)); } catch { }
        return log.Fails;
    }

    // "SysWidget.exe --shots folder": pictures of every look at 125% (for the website and for comparing with it).
    public static int SaveShots(string dir)
    {
        selfTesting = true;
        Directory.CreateDirectory(dir);
        using (var w = new WidgetForm()) { var h = w.Handle; w.Shots(dir); }
        return 0;
    }

    void Shots(string dir)
    {
        Sample(); Thread.Sleep(1000); Sample();
        Thread.Sleep(2500); // let a reading that is still under way finish first
        NowPlaying.Fake("Midnight Drive", "Neon Harbor", "City Lights", "Spotify"); Sample();
        hiddenFull.Clear(); hiddenMini.Clear(); detailsOff.Clear();
        scale = 1.25f / dpi; ApplyScale();
        Action<string> save = name => { Render(); canvas.Save(Path.Combine(dir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png); };
        foreach (int theme in new[] { 0, 1, 2 })
        {
            SetThemeQuiet(theme); miniPref = false; islandStyle = true; Relayout();
            save("full-" + new[] { "dark", "accent", "light" }[theme]);
        }
        SetThemeQuiet(0);
        // updating: the progress line (downloading, then installing)
        foreach (int mode in new[] { 0, 1, 2 })
        {
            miniPref = mode != 0; miniDir = mode == 2 ? 2 : 1;
            updProgress = 0.55f; updInstalling = false; Relayout(); save(new[] { "full", "row", "column" }[mode] + "-downloading");
            updProgress = 0.95f; updInstalling = true; Relayout(); save(new[] { "full", "row", "column" }[mode] + "-installing");
        }
        updProgress = -1; updInstalling = false;
        foreach (int dir2 in new[] { 1, 2 })
        {
            string kind = dir2 == 1 ? "row" : "column";
            miniPref = true; miniDir = dir2; Relayout(); save(kind);
            foreach (var id in new[] { "cpu", "ram", "net", "media" })
            {
                OpenIsland(id); RunAnimation(new List<double>());
                var c = Stopwatch.StartNew();
                while (Ms(c) < 1500) { Application.DoEvents(); Thread.Sleep(20); }
                BuildIslandContent(); save(kind + "-" + id);
                CloseIslandNow();
            }
        }
        PluginShots(dir, save);
        TaskbarShots(dir);
        SettingsShot(dir);
        MenuShot(dir);
    }

    // The right-click menu, as it looks on screen (shown for a moment, then closed).
    void MenuShot(string dir)
    {
        try
        {
            menu.Show(new Point(80, 80));
            var c = Stopwatch.StartNew();
            while (Ms(c) < 400) { Application.DoEvents(); Thread.Sleep(20); }
            using (var bmp = new Bitmap(menu.Width, menu.Height))
            {
                menu.DrawToBitmap(bmp, new Rectangle(Point.Empty, menu.Size));
                bmp.Save(Path.Combine(dir, "menu.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            menu.Close();
        }
        catch { }
    }

    // The website's picture of Settings > Plugins: Uptime installed with its options open, World clock available.
    sealed class ShotUptime : IPlugin
    {
        public void Start(IPluginHost h)
        {
            h.SetStat("uptime", new Stat("UP", "3h 55m") { Text = "Since 17.12.2026 22:27", Color = "#4DD0E1" });
            h.AddToggle("seconds", "Show seconds", false);
            h.AddMenuItem("copy", "Copy uptime", () => { });
            h.AddHotkey("started", "When Windows started", "Ctrl+Alt+U", () => { });
        }
        public void Stop() { }
    }

    void SettingsShot(string dir)
    {
        var saved = plugins; string err;
        string root = Path.Combine(Path.GetTempPath(), "SysWidget-shots2-" + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture));
        string up = "\"id\":\"uptime\",\"name\":\"Uptime\",\"version\":\"1.0.0\",\"description\":\"How long Windows has been running since it last started.\",\"author\":\"Dimokat\",\"type\":\"dll\",\"main\":\"Uptime.dll\"";
        string wc = "\"id\":\"world-clock\",\"name\":\"World clock\",\"version\":\"1.0.0\",\"description\":\"The time in another city: pick it in the plugin's options.\",\"author\":\"Dimokat\",\"type\":\"exe\",\"main\":\"WorldClock.exe\"";
        string dl = ",\"download\":{\"url\":\"https://example.com/x.zip\",\"sha256\":\"" + new string('a', 64) + "\"}";
        try
        {
            plugins = new PluginManager(this, root);
            var p = new Plugin(plugins, PluginInfo.Parse("{" + up + "}", out err), Path.Combine(root, "uptime"));
            p.TestInstance = new ShotUptime(); plugins.Installed.Add(p); p.Start();
            plugins.Catalog = PluginManager.ParseCatalog("{\"plugins\":[{" + up + dl + "},{" + wc + dl + "}]}", out err);
            using (var sw = new SettingsWindow(this, 1f))
            using (var icon = AppIcon(new Size(16, 16)))
            {
                sw.TestOpenPlugin("uptime"); sw.TestTabHeight(5);
                using (var b = sw.TestFramed(icon)) b.Save(Path.Combine(dir, "settings.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            p.Stop();
        }
        finally { plugins = saved; Relayout(); try { Directory.Delete(root, true); } catch { } }
    }

    // Plugins: the panel with a plugin's stats, the row and its card, and Settings > Plugins.
    void PluginShots(string dir, Action<string> save)
    {
        var saved = plugins; string err;
        string root = Path.Combine(Path.GetTempPath(), "SysWidget-shots-" + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture));
        try
        {
            plugins = new PluginManager(this, root);
            var p = new Plugin(plugins, PluginInfo.Parse("{\"id\":\"sample\",\"name\":\"Sample plugin\",\"version\":\"1.0.0\",\"type\":\"dll\",\"main\":\"Sample.dll\",\"description\":\"Shows what a plugin can add.\",\"author\":\"Dimokat\"}", out err), Path.Combine(root, "sample"));
            p.TestInstance = new TestPlugin(); plugins.Installed.Add(p); p.Start();
            for (int i = 0; i < 40; i++) { p.SetStat("load", new Stat("TST", (40 + i % 9).ToString(CultureInfo.InvariantCulture) + "%") { Value2 = "3.1 GHz", Text = "a test plugin", Graph = 30 + (i * 37 % 50), GraphMax = 100 }); Sample(); }
            string sha = new string('a', 64);
            plugins.Catalog = PluginManager.ParseCatalog("{\"plugins\":[" +
                Manifest("world-clock", "exe", ",\"description\":\"The time in another city.\",\"author\":\"Dimokat\",\"download\":{\"url\":\"https://example.com/a.zip\",\"sha256\":\"" + sha + "\"}") + "," +
                Manifest("uptime", "dll", ",\"description\":\"How long Windows has been running.\",\"author\":\"Dimokat\",\"download\":{\"url\":\"https://example.com/b.zip\",\"sha256\":\"" + sha + "\"}") + "]}", out err);
            miniPref = false; Relayout(); save("plugin-full");
            miniPref = true; miniDir = 1; Relayout(); save("plugin-row");
            OpenIsland(PluginManager.SectionId("sample", "load")); RunAnimation(new List<double>());
            var c = Stopwatch.StartNew(); while (Ms(c) < 1200) { Application.DoEvents(); Thread.Sleep(20); }
            BuildIslandContent(); save("plugin-row-card"); CloseIslandNow();
            using (var sw = new SettingsWindow(this, dpi))
            {
                sw.TestOpenPlugin("sample"); sw.TestTabHeight(5);
                using (var b = sw.TestBitmap()) b.Save(Path.Combine(dir, "settings-plugins.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            p.Stop();
        }
        finally { plugins = saved; try { Directory.Delete(root, true); } catch { } }
    }

    // ------------------------------------------------------------------ the run
    void RunTests(TestLog log)
    {
        Sample(); Sample();
        RunTaskbarTests(log);
        // Show every section everywhere for the run (only in memory: nothing is saved).
        hiddenFull.Clear(); hiddenMini.Clear(); detailsOff.Clear(); detailsOn.Clear();
        log.Line("Screen: " + Screen.FromRectangle(Body).WorkingArea + ", DPI scale " + dpi.ToString("0.##", CultureInfo.InvariantCulture) + ", sections: " + string.Join(", ", new List<string>(Sections())));
        log.Line("");

        TestFormatting(log);
        TestRelease(log);
        TestLooks(log);
        TestSamplingStall(log);
        TestIsland(log, 1, "row");
        TestIsland(log, 2, "column");
        TestFullscreenEdge(log);
        TestMotion(log);
        TestFpsInGames(log);
        TestPlugins(log);
        TestSettingsWindow(log);
        TestLanguages(log);
    }

    static double Ms(Stopwatch sw) { return sw.Elapsed.TotalMilliseconds; }

    static string Stats(List<double> v)
    {
        if (v.Count == 0) return "-";
        var s = new List<double>(v); s.Sort();
        double sum = 0; foreach (var x in s) sum += x;
        return string.Format(CultureInfo.InvariantCulture, "avg {0:0.0} ms, p95 {1:0.0} ms, max {2:0.0} ms ({3} frames)", sum / s.Count, s[(int)Math.Min(s.Count - 1, Math.Floor(s.Count * 0.95))], s[s.Count - 1], s.Count);
    }

    static double Max(List<double> v) { double m = 0; foreach (var x in v) m = Math.Max(m, x); return m; }

    // ---- small pure functions
    void TestFormatting(TestLog log)
    {
        log.Line("== Formatting");
        log.Check(TimeText(0) == "0:00" && TimeText(83) == "1:23" && TimeText(3725) == "1:02:05", "TimeText");
        log.Check(NowPlaying.GuessName("Spotify.exe") == "Spotify", "app name: Spotify.exe");
        log.Check(NowPlaying.GuessName("com.deezer.deezer-desktop") == "Deezer", "app name: com.deezer.deezer-desktop");
        log.Check(NowPlaying.GuessName("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic") == "ZuneMusic", "app name: ZuneMusic");
        log.Check(NowPlaying.GuessName("Brave.UO3XOVLQWRHXOHZXGF5GZSGVGU") == "Brave", "app name: Brave");
        bool bits = netBits; netBits = true;
        log.Check(RateNet(125000).Contains("1") && RateNet(125000).Contains(Lang.F("unit.mbits", "").Trim()), "1 Mb/s in bits: " + RateNet(125000));
        netBits = bits;
        log.Check(PingText(float.NaN) == Lang.T("ping.timeout"), "ping timeout text");
        log.Check(ValidHost("1.1.1.1") && ValidHost("example.com") && !ValidHost("a b") && !ValidHost("x;rm"), "ValidHost");
        log.Check(!string.IsNullOrEmpty(RtssText()), "RivaTuner text is built");
        log.Line("");
    }

    void TestRelease(TestLog log)
    {
        log.Line("== Update check parsing");
        string json = "{\"html_url\":\"https://github.com/SysWidget/SysWidget/releases/tag/v99.1.0\",\"tag_name\":\"v99.1.0\"," +
            "\"body\":\"SHA-256:\\n- `SysWidget-v99.1.0.zip`: `" + new string('a', 64) + "`\\n- `SysWidget.exe`: `" + new string('b', 64) + "`\"," +
            "\"assets\":[{\"browser_download_url\":\"https://github.com/SysWidget/SysWidget/releases/download/v99.1.0/SysWidget-v99.1.0.zip\"}]}";
        string t, u, z, h;
        bool ok = ParseRelease(json, out t, out u, out z, out h);
        log.Check(ok && t == "v99.1.0", "newer release found");
        log.Check(z == "https://github.com/SysWidget/SysWidget/releases/download/v99.1.0/SysWidget-v99.1.0.zip", "zip url");
        log.Check(ParseRelease(json.Replace("github.com/SysWidget/SysWidget", "github.com/Dimokat/SysWidget"), out t, out u, out z, out h) && z != null && z.Contains("/Dimokat/SysWidget/"), "zip url from the old address");
        log.Check(h == new string('a', 64), "zip SHA-256 (not the exe's)");
        log.Check(!ParseRelease(json.Replace("99.1.0", "0.0.1"), out t, out u, out z, out h), "older release ignored");
        log.Check(!ParseRelease(json.Replace("github.com/SysWidget/SysWidget/releases/download", "evil.example/x"), out t, out u, out z, out h) || z == null, "zip only from this repo");
        // the short summary at the top of the release notes
        string withNotes = json.Replace("\"body\":\"SHA-256:", "\"body\":\"<!--summary-->\\r\\n- Cards **slide** smoothly\\r\\n- Fixed `ping` in the column \\u2014 really\\r\\n<!--/summary-->\\n\\n**Full changelog**: x\\nSHA-256:");
        string n;
        ParseRelease(withNotes, out t, out u, out z, out h, out n);
        log.Check(n == "\u2022 Cards slide smoothly\n\u2022 Fixed ping in the column \u2014 really", "release summary read from the notes (" + (n ?? "null").Replace("\n", " | ") + ")");
        log.Check(h == new string('a', 64), "zip SHA-256 still found with a summary");
        ParseRelease(json, out t, out u, out z, out h, out n);
        log.Check(n == null, "no summary in older notes");
        log.Check(BalloonText(new string('x', 400), "Click to update now.").Length <= 255, "a long summary still fits a notification");
        // the downloaded zip is checked against the SHA-256 from the notes; no checksum means no install
        string tmpZip = Path.Combine(Path.GetTempPath(), "syswidget-selftest-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            File.WriteAllBytes(tmpZip, new byte[] { 1, 2, 3 });
            string good;
            using (var hs = System.Security.Cryptography.SHA256.Create()) good = BitConverter.ToString(hs.ComputeHash(new byte[] { 1, 2, 3 })).Replace("-", "").ToLowerInvariant();
            log.Check(ZipMatches(tmpZip, good), "update zip with the right SHA-256 is accepted");
            log.Check(!ZipMatches(tmpZip, new string('0', 64)), "update zip with a wrong SHA-256 is refused");
            log.Check(!ZipMatches(tmpZip, null), "update without a SHA-256 in the notes is refused");
        }
        finally { try { File.Delete(tmpZip); } catch { } }
        log.Line("");
    }

    // ---- full widget and mini mode in every look: layout rules + drawing time
    void TestLooks(TestLog log)
    {
        log.Line("== Looks (layout rules and drawing time)");
        float oldScale = scale; int oldTheme = Theme, oldGraph = graphStyle; bool oldCompact = compact, oldMini = miniPref, oldIsland = islandStyle; int oldDir = miniDir;
        var times = new List<double>();
        foreach (float sc in new[] { 0.75f, 1f, 1.3f, 1.75f })
            foreach (int theme in new[] { 0, 1, 2 })
                foreach (bool comp in new[] { false, true })
                {
                    scale = sc; accentBg = theme == 1; lightBg = theme == 2; UpdatePanelColor(); UpdateInk();
                    compact = comp; graphStyle = (graphStyle + 1) % 3; ApplyScale();
                    string name = string.Format(CultureInfo.InvariantCulture, "{0:0}% {1}{2}", sc * 100, new[] { "dark", "accent", "light" }[theme], comp ? " compact" : "");
                    miniPref = false; Relayout();
                    CheckLayout(log, "full " + name, times);
                    miniPref = true; islandStyle = true; miniDir = 1; Relayout();
                    CheckLayout(log, "row " + name, times);
                    miniDir = 2; Relayout();
                    CheckLayout(log, "column " + name, times);
                }
        // updating: the progress line at the bottom, downloading then installing, in every mode
        SetThemeQuiet(0); scale = 1f; ApplyScale();
        foreach (int mode in new[] { 0, 1, 2 })
        {
            miniPref = mode != 0; islandStyle = true; miniDir = mode == 2 ? 2 : 1;
            string what = new[] { "full", "row", "column" }[mode];
            updProgress = -1; Relayout(); int h0 = H;
            foreach (bool inst in new[] { false, true })
            {
                updProgress = inst ? 0.95f : 0.4f; updInstalling = inst; Relayout();
                CheckLayout(log, what + (inst ? " installing" : " downloading"), times);
                log.Check(H > h0, what + ": grows for the progress line (" + h0 + " -> " + H + " px)");
            }
            updProgress = -1; updInstalling = false; Relayout();
            log.Check(H == h0, what + ": back to its size after updating");
        }
        log.Line("Drawing a frame (any look): " + Stats(times));
        if (Max(times) > 16) log.Warn("a frame took over 16 ms to draw");
        scale = oldScale; ApplyScale(); SetThemeQuiet(oldTheme); graphStyle = oldGraph; compact = oldCompact; miniPref = oldMini; islandStyle = oldIsland; miniDir = oldDir; Relayout();
        log.Line("");
    }

    void SetThemeQuiet(int t) { accentBg = t == 1; lightBg = t == 2; UpdatePanelColor(); UpdateInk(); }

    // Draws once while recording every text, then checks: inside the panel, no two texts overlapping.
    void CheckLayout(TestLog log, string name, List<double> times)
    {
        log.Check(W > 0 && H > 0, name + ": has a size (" + W + "x" + H + ")");
        textLog = new List<KeyValuePair<string, RectangleF>>();
        var sw = Stopwatch.StartNew();
        Render();
        if (times != null) times.Add(Ms(sw));
        var texts = textLog; textLog = null;
        CheckTexts(log, name, texts, W, H);
        foreach (var kv in sectionRects)
        {
            var r = kv.Value;
            log.Check(r.Right <= W + 1 && r.Bottom <= H + 1 + (mini ? 0 : 12 * s), name + ": " + kv.Key + " inside the panel (" + Fmt(r) + " in " + W + "x" + H + ")");
        }
    }

    static string Fmt(RectangleF r) { return string.Format(CultureInfo.InvariantCulture, "{0:0},{1:0} {2:0}x{3:0}", r.X, r.Y, r.Width, r.Height); }

    void CheckTexts(TestLog log, string name, List<KeyValuePair<string, RectangleF>> texts, float w, float h)
    {
        foreach (var t in texts)
        {
            var r = t.Value;
            log.Check(r.Left >= -0.5f && r.Right <= w + 0.5f && r.Top >= -0.5f && r.Bottom <= h + 2,
                name + ": text \"" + t.Key + "\" inside (" + Fmt(r) + " in " + w.ToString("0", CultureInfo.InvariantCulture) + "x" + h.ToString("0", CultureInfo.InvariantCulture) + ")");
        }
        for (int i = 0; i < texts.Count; i++)
            for (int j = i + 1; j < texts.Count; j++)
            {
                RectangleF a = texts[i].Value, b = texts[j].Value;
                float vy = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top), vx = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
                bool sameLine = vy > 0.5f * Math.Min(a.Height, b.Height);
                if (sameLine && vx > 1.5f) log.Check(false, name + ": \"" + texts[i].Key + "\" and \"" + texts[j].Key + "\" overlap");
            }
    }

    // ---- the island: open every stat, switch quickly, close; geometry rules + frame times
    void TestIsland(TestLog log, int dir, string what)
    {
        log.Line("== Island (" + what + ")");
        bool oldMini = miniPref, oldIsland = islandStyle; int oldDir = miniDir;
        miniPref = true; islandStyle = true; miniDir = dir; Relayout(); Render();
        var ids = new List<string>(); foreach (var id in Sections()) if (IsShown(id, true)) ids.Add(id);
        var open = new List<double>(); var frames = new List<double>(); var switches = new List<double>();
        var home = Body;
        foreach (var id in ids)
        {
            var sw = Stopwatch.StartNew();
            OpenIsland(id);
            open.Add(Ms(sw));
            { RECT wr; GetWindowRect(Handle, out wr); log.Check(wr.L == Left && wr.T == Top && wr.R - wr.L == Width && wr.B - wr.T == Height, what + " " + id + ": the window is where the widget thinks it is"); }
            if (Ms(sw) > 30) log.Warn(what + ": opening " + id + " took " + Ms(sw).ToString("0", CultureInfo.InvariantCulture) + " ms");
            RunAnimation(frames);
            CheckIsland(log, what + " " + id);
            // the card's texts stay inside the card
            textLog = new List<KeyValuePair<string, RectangleF>>();
            using (var b = new Bitmap(1, 1)) using (var g = Graphics.FromImage(b)) { float ch = DrawCard(g, id, islandCardW); var tl = textLog; textLog = null; CheckTexts(log, what + " card " + id, tl, islandCardW, ch); }
            CloseIslandNow();
            log.Check(!islandOpen && Body == home && Width == W + 2 * M, what + " " + id + ": closes back to the strip");
        }
        // Moving quickly along the strip: a new stat every few frames.
        cardOut = 0; cardOutAt = null;
        if (ids.Count > 1)
        {
            OpenIsland(ids[0]); RunAnimation(frames, 3);
            for (int k = 1; k < ids.Count; k++)
            {
                var sw = Stopwatch.StartNew(); OpenIsland(ids[k]); switches.Add(Ms(sw));
                RunAnimation(frames, 3);
            }
            for (int k = ids.Count - 2; k >= 0; k--) { var sw = Stopwatch.StartNew(); OpenIsland(ids[k]); switches.Add(Ms(sw)); RunAnimation(frames, 2); }
            RunAnimation(frames);
            CheckIsland(log, what + " after quick switching");
            log.Check(cardOut == 0, what + ": while switching, the card never sticks out past the strip's ends (" + cardOut + " frames, first: " + cardOutAt + ")");
            CloseIsland(); RunAnimation(frames);
            log.Check(!islandOpen && Body == home, what + ": closes after quick switching");
        }
        log.Check(islandPrev == null && !hiResTimer, what + ": the crossfade and the fast timer end with the animation");
        TestMotion(log, what, ids);
        if (ids.Contains("cpu")) TestTopApps(log, what);
        log.Line("Opening a card: " + Stats(open));
        log.Line("Switching cards: " + Stats(switches));
        log.Line("Animation frames: " + Stats(frames));
        if (Max(frames) > 16) log.Warn(what + ": an animation frame took over 16 ms (a visible stutter at 60 Hz)");
        if (Max(switches) > 16) log.Warn(what + ": switching cards took over 16 ms");
        miniPref = oldMini; islandStyle = oldIsland; miniDir = oldDir; Relayout();
        log.Line("");
    }

    // Steps the animation like its timer would (every ~10 ms), timing each frame. limit = stop after that many.
    // trace gets the card's depth after each frame.
    void RunAnimation(List<double> frames, int limit = 400, List<float> trace = null, int every = 10)
    {
        for (int n = 0; n < limit && islandAnim.Enabled; n++)
        {
            var sw = Stopwatch.StartNew();
            IslandStep();
            frames.Add(Ms(sw));
            if (trace != null) trace.Add(islandCurH);
            WatchCard();
            Thread.Sleep(Math.Max(0, every - (int)Ms(sw)));
        }
    }

    int cardOut; string cardOutAt;
    void WatchCard()
    {
        if (!islandOpen || IslandWide || !Fits || islandCurH < 0.5f) return;
        var cc = CardCanon(islandA, islandCurH);
        if (cc.Left < -0.5f || cc.Right > StripLen + 0.5f) { cardOut++; if (cardOutAt == null) cardOutAt = islandId + " " + Fmt(cc) + " strip length " + StripLen; }
    }

    // How the card moves: it gets there in a sensible time, only ever moves toward its target (no bounce or
    // jitter), and moves the same however the frames are spaced (here 10 ms vs uneven 8-40 ms ticks).
    void TestMotion(TestLog log, string what, List<string> ids)
    {
        string id = ids.Contains("ram") ? "ram" : ids[0];
        foreach (int every in new[] { 10, 0 })
        {
            string how = every == 10 ? "even frames" : "uneven frames";
            var frames = new List<double>(); var up = new List<float>(); var down = new List<float>();
            var clock = Stopwatch.StartNew();
            OpenIsland(id);
            if (every == 10) RunAnimation(frames, 400, up, 10);
            else { var rnd = new Random(7); for (int n = 0; n < 400 && islandAnim.Enabled; n++) { IslandStep(); up.Add(islandCurH); Thread.Sleep(rnd.Next(4) == 0 ? 40 : 8); } }
            double openMs = Ms(clock);
            float target = islandTargetH;
            clock.Restart(); CloseIsland(); RunAnimation(frames, 400, down, 10); double closeMs = Ms(clock);
            bool upOk = true, downOk = true;
            for (int i = 1; i < up.Count; i++) if (up[i] < up[i - 1] - 0.01f || up[i] > target + 0.5f) upOk = false;
            for (int i = 1; i < down.Count; i++) if (down[i] > down[i - 1] + 0.01f || down[i] < -0.01f) downOk = false;
            log.Check(upOk, what + " " + how + ": opening only moves outward, no overshoot");
            log.Check(downOk, what + " " + how + ": closing only moves inward");
            log.Check(openMs > 120 && openMs < 600, what + " " + how + ": opening takes " + openMs.ToString("0", CultureInfo.InvariantCulture) + " ms (120-600)");
            log.Check(closeMs > 100 && closeMs < 600, what + " " + how + ": closing takes " + closeMs.ToString("0", CultureInfo.InvariantCulture) + " ms (100-600)");
            log.Check(!islandOpen && !hiResTimer, what + " " + how + ": closed and the timer is back to normal");
            log.Line(what + " " + how + ": open " + openMs.ToString("0", CultureInfo.InvariantCulture) + " ms in " + up.Count + " frames, close " + closeMs.ToString("0", CultureInfo.InvariantCulture) + " ms");
        }
        // Retargeting mid-way keeps the speed: pointing at a stat while the card is still moving doesn't stop it.
        if (ids.Count > 1)
        {
            var frames = new List<double>();
            OpenIsland(ids[0]); RunAnimation(frames, 5);
            float v = islandVH; OpenIsland(ids[1]);
            log.Check(Math.Abs(islandVH - v) < 0.01f && islandPrev != null, what + ": switching mid-way keeps the card moving and crossfades");
            RunAnimation(frames);
            log.Check(islandPrev == null && islandContent != null, what + ": the old card is dropped after the crossfade");
            CloseIslandNow();
        }
    }

    // The widget's own measuring (on the UI thread, every second) must not wait while the busiest apps start
    // being measured on the other thread: a wait there freezes the widget mid-animation.
    void TestSamplingStall(TestLog log)
    {
        log.Line("== Measuring");
        var alone = new List<double>(); var during = new List<double>();
        for (int round = 0; round < 10; round++)
        {
            bool apps = round % 2 == 1;
            if (apps) StartTopApps();
            var clock = Stopwatch.StartNew();
            while (Ms(clock) < 700) { var c = Stopwatch.StartNew(); Sample(); (apps ? during : alone).Add(Ms(c)); Thread.Sleep(15); }
            StopTopApps(); Thread.Sleep(300);
        }
        log.Line("Widget measuring alone: " + Stats(alone));
        log.Line("Widget measuring while busiest apps start: " + Stats(during));
        // The widget's own measuring has a slow moment now and then (about once a second, whatever else runs), so
        // compare the typical times: the average of the fastest 80% of each.
        Func<List<double>, double> typical = l => { var c = new List<double>(l); c.Sort(); int n = Math.Max(1, (int)(c.Count * 0.8)); double sum = 0; for (int i = 0; i < n; i++) sum += c[i]; return sum / n; };
        double pa = typical(alone), pd = typical(during);
        log.Check(pd < pa + 3, "the widget's measuring isn't held up by the busiest apps (typical " + pd.ToString("0.0", CultureInfo.InvariantCulture) + " vs " + pa.ToString("0.0", CultureInfo.InvariantCulture) + " ms alone)");
        log.Line("");
    }

    // The busiest apps are measured on another thread: opening the CPU card doesn't wait for them, the list
    // arrives within about a second, and the card's size doesn't jump when it does.
    void TestTopApps(TestLog log, string what)
    {
        var sw = Stopwatch.StartNew();
        OpenIsland("cpu");
        double openMs = Ms(sw);
        RunAnimation(new List<double>());
        int h0 = islandContent != null ? islandContent.Height : -1;
        sw.Restart();
        while (Ms(sw) < 3000 && (topApps == null || !topApps.HasCpu || topApps.Cpu.Count == 0)) { Application.DoEvents(); Thread.Sleep(20); }
        double gotMs = Ms(sw);
        Application.DoEvents(); // the rebuild it asked for
        int h1 = islandContent != null ? islandContent.Height : -1;
        log.Check(topApps != null && topApps.Cpu.Count > 0 && topApps.Mem.Count > 0, what + ": busiest apps arrive (" + gotMs.ToString("0", CultureInfo.InvariantCulture) + " ms)");
        log.Check(openMs < 16, what + ": opening the CPU card doesn't wait for them (" + openMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms)");
        log.Check(Math.Abs(h1 - h0) <= 2 * s + 1, what + ": the CPU card keeps its size when they arrive (" + h0 + " -> " + h1 + " px)");
        CloseIslandNow();
        log.Check(topApps == null, what + ": measuring them stops when the island closes");
    }

    void CheckIsland(TestLog log, string name)
    {
        log.Check(islandOpen && Math.Abs(islandCurH - islandTargetH) < 0.01f && !islandAnim.Enabled, name + ": animation finished");
        log.Check(islandContent != null && islandContent.Width == islandCardW, name + ": card drawn");
        var win = new Rectangle(Left, Top, Width, Height);
        var wa = Screen.FromRectangle(islandHome).WorkingArea;
        RectangleF shape = IslandWide ? IslandRect(islandCurH) : RectangleF.Union(islandHome, Map(CardCanon(islandA, islandCurH), 0, 0));
        var r = Rectangle.Round(shape);
        log.Check(win.Contains(r), name + ": the window covers the whole island (" + r + " in " + win + ")");
        var card = IslandWide ? IslandRect(islandCurH) : Map(CardCanon(islandA, islandCurH), 0, 0);
        bool inX = card.Left >= wa.Left - 1 && card.Right <= wa.Right + 1, inY = card.Top >= wa.Top - 1 && card.Bottom <= wa.Bottom + 1;
        log.Check(inX && inY, name + ": the card is on screen (" + Fmt(card) + " in " + wa + ")");
    }

    // ---- motion: moving between screen positions plays as a ball (all) or a glide (basic) and lands exactly where
    // the instant move would; layout changes flow; nothing is left running afterwards.
    void TestMotion(TestLog log)
    {
        log.Line("== Motion");
        if (!SystemInformation.UIEffectsEnabled) { log.Line("Windows' animation effects are off here: skipped."); log.Line(""); return; }
        int oldMotion = motion; string oldAnchor = anchor; bool oldMini = miniPref; var oldLoc = Location;
        motionTest = true;
        try
        {
            miniPref = false; Relayout();
            string[][] moves = { new[] { "BC", "TC" }, new[] { "TL", "BR" }, new[] { "MR", "ML" } };
            foreach (int lvl in new[] { 2, 1 })
            {
                motion = lvl;
                foreach (var mv in moves)
                {
                    string what = (lvl == 2 ? "all" : "basic") + " " + mv[0] + " -> " + mv[1];
                    SnapTo(mv[0]); Render();
                    mTestMs = 0; SnapTo(mv[1], true);
                    log.Check(mLive && mKind == (lvl == 2 ? MorphKind.Ball : MorphKind.Resize), what + ": the move plays as an animation");
                    int frames = 0; bool fits = true;
                    for (double t = 0; t <= mDur + 40 && mLive; t += 16) { mTestMs = t; MorphStep(); frames++; if (mWinW < W || mWinH < H) fits = false; }
                    log.Check(!mLive && !morphing && !mHiRes && !morphTimer.Enabled && mOld == null && mNew == null, what + ": it ends clean after " + frames + " frames");
                    log.Check(fits, what + ": the frame window holds the whole panel");
                    var wa = WorkArea(Body); var b = Body;
                    int ex = mv[1][1] == 'L' ? wa.Left : mv[1][1] == 'R' ? wa.Right - W : wa.Left + (wa.Width - W) / 2;
                    int ey = mv[1][0] == 'T' ? wa.Top : mv[1][0] == 'B' ? wa.Bottom - H : wa.Top + (wa.Height - H) / 2;
                    log.Check(b.Location == new Point(ex, ey) && Size == WinSize() && anchor == mv[1], what + ": lands at " + Fmt(b));
                }
                // a layout change (mini mode on and off) flows into the new size
                mTestMs = 0; int w0 = W; ChangeAnimated(delegate { miniPref = true; Relayout(); });
                log.Check(W != w0 ? mLive && mKind == MorphKind.Resize : true, "motion " + lvl + ": mini mode flows into its size");
                for (double t = 0; t <= 1000 && mLive; t += 16) { mTestMs = t; MorphStep(); }
                log.Check(!mLive && !morphing && Size == WinSize(), "motion " + lvl + ": the layout change ends at the real size");
                miniPref = false; Relayout();
            }
            motion = 0; SnapTo("BC"); mTestMs = 0; SnapTo("TC", true);
            log.Check(!mLive && !morphing, "motion none: moves at once");
            // a layout change that throws must not leave the widget frozen or invisible
            motion = 2; mTestMs = 0; bool threw = false;
            try { ChangeAnimated(delegate { throw new InvalidOperationException("test"); }); } catch (InvalidOperationException) { threw = true; }
            log.Check(threw && !mLive && !morphing && mOld == null && mNew == null, "a failing layout change ends clean (the widget is not left frozen)");
            // the GPU overlay: one failure pauses it and it is tried again; only repeated failures end it
            Overlay.ResetForTest();
            log.Check(!Overlay.Broken, "overlay: usable at the start");
            Overlay.Fail("test"); log.Check(Overlay.Broken, "overlay: one failure pauses it");
            Overlay.ExpireForTest(); log.Check(!Overlay.Broken, "overlay: tried again after the pause");
            Overlay.Fail("test"); Overlay.ExpireForTest(); Overlay.Fail("test"); Overlay.ExpireForTest();
            log.Check(!Overlay.Broken, "overlay: still allowed after three failures");
            Overlay.Fail("test"); Overlay.ExpireForTest();
            log.Check(Overlay.Broken, "overlay: the fourth failure in a row ends it");
            Overlay.ResetForTest();
        }
        finally
        {
            mTestMs = -1; FinishMorph(); motionTest = false; morphing = false; motion = oldMotion;
            miniPref = oldMini; anchor = oldAnchor; Relayout(); Location = oldLoc;
        }
        log.Line("");
    }

    // ---- a fullscreen app hides the taskbar: a widget docked against it slides onto the screen edge and back;
    // a widget elsewhere stays put; in mini mode the island's cards open away from that edge.
    void TestFullscreenEdge(TestLog log)
    {
        log.Line("== Fullscreen apps and the taskbar");
        var mon = new Rectangle(0, 0, 1920, 1080);
        log.Check(LooksFullscreen(mon, mon, true, 0x170B0000), "a browser's fullscreen video (maximized, no title bar) counts as fullscreen");
        log.Check(!LooksFullscreen(new Rectangle(-8, -8, 1936, 1048), mon, true, 0x16CF0000), "a maximized window isn't fullscreen");
        log.Check(!LooksFullscreen(new Rectangle(-8, -8, 1936, 1096), mon, true, 0x16CF0000), "a maximized window with an auto-hiding taskbar isn't fullscreen");
        log.Check(LooksFullscreen(mon, mon, false, 0x14000000), "a borderless game counts as fullscreen");
        log.Check(!LooksFullscreen(new Rectangle(0, 0, 1920, 1032), mon, false, 0x14000000), "a window the size of the work area isn't fullscreen");
        var sc = Screen.FromHandle(Handle); Rectangle wa = sc.WorkingArea, bounds = sc.Bounds;
        if (wa == bounds) { log.Line("No taskbar on this screen (or it hides itself): skipped."); log.Line(""); return; }
        bool oldMini = miniPref; string oldAnchor = anchor; var oldLoc = Location;
        Action run = () => { for (int i = 0; i < 100 && sliding; i++) { SlideStep(); Thread.Sleep(10); } };
        foreach (bool m in new[] { false, true })
        {
            string what = m ? "mini" : "full";
            miniPref = m; anchor = ""; Relayout();
            // docked against the taskbar's edge (whichever side it's on)
            int x = wa.Left + (wa.Width - W) / 2, y = wa.Top + (wa.Height - H) / 2;
            if (wa.Bottom < bounds.Bottom) y = wa.Bottom - H; else if (wa.Top > bounds.Top) y = wa.Top; else if (wa.Right < bounds.Right) x = wa.Right - W; else x = wa.Left;
            PlaceBody(new Point(x, y)); Render();
            var before = Body;
            var clock = Stopwatch.StartNew();
            EdgeChanged(true); bool started = sliding; run();
            double ms = Ms(clock);
            var b = Body;
            bool onEdge = (wa.Bottom < bounds.Bottom && b.Bottom == bounds.Bottom) || (wa.Top > bounds.Top && b.Top == bounds.Top)
                || (wa.Right < bounds.Right && b.Right == bounds.Right) || (wa.Left > bounds.Left && b.Left == bounds.Left);
            log.Check(started && onEdge, what + ": slides onto the freed screen edge (" + before + " -> " + b + ")");
            log.Check(ms > 80 && ms < 600, what + ": the slide takes " + ms.ToString("0", CultureInfo.InvariantCulture) + " ms");
            log.Check(dB == (wa.Bottom < bounds.Bottom) || dT == (wa.Top > bounds.Top), what + ": drawn docked to that edge");
            if (m)
            {
                string first = null; foreach (var id in Sections()) if (IsShown(id, true)) { first = id; break; }
                OpenIsland(first);
                RunAnimation(new List<double>());
                var card = IslandWide ? IslandRect(islandCurH) : Map(CardCanon(islandA, islandCurH), 0, 0);
                log.Check(islandOpen && Rectangle.Round(card).IntersectsWith(bounds) && bounds.Contains(Rectangle.Round(card)), what + ": a card opens onto the screen, away from the edge (" + Fmt(card) + ")");
                CloseIslandNow();
            }
            EdgeChanged(false); run();
            log.Check(Body == before, what + ": back to where it was when the taskbar returns (" + Body + ")");
            // a widget away from the taskbar stays put
            PlaceBody(new Point(wa.Left + (wa.Width - W) / 2, wa.Top + (wa.Height - H) / 2)); Render();
            var mid = Body; EdgeChanged(true); run();
            log.Check(Body == mid && !sliding, what + ": a widget away from the taskbar doesn't move");
            EdgeChanged(false); run();
        }
        miniPref = oldMini; anchor = oldAnchor; Relayout(); Location = oldLoc;
        log.Line("");
    }

    // ---- FPS "only in games": hidden on the desktop, shown while a game (any fullscreen app) is in front
    void TestFpsInGames(TestLog log)
    {
        log.Line("== FPS only in games");
        bool oldMini = miniPref; int oldDir = miniDir; bool oldGame = gameNow;
        foreach (int mode in new[] { 0, 1, 2 })
        {
            string what = new[] { "full", "row", "column" }[mode];
            miniPref = mode != 0; miniDir = mode == 2 ? 2 : 1;
            SetOpt("fps", "games", false); gameNow = false; Relayout(); int hAll = mode == 1 ? W : H;
            SetOpt("fps", "games", true); gameNow = false; Relayout(); Render(); int hDesk = mode == 1 ? W : H;
            log.Check(!sectionRects.ContainsKey("fps") && hDesk < hAll, what + ": FPS hidden on the desktop (" + hAll + " -> " + hDesk + " px)");
            gameNow = true; Relayout(); Render();
            log.Check(sectionRects.ContainsKey("fps") && (mode == 1 ? W : H) == hAll, what + ": FPS shown in a game");
            SetOpt("fps", "games", false); gameNow = oldGame;
        }
        log.Check(!Opt("fps", "games") && Opt("fps", "graph"), "the option starts off and doesn't touch the others");
        miniPref = oldMini; miniDir = oldDir; Relayout();
        log.Line("");
    }

    // ---- plugins: plugin.json, shortcuts, the catalog, a plugin's stats/menu/shortcut/options, the program protocol,
    // installing from a zip and removing. Runs in a folder of its own: your plugins aren't loaded or touched.
    sealed class TestPlugin : IPlugin
    {
        public int Clicks, KeyPresses, Stops; public string LastKey, LastValue; public IPluginHost Host;
        public void Start(IPluginHost host)
        {
            Host = host;
            host.SetStat("load", new Stat("TST", "42%") { Value2 = "3.1 GHz", Text = "a test plugin", Graph = 42, GraphMax = 100 });
            host.SetStat("bar", new Stat("BAR", "70%") { Bar = 0.7, Color = "#FF8A65" });
            host.AddMenuItem("do", "Do the test thing", () => Clicks++);
            host.AddMenuItem("boom", "Throws", () => { throw new InvalidOperationException("boom"); });
            host.AddHotkey("key", "Test key", "Ctrl+Alt+Shift+F12", () => KeyPresses++);
            host.AddToggle("on", "A toggle", true);
            host.AddChoice("pick", "A choice", new[] { "one", "two", "three" }, "two");
            host.AddText("name", "A text", "hello");
            host.SettingChanged += (k, v) => { LastKey = k; LastValue = v; };
        }
        public void Stop() { Stops++; }
    }

    static string Manifest(string id, string type, string extra)
    {
        return "{\"id\":\"" + id + "\",\"name\":\"" + id + "\",\"version\":\"1.0.0\",\"type\":\"" + type + "\",\"main\":\"" + id + "." + type + "\"" + extra + "}";
    }

    List<string> PluginMenuTexts()
    {
        var l = new List<string>();
        foreach (ToolStripItem it in menu.Items) if ((it.Tag as string) == "plugin" && it is ToolStripMenuItem) l.Add(it.Text);
        return l;
    }

    void TestPlugins(TestLog log)
    {
        log.Line("== Plugins");
        string err;
        var good = PluginInfo.Parse("{\"id\":\"test-plugin\",\"name\":\"Test\",\"version\":\"1.2.0\",\"type\":\"dll\",\"main\":\"Test.dll\",\"minApp\":\"1.0.0\"}", out err);
        log.Check(good != null && good.Id == "test-plugin" && good.Blocker(VersionText) == null, "plugin.json: a good one reads (" + err + ")");
        foreach (var bad in new[] {
            "{\"id\":\"Bad Id\",\"name\":\"x\",\"version\":\"1.0\",\"type\":\"dll\",\"main\":\"x.dll\"}",
            "{\"id\":\"ok\",\"name\":\"x\",\"version\":\"one\",\"type\":\"dll\",\"main\":\"x.dll\"}",
            "{\"id\":\"ok\",\"name\":\"x\",\"version\":\"1.0\",\"type\":\"bat\",\"main\":\"x.bat\"}",
            "{\"id\":\"ok\",\"name\":\"x\",\"version\":\"1.0\",\"type\":\"exe\",\"main\":\"..\\\\x.exe\"}",
            "{\"id\":\"ok\",\"name\":\"x\",\"version\":\"1.0\",\"type\":\"exe\",\"main\":\"x.dll\"}",
            "{\"id\":\"ok\",\"name\":\"x\",\"version\":\"1.0\",\"type\":\"exe\",\"main\":\"x.exe\",\"download\":{\"url\":\"http://example.com/x.zip\",\"sha256\":\"00\"}}",
            "{\"id\":\"data\",\"name\":\"x\",\"version\":\"1.0\",\"type\":\"exe\",\"main\":\"x.exe\"}",
            "[1,2]", "not json" })
            log.Check(PluginInfo.Parse(bad, out err) == null && err != null, "plugin.json: refuses " + bad + " (" + err + ")");
        var later = PluginInfo.Parse(Manifest("later", "exe", ",\"minApp\":\"99.0\""), out err);
        log.Check(later != null && later.Blocker(VersionText) == "99.0", "plugin.json: one for a newer SysWidget is recognised");
        var v110 = PluginInfo.Parse(Manifest("ver", "exe", "").Replace("1.0.0", "1.10.0"), out err);
        var v19 = PluginInfo.Parse(Manifest("ver", "exe", "").Replace("1.0.0", "1.9"), out err);
        log.Check(v110 != null && v19 != null && v110.NewerThan(v19) && !v19.NewerThan(v110), "versions compare as numbers (1.10.0 > 1.9)");

        uint mo, vk;
        log.Check(PluginManager.ParseShortcut("Ctrl+Alt+T", out mo, out vk) && mo == 3 && vk == 'T', "shortcut Ctrl+Alt+T");
        log.Check(PluginManager.ParseShortcut("shift+win+f5", out mo, out vk) && mo == 12 && vk == 0x74, "shortcut Shift+Win+F5");
        log.Check(PluginManager.ParseShortcut("F9", out mo, out vk) && !PluginManager.ParseShortcut("T", out mo, out vk) && !PluginManager.ParseShortcut("Ctrl+", out mo, out vk) &&
                  !PluginManager.ParseShortcut("Ctrl+A+B", out mo, out vk) && !PluginManager.ParseShortcut("Ctrl+Banana", out mo, out vk) && !PluginManager.ParseShortcut("", out mo, out vk), "shortcut rules");
        log.Check(PluginManager.FormatShortcut("alt+ctrl+t") == "Ctrl+Alt+T" && PluginManager.FormatShortcut("ctrl+pgup") == "Ctrl+PageUp" && PluginManager.FormatShortcut("win+1") == "Win+1" &&
                  PluginManager.FormatShortcut("nonsense") == "", "shortcuts are written the same way: " + PluginManager.FormatShortcut("ctrl+pgup"));

        string sha = new string('a', 64), dl = ",\"download\":{\"url\":\"https://example.com/p.zip\",\"sha256\":\"" + sha + "\"}";
        var cat = PluginManager.ParseCatalog("{\"plugins\":[" + Manifest("alpha", "exe", dl) + "," + Manifest("Broken", "exe", dl) + "," + Manifest("alpha", "dll", dl) + "," +
                                             Manifest("beta", "dll", dl) + "," + Manifest("nodownload", "exe", "") + "," + Manifest("future", "exe", dl + ",\"minApp\":\"99.0\"") + "]}", out err);
        log.Check(cat != null && cat.Count == 3 && cat.Find(x => x.Id == "alpha").Type == "exe", "catalog: good entries only, the first of a duplicate (" + (cat == null ? err : cat.Count.ToString(CultureInfo.InvariantCulture)) + ")");
        log.Check(PluginManager.ParseCatalog("{}", out err) == null && PluginManager.ParseCatalog("<html>", out err) == null, "catalog: refuses a file that isn't one");

        var saved = plugins; bool oldMini = miniPref; int oldDir = miniDir;
        string root = Path.Combine(Path.GetTempPath(), "SysWidget-selftest-" + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture));
        try
        {
            plugins = new PluginManager(this, root);
            // ---- a DLL plugin at work
            var p = new Plugin(plugins, PluginInfo.Parse("{\"id\":\"selftest\",\"name\":\"Self-test\",\"version\":\"1.0.0\",\"type\":\"dll\",\"main\":\"SelfTest.dll\"}", out err), Path.Combine(root, "selftest"));
            var tp = new TestPlugin(); p.TestInstance = tp;
            plugins.Installed.Add(p);
            p.Start();
            string load = PluginManager.SectionId("selftest", "load"), bar = PluginManager.SectionId("selftest", "bar");
            var secs = new List<string>(Sections());
            log.Check(p.Running && p.Error == null, "plugin: runs (" + p.Error + ")");
            log.Check(secs.Contains(load) && secs.Contains(bar), "plugin: its stats are sections: " + string.Join(", ", secs));
            log.Check(IsShown(load, false) && IsShown(load, true), "plugin: a new stat shows in the panel and in mini mode");
            log.Check(Title(load) == "Self-test \u00B7 TST", "plugin: the stat's title: " + Title(load));
            log.Check(string.Join(",", Array.ConvertAll(DetailsOf(load), d => d[0])) == "info,graph" && string.Join(",", Array.ConvertAll(DetailsOf(bar), d => d[0])) == "bar", "plugin: details follow what the stat has");
            log.Check(ColorOf(bar).ToArgb() == Color.FromArgb(0xFF, 0x8A, 0x65).ToArgb(), "plugin: the stat's colour comes from the plugin");
            for (int i = 0; i < 5; i++) Sample();
            log.Check(plugins.Stat(load).History.Count >= 5, "plugin: its graph fills as the widget samples");
            miniPref = false; Relayout(); CheckLayout(log, "plugin full", null);
            log.Check(sectionRects.ContainsKey(load) && sectionRects.ContainsKey(bar), "plugin: drawn in the panel");
            miniPref = true; miniDir = 2; Relayout(); CheckLayout(log, "plugin column", null);
            log.Check(sectionRects.ContainsKey(load), "plugin: drawn in the column");
            miniDir = 1; Relayout(); CheckLayout(log, "plugin row", null);
            log.Check(sectionRects.ContainsKey(load), "plugin: drawn in the row");
            foreach (var id in new[] { load, bar })
            {
                textLog = new List<KeyValuePair<string, RectangleF>>();
                using (var b = new Bitmap(1, 1)) using (var g = Graphics.FromImage(b))
                {
                    int cw = (int)Math.Round(300 * s); float ch = DrawCard(g, id, cw); var tl = textLog; textLog = null;
                    CheckTexts(log, "plugin card " + id, tl, cw, ch);
                    log.Check(ch > 30 * s, "plugin: the card for " + id + " has content");
                }
            }
            int w0 = W;
            tp.Host.SetStat("load", new Stat("TST", "12345%") { Value2 = "3.1 GHz", Text = "a test plugin", Graph = 50, GraphMax = 100 });
            int w1 = W;
            tp.Host.SetStat("load", new Stat("TST", "1%") { Value2 = "3.1 GHz", Text = "a test plugin", Graph = 1, GraphMax = 100 });
            log.Check(w1 > w0 && W == w1, "plugin: the row grows for a wider value and keeps its width when it shrinks (" + w0 + ", " + w1 + ", " + W + ")");
            tp.Host.SetStat("load", new Stat("TST", "1%") { Graph = 1 });
            log.Check(string.Join(",", Array.ConvertAll(DetailsOf(load), d => d[0])) == "graph", "plugin: details change with the stat");

            FillPluginMenu(); FillPluginMenu();
            var items = PluginMenuTexts();
            log.Check(items.Count == 2 && items[0] == "Do the test thing", "plugin: menu items, once: " + string.Join(", ", items));
            foreach (ToolStripItem it in menu.Items) if (it.Text == "Do the test thing") it.PerformClick();
            log.Check(tp.Clicks == 1, "plugin: a menu item calls the plugin");
            foreach (ToolStripItem it in menu.Items) if (it.Text == "Throws") it.PerformClick();
            log.Check(p.Running && p.Error != null && p.Error.Contains("boom"), "plugin: its exception is caught and shown, the widget goes on: " + p.Error);
            p.Error = null;

            var hk = p.Hotkeys.Find(h => h.Key == "key");
            log.Check(hk != null && hk.Shortcut == "Ctrl+Alt+Shift+F12" && !hk.Failed && hk.Id < 0, "plugin: its shortcut is listed (the test doesn't take keys from your widget)");
            if (hk != null)
            {
                p.Call(hk.Pressed, hk.Title); log.Check(tp.KeyPresses == 1, "plugin: a shortcut calls the plugin");
                p.SetShortcut(hk, "ctrl+alt+y"); log.Check(hk.Shortcut == "Ctrl+Alt+Y" && p.GetSetting("hotkey.key") == "Ctrl+Alt+Y", "plugin: a shortcut can be changed");
                p.SetShortcut(hk, ""); log.Check(hk.Shortcut == "", "plugin: a shortcut can be turned off");
            }
            log.Check(p.GetSetting("on") == "1" && p.GetSetting("pick") == "two" && p.GetSetting("name") == "hello" && p.GetSetting("nope") == null, "plugin: options start at their defaults");
            p.SetSetting("pick", "three");
            log.Check(p.GetSetting("pick") == "three" && tp.LastKey == "pick" && tp.LastValue == "three", "plugin: changing an option tells the plugin");

            plugins.Catalog = cat;
            using (var sw = new SettingsWindow(this, dpi))
            {
                int h0 = sw.TestTabHeight(0); sw.TestOpenPlugin("selftest"); int h5 = sw.TestTabHeight(5); sw.TestPaint();
                plugins.CatalogError = "test"; sw.TestPaint(); plugins.CatalogError = null; plugins.LastError = "test"; sw.TestPaint(); plugins.LastError = null;
                log.Check(h5 == h0, "settings: the Plugins tab keeps the window's height (it scrolls) " + h0 + "/" + h5);
            }

            plugins.SetEnabled(p, false);
            log.Check(tp.Stops == 1 && !p.Running && !new List<string>(Sections()).Contains(load) && p.Menu.Count == 0 && p.Hotkeys.Count == 0, "plugin: turned off, Stop is called and its stats, menu items and shortcut go");
            FillPluginMenu();
            log.Check(PluginMenuTexts().Count == 0, "plugin: no menu items while it's off");
            log.Check(order.Contains(load), "plugin: while it's off, its stats keep their place");
            plugins.Installed.Remove(p); ForgetPluginSections("selftest");
            log.Check(!order.Contains(load) && !known.Contains(load), "plugin: removing it forgets its stats");

            // ---- a program plugin's messages
            var p2 = new Plugin(plugins, PluginInfo.Parse(Manifest("proto", "exe", ""), out err), Path.Combine(root, "proto"));
            plugins.Installed.Add(p2); p2.TestRun();
            var exeP = new ExePlugin(p2, "proto.exe"); p2.exe = exeP;
            exeP.Handle("{\"op\":\"stat\",\"key\":\"t\",\"label\":\"TMP\",\"value\":\"21\u00B0C\",\"graph\":21.5,\"bar\":0.5,\"color\":\"#123456\"}");
            exeP.Handle("{\"op\":\"menu\",\"key\":\"m\",\"text\":\"From a program\"}");
            exeP.Handle("{\"op\":\"hotkey\",\"key\":\"h\",\"title\":\"Key\",\"shortcut\":\"Ctrl+Alt+H\"}");
            exeP.Handle("{\"op\":\"toggle\",\"key\":\"a\",\"title\":\"A\",\"value\":true}");
            exeP.Handle("{\"op\":\"choice\",\"key\":\"b\",\"title\":\"B\",\"options\":[\"x\",\"y\"],\"value\":\"y\"}");
            exeP.Handle("{\"op\":\"text\",\"key\":\"c\",\"title\":\"C\",\"value\":\"hi\"}");
            exeP.Handle("not json"); exeP.Handle("{\"op\":\"stat\",\"key\":\"Bad Key\"}"); exeP.Handle("{\"op\":\"dance\"}"); exeP.Handle("{\"op\":\"hotkey\",\"key\":\"x\",\"shortcut\":\"Banana\"}");
            var pst = plugins.Stat(PluginManager.SectionId("proto", "t"));
            log.Check(pst != null && pst.S.Value == "21\u00B0C" && pst.S.Graph == 21.5 && pst.S.Bar == 0.5 && ColorOf(pst.Id).ToArgb() == Color.FromArgb(0x12, 0x34, 0x56).ToArgb(), "protocol: a stat");
            log.Check(p2.Menu.Count == 1 && p2.Hotkeys.Count == 1 && p2.GetSetting("a") == "1" && p2.GetSetting("b") == "y" && p2.GetSetting("c") == "hi", "protocol: menu item, shortcut and options");
            log.Check(p2.Running && p2.Error == null && File.Exists(Path.Combine(p2.DataFolder, "log.txt")), "protocol: mistakes go to the plugin's log and it keeps running");
            p2.Stop(); plugins.Installed.Remove(p2); ForgetPluginSections("proto");

            // ---- installing from a zip (plugin.json in a folder inside it), again (an update), removing
            string zip = Path.Combine(root, "z.zip");
            using (var za = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var wr = new StreamWriter(za.CreateEntry("zplug/plugin.json").Open())) wr.Write(Manifest("zplug", "exe", ""));
                using (var wr = new StreamWriter(za.CreateEntry("zplug/zplug.exe").Open())) wr.Write("not really a program");
            }
            plugins.InstallFile(zip);
            var zp = plugins.Find("zplug");
            log.Check(zp != null && File.Exists(Path.Combine(Path.Combine(root, "zplug"), "plugin.json")) && plugins.LastError == null && plugins.Busy == null, "install: from a zip (" + plugins.LastError + ")");
            plugins.InstallFile(zip);
            log.Check(plugins.Installed.FindAll(x => x.Info.Id == "zplug").Count == 1 && plugins.LastError == null, "install: again replaces it");
            if (zp != null) plugins.Remove(plugins.Find("zplug"));
            log.Check(plugins.Find("zplug") == null && !Directory.Exists(Path.Combine(root, "zplug")), "install: remove takes its folder away");
            string badZip = Path.Combine(root, "bad.zip");
            using (var za = System.IO.Compression.ZipFile.Open(badZip, System.IO.Compression.ZipArchiveMode.Create))
                using (var wr = new StreamWriter(za.CreateEntry("readme.txt").Open())) wr.Write("no plugin here");
            plugins.InstallFile(badZip);
            log.Check(plugins.LastError != null && plugins.Busy == null && plugins.Installed.Count == 0, "install: a zip without plugin.json is refused: " + plugins.LastError);
            plugins.LastError = null;

            // ---- what's in the folder at start
            foreach (var d in new[] { "good", "wrong" }) Directory.CreateDirectory(Path.Combine(root, d));
            File.WriteAllText(Path.Combine(Path.Combine(root, "good"), "plugin.json"), Manifest("good", "exe", ""));
            File.WriteAllText(Path.Combine(Path.Combine(root, "good"), "good.exe"), "x");
            File.WriteAllText(Path.Combine(Path.Combine(root, "wrong"), "plugin.json"), Manifest("other", "exe", ""));
            plugins.LoadInstalled();
            log.Check(plugins.Find("good") != null && plugins.LoadErrors.ContainsKey("wrong") && plugins.Installed.Count == 1, "start: installed plugins load, a misnamed folder is reported");
        }
        catch (Exception ex) { log.Check(false, "plugins: " + ex); }
        finally
        {
            plugins = saved; miniPref = oldMini; miniDir = oldDir; Relayout();
            try { Directory.Delete(root, true); } catch { }
        }
        log.Line("");
    }

    // ---- settings window: every tab, height and drawing time
    void TestSettingsWindow(TestLog log)
    {
        log.Line("== Settings window");
        var wa = Screen.FromRectangle(Body).WorkingArea;
        using (var sw = new SettingsWindow(this, dpi))
        {
            var heights = new List<string>(); var times = new List<double>();
            for (int t = 0; t < 6; t++)
            {
                var clock = Stopwatch.StartNew();
                int h = sw.TestTabHeight(t); sw.TestPaint();
                times.Add(Ms(clock));
                heights.Add(h.ToString(CultureInfo.InvariantCulture));
                if (h + 40 > wa.Height) log.Warn("settings tab " + t + " is taller than the screen (" + h + " px)");
            }
            log.Line("Tab heights: " + string.Join(", ", heights) + " px; first pass: " + Stats(times));
            var per = new List<string>(); times.Clear();
            for (int t = 0; t < 6; t++)
            {
                var c1 = Stopwatch.StartNew(); sw.TestTabHeight(t); double m1 = Ms(c1);
                c1.Restart(); sw.TestPaint(); double m2 = Ms(c1);
                times.Add(m1 + m2); per.Add(t + ": " + m1.ToString("0.0", CultureInfo.InvariantCulture) + "+" + m2.ToString("0.0", CultureInfo.InvariantCulture));
            }
            log.Line("Switching a tab (measure+paint ms): " + string.Join(", ", per) + "; " + Stats(times));
            if (Max(times) > 40) log.Warn("settings: switching a tab takes over 40 ms");
            // Where it opens: never under the widget when there's room beside, below or above it.
            var sz = new Size(sw.Width, sw.Height); int bw = (int)Math.Round(700 * dpi), bh = (int)Math.Round(40 * dpi), fw = (int)Math.Round(260 * dpi), fh = (int)Math.Round(420 * dpi);
            var spots = new Dictionary<string, Rectangle>
            {
                { "row at the top centre", new Rectangle(wa.Left + (wa.Width - bw) / 2, wa.Top, bw, bh) },
                { "full-width row at the top", new Rectangle(wa.Left, wa.Top, wa.Width, bh) },
                { "full-width row at the bottom", new Rectangle(wa.Left, wa.Bottom - bh, wa.Width, bh) },
                { "panel top left", new Rectangle(wa.Left, wa.Top, fw, fh) },
                { "panel top right", new Rectangle(wa.Right - fw, wa.Top, fw, fh) },
                { "panel in the middle", new Rectangle(wa.Left + (wa.Width - fw) / 2, wa.Top + (wa.Height - fh) / 2, fw, fh) },
                { "column on the left", new Rectangle(wa.Left, wa.Top + 100, (int)Math.Round(60 * dpi), wa.Height - 200) },
            };
            foreach (var kv in spots)
            {
                var p = SettingsSpot(sz, kv.Value, wa); var r = new Rectangle(p, sz);
                bool room = wa.Width - kv.Value.Width >= sz.Width || wa.Height - kv.Value.Height >= sz.Height;
                log.Check(wa.Contains(r), "settings next to a " + kv.Key + ": on screen (" + r + ")");
                log.Check(!room || !r.IntersectsWith(kv.Value), "settings next to a " + kv.Key + ": not under the widget (" + r + " vs " + kv.Value + ")");
            }
            bool same = true; foreach (var hh in heights) if (hh != heights[0]) same = false;
            log.Check(same, "settings: every tab has the same height, so switching tabs doesn't resize the window");
        }
        log.Line("");
    }

    // ---- every language: full, row, column, cards, settings, tips (no errors, texts inside and apart)
    void TestLanguages(TestLog log)
    {
        log.Line("== Languages");
        string old = langChoice; bool oldMini = miniPref; int oldDir = miniDir;
        var codes = Lang.Available(); codes.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (var code in codes)
        {
            int before = log.Fails;
            try
            {
                langChoice = code; ApplyLanguage();
                miniPref = false; Relayout(); CheckLayout(log, code + " full", null);
                miniPref = true; miniDir = 1; Relayout(); CheckLayout(log, code + " row", null);
                miniDir = 2; Relayout(); CheckLayout(log, code + " column", null);
                foreach (var id in Sections())
                {
                    textLog = new List<KeyValuePair<string, RectangleF>>();
                    using (var b = new Bitmap(1, 1)) using (var g = Graphics.FromImage(b))
                    { int cw = (int)Math.Round(300 * s); float ch = DrawCard(g, id, cw); var tl = textLog; textLog = null; CheckTexts(log, code + " card " + id, tl, cw, ch); }
                }
                using (var sw = new SettingsWindow(this, dpi)) for (int t = 0; t < 6; t++) { sw.TestTabHeight(t); sw.TestPaint(); }
                using (var tw = new TipsWindow(dpi)) log.Check(tw.Height < Screen.FromRectangle(Body).WorkingArea.Height, code + ": How to use fits on screen");
            }
            catch (Exception ex) { textLog = null; log.Check(false, code + ": " + ex.GetType().Name + ": " + ex.Message); }
            log.Line(code + (log.Fails == before ? ": ok" : ": " + (log.Fails - before) + " problem(s)"));
        }
        langChoice = old; ApplyLanguage(); miniPref = oldMini; miniDir = oldDir; Relayout();
        log.Line("");
    }
}
