// SysWidget - plugins (author: Dimokat).
// A plugin adds stats to the widget, items to its menu, keyboard shortcuts and options of its own.
// It's a folder with a plugin.json and one of:
//   - a .NET DLL that SysWidget loads ("type": "dll"); its class implements SysWidget.Plugins.IPlugin;
//   - a program in any language that SysWidget starts ("type": "exe") and talks to with one JSON object
//     per line over the program's standard input and output (the same calls, see ExePlugin below).
// The list of plugins is the SysWidget/syswidget-plugins repository (index.json). Nothing is downloaded
// unless you open the Plugins tab in Settings or install something; plugins run only while turned on.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using SysWidget.Plugins;

namespace SysWidget.Plugins
{
    /// <summary>What a DLL plugin implements (a public class with a parameterless constructor).</summary>
    public interface IPlugin
    {
        /// <summary>Called on SysWidget's UI thread when the plugin is turned on. Add stats, menu items, shortcuts and options here.</summary>
        void Start(IPluginHost host);
        /// <summary>Called when the plugin is turned off, updated or removed, and when SysWidget exits. Stop your timers and threads.</summary>
        void Stop();
    }

    /// <summary>What SysWidget offers a plugin. Every method can be called from any thread.</summary>
    public interface IPluginHost
    {
        /// <summary>The plugin's id from plugin.json.</summary>
        string PluginId { get; }
        /// <summary>SysWidget's version, e.g. "1.7.0".</summary>
        string AppVersion { get; }
        /// <summary>The language SysWidget shows, e.g. "en", "uk", "pt-BR".</summary>
        string Language { get; }
        /// <summary>A folder for the plugin's own files. It's kept when the plugin is updated, and removed with it.</summary>
        string DataFolder { get; }

        /// <summary>Adds or updates a stat. Key: 1-32 of a-z, 0-9, - and _. It shows like CPU or RAM: in the panel,
        /// the mini row and column and their cards; the user can hide it, move it and change its colour.</summary>
        void SetStat(string key, Stat stat);
        void RemoveStat(string key);

        /// <summary>Adds (or renames) an item in the widget's right-click menu.</summary>
        void AddMenuItem(string key, string text, Action click);
        void RemoveMenuItem(string key);

        /// <summary>A keyboard shortcut that works in every app, e.g. "Ctrl+Alt+T". The user can change it or turn it off.</summary>
        void AddHotkey(string key, string title, string shortcut, Action pressed);

        /// <summary>Options in Settings > Plugins. Their values are kept for you; read them with GetSetting.</summary>
        void AddToggle(string key, string title, bool value);
        void AddChoice(string key, string title, string[] options, string value);
        void AddText(string key, string title, string value);
        /// <summary>A toggle reads "1" or "0", a choice reads the chosen option, text reads the text.</summary>
        string GetSetting(string key);
        /// <summary>The user changed an option: (key, new value). Raised on the UI thread.</summary>
        event Action<string, string> SettingChanged;

        /// <summary>A notification from SysWidget's tray icon.</summary>
        void Notify(string title, string text);
        /// <summary>Writes a line to log.txt in DataFolder (and Settings shows the last error).</summary>
        void Log(string text);
        /// <summary>Runs an action on SysWidget's UI thread (needed to show your own windows).</summary>
        void RunOnUi(Action action);
    }

    /// <summary>One stat, drawn like the built-in ones: "LABEL  value  value2", an optional line of text,
    /// and an optional progress bar or graph.</summary>
    public sealed class Stat
    {
        /// <summary>Short label, e.g. "UP" (the plugin's name if empty).</summary>
        public string Label;
        public string Value;
        /// <summary>An optional second value, shown dimmer to the right of the first.</summary>
        public string Value2;
        /// <summary>An optional line under the label (in the panel and the card).</summary>
        public string Text;
        /// <summary>"#RRGGBB"; the user can still pick another colour.</summary>
        public string Color;
        /// <summary>A number to draw as a graph over time (NaN = no graph).</summary>
        public double Graph = double.NaN;
        /// <summary>The graph's top (0 = the highest value shown).</summary>
        public double GraphMax;
        /// <summary>0..1 for a progress bar (NaN = no bar).</summary>
        public double Bar = double.NaN;
        /// <summary>An optional built-in icon for the mini row and column: "mouse", "keyboard" or "headset"
        /// (otherwise the plugin's icon.png, or a puzzle piece).</summary>
        public string Icon;

        public Stat() { }
        public Stat(string label, string value) { Label = label; Value = value; }
        internal Stat Copy() { return (Stat)MemberwiseClone(); }
    }
}

// ---------------------------------------------------------------------- plugin.json
// In a plugin's zip (what it is and how to start it) and in the catalog (plus where to download it).
sealed class PluginInfo
{
    public string Id, Name, Version, Description, Author, Type, Main, Class, MinApp, Homepage, License, Url, Sha256;
    public int Api = 1;

    public static PluginInfo Parse(string json, out string error)
    {
        Dictionary<string, object> d = null;
        try { d = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>; }
        catch (Exception ex) { error = ex.Message; return null; }
        if (d == null) { error = "not a JSON object"; return null; }
        return From(d, out error);
    }

    public static PluginInfo From(Dictionary<string, object> d, out string error)
    {
        var p = new PluginInfo
        {
            Id = S(d, "id"), Name = S(d, "name"), Version = S(d, "version"), Description = S(d, "description") ?? "", Author = S(d, "author") ?? "",
            Type = (S(d, "type") ?? "").ToLowerInvariant(), Main = S(d, "main"), Class = S(d, "class"), MinApp = S(d, "minApp"),
            Homepage = S(d, "homepage"), License = S(d, "license")
        };
        object o;
        if (d.TryGetValue("download", out o) && o is Dictionary<string, object>)
        {
            var dl = (Dictionary<string, object>)o;
            p.Url = S(dl, "url"); p.Sha256 = (S(dl, "sha256") ?? "").ToLowerInvariant();
        }
        if (d.TryGetValue("api", out o) && o != null) { int a; if (int.TryParse(Convert.ToString(o, CultureInfo.InvariantCulture), out a)) p.Api = a; }
        error = p.Problem();
        return error == null ? p : null;
    }

    static string S(Dictionary<string, object> d, string k)
    {
        object v; if (!d.TryGetValue(k, out v) || v == null) return null;
        string s = Convert.ToString(v, CultureInfo.InvariantCulture).Trim();
        return s == "" ? null : s;
    }

    string Problem()
    {
        if (!ValidId(Id)) return "\"id\" must be 2-40 characters: a-z, 0-9 and -";
        if (string.IsNullOrEmpty(Name)) return "\"name\" is missing";
        if (ParseVersion(Version) == null) return "\"version\" must look like 1.0.0";
        if (Type != "dll" && Type != "exe") return "\"type\" must be \"dll\" or \"exe\"";
        if (string.IsNullOrEmpty(Main) || Main.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !Main.EndsWith("." + Type, StringComparison.OrdinalIgnoreCase))
            return "\"main\" must be the ." + Type + " file's name";
        if (MinApp != null && ParseVersion(MinApp) == null) return "\"minApp\" must look like 1.7.0";
        if (Url != null && !Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return "\"download.url\" must be https";
        if (Url != null && !Regex.IsMatch(Sha256 ?? "", "^[0-9a-f]{64}$")) return "\"download.sha256\" must be the zip's SHA-256";
        return null;
    }

    public static bool ValidId(string id) { return id != null && id != "data" && Regex.IsMatch(id, "^[a-z0-9][a-z0-9-]{1,39}$"); }

    public static Version ParseVersion(string v)
    {
        Version r;
        if (v == null || !Regex.IsMatch(v, @"^\d+(\.\d+){1,3}$") || !System.Version.TryParse(v, out r)) return null;
        return new Version(r.Major, r.Minor, Math.Max(0, r.Build), Math.Max(0, r.Revision));
    }

    /// <summary>Why this SysWidget can't run it (null = it can).</summary>
    public string Blocker(string appVersion)
    {
        if (Api > PluginManager.ApiVersion || (MinApp != null && ParseVersion(MinApp) > ParseVersion(appVersion))) return MinApp ?? "?";
        return null;
    }

    public bool NewerThan(PluginInfo other) { return other == null || ParseVersion(Version) > ParseVersion(other.Version); }
}

// ---------------------------------------------------------------------- what plugins add
sealed class PluginStat
{
    public Plugin Owner; public string Key, Id; public Stat S;
    public Ring History = new Ring(60);
    public string Wide1 = "", Wide2 = ""; // the widest values so far (digits as 8), so the mini row doesn't jitter
    public bool HasGraph { get { return !double.IsNaN(S.Graph); } }
    public bool HasBar { get { return !double.IsNaN(S.Bar); } }
    public string Label { get { return string.IsNullOrEmpty(S.Label) ? Owner.Info.Name : S.Label; } }
    public string Shape { get { return Label + "|" + (S.Value2 != null) + (string.IsNullOrEmpty(S.Text) ? "" : "t") + (HasBar ? "b" : "") + (HasGraph ? "g" : "") + "|" + Wide1 + "|" + Wide2; } }
}

sealed class PluginMenuItem { public string Key, Text; public Action Click; }
sealed class PluginHotkey { public Plugin Owner; public string Key, Title, Default, Shortcut; public Action Pressed; public int Id = -1; public bool Failed; }
sealed class PluginSetting { public int Kind; public string Key, Title, Default; public string[] Options; } // Kind: 0 toggle, 1 choice, 2 text

// ---------------------------------------------------------------------- one installed plugin
sealed class Plugin : IPluginHost
{
    readonly PluginManager m;
    public readonly PluginInfo Info;
    public readonly string Dir;
    public string Error;
    public bool Running;
    public Bitmap Icon;
    public readonly List<PluginMenuItem> Menu = new List<PluginMenuItem>();
    public readonly List<PluginHotkey> Hotkeys = new List<PluginHotkey>();
    public readonly List<PluginSetting> Settings = new List<PluginSetting>();
    readonly Dictionary<string, string> values = new Dictionary<string, string>(), defaults = new Dictionary<string, string>();
    readonly object gate = new object();
    readonly Dictionary<string, Stat> pending = new Dictionary<string, Stat>(); bool flushQueued;
    IPlugin dll; internal ExePlugin exe;
    internal IPlugin TestInstance; // the self-test's plugin, instead of loading a DLL
    internal void TestRun() { Running = true; }
    public event Action<string, string> SettingChanged;

    public Plugin(PluginManager manager, PluginInfo info, string dir)
    {
        m = manager; Info = info; Dir = dir;
        string icon = Path.Combine(dir, "icon.png");
        try { if (File.Exists(icon)) using (var ms = new MemoryStream(File.ReadAllBytes(icon))) using (var img = Image.FromStream(ms)) Icon = new Bitmap(img); } catch { }
        LoadValues();
    }

    public string PluginId { get { return Info.Id; } }
    public string AppVersion { get { return WidgetForm.AppVersionText; } }
    public string Language { get { return Lang.Code; } }
    public string DataFolder
    {
        get { string d = Path.Combine(Path.Combine(m.Root, "data"), Info.Id); try { Directory.CreateDirectory(d); } catch { } return d; }
    }

    // ---- turning on and off (UI thread)
    public void Start()
    {
        if (Running) return;
        Error = null; Running = true;
        try
        {
            if (Info.Type == "dll") { dll = TestInstance ?? m.CreateDll(this); dll.Start(this); }
            else { exe = new ExePlugin(this, Path.Combine(Dir, Info.Main)); exe.Start(); }
        }
        catch (Exception ex) { Fail(ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex); }
    }

    public void Stop()
    {
        bool was = Running; Running = false;
        if (was)
        {
            try { if (dll != null) dll.Stop(); } catch (Exception ex) { Log("Stop: " + ex); }
            if (exe != null) exe.Stop();
        }
        dll = null; exe = null;
        lock (gate) pending.Clear();
        m.RemoveStats(this); Menu.Clear(); m.UnregisterHotkeys(this); Hotkeys.Clear(); Settings.Clear();
        lock (gate) defaults.Clear();
        SettingChanged = null;
        m.Changed();
    }

    public void Fail(Exception ex) { Fail(ex.GetType().Name == "Exception" ? ex.Message : ex.GetType().Name + ": " + ex.Message, ex.ToString()); }
    public void Fail(string why, string detail)
    {
        Log("Stopped: " + (detail ?? why));
        Stop();
        Error = why;
        m.Changed();
    }

    // Runs plugin code from SysWidget (a click, a shortcut); a problem is written down instead of crashing the widget.
    public void Call(Action a, string what)
    {
        if (a == null || !Running) return;
        try { a(); }
        catch (Exception ex) { Error = what + ": " + ex.Message; Log(what + ": " + ex); m.Changed(); }
    }

    static readonly Regex KeyRx = new Regex("^[a-z0-9][a-z0-9_-]{0,31}$");
    static void CheckKey(string key) { if (key == null || !KeyRx.IsMatch(key)) throw new ArgumentException("A key must be 1-32 characters: a-z, 0-9, - and _ (got \"" + key + "\")"); }

    // ---- IPluginHost
    public void SetStat(string key, Stat stat)
    {
        CheckKey(key);
        if (stat == null) { RemoveStat(key); return; }
        var copy = stat.Copy();
        lock (gate)
        {
            pending[key] = copy;
            if (flushQueued) return;
            flushQueued = true;
        }
        m.Ui(Flush); // many updates in a row become one
    }

    void Flush()
    {
        Dictionary<string, Stat> batch;
        lock (gate) { batch = new Dictionary<string, Stat>(pending); pending.Clear(); flushQueued = false; }
        if (!Running) return;
        foreach (var kv in batch) m.PutStat(this, kv.Key, kv.Value);
    }

    public void RemoveStat(string key)
    {
        CheckKey(key);
        lock (gate) pending.Remove(key);
        m.Ui(() => { if (Running) m.RemoveStat(this, key); });
    }

    public void AddMenuItem(string key, string text, Action click)
    {
        CheckKey(key);
        m.Ui(() =>
        {
            if (!Running) return;
            var it = Menu.Find(x => x.Key == key);
            if (it == null) { it = new PluginMenuItem { Key = key }; Menu.Add(it); }
            it.Text = string.IsNullOrEmpty(text) ? key : text; it.Click = click;
        });
    }

    public void RemoveMenuItem(string key) { m.Ui(() => Menu.RemoveAll(x => x.Key == key)); }

    public void AddHotkey(string key, string title, string shortcut, Action pressed)
    {
        CheckKey(key);
        uint mods, vk;
        if (!string.IsNullOrEmpty(shortcut) && !PluginManager.ParseShortcut(shortcut, out mods, out vk)) throw new ArgumentException("Not a shortcut: \"" + shortcut + "\" (try Ctrl+Alt+T)");
        m.Ui(() =>
        {
            if (!Running) return;
            var h = Hotkeys.Find(x => x.Key == key);
            if (h != null) m.UnregisterHotkey(h); else { h = new PluginHotkey { Owner = this, Key = key }; Hotkeys.Add(h); }
            h.Title = string.IsNullOrEmpty(title) ? key : title; h.Default = PluginManager.FormatShortcut(shortcut ?? ""); h.Pressed = pressed;
            string saved; lock (gate) h.Shortcut = values.TryGetValue("hotkey." + key, out saved) ? saved : h.Default;
            m.RegisterHotkey(h);
            m.Changed();
        });
    }

    public void AddToggle(string key, string title, bool value) { AddSetting(new PluginSetting { Kind = 0, Key = key, Title = title, Default = value ? "1" : "0" }); }
    public void AddChoice(string key, string title, string[] options, string value)
    {
        if (options == null || options.Length == 0) throw new ArgumentException("A choice needs options");
        AddSetting(new PluginSetting { Kind = 1, Key = key, Title = title, Options = (string[])options.Clone(), Default = Array.IndexOf(options, value) >= 0 ? value : options[0] });
    }
    public void AddText(string key, string title, string value) { AddSetting(new PluginSetting { Kind = 2, Key = key, Title = title, Default = value ?? "" }); }

    void AddSetting(PluginSetting st)
    {
        CheckKey(st.Key);
        if (string.IsNullOrEmpty(st.Title)) st.Title = st.Key;
        lock (gate) defaults[st.Key] = st.Default;
        m.Ui(() =>
        {
            if (!Running) return;
            Settings.RemoveAll(x => x.Key == st.Key); Settings.Add(st);
            if (exe != null) exe.SendSetting(st.Key, GetSetting(st.Key)); // a program learns the current value right away
            m.Changed();
        });
    }

    public string GetSetting(string key)
    {
        lock (gate)
        {
            string v;
            if (values.TryGetValue(key, out v)) return v;
            return defaults.TryGetValue(key, out v) ? v : null;
        }
    }

    // From Settings (UI thread).
    public void SetSetting(string key, string value)
    {
        lock (gate) values[key] = value ?? "";
        SaveValues();
        if (exe != null) exe.SendSetting(key, value);
        var h = SettingChanged;
        if (h != null) Call(() => h(key, value), "Option " + key);
        m.Changed();
    }

    public void SetShortcut(PluginHotkey h, string shortcut)
    {
        m.UnregisterHotkey(h);
        h.Shortcut = PluginManager.FormatShortcut(shortcut);
        lock (gate) values["hotkey." + h.Key] = h.Shortcut;
        SaveValues();
        m.RegisterHotkey(h);
        m.Changed();
    }

    public void Notify(string title, string text) { m.Ui(() => m.W.PluginNotice(Info.Name + (string.IsNullOrEmpty(title) ? "" : ": " + title), text ?? "")); }

    public void Log(string text)
    {
        try
        {
            string f = Path.Combine(DataFolder, "log.txt");
            lock (gate)
            {
                var fi = new FileInfo(f);
                if (fi.Exists && fi.Length > 256 * 1024) { string old = Path.Combine(DataFolder, "log.old.txt"); File.Delete(old); File.Move(f, old); }
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + text + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch { }
    }

    public void RunOnUi(Action action) { m.Ui(() => Call(action, "RunOnUi")); }

    // ---- options kept in data\<id>\settings.ini
    void LoadValues()
    {
        try
        {
            string f = Path.Combine(Path.Combine(Path.Combine(m.Root, "data"), Info.Id), "settings.ini");
            if (!File.Exists(f)) return;
            foreach (var line in File.ReadAllLines(f, Encoding.UTF8))
            {
                int i = line.IndexOf('='); if (i <= 0) continue;
                values[line.Substring(0, i)] = line.Substring(i + 1).Replace("\\n", "\n").Replace("\\\\", "\\");
            }
        }
        catch { }
    }

    void SaveValues()
    {
        if (WidgetForm.selfTesting) return;
        try
        {
            var l = new List<string>();
            lock (gate) foreach (var kv in values) l.Add(kv.Key + "=" + kv.Value.Replace("\\", "\\\\").Replace("\r", "").Replace("\n", "\\n"));
            File.WriteAllLines(Path.Combine(DataFolder, "settings.ini"), l.ToArray(), new UTF8Encoding(false));
        }
        catch { }
    }
}

// ---------------------------------------------------------------------- a plugin that is a program
// SysWidget starts the program with "--syswidget" (working folder: the plugin's folder) and talks to it with
// one JSON object per line, UTF-8. The program writes to its standard output:
//   {"op":"stat","key":"k","label":"UP","value":"3h 12m","value2":"...","text":"...","color":"#4FC3F7","graph":12.5,"graphMax":100,"bar":0.4}
//   {"op":"removeStat","key":"k"}
//   {"op":"menu","key":"k","text":"Do something"}          {"op":"removeMenu","key":"k"}
//   {"op":"hotkey","key":"k","title":"Do something","shortcut":"Ctrl+Alt+T"}
//   {"op":"toggle","key":"k","title":"...","value":true}   {"op":"choice","key":"k","title":"...","options":["a","b"],"value":"a"}
//   {"op":"text","key":"k","title":"...","value":"..."}
//   {"op":"notify","title":"...","text":"..."}             {"op":"log","text":"..."}
// and reads from its standard input:
//   {"op":"hello","api":1,"app":"1.7.0","lang":"en","data":"C:\\...\\data\\id"}   first, once
//   {"op":"menu","key":"k"}  {"op":"hotkey","key":"k"}  {"op":"setting","key":"k","value":"..."}
//   {"op":"stop"}  then standard input closes: exit within 2 seconds (SysWidget ends the program after that).
// The program also ends when SysWidget does (it's in a job object), and should exit when its input closes.
sealed class ExePlugin
{
    readonly Plugin p; readonly string exe;
    Process proc; StreamWriter input; readonly object sendGate = new object(); volatile bool stopping;
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 1 << 20 };

    public ExePlugin(Plugin plugin, string path) { p = plugin; exe = path; }

    public void Start()
    {
        if (!File.Exists(exe)) throw new FileNotFoundException("Not found: " + Path.GetFileName(exe));
        var si = new ProcessStartInfo(exe, "--syswidget")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = p.Dir,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false)
        };
        si.EnvironmentVariables["SYSWIDGET_DATA"] = p.DataFolder;
        si.EnvironmentVariables["SYSWIDGET_LANG"] = Lang.Code;
        proc = new Process { StartInfo = si, EnableRaisingEvents = true };
        proc.Exited += delegate { if (!stopping) { int code = -1; try { code = proc.ExitCode; } catch { } PluginManager.UiStatic(() => { if (p.exe == this) p.Fail("the program stopped (exit code " + code + ")", null); }); } };
        proc.ErrorDataReceived += (o, e) => { if (e.Data != null && e.Data.Trim() != "") p.Log("stderr: " + e.Data); };
        proc.Start();
        PluginManager.AddToJob(proc);
        input = new StreamWriter(proc.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        proc.BeginErrorReadLine();
        var t = new Thread(ReadLoop) { IsBackground = true, Name = "plugin " + p.Info.Id };
        t.Start();
        Send(new Dictionary<string, object> { { "op", "hello" }, { "api", PluginManager.ApiVersion }, { "app", WidgetForm.AppVersionText }, { "lang", Lang.Code }, { "data", p.DataFolder } });
    }

    public void Stop()
    {
        stopping = true;
        try { Send(new Dictionary<string, object> { { "op", "stop" } }); } catch { }
        try { lock (sendGate) { if (input != null) input.Close(); input = null; } } catch { }
        try { if (proc != null && !proc.WaitForExit(2000)) proc.Kill(); } catch { }
        try { if (proc != null) { proc.WaitForExit(1000); proc.Dispose(); } } catch { }
        proc = null;
    }

    public void SendSetting(string key, string value) { Send(new Dictionary<string, object> { { "op", "setting" }, { "key", key }, { "value", value ?? "" } }); }

    void Send(Dictionary<string, object> msg)
    {
        lock (sendGate)
        {
            if (input == null) return;
            try { input.WriteLine(Json.Serialize(msg)); } catch { } // the program is gone: Exited says so
        }
    }

    void ReadLoop()
    {
        try
        {
            var outp = proc.StandardOutput; string line;
            while ((line = outp.ReadLine()) != null)
            {
                if (line.Length == 0 || line.Length > 64 * 1024) continue;
                Handle(line);
            }
        }
        catch { }
    }

    // One line from the program. Mistakes are logged, not fatal.
    internal void Handle(string line)
    {
        Dictionary<string, object> d;
        try { d = Json.DeserializeObject(line) as Dictionary<string, object>; }
        catch { p.Log("not JSON: " + (line.Length > 200 ? line.Substring(0, 200) : line)); return; }
        if (d == null) return;
        try
        {
            string op = Str(d, "op"), key = Str(d, "key");
            switch (op)
            {
                case "stat":
                    p.SetStat(key, new Stat
                    {
                        Label = Str(d, "label"), Value = Str(d, "value"), Value2 = Str(d, "value2"), Text = Str(d, "text"), Color = Str(d, "color"),
                        Graph = Num(d, "graph", double.NaN), GraphMax = Num(d, "graphMax", 0), Bar = Num(d, "bar", double.NaN), Icon = Str(d, "icon")
                    });
                    break;
                case "removeStat": p.RemoveStat(key); break;
                case "menu": { string k = key; p.AddMenuItem(k, Str(d, "text"), () => Send(new Dictionary<string, object> { { "op", "menu" }, { "key", k } })); break; }
                case "removeMenu": p.RemoveMenuItem(key); break;
                case "hotkey": { string k = key; p.AddHotkey(k, Str(d, "title"), Str(d, "shortcut"), () => Send(new Dictionary<string, object> { { "op", "hotkey" }, { "key", k } })); break; }
                case "toggle": p.AddToggle(key, Str(d, "title"), Str(d, "value") == "True" || Str(d, "value") == "1" || Str(d, "value") == "true"); break;
                case "choice":
                {
                    var opts = new List<string>(); object o;
                    if (d.TryGetValue("options", out o) && o is object[]) foreach (var x in (object[])o) if (x != null) opts.Add(Convert.ToString(x, CultureInfo.InvariantCulture));
                    p.AddChoice(key, Str(d, "title"), opts.ToArray(), Str(d, "value"));
                    break;
                }
                case "text": p.AddText(key, Str(d, "title"), Str(d, "value")); break;
                case "notify": p.Notify(Str(d, "title"), Str(d, "text")); break;
                case "log": p.Log(Str(d, "text")); break;
                default: p.Log("unknown op: " + op); break;
            }
        }
        catch (Exception ex) { p.Log(ex.Message + " in: " + (line.Length > 200 ? line.Substring(0, 200) : line)); }
    }

    static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null; }
    static double Num(Dictionary<string, object> d, string k, double def)
    {
        object v; if (!d.TryGetValue(k, out v) || v == null) return def;
        try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return def; }
    }
}

// ---------------------------------------------------------------------- all plugins
sealed class PluginManager
{
    public const int ApiVersion = 1;
    public const string CatalogUrl = "https://raw.githubusercontent.com/SysWidget/syswidget-plugins/main/index.json";
    public const string DocsUrl = "https://github.com/SysWidget/syswidget-plugins#readme";

    public readonly WidgetForm W;
    public readonly string Root;
    public readonly List<Plugin> Installed = new List<Plugin>();
    public readonly HashSet<string> Disabled = new HashSet<string>();
    public readonly Dictionary<string, PluginStat> Stats = new Dictionary<string, PluginStat>();
    public readonly Dictionary<string, string> LoadErrors = new Dictionary<string, string>(); // folder -> why it didn't load

    // the catalog
    public List<PluginInfo> Catalog; public string CatalogError; public bool CatalogLoading;
    public string Busy, LastError; // the plugin being installed; the last install's problem

    static PluginManager current;

    public PluginManager(WidgetForm w, string root) { W = w; Root = root; current = this; }

    // ---- threads: everything that touches plugins runs on the widget's UI thread
    public void Ui(Action a)
    {
        if (W.IsHandleCreated && W.InvokeRequired) { try { W.BeginInvoke(a); } catch { } }
        else a();
    }
    public static void UiStatic(Action a) { if (current != null) current.Ui(a); }

    public void Changed() { W.PluginUiChanged(); }

    // ---- installed plugins: <root>\<id>\plugin.json
    public void LoadInstalled()
    {
        Installed.Clear(); LoadErrors.Clear();
        CleanUp();
        if (!Directory.Exists(Root)) return;
        foreach (var dir in Directory.GetDirectories(Root))
        {
            string name = Path.GetFileName(dir);
            if (name == "data" || name.StartsWith(".")) continue;
            string error; var info = ReadInfo(dir, out error);
            if (info == null) { LoadErrors[name] = error; continue; }
            if (info.Id != name) { LoadErrors[name] = "its folder must be named like its id (" + info.Id + ")"; continue; }
            Installed.Add(new Plugin(this, info, dir));
        }
        Installed.Sort((a, b) => string.Compare(a.Info.Name, b.Info.Name, StringComparison.CurrentCultureIgnoreCase));
    }

    public static PluginInfo ReadInfo(string dir, out string error)
    {
        string f = Path.Combine(dir, "plugin.json");
        if (!File.Exists(f)) { error = "no plugin.json"; return null; }
        string json;
        try { json = File.ReadAllText(f, Encoding.UTF8); } catch (Exception ex) { error = ex.Message; return null; }
        var info = PluginInfo.Parse(json, out error);
        if (info != null && !File.Exists(Path.Combine(dir, info.Main))) { error = info.Main + " is missing"; return null; }
        return info;
    }

    public void StartEnabled()
    {
        foreach (var p in Installed)
            if (!Disabled.Contains(p.Info.Id) && p.Info.Blocker(WidgetForm.AppVersionText) == null) p.Start();
    }

    public void StopAll() { foreach (var p in Installed) p.Stop(); }

    public Plugin Find(string id) { return Installed.Find(p => p.Info.Id == id); }

    public void SetEnabled(Plugin p, bool on)
    {
        if (on) { Disabled.Remove(p.Info.Id); p.Start(); }
        else { Disabled.Add(p.Info.Id); p.Stop(); p.Error = null; }
        W.PluginSettingsChanged();
        Changed();
    }

    // ---- stats: shown as sections with ids "plugin:<plugin id>.<key>"
    public static string SectionId(string pluginId, string key) { return "plugin:" + pluginId + "." + key; }

    public void PutStat(Plugin p, string key, Stat st)
    {
        string id = SectionId(p.Info.Id, key);
        PluginStat ps; bool isNew = !Stats.TryGetValue(id, out ps);
        string before = isNew ? null : ps.Shape;
        if (isNew) { ps = new PluginStat { Owner = p, Key = key, Id = id, History = new Ring(W.HistoryCapacity) }; Stats[id] = ps; }
        ps.S = st;
        ps.Wide1 = Wider(ps.Wide1, st.Value); ps.Wide2 = Wider(ps.Wide2, st.Value2);
        if (isNew || ps.Shape != before) W.PluginSectionsChanged();
    }

    static string Wider(string old, string v)
    {
        if (v == null) return old;
        string t = Regex.Replace(v, "[0-9]", "8");
        return t.Length > old.Length ? t : old;
    }

    public void RemoveStat(Plugin p, string key)
    {
        if (Stats.Remove(SectionId(p.Info.Id, key))) W.PluginSectionsChanged();
    }

    public void RemoveStats(Plugin p)
    {
        var gone = new List<string>();
        foreach (var kv in Stats) if (kv.Value.Owner == p) gone.Add(kv.Key);
        foreach (var id in gone) Stats.Remove(id);
        if (gone.Count > 0) W.PluginSectionsChanged();
    }

    public PluginStat Stat(string id) { PluginStat ps; return id != null && Stats.TryGetValue(id, out ps) ? ps : null; }

    // Graphs advance with the widget's own sampling, like CPU and the others.
    public void Sample() { foreach (var ps in Stats.Values) if (ps.HasGraph) ps.History.Add((float)ps.S.Graph); }
    public void ResizeHistory(int cap) { foreach (var ps in Stats.Values) ps.History = ps.History.Resized(cap); }

    // ---- DLL plugins: loaded from a copy, so the installed files can be updated or removed while it runs
    bool resolverHooked;
    public IPlugin CreateDll(Plugin p)
    {
        if (!resolverHooked)
        {
            resolverHooked = true;
            AppDomain.CurrentDomain.AssemblyResolve += (o, e) =>
                new AssemblyName(e.Name).Name.Equals("SysWidget", StringComparison.OrdinalIgnoreCase) ? typeof(WidgetForm).Assembly : null;
        }
        string run = Path.Combine(RunDir, p.Info.Id + "-" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
        CopyDir(p.Dir, run);
        // A copy of SysWidget's API shipped by mistake would make the plugin's IPlugin a different type than ours.
        foreach (var stub in new[] { "SysWidget.dll", "SysWidget.exe" }) try { File.Delete(Path.Combine(run, stub)); } catch { }
        var asm = Assembly.LoadFrom(Path.Combine(run, p.Info.Main));
        Type type = null;
        if (p.Info.Class != null) type = asm.GetType(p.Info.Class, true);
        else
        {
            Type[] types;
            try { types = asm.GetExportedTypes(); } catch (ReflectionTypeLoadException ex) { types = ex.Types; }
            foreach (var t in types) if (t != null && !t.IsAbstract && typeof(IPlugin).IsAssignableFrom(t)) { type = t; break; }
        }
        if (type == null || !typeof(IPlugin).IsAssignableFrom(type)) throw new Exception(p.Info.Main + " has no public class that implements SysWidget.Plugins.IPlugin");
        return (IPlugin)Activator.CreateInstance(type);
    }

    static string RunDir { get { return Path.Combine(Path.GetTempPath(), "SysWidget-plugins"); } }

    static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    // Copies from earlier runs and half-finished installs (whatever is still in use stays).
    void CleanUp()
    {
        if (WidgetForm.selfTesting) return;
        try { foreach (var d in Directory.GetDirectories(RunDir)) try { Directory.Delete(d, true); } catch { } } catch { }
        foreach (var name in new[] { ".new", ".download" }) try { Directory.Delete(Path.Combine(Root, name), true); } catch { }
    }

    // ---- program plugins end with SysWidget, even if it's killed
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attr, string name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int cls, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int size);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] struct IO_COUNTERS { public ulong a, b, c, d, e, f; }
    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION Basic; public IO_COUNTERS Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
    static IntPtr job;
    public static void AddToJob(Process p)
    {
        try
        {
            if (job == IntPtr.Zero)
            {
                job = CreateJobObject(IntPtr.Zero, null);
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION(); info.Basic.LimitFlags = 0x2000; // KILL_ON_JOB_CLOSE
                SetInformationJobObject(job, 9 /*ExtendedLimitInformation*/, ref info, Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION)));
            }
            AssignProcessToJobObject(job, p.Handle);
        }
        catch { }
    }

    // ---- shortcuts
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    readonly Dictionary<int, PluginHotkey> hotIds = new Dictionary<int, PluginHotkey>();
    int nextHot = 100; // 1 and 2 are SysWidget's own

    public void RegisterHotkey(PluginHotkey h)
    {
        UnregisterHotkey(h);
        h.Failed = false;
        uint mods, vk;
        if (string.IsNullOrEmpty(h.Shortcut) || !ParseShortcut(h.Shortcut, out mods, out vk)) return;
        if (WidgetForm.selfTesting || !W.IsHandleCreated) return; // the self-test doesn't take keys from the running widget
        int id = nextHot++;
        if (RegisterHotKey(W.Handle, id, mods | 0x4000 /*NOREPEAT*/, vk)) { h.Id = id; hotIds[id] = h; }
        else h.Failed = true;
    }

    public void UnregisterHotkey(PluginHotkey h)
    {
        if (h.Id < 0) return;
        if (W.IsHandleCreated) UnregisterHotKey(W.Handle, h.Id);
        hotIds.Remove(h.Id); h.Id = -1;
    }

    public void UnregisterHotkeys(Plugin p) { foreach (var h in p.Hotkeys) UnregisterHotkey(h); }

    public bool HotkeyPressed(int id)
    {
        PluginHotkey h; if (!hotIds.TryGetValue(id, out h)) return false;
        h.Owner.Call(h.Pressed, h.Title);
        return true;
    }

    // "Ctrl+Alt+T", "Ctrl+Shift+F5", "Win+Alt+1"; F-keys may go without a modifier.
    public static bool ParseShortcut(string text, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var raw in text.Split('+'))
        {
            string t = raw.Trim(); if (t == "") return false;
            switch (t.ToLowerInvariant())
            {
                case "ctrl": case "control": case "strg": mods |= 2; continue;
                case "alt": mods |= 1; continue;
                case "shift": mods |= 4; continue;
                case "win": case "windows": mods |= 8; continue;
            }
            if (vk != 0) return false;
            vk = KeyCode(t);
            if (vk == 0) return false;
        }
        if (vk == 0) return false;
        bool fkey = vk >= 0x70 && vk <= 0x87;
        return mods != 0 || fkey;
    }

    static readonly string[] KeyNames = { "Space", "Enter", "Tab", "Esc", "Insert", "Delete", "Home", "End", "PageUp", "PageDown", "Left", "Up", "Right", "Down", "PrintScreen", "Pause" };
    static readonly uint[] KeyVks = { 0x20, 0x0D, 0x09, 0x1B, 0x2D, 0x2E, 0x24, 0x23, 0x21, 0x22, 0x25, 0x26, 0x27, 0x28, 0x2C, 0x13 };

    static uint KeyCode(string t)
    {
        if (t.Length == 1)
        {
            char c = char.ToUpperInvariant(t[0]);
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return c;
        }
        var fm = Regex.Match(t, "^[Ff]([1-9]|1[0-9]|2[0-4])$");
        if (fm.Success) return (uint)(0x6F + int.Parse(fm.Groups[1].Value, CultureInfo.InvariantCulture));
        string l = t.ToLowerInvariant();
        for (int i = 0; i < KeyNames.Length; i++) if (KeyNames[i].ToLowerInvariant() == l) return KeyVks[i];
        switch (l) { case "escape": return 0x1B; case "ins": return 0x2D; case "del": return 0x2E; case "pgup": return 0x21; case "pgdn": return 0x22; case "prtsc": return 0x2C; }
        return 0;
    }

    static string KeyName(uint vk)
    {
        if ((vk >= 'A' && vk <= 'Z') || (vk >= '0' && vk <= '9')) return ((char)vk).ToString();
        if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F).ToString(CultureInfo.InvariantCulture);
        int i = Array.IndexOf(KeyVks, vk); return i >= 0 ? KeyNames[i] : "?";
    }

    // "alt+ctrl+t" -> "Ctrl+Alt+T"; "" when it isn't a shortcut.
    public static string FormatShortcut(string text)
    {
        uint mods, vk;
        if (!ParseShortcut(text, out mods, out vk)) return "";
        var l = new List<string>();
        if ((mods & 2) != 0) l.Add("Ctrl"); if ((mods & 1) != 0) l.Add("Alt"); if ((mods & 4) != 0) l.Add("Shift"); if ((mods & 8) != 0) l.Add("Win");
        l.Add(KeyName(vk));
        return string.Join("+", l);
    }

    // ---- the catalog
    public void FetchCatalog()
    {
        if (CatalogLoading || WidgetForm.selfTesting) return;
        CatalogLoading = true; CatalogError = null; Changed();
        ThreadPool.QueueUserWorkItem(delegate
        {
            List<PluginInfo> list = null; string err = null;
            try { list = ParseCatalog(Encoding.UTF8.GetString(Download(CatalogUrl, 2 << 20, null)).TrimStart('\uFEFF'), out err); }
            catch (Exception ex) { err = ex.Message; }
            Ui(() => { CatalogLoading = false; if (list != null) Catalog = list; CatalogError = list == null ? err : null; Changed(); });
        });
    }

    // {"plugins":[ {plugin.json + "download":{"url","sha256"}}, ... ]}; entries this version can't read are left out.
    public static List<PluginInfo> ParseCatalog(string json, out string error)
    {
        error = null;
        Dictionary<string, object> d;
        try { d = new JavaScriptSerializer { MaxJsonLength = 4 << 20 }.DeserializeObject(json) as Dictionary<string, object>; }
        catch (Exception ex) { error = ex.Message; return null; }
        object o;
        if (d == null || !d.TryGetValue("plugins", out o) || !(o is object[])) { error = "the list has no \"plugins\""; return null; }
        var list = new List<PluginInfo>();
        foreach (var e in (object[])o)
        {
            var ed = e as Dictionary<string, object>; if (ed == null) continue;
            string why; var info = PluginInfo.From(ed, out why);
            if (info != null && info.Url != null && list.Find(x => x.Id == info.Id) == null) list.Add(info);
        }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return list;
    }

    public PluginInfo CatalogEntry(string id) { return Catalog == null ? null : Catalog.Find(e => e.Id == id); }

    public PluginInfo UpdateFor(Plugin p)
    {
        var e = CatalogEntry(p.Info.Id);
        return e != null && e.NewerThan(p.Info) && e.Blocker(WidgetForm.AppVersionText) == null ? e : null;
    }

    static byte[] Download(string url, int max, Action<float> progress)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var req = WebRequest.Create(url);
        var http = req as HttpWebRequest;
        if (http != null) { http.UserAgent = "SysWidget/" + WidgetForm.AppVersionText; http.ReadWriteTimeout = 30000; }
        req.Timeout = 20000;
        using (var resp = req.GetResponse()) using (var src = resp.GetResponseStream()) using (var ms = new MemoryStream())
        {
            long total = resp.ContentLength; var buf = new byte[65536]; int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                ms.Write(buf, 0, n);
                if (ms.Length > max) throw new Exception("the download is too big");
                if (progress != null && total > 0) progress((float)ms.Length / total);
            }
            return ms.ToArray();
        }
    }

    public static string Sha256(byte[] data)
    {
        using (var h = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(h.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
    }

    // From the catalog: download, check the SHA-256 the catalog lists, install.
    public void Install(PluginInfo entry)
    {
        if (Busy != null || entry.Url == null) return;
        Busy = entry.Id; LastError = null; Changed();
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                var zip = Download(entry.Url, 64 << 20, null);
                if (Sha256(zip) != entry.Sha256) throw new Exception(Lang.T("notify.update.badfile"));
                string dir; var info = Unpack(zip, out dir);
                if (info.Id != entry.Id) throw new Exception("the download is \"" + info.Id + "\", not \"" + entry.Id + "\"");
                Ui(() => Put(info, dir));
            }
            catch (Exception ex) { string msg = ex.Message; Ui(() => { Busy = null; LastError = entry.Name + ": " + msg; Changed(); }); }
        });
    }

    // A zip you have (making or testing a plugin).
    public void InstallFile(string path)
    {
        if (Busy != null) return;
        Busy = "file"; LastError = null; Changed();
        try { string dir; var info = Unpack(File.ReadAllBytes(path), out dir); Put(info, dir); }
        catch (Exception ex) { Busy = null; LastError = Lang.F("settings.plugins.badfile", ex.Message); Changed(); }
    }

    // Unpacks into <root>\.new\..., with plugin.json at the top or in the zip's only folder.
    public PluginInfo Unpack(byte[] zip, out string dir)
    {
        string tmp = Path.Combine(Path.Combine(Root, ".new"), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        string file = tmp + ".zip";
        try
        {
            File.WriteAllBytes(file, zip);
            System.IO.Compression.ZipFile.ExtractToDirectory(file, tmp); // refuses entries that point outside the folder
        }
        finally { try { File.Delete(file); } catch { } }
        dir = tmp;
        if (!File.Exists(Path.Combine(dir, "plugin.json")))
        {
            var subs = Directory.GetDirectories(dir);
            if (subs.Length == 1 && Directory.GetFiles(dir).Length == 0) dir = subs[0];
        }
        string error; var info = ReadInfo(dir, out error);
        if (info == null) { try { Directory.Delete(tmp, true); } catch { } throw new Exception(error); }
        return info;
    }

    // Replaces (or adds) the plugin with the unpacked one and turns it on.
    void Put(PluginInfo info, string dir)
    {
        try
        {
            var old = Find(info.Id);
            if (old != null) { old.Stop(); Installed.Remove(old); }
            string target = Path.Combine(Root, info.Id);
            DeleteDir(target);
            Directory.Move(dir, target);
            try { Directory.Delete(Path.Combine(Root, ".new"), true); } catch { }
            var p = new Plugin(this, info, target);
            Installed.Add(p);
            Installed.Sort((a, b) => string.Compare(a.Info.Name, b.Info.Name, StringComparison.CurrentCultureIgnoreCase));
            Disabled.Remove(info.Id); LoadErrors.Remove(info.Id);
            if (info.Blocker(WidgetForm.AppVersionText) == null && !WidgetForm.selfTesting) p.Start();
            W.PluginSettingsChanged();
        }
        catch (Exception ex) { LastError = info.Name + ": " + ex.Message; }
        Busy = null; Changed();
    }

    public void Remove(Plugin p)
    {
        p.Stop();
        Installed.Remove(p);
        try { DeleteDir(p.Dir); DeleteDir(Path.Combine(Path.Combine(Root, "data"), p.Info.Id)); }
        catch (Exception ex) { LastError = p.Info.Name + ": " + ex.Message; }
        Disabled.Remove(p.Info.Id);
        W.ForgetPluginSections(p.Info.Id);
        Changed();
    }

    // A program that was just ended can hold its files for a moment.
    static void DeleteDir(string d)
    {
        for (int i = 0; ; i++)
        {
            try { if (Directory.Exists(d)) Directory.Delete(d, true); return; }
            catch { if (i >= 5) throw; Thread.Sleep(200); }
        }
    }

    public void OpenFolder()
    {
        try { Directory.CreateDirectory(Root); Process.Start(new ProcessStartInfo(Root) { UseShellExecute = true }); } catch { }
    }
}

// ---------------------------------------------------------------------- the widget's side
sealed partial class WidgetForm
{
    internal PluginManager plugins;
    List<string> pluginsOff = new List<string>();
    internal PluginManager Plugins { get { return plugins; } }
    internal static string AppVersionText { get { return VersionText; } }
    internal static void OpenLink(string url) { OpenUrl(url); }
    internal int HistoryCapacity { get { return HistoryCap; } }

    // Next to the exe for a portable copy (SysWidget.ini beside it), else in %LOCALAPPDATA%\SysWidget\plugins.
    static string PluginsRoot()
    {
        string exeDir = AppDomain.CurrentDomain.BaseDirectory;
        if (File.Exists(Path.Combine(exeDir, "SysWidget.ini"))) return Path.Combine(exeDir, "plugins");
        return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SysWidget"), "plugins");
    }

    void InitPlugins()
    {
        plugins = new PluginManager(this, PluginsRoot());
        plugins.Disabled.UnionWith(pluginsOff);
        if (!selfTesting) plugins.LoadInstalled();
    }

    internal static bool IsPluginId(string id) { return id.StartsWith("plugin:", StringComparison.Ordinal); }
    PluginStat PluginStatOf(string id) { return plugins == null ? null : plugins.Stat(id); }

    // A stat appeared, went away or changed its shape: new sections go to the end, shown in both modes.
    bool pluginLayoutQueued;
    internal void PluginSectionsChanged()
    {
        if (pluginLayoutQueued) return;
        pluginLayoutQueued = true;
        if (IsHandleCreated && !selfTesting) BeginInvoke((MethodInvoker)ApplyPluginSections); else ApplyPluginSections();
    }

    void ApplyPluginSections()
    {
        pluginLayoutQueued = false;
        bool save = false;
        foreach (var id in plugins.Stats.Keys)
        {
            if (!order.Contains(id)) { order.Add(id); save = true; }
            if (!known.Contains(id)) { known.Add(id); hiddenFull.Remove(id); hiddenMini.Remove(id); save = true; }
        }
        Relayout();
        if (save) SaveSettings();
        PluginUiChanged();
    }

    internal void PluginUiChanged() { if (settings != null && !settings.IsDisposed) settings.Reflow(); }
    internal void PluginSettingsChanged() { SaveSettings(); }

    // Uninstalled: forget where its stats were, their colours and options.
    internal void ForgetPluginSections(string pluginId)
    {
        string pre = "plugin:" + pluginId + ".";
        Predicate<string> mine = id => id.StartsWith(pre, StringComparison.Ordinal);
        order.RemoveAll(mine); known.RemoveWhere(mine); hiddenFull.RemoveWhere(mine); hiddenMini.RemoveWhere(mine);
        detailsOff.RemoveWhere(mine); detailsOn.RemoveWhere(mine);
        foreach (var k in new List<string>(colors.Keys)) if (mine(k)) colors.Remove(k);
        SaveSettings();
    }

    internal void PluginNotice(string title, string text)
    {
        if (tray == null || selfTesting) return;
        balloonUpdate = false; balloonTaskMgr = false; balloonUrl = null;
        tray.ShowBalloonTip(6000, title, text == "" ? " " : text, ToolTipIcon.None);
    }

    string PluginTitle(string id)
    {
        var ps = PluginStatOf(id); if (ps == null) return id;
        return ps.Label == ps.Owner.Info.Name ? ps.Label : ps.Owner.Info.Name + " \u00B7 " + ps.Label;
    }

    string[] PluginDetailKeys(string id)
    {
        var ps = PluginStatOf(id); var l = new List<string>();
        if (ps != null && !string.IsNullOrEmpty(ps.S.Text)) l.Add("info");
        if (ps != null && ps.HasBar) l.Add("bar");
        if (ps != null && ps.HasGraph) l.Add("graph");
        return l.ToArray();
    }

    static readonly Color[] PluginPalette = { Color.FromArgb(0x4D, 0xD0, 0xE1), Color.FromArgb(0xCE, 0x93, 0xD8), Color.FromArgb(0xFF, 0x8A, 0x65),
        Color.FromArgb(0xAE, 0xD5, 0x81), Color.FromArgb(0x79, 0x86, 0xCB), Color.FromArgb(0xF0, 0x62, 0x92), Color.FromArgb(0xFF, 0xD5, 0x4F) };

    Color PluginDefaultColor(string key)
    {
        var ps = PluginStatOf(key);
        if (ps != null && ps.S.Color != null)
        {
            var mc = Regex.Match(ps.S.Color, "^#?([0-9A-Fa-f]{6})$");
            if (mc.Success) return Color.FromArgb(255, Color.FromArgb(int.Parse(mc.Groups[1].Value, NumberStyles.HexNumber, CI)));
        }
        int h = 0; foreach (char ch in key) h = h * 31 + ch;
        return PluginPalette[(h & 0x7FFFFFFF) % PluginPalette.Length];
    }

    // The panel: like the built-in sections.
    float DrawPluginSection(Graphics g, string id, float x, float w, ref float y, float gh, float sgap, Color c)
    {
        var ps = PluginStatOf(id); if (ps == null) return 0;
        var st = ps.S;
        Header(g, ref y, Fit(g, ps.Label, fLabel, w * 0.45f), c, st.Value ?? "", brValue, st.Value2, brLabel);
        if (!string.IsNullOrEmpty(st.Text) && Opt(id, "info")) Small(g, ref y, Fit(g, st.Text, fSmall, w), "");
        if (ps.HasBar && Opt(id, "bar")) { y += 5 * s; Bar(g, x, y, w, 5 * s, (float)Math.Max(0, Math.Min(1, st.Bar)), c); y += 5 * s; return sgap + s; }
        if (ps.HasGraph && Opt(id, "graph"))
        {
            y += 3 * s;
            float max = st.GraphMax > 0 ? (float)st.GraphMax : Math.Max(1e-6f, ps.History.Max());
            Graph(g, x, y, w, gh, ps.History, max, c, null, Color.Empty); y += gh;
        }
        return sgap;
    }

    void PluginSeg(Graphics g, bool draw, ref float x, float y, ref bool any, string id, Color c)
    {
        var ps = PluginStatOf(id); if (ps == null) return;
        Seg(g, draw, ref x, y, ref any, ps.Label, c, ps.S.Value ?? "", brValue, ps.Wide1, ps.S.Value2, brLabel, ps.S.Value2 != null ? ps.Wide2 : null);
    }

    void PluginTile(Graphics g, bool draw, ref float y, ref bool any, string id, Color c)
    {
        var ps = PluginStatOf(id); if (ps == null) return;
        Tile(g, draw, ref y, ref any, id, null, c, ps.S.Value ?? "", brValue, ps.Wide1, ps.S.Value2, brLabel, ps.S.Value2 != null ? ps.Wide2 : null);
    }

    // The plugin's icon.png, or a puzzle piece in the section's colour.
    void PluginIcon(Graphics g, string id, float cx, float cy, float sz, Color c)
    {
        var ps = PluginStatOf(id);
        if (ps != null && (ps.S.Icon == "mouse" || ps.S.Icon == "keyboard" || ps.S.Icon == "headset")) { DeviceIcon(g, ps.S.Icon, cx, cy, sz, c); return; }
        if (ps != null && ps.Owner.Icon != null)
        {
            var mode = g.InterpolationMode; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(ps.Owner.Icon, new RectangleF(cx - sz / 2, cy - sz / 2, sz, sz));
            g.InterpolationMode = mode;
            return;
        }
        float u = sz / 2, h = u * 0.62f, k = u * 0.28f;
        using (var p = new Pen(c, Math.Max(1f, 1.3f * s)) { LineJoin = LineJoin.Round })
        {
            using (var rp = Round(new RectangleF(cx - h - k * 0.4f, cy - h + k * 0.4f, 2 * h, 2 * h), 1.5f * s)) g.DrawPath(p, rp);
            g.DrawEllipse(p, cx - k * 0.4f - k, cy - h + k * 0.4f - 2 * k, 2 * k, 2 * k);   // knob on top
            g.DrawEllipse(p, cx + h - k * 0.4f - k * 0.2f, cy + k * 0.4f - k, 2 * k, 2 * k); // knob on the right
        }
    }

    // Built-in line icons a plugin can ask for with Stat.Icon.
    void DeviceIcon(Graphics g, string kind, float cx, float cy, float sz, Color c)
    {
        float u = sz / 2;
        using (var p = new Pen(c, Math.Max(1f, 1.3f * s)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
        using (var b = new SolidBrush(c))
        {
            if (kind == "mouse")
            {
                using (var rp = Round(new RectangleF(cx - u * 0.52f, cy - u * 0.9f, u * 1.04f, u * 1.8f), u * 0.5f)) g.DrawPath(p, rp);
                g.DrawLine(p, cx, cy - u * 0.9f, cx, cy - u * 0.1f);
                g.DrawLine(p, cx - u * 0.52f, cy - u * 0.1f, cx + u * 0.52f, cy - u * 0.1f);
            }
            else if (kind == "keyboard")
            {
                float w = u * 0.98f, h = u * 0.6f;
                using (var rp = Round(new RectangleF(cx - w, cy - h, 2 * w, 2 * h), 2 * s)) g.DrawPath(p, rp);
                for (int i = -2; i <= 2; i++) g.FillRectangle(b, cx + i * w * 0.36f - 1.1f * s, cy - h * 0.5f, 2.2f * s, 2.2f * s);
                for (int i = -1; i <= 1; i++) g.FillRectangle(b, cx + i * w * 0.36f - 1.1f * s, cy - h * 0.05f, 2.2f * s, 2.2f * s);
                g.DrawLine(p, cx - w * 0.45f, cy + h * 0.5f, cx + w * 0.45f, cy + h * 0.5f);
            }
            else // headset: a band over two ear cups
            {
                float r = u * 0.78f;
                g.DrawArc(p, cx - r, cy - u * 0.85f, 2 * r, 2 * r * 1.1f, 180, 180);
                using (var l = Round(new RectangleF(cx - r - u * 0.17f, cy - u * 0.05f, u * 0.38f, u * 0.8f), 1.5f * s)) g.FillPath(b, l);
                using (var rr = Round(new RectangleF(cx + r - u * 0.21f, cy - u * 0.05f, u * 0.38f, u * 0.8f), 1.5f * s)) g.FillPath(b, rr);
            }
        }
    }

    // The menu: plugins' items under "Hide", while they run.
    void FillPluginMenu()
    {
        for (int i = menu.Items.Count - 1; i >= 0; i--) if ((menu.Items[i].Tag as string) == "plugin") menu.Items.RemoveAt(i);
        if (plugins == null) return;
        int at = menu.Items.IndexOf(miHide) + 2;
        int added = 0;
        foreach (var p in plugins.Installed)
        {
            if (!p.Running) continue;
            foreach (var it in p.Menu)
            {
                var pp = p; var item = it;
                var mi = new ToolStripMenuItem(it.Text, null, delegate { pp.Call(item.Click, item.Text); }) { Tag = "plugin" };
                StyleItem(mi);
                menu.Items.Insert(at + added++, mi);
            }
        }
        if (added > 0) menu.Items.Insert(at + added, new ToolStripSeparator { Tag = "plugin" });
    }
}
