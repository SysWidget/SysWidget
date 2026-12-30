// SysWidget - settings window: what the widget shows, in which order, and how it looks.
// Drawn by hand in the widget's style (same panel colour, accent and type); every change applies live.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

sealed class SettingsWindow : Form
{
    readonly WidgetForm w;
    readonly float d;                        // DPI scale
    int tab;                                 // 0 sections, 1 mini mode, 2 appearance, 3 general, 4 alerts, 5 plugins
    string colorKey;                         // colour being picked (strip open under its section)
    readonly List<Hit> hits = new List<Hit>();
    Font fText, fBold, fSmall, fHead;
    static readonly string[] Tabs = { "settings.tab.sections", "settings.tab.mini", "settings.tab.appearance", "settings.tab.general", "settings.tab.alerts", "settings.tab.plugins" };
    static readonly Color[] Swatches =
    {
        Color.FromArgb(0x4F, 0xC3, 0xF7), Color.FromArgb(0x64, 0xB5, 0xF6), Color.FromArgb(0x79, 0x86, 0xCB), Color.FromArgb(0xBA, 0x68, 0xC8),
        Color.FromArgb(0xF0, 0x62, 0x92), Color.FromArgb(0xE5, 0x73, 0x73), Color.FromArgb(0xFF, 0x8A, 0x65), Color.FromArgb(0xFF, 0xB7, 0x4D),
        Color.FromArgb(0xFF, 0xD5, 0x4F), Color.FromArgb(0xAE, 0xD5, 0x81), Color.FromArgb(0x81, 0xC7, 0x84), Color.FromArgb(0x4D, 0xB6, 0xAC),
        Color.FromArgb(0x90, 0xA4, 0xAE), Color.FromArgb(0xE0, 0xE0, 0xE0)
    };

    sealed class Hit { public RectangleF R; public Action Click; }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public SettingsWindow(WidgetForm widget, float dpi)
    {
        w = widget; d = dpi;
        Text = Lang.T("settings.title");
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; MinimizeBox = true;
        ShowInTaskbar = true; StartPosition = FormStartPosition.Manual; KeyPreview = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        MakeFonts();
        BackColor = Bg; // what shows for a moment while Windows resizes or uncovers the window
        ClientSize = new Size(S(560), S(420));
        KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape) Close(); };
    }

    int S(float v) { return (int)Math.Round(v * d); }

    void MakeFonts()
    {
        fText = Lang.MakeFont(9.75f, false); fBold = Lang.MakeFont(9.75f, true);
        fSmall = Lang.MakeFont(8.75f, false); fHead = Lang.MakeFont(8.75f, true);
        Font = fText;
    }

    // The widget switched language: new fonts (CJK need their own), new title, new layout.
    public void LanguageChanged()
    {
        var old = new[] { fText, fBold, fSmall, fHead };
        MakeFonts();
        foreach (var f in old) f.Dispose();
        Text = Lang.T("settings.title");
        tallest = 0;
        Reflow();
    }

    static string Upper(string t) { return t.ToUpper(System.Globalization.CultureInfo.CurrentUICulture); }

    static Color Bg { get { return MenuLook.Bg; } }
    static Color Line { get { return MenuLook.Border; } }
    static Color Ink { get { return MenuLook.Text; } }
    static Color Dim { get { return MenuLook.Dim; } }
    static Color Acc { get { return MenuLook.Accent; } }
    static Color Raised { get { return Color.FromArgb(14, 255, 255, 255); } }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyFrameColors();
    }

    // Dark title bar in the panel colour (Windows 11; Windows 10 1809+ gets the dark bar only).
    public void ApplyFrameColors()
    {
        if (!IsHandleCreated) return;
        try
        {
            int on = 1; DwmSetWindowAttribute(Handle, 20 /*USE_IMMERSIVE_DARK_MODE*/, ref on, 4);
            int cap = Bg.R | Bg.G << 8 | Bg.B << 16; DwmSetWindowAttribute(Handle, 35 /*CAPTION_COLOR*/, ref cap, 4);
            int txt = Ink.R | Ink.G << 8 | Ink.B << 16; DwmSetWindowAttribute(Handle, 36 /*TEXT_COLOR*/, ref txt, 4);
            int brd = Line.R | Line.G << 8 | Line.B << 16; DwmSetWindowAttribute(Handle, 34 /*BORDER_COLOR*/, ref brd, 4);
        }
        catch { }
        BackColor = Bg;
        Invalidate();
    }

    // Re-measure and repaint. The window is as tall as its tallest tab, so switching tabs doesn't resize it
    // (it only grows if a tab gets taller, e.g. with a colour picker open).
    int tallest;
    public void Reflow()
    {
        using (var b = new Bitmap(1, 1)) using (var g = Graphics.FromImage(b))
        {
            if (tallest == 0)
            {
                int keep = tab; string keepKey = colorKey;
                for (int i = 2; i < PluginsTab; i++) { tab = i; colorKey = null; tallest = Math.Max(tallest, (int)Math.Ceiling(Build(g, false))); }
                int basis = Math.Max(tallest, S(560)); // Sections and Mini mode grow with the plugins installed: they scroll instead of stretching the window
                for (int i = 0; i < 2; i++) { tab = i; colorKey = null; tallest = Math.Max(tallest, Math.Min(basis, (int)Math.Ceiling(Build(g, false)))); }
                tab = keep; colorKey = keepKey;
            }
            if (tab >= 2 && tab != PluginsTab) tallest = Math.Max(tallest, (int)Math.Ceiling(Build(g, false)));
            else Build(g, false); // measures how far the list scrolls
            int max = Screen.FromControl(this).WorkingArea.Height - (Height - ClientSize.Height);
            int h = Math.Min(tallest, Math.Max(S(200), max));
            if (ClientSize.Height != h) ClientSize = new Size(ClientSize.Width, h);
        }
        Invalidate();
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); Reflow(); }

    // Dragged over the always-on-top widget: stay above it.
    protected override void OnResizeEnd(EventArgs e) { base.OnResizeEnd(e); w.KeepSettingsReachable(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        Build(g, true);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int over = -1; for (int i = hits.Count - 1; i >= 0; i--) if (hits[i].R.Contains(e.Location)) { over = i; break; }
        Cursor = over >= 0 ? Cursors.Hand : Cursors.Default;
        // Repaint only when the pointer moves onto another control (a full repaint takes a few ms).
        if (over != hoverHit) { hoverHit = over; Invalidate(); }
    }
    int hoverHit = -1;

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hoverHit = -1; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        for (int i = hits.Count - 1; i >= 0; i--)
            if (hits[i].R.Contains(e.Location)) { hits[i].Click(); hoverHit = -2; Reflow(); return; }
    }

    bool Hover(RectangleF r)
    {
        var p = PointToClient(Cursor.Position);
        if (scrolling && p.Y < viewTop) return false; // scrolled content is laid out at its on-screen position
        return r.Contains(p);
    }

    // Clickable areas; in the scrolling tab they move with the list and only the visible part counts.
    void Add(RectangleF r, Action a, bool draw)
    {
        if (!draw) return;
        if (scrolling) { r.Intersect(new RectangleF(0, viewTop, ClientSize.Width, ClientSize.Height - viewTop)); if (r.IsEmpty) return; }
        hits.Add(new Hit { R = r, Click = a });
    }

    // ------------------------------------------------------------------ layout (draw == false only measures)
    // For the self-test: show a tab (returns the window height) and draw it into a bitmap; the window stays hidden.
    internal int TestTabHeight(int t) { tab = t; colorKey = null; Reflow(); return ClientSize.Height; }
    // For the website: the window with a title bar like Windows 11's, cut to what the Plugins tab shows.
    internal Bitmap TestFramed(Icon icon)
    {
        int cap = S(31), w = ClientSize.Width + 2, h = Math.Min(ClientSize.Height, (int)Math.Ceiling(contentEnd) + S(18)) + cap + 2;
        var b = new Bitmap(w, h);
        using (var g = Graphics.FromImage(b))
        {
            g.Clear(Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            if (icon != null) g.DrawIcon(icon, new Rectangle(S(9), (cap - S(16)) / 2 + 1, S(16), S(16)));
            using (var tf = Lang.MakeFont(9f, false))
                TextRenderer.DrawText(g, Text, tf, new Rectangle(S(32), 1, w - S(170), cap), Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            using (var gf = new Font("Segoe MDL2 Assets", 7.5f))
            {
                string[] glyphs = { "\uE921", "\uE922", "\uE8BB" };
                for (int i = 0; i < 3; i++)
                    TextRenderer.DrawText(g, glyphs[i], gf, new Rectangle(w - 1 - S(46) * (3 - i), 1, S(46), cap), i == 1 ? Color.FromArgb(90, Ink) : Ink,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
            using (var p = new Pen(Line)) g.DrawRectangle(p, 0, 0, w - 1, h - 1);
            using (var client = TestBitmap()) // TextRenderer ignores transforms: draw the client area on its own, then place it
                g.DrawImage(client, new Rectangle(1, cap + 1, w - 2, h - cap - 2), new Rectangle(0, 0, w - 2, h - cap - 2), GraphicsUnit.Pixel);
        }
        return b;
    }

    internal Bitmap TestBitmap()
    {
        var b = new Bitmap(ClientSize.Width, ClientSize.Height);
        using (var g = Graphics.FromImage(b)) { g.Clear(Bg); g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; Build(g, true); }
        return b;
    }
    internal void TestPaint()
    {
        using (var b = new Bitmap(ClientSize.Width, ClientSize.Height)) using (var g = Graphics.FromImage(b))
        { g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; Build(g, true); }
    }

    // The tab buttons. hits: false when repainting over text that spilled out of the scrolled area.
    void TabStrip(Graphics g, bool draw, bool hits, float x, float y, float width)
    {
        // tabs: a segmented control
        var bar = new RectangleF(x, y, width, S(32));
        if (draw) using (var p = Round(bar, S(8))) using (var b = new SolidBrush(Raised)) g.FillPath(b, p);
        float tw = width / Tabs.Length;
        for (int i = 0; i < Tabs.Length; i++)
        {
            var r = new RectangleF(x + i * tw + S(3), y + S(3), tw - S(6), S(26)); int t = i;
            if (draw)
            {
                if (tab == i) using (var p = Round(r, S(6))) using (var b = new SolidBrush(Color.FromArgb(46, Acc))) g.FillPath(b, p);
                else if (Hover(r)) using (var p = Round(r, S(6))) using (var b = new SolidBrush(Color.FromArgb(10, 255, 255, 255))) g.FillPath(b, p);
                Center(g, Lang.T(Tabs[i]), tab == i ? fBold : fText, tab == i ? Ink : Dim, r);
            }
            Add(r, () =>
            {
                tab = t; colorKey = null; scroll = 0;
                if (t == PluginsTab) { var pm = w.Plugins; if (pm != null && pm.Catalog == null && !pm.CatalogLoading) pm.FetchCatalog(); }
            }, draw && hits);
        }
    }

    float Build(Graphics g, bool draw)
    {
        if (draw) hits.Clear();
        float x = S(18), width = ClientSize.Width - 2 * x, y = S(14);

        TabStrip(g, draw, true, x, y, width);
        y += S(32) + S(16);

        if (tab == 0) y = ScrollArea(g, draw, x, width, y, (sx, sw, sy) => SectionsTab(g, draw, sx, sw, sy), false);
        else if (tab == 1) y = ScrollArea(g, draw, x, width, y, (sx, sw, sy) => MiniTab(g, draw, sx, sw, sy), false);
        else if (tab == 2) y = AppearanceTab(g, draw, x, width, y);
        else if (tab == 3) y = GeneralTab(g, draw, x, width, y);
        else if (tab == 4) y = AlertsTab(g, draw, x, width, y);
        else y = PluginsArea(g, draw, x, width, y);
        return y + S(16);
    }

    float SectionsTab(Graphics g, bool draw, float x, float width, float y)
    {
        y = Note(g, draw, x, width, y, Lang.T("settings.sections.note"));
        var ids = new List<string>(w.Sections());
        for (int i = 0; i < ids.Count; i++)
        {
            string id = ids[i];
            if (i > 0) { if (draw) using (var p = new Pen(Color.FromArgb(18, 255, 255, 255))) g.DrawLine(p, x, y, x + width, y); y += S(6); }
            float rowH = S(30), cy = y + rowH / 2;

            // on/off
            bool on = w.IsShown(id, false);
            var cb = new RectangleF(x, cy - S(9), S(18), S(18));
            if (draw) Check(g, cb, on);
            Add(Inflate(cb, S(4)), () => w.SetShown(id, false, !on), draw);

            // colour dot(s)
            float cx = x + S(30);
            foreach (var ck in w.ColorKeys(id))
            {
                string key = ck[0];
                var dot = new RectangleF(cx, cy - S(8), S(16), S(16));
                if (draw)
                {
                    using (var b = new SolidBrush(w.ColorOf(key))) g.FillEllipse(b, dot);
                    if (colorKey == key || Hover(Inflate(dot, S(3)))) using (var p = new Pen(Ink, 1.5f * d)) g.DrawEllipse(p, Inflate(dot, S(3)));
                }
                Add(Inflate(dot, S(3)), () => colorKey = colorKey == key ? null : key, draw);
                cx += S(22);
            }

            // name
            if (draw) Txt(g, w.Title(id), fBold, on ? Ink : Dim, cx + S(6), cy - S(10));

            // move up / down
            var up = new RectangleF(x + width - S(56), cy - S(12), S(24), S(24));
            var dn = new RectangleF(x + width - S(28), cy - S(12), S(24), S(24));
            bool canUp = i > 0, canDn = i < ids.Count - 1;
            if (draw) { Arrow(g, up, true, canUp); Arrow(g, dn, false, canDn); }
            if (canUp) Add(up, () => w.MoveSection(id, -1), draw);
            if (canDn) Add(dn, () => w.MoveSection(id, +1), draw);
            y += rowH;

            // colour strip
            foreach (var ck in w.ColorKeys(id))
                if (colorKey == ck[0]) y = Strip(g, draw, x + S(30), width - S(30), y, ck[0], ck[1]);

            // details as toggle chips
            float chipX = x + S(30), chipY = y + S(2);
            foreach (var det in w.DetailsOf(id))
            {
                string dk = det[0]; bool v = w.Opt(id, dk);
                float cw = g.MeasureString(det[1], fSmall).Width + S(16);
                if (chipX + cw > x + width) { chipX = x + S(30); chipY += S(28); }
                var r = new RectangleF(chipX, chipY, cw, S(22));
                if (draw) Chip(g, r, det[1], v, on);
                Add(r, () => w.SetOpt(id, dk, !v), draw);
                chipX += cw + S(6);
            }
            y = chipY + S(22) + S(10);
        }
        return y;
    }

    float MiniTab(Graphics g, bool draw, float x, float width, float y)
    {
        y = Choice(g, draw, x, width, y, Lang.T("settings.ministyle"), new[] { Lang.T("settings.ministyle.island"), Lang.T("settings.ministyle.classic") },
            w.IslandStyle ? 0 : 1, i => w.IslandStyle = i == 0);
        y = Choice(g, draw, x, width, y, Lang.T("settings.minidir"), new[] { Lang.T("settings.minidir.auto"), Lang.T("settings.minidir.row"), Lang.T("settings.minidir.column") },
            w.MiniDirection, i => w.MiniDirection = i);
        y = Note(g, draw, x, width, y - S(6), Lang.T("settings.minidir.note"));
        if (w.IslandStyle)
        {
            y = Note(g, draw, x, width, y - S(6), Lang.T("settings.mini.island.note"));
            y = Toggle(g, draw, x, width, y - S(4), Lang.T("settings.islandpop"), w.IslandPop, () => w.IslandPop = !w.IslandPop);
            y += S(10);
        }
        y = Note(g, draw, x, width, y, Lang.T("settings.mini.note"));
        foreach (var id in w.Sections())
        {
            string sid = id; bool on = w.IsShown(id, true);
            float cy = y + S(15);
            var cb = new RectangleF(x, cy - S(9), S(18), S(18));
            if (draw)
            {
                Check(g, cb, on);
                using (var b = new SolidBrush(w.ColorOf(id))) g.FillEllipse(b, x + S(30), cy - S(5), S(10), S(10));
                Txt(g, w.Title(id), fText, on ? Ink : Dim, x + S(48), cy - S(10));
            }
            var row = new RectangleF(x - S(4), y, width + S(8), S(30));
            if (draw && Hover(row)) using (var p = Round(row, S(6))) using (var b = new SolidBrush(Color.FromArgb(8, 255, 255, 255))) g.FillPath(b, p);
            Add(row, () => w.SetShown(sid, true, !on), draw);
            y += S(32);
        }
        return y;
    }

    float AppearanceTab(Graphics g, bool draw, float x, float width, float y)
    {
        y = Choice(g, draw, x, width, y, Lang.T("settings.layout"), new[] { Lang.T("settings.layout.normal"), Lang.T("settings.layout.compact") }, w.Compact ? 1 : 0, i => w.Compact = i == 1);
        y = Choice(g, draw, x, width, y, Lang.T("menu.background"), new[] { Lang.T("menu.bg.dark"), Lang.T("menu.bg.accent"), Lang.T("menu.bg.light") }, w.Theme, i => w.Theme = i);
        y = Choice(g, draw, x, width, y, Lang.T("settings.graph"), new[] { Lang.T("settings.graph.area"), Lang.T("settings.graph.line"), Lang.T("settings.graph.bars") }, w.GraphStyle, i => w.GraphStyle = i);
        int[] sizes = { 75, 90, 100, 115, 130, 150, 175 };
        y = Choice(g, draw, x, width, y, Lang.T("menu.size"), Array.ConvertAll(sizes, v => v + "%"), Array.IndexOf(sizes, w.SizePercent), i => w.SizePercent = sizes[i]);
        int[] ops = { 100, 90, 80, 70, 60, 50, 40, 30 };
        y = Choice(g, draw, x, width, y, Lang.T("menu.opacity"), Array.ConvertAll(ops, v => v + "%"), Array.IndexOf(ops, w.OpacityPercent), i => w.OpacityPercent = ops[i]);
        y = Choice(g, draw, x, width, y, Lang.T("settings.motion"), new[] { Lang.T("settings.motion.all"), Lang.T("settings.motion.basic"), Lang.T("settings.motion.none") }, 2 - w.MotionLevel, i => w.MotionLevel = 2 - i);

        // language: a field that opens the list of available languages
        if (draw) Txt(g, Upper(Lang.T("settings.language")), fHead, Dim, x, y);
        y += S(20);
        string cur = w.LanguageChoice == "" ? Lang.F("settings.language.auto", Lang.NativeName(Lang.AutoCode())) : Lang.NativeName(w.LanguageChoice);
        var lr = new RectangleF(x, y, width, S(32));
        if (draw)
        {
            using (var p = Round(lr, S(8)))
            {
                using (var b = new SolidBrush(Hover(lr) ? Color.FromArgb(22, 255, 255, 255) : Raised)) g.FillPath(b, p);
                using (var pen = new Pen(Line)) g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, cur, fText, Rectangle.Round(new RectangleF(lr.X + S(12), lr.Y, lr.Width - S(48), lr.Height)), Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            Arrow(g, new RectangleF(lr.Right - S(32), lr.Y + S(4), S(24), S(24)), false, true);
        }
        Add(lr, () => w.ShowLanguageMenu(this, new Point((int)lr.Left, (int)lr.Bottom + S(4))), draw);
        y += S(32) + S(8);
        y = Note(g, draw, x, width, y, Lang.T("settings.language.note"));

        y += S(4);
        string label = Lang.T("settings.reset");
        var r = new RectangleF(x, y, g.MeasureString(label, fText).Width + S(28), S(30));
        if (draw)
        {
            using (var p = Round(r, S(6)))
            {
                using (var b = new SolidBrush(Hover(r) ? Color.FromArgb(22, 255, 255, 255) : Raised)) g.FillPath(b, p);
                using (var pen = new Pen(Line)) g.DrawPath(pen, p);
            }
            Center(g, label, fText, Ink, r);
        }
        Add(r, () => { colorKey = null; w.ResetLayout(); }, draw);
        return y + S(30);
    }

    float GeneralTab(Graphics g, bool draw, float x, float width, float y)
    {
        y = Toggle(g, draw, x, width, y, Lang.T("menu.startup"), w.Startup, () => w.Startup = !w.Startup);
        y = Toggle(g, draw, x, width, y, Lang.T("menu.updates"), w.CheckUpdates, () => w.CheckUpdates = !w.CheckUpdates);
        y = Toggle(g, draw, x, width, y, Lang.T("settings.hoverapps"), w.HoverApps, () => w.HoverApps = !w.HoverApps);
        y = Toggle(g, draw, x, width, y, Lang.T("settings.rtss"), w.RivaTuner, () => w.RivaTuner = !w.RivaTuner);
        y = Note(g, draw, x + S(30), width - S(30), y - S(4), Lang.T(w.RivaTuner && !w.RivaTunerFound ? "settings.rtss.missing" : "settings.rtss.note"));
        y = Toggle(g, draw, x, width, y, Lang.T("settings.hotkeys"), w.Hotkeys, () => w.Hotkeys = !w.Hotkeys);
        y = Note(g, draw, x + S(30), width - S(30), y - S(4), Lang.T(w.HotkeysFailed ? "settings.hotkeys.busy" : "settings.hotkeys.note"));
        y = Choice(g, draw, x, width, y, Lang.T("settings.fullscreen"),
            new[] { Lang.T("settings.fullscreen.none"), Lang.T("settings.fullscreen.mini"), Lang.T("settings.fullscreen.hide") }, w.FullscreenMode, i => w.FullscreenMode = i);
        float half = (width - S(16)) / 2, y1, y2;
        int[] iv = { 500, 1000, 2000 };
        y1 = Choice(g, draw, x, half, y, Lang.T("settings.interval"), Array.ConvertAll(iv, ms => Lang.F("settings.seconds", ms / 1000.0)), Array.IndexOf(iv, w.IntervalMs), i => w.IntervalMs = iv[i]);
        y2 = Choice(g, draw, x + half + S(16), half, y, Lang.T("settings.history"), new[] { Lang.F("settings.minutes", 1), Lang.F("settings.minutes", 5) },
            w.GraphSeconds == 300 ? 1 : 0, i => w.GraphSeconds = i == 1 ? 300 : 60);
        y = Math.Max(y1, y2);
        y1 = Choice(g, draw, x, half, y, Lang.T("settings.temp"), new[] { "\u00B0C", "\u00B0F" }, w.Fahrenheit ? 1 : 0, i => w.Fahrenheit = i == 1);
        y2 = Choice(g, draw, x + half + S(16), half, y, Lang.T("settings.netunit"), new[] { Lang.F("unit.mbps", "").Trim(), Lang.F("unit.mbits", "").Trim() },
            w.NetBits ? 1 : 0, i => w.NetBits = i == 1);
        y = Math.Max(y1, y2);
        string host = w.PingHost; int sel = host == "1.1.1.1" ? 0 : host == "8.8.8.8" ? 1 : host == "router" ? 2 : 3;
        y = Choice(g, draw, x, width, y, Lang.T("settings.ping"), new[] { "Cloudflare", "Google", Lang.T("ping.router"), sel == 3 ? host : Lang.T("settings.ping.custom") }, sel, i =>
        {
            if (i == 0) w.PingHost = "1.1.1.1";
            else if (i == 1) w.PingHost = "8.8.8.8";
            else if (i == 2) w.PingHost = "router";
            else w.ShowInput(this, Lang.T("settings.ping"), Lang.T("settings.ping.prompt"), sel == 3 ? host : "", v => { v = v.Trim(); if (WidgetForm.ValidHost(v)) w.PingHost = v; });
        });
        return ButtonRow(g, draw, x, width, y, new[] { Lang.T("settings.export"), Lang.T("settings.import"), Lang.T("menu.tips") },
            new Action[] { () => w.ExportSettings(this), () => w.ImportSettings(this), () => w.ShowTips() });
    }

    float AlertsTab(Graphics g, bool draw, float x, float width, float y)
    {
        y = Note(g, draw, x, width, y, Lang.T("settings.alerts.note"));
        int[] temps = { 80, 85, 90, 95 }, ram = { 85, 90, 95 }, disk = { 5, 10, 15 };
        y = AlertRow(g, draw, x, width, y, 0, Lang.T("settings.alert.cpu"), temps, v => w.TempLabel(v));
        y = AlertRow(g, draw, x, width, y, 1, Lang.T("settings.alert.gpu"), temps, v => w.TempLabel(v));
        y = AlertRow(g, draw, x, width, y, 2, Lang.T("settings.alert.ram"), ram, v => v + "%");
        y = AlertRow(g, draw, x, width, y, 3, Lang.T("settings.alert.disk"), disk, v => v + "%");
        return y - S(16);
    }

    // A switch with its threshold underneath.
    float AlertRow(Graphics g, bool draw, float x, float width, float y, int i, string label, int[] values, Func<int, string> fmt)
    {
        bool on = w.AlertOn(i); int at = w.AlertAt(i);
        y = Toggle(g, draw, x, width, y, label, on, () => w.SetAlert(i, !on, at));
        return Choice(g, draw, x + S(30), width - S(30), y, null, Array.ConvertAll(values, v => fmt(v)), Array.IndexOf(values, at), k => w.SetAlert(i, true, values[k]));
    }

    // ------------------------------------------------------------------ plugins (this tab scrolls; the window keeps its height)
    const int PluginsTab = 5;
    float scroll, scrollMax, viewTop, contentEnd; bool scrolling;
    string pluginOpen; // the plugin whose options are open
    internal void TestOpenPlugin(string id) { pluginOpen = id; }
    static readonly Color Hot = Color.FromArgb(0xEF, 0x53, 0x50), Warn = Color.FromArgb(0xFF, 0xA7, 0x26);

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (scrollMax <= 0) return;
        scroll = Math.Max(0, Math.Min(scrollMax, scroll - e.Delta / 120f * S(48)));
        hoverHit = -2; Invalidate();
    }

    float PluginsArea(Graphics g, bool draw, float x, float width, float y)
    {
        return ScrollArea(g, draw, x, width, y, (sx, sw, sy) => PluginsList(g, draw, sx, sw - S(4), sy), true);
    }

    // Content below the tab strip that scrolls when the window is shorter than it. 'excluded': the content doesn't count towards the window's height.
    float ScrollArea(Graphics g, bool draw, float x, float width, float y, Func<float, float, float, float> list, bool excluded)
    {
        viewTop = y - S(8);
        var state = g.Save();
        if (draw) g.SetClip(new RectangleF(0, viewTop, ClientSize.Width, ClientSize.Height - viewTop)); // no transform: TextRenderer would ignore it, so the content is laid out shifted instead
        float shift = draw ? scroll : 0;
        scrolling = true;
        float end;
        try { end = list(x, width, y - shift) + shift; }
        finally { scrolling = false; g.Restore(state); }
        if (draw) { using (var bb = new SolidBrush(Bg)) g.FillRectangle(bb, 0, 0, ClientSize.Width, viewTop); TabStrip(g, true, false, S(18), S(14), ClientSize.Width - 2 * S(18)); } // TextRenderer ignores the clip: cover text that spilled above
        contentEnd = end;
        float view = ClientSize.Height - viewTop, content = end + S(16) - viewTop;
        scrollMax = Math.Max(0, content - view);
        if (scroll > scrollMax) scroll = scrollMax;
        if (draw && scrollMax > 0)
        {
            float th = Math.Max(S(24), view * view / content), ty = viewTop + (view - th) * (scroll / scrollMax);
            using (var p = Round(new RectangleF(ClientSize.Width - S(7), ty + S(3), S(3), th - S(6)), S(1.5f))) using (var b = new SolidBrush(Color.FromArgb(70, Ink))) g.FillPath(b, p);
        }
        return excluded ? y : end;
    }

    float PluginsList(Graphics g, bool draw, float x, float width, float y)
    {
        var pm = w.Plugins;
        y = Note(g, draw, x, width, y, Lang.T("settings.plugins.note"));
        if (pm == null) return y;
        if (pm.LastError != null) y = Note(g, draw, x, width, y - S(4), pm.LastError, Hot);

        if (draw) Txt(g, Upper(Lang.T("settings.plugins.installed")), fHead, Dim, x, y);
        y += S(22);
        if (pm.Installed.Count == 0 && pm.LoadErrors.Count == 0) y = Note(g, draw, x, width, y, Lang.T("settings.plugins.none"));
        foreach (var p in new List<Plugin>(pm.Installed)) y = InstalledRow(g, draw, x, width, y, pm, p);
        foreach (var kv in pm.LoadErrors) y = Note(g, draw, x, width, y, kv.Key + ": " + kv.Value, Warn);
        y += S(8);

        if (draw) Txt(g, Upper(Lang.T("settings.plugins.available")), fHead, Dim, x, y);
        if (!pm.CatalogLoading && pm.Catalog != null) SmallButton(g, draw, x + width, y + S(7), Lang.T("settings.plugins.refresh"), () => pm.FetchCatalog(), false);
        y += S(22);
        if (pm.CatalogLoading) y = Note(g, draw, x, width, y, Lang.T("settings.plugins.loading"));
        else if (pm.CatalogError != null)
        {
            y = Note(g, draw, x, width, y, Lang.F("settings.plugins.error", pm.CatalogError), Warn);
            y = ButtonRow(g, draw, x, width, y - S(4), new[] { Lang.T("settings.plugins.retry") }, new Action[] { () => pm.FetchCatalog() }) + S(12);
        }
        else if (pm.Catalog != null)
        {
            int shown = 0;
            foreach (var e in pm.Catalog) { if (pm.Find(e.Id) != null) continue; y = CatalogRow(g, draw, x, width, y, pm, e); shown++; }
            if (shown == 0) y = Note(g, draw, x, width, y, Lang.T("settings.plugins.empty"));
        }
        y += S(4);
        return ButtonRow(g, draw, x, width, y, new[] { Lang.T("settings.plugins.fromfile"), Lang.T("settings.plugins.folder"), Lang.T("settings.plugins.make") },
            new Action[] { InstallFromFile, () => pm.OpenFolder(), () => WidgetForm.OpenLink(PluginManager.DocsUrl) });
    }

    float InstalledRow(Graphics g, bool draw, float x, float width, float y, PluginManager pm, Plugin p)
    {
        string id = p.Info.Id; bool on = !pm.Disabled.Contains(id);
        float cy = y + S(15);
        var cb = new RectangleF(x, cy - S(9), S(18), S(18));
        if (draw) Check(g, cb, on);
        Add(Inflate(cb, S(4)), () => pm.SetEnabled(p, !on), draw);

        float bx = x + width;
        bx = SmallButton(g, draw, bx, cy, Lang.T("settings.plugins.remove"), () => ConfirmRemove(pm, p), false);
        if (p.Running && (p.Settings.Count > 0 || p.Hotkeys.Count > 0))
            bx = SmallButton(g, draw, bx, cy, Lang.T("settings.plugins.options") + (pluginOpen == id ? "  \u25B4" : "  \u25BE"), () => pluginOpen = pluginOpen == id ? null : id, pluginOpen == id);
        var upd = pm.UpdateFor(p);
        if (upd != null) bx = SmallButton(g, draw, bx, cy, pm.Busy == id ? Lang.T("settings.plugins.installing") : Lang.F("settings.plugins.update", upd.Version), pm.Busy == null ? (Action)(() => pm.Install(upd)) : null, true);
        NameLine(g, draw, x + S(30), bx - S(8), y, p.Info.Name, p.Info.Version, on);
        y += S(30);

        string blocker = p.Info.Blocker(WidgetForm.AppVersionText);
        if (p.Error != null) y = Note(g, draw, x + S(30), width - S(30), y - S(4), Lang.F("settings.plugins.failed", p.Error), Hot);
        else if (blocker != null) y = Note(g, draw, x + S(30), width - S(30), y - S(4), Lang.F("settings.plugins.needs", blocker), Warn);
        else y = Note(g, draw, x + S(30), width - S(30), y - S(4), About(p.Info));
        if (pluginOpen == id && p.Running) y = PluginOptions(g, draw, x + S(30), width - S(30), y - S(2), p);
        return y;
    }

    float CatalogRow(Graphics g, bool draw, float x, float width, float y, PluginManager pm, PluginInfo e)
    {
        float cy = y + S(15);
        string blocker = e.Blocker(WidgetForm.AppVersionText);
        float bx = x + width;
        if (pm.Busy == e.Id) bx = SmallButton(g, draw, bx, cy, Lang.T("settings.plugins.installing"), null, true);
        else bx = SmallButton(g, draw, bx, cy, Lang.T("settings.plugins.install"), blocker == null && pm.Busy == null ? (Action)(() => ConfirmInstall(pm, e)) : null, true);
        NameLine(g, draw, x, bx - S(8), y, e.Name, e.Version, true);
        y += S(30);
        y = Note(g, draw, x, width, y - S(4), About(e));
        if (blocker != null) y = Note(g, draw, x, width, y - S(6), Lang.F("settings.plugins.needs", blocker), Warn);
        return y;
    }

    static string About(PluginInfo i)
    {
        string by = i.Author == "" ? "" : Lang.F("settings.plugins.by", i.Author);
        return i.Description == "" ? by : by == "" ? i.Description : i.Description + "  \u00B7  " + by;
    }

    // "Name  1.0.0", cut to fit before the buttons.
    void NameLine(Graphics g, bool draw, float x, float right, float y, string name, string version, bool on)
    {
        if (!draw) return;
        float vw = TextRenderer.MeasureText(version, fSmall).Width;
        var nr = Rectangle.Round(new RectangleF(x, y, Math.Max(S(20), right - x - vw - S(6)), S(30)));
        TextRenderer.DrawText(g, name, fBold, nr, on ? Ink : Dim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        float nw = Math.Min(nr.Width, TextRenderer.MeasureText(name, fBold).Width);
        TextRenderer.DrawText(g, version, fSmall, Rectangle.Round(new RectangleF(x + nw + S(2), y + S(1), vw + S(4), S(30))), Dim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }

    // A small button, right-aligned at `right`, vertically centred on cy; returns the space left of it.
    float SmallButton(Graphics g, bool draw, float right, float cy, string label, Action click, bool accent)
    {
        float bw = TextRenderer.MeasureText(label, fSmall).Width + S(18);
        var r = new RectangleF(right - bw, cy - S(12), bw, S(24));
        if (draw)
        {
            using (var p = Round(r, S(6)))
            {
                Color fill = click == null ? Color.FromArgb(6, 255, 255, 255) : accent ? Color.FromArgb(Hover(r) ? 70 : 46, Acc) : Hover(r) ? Color.FromArgb(22, 255, 255, 255) : Raised;
                using (var b = new SolidBrush(fill)) g.FillPath(b, p);
                using (var pen = new Pen(accent && click != null ? Color.FromArgb(140, Acc) : Line)) g.DrawPath(pen, p);
            }
            Center(g, label, fSmall, click == null ? Dim : Ink, r);
        }
        if (click != null) Add(r, click, draw);
        return r.Left - S(6);
    }

    float PluginOptions(Graphics g, bool draw, float x, float width, float y, Plugin p)
    {
        foreach (var st in new List<PluginSetting>(p.Settings))
        {
            var o = st; string cur = p.GetSetting(o.Key) ?? "";
            if (o.Kind == 0) y = Toggle(g, draw, x, width, y, o.Title, cur == "1", () => p.SetSetting(o.Key, cur == "1" ? "0" : "1"));
            else if (o.Kind == 1) y = Choice(g, draw, x, width, y, o.Title, o.Options, Array.IndexOf(o.Options, cur), i => p.SetSetting(o.Key, o.Options[i]));
            else y = ValueRow(g, draw, x, width, y, o.Title, cur, () => w.ShowInput(this, o.Title, o.Title, cur, v => p.SetSetting(o.Key, v)));
        }
        foreach (var hk in new List<PluginHotkey>(p.Hotkeys))
        {
            var h = hk;
            string v = h.Shortcut == "" ? Lang.T("settings.plugins.shortcut.off") : h.Failed ? Lang.F("settings.plugins.shortcut.busy", h.Shortcut) : h.Shortcut;
            y = ValueRow(g, draw, x, width, y, h.Title, v, () => w.ShowInput(this, h.Title, Lang.T("settings.plugins.shortcut.prompt"), h.Shortcut, s =>
            {
                s = s.Trim(); uint a, b;
                if (s == "" || PluginManager.ParseShortcut(s, out a, out b)) p.SetShortcut(h, s);
            }));
        }
        return y + S(4);
    }

    // A name on the left and its value on the right; a click edits it.
    float ValueRow(Graphics g, bool draw, float x, float width, float y, string label, string value, Action click)
    {
        var row = new RectangleF(x - S(4), y, width + S(8), S(30));
        if (draw)
        {
            if (Hover(row)) using (var p = Round(row, S(6))) using (var b = new SolidBrush(Color.FromArgb(8, 255, 255, 255))) g.FillPath(b, p);
            TextRenderer.DrawText(g, label, fText, Rectangle.Round(new RectangleF(x, y, width * 0.5f, S(30))), Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            var vr = new RectangleF(x + width * 0.5f, y + S(3), width * 0.5f, S(24));
            using (var p = Round(vr, S(6)))
            {
                using (var b = new SolidBrush(Raised)) g.FillPath(b, p);
                using (var pen = new Pen(Line)) g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, value == "" ? "\u2014" : value, fSmall, Rectangle.Round(new RectangleF(vr.X + S(8), vr.Y, vr.Width - S(16), vr.Height)), value == "" ? Dim : Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
        Add(row, click, draw);
        return y + S(32);
    }

    void ConfirmInstall(PluginManager pm, PluginInfo e)
    {
        string text = Lang.F("settings.plugins.confirm", e.Name, e.Author == "" ? "?" : e.Author);
        if (MessageBox.Show(this, text, Lang.T("settings.tab.plugins"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            pm.Install(e);
    }

    void ConfirmRemove(PluginManager pm, Plugin p)
    {
        if (MessageBox.Show(this, Lang.F("settings.plugins.confirm.remove", p.Info.Name), Lang.T("settings.tab.plugins"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
        {
            if (pluginOpen == p.Info.Id) pluginOpen = null;
            pm.Remove(p);
        }
    }

    void InstallFromFile()
    {
        var pm = w.Plugins; if (pm == null) return;
        using (var dlg = new OpenFileDialog { Filter = Lang.T("settings.plugins.filter") + " (*.zip)|*.zip", Title = Lang.T("settings.plugins.fromfile").TrimEnd('\u2026', '.') })
            if (dlg.ShowDialog(this) == DialogResult.OK) pm.InstallFile(dlg.FileName);
    }

    // ------------------------------------------------------------------ pieces
    float Toggle(Graphics g, bool draw, float x, float width, float y, string label, bool on, Action click)
    {
        float cy = y + S(15);
        var row = new RectangleF(x - S(4), y, width + S(8), S(30));
        if (draw)
        {
            if (Hover(row)) using (var p = Round(row, S(6))) using (var b = new SolidBrush(Color.FromArgb(8, 255, 255, 255))) g.FillPath(b, p);
            Check(g, new RectangleF(x, cy - S(9), S(18), S(18)), on);
            TextRenderer.DrawText(g, label, fText, Rectangle.Round(new RectangleF(x + S(30), y, width - S(30), S(30))), Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
        Add(row, click, draw);
        return y + S(32);
    }

    float ButtonRow(Graphics g, bool draw, float x, float width, float y, string[] labels, Action[] clicks)
    {
        float bx = x;
        for (int i = 0; i < labels.Length; i++)
        {
            float bw = TextRenderer.MeasureText(labels[i], fText).Width + S(28);
            if (bx > x && bx + bw > x + width) { bx = x; y += S(38); }
            var r = new RectangleF(bx, y, bw, S(30));
            if (draw)
            {
                using (var p = Round(r, S(6)))
                {
                    using (var b = new SolidBrush(Hover(r) ? Color.FromArgb(22, 255, 255, 255) : Raised)) g.FillPath(b, p);
                    using (var pen = new Pen(Line)) g.DrawPath(pen, p);
                }
                Center(g, labels[i], fText, Ink, r);
            }
            Add(r, clicks[i], draw);
            bx += bw + S(8);
        }
        return y + S(30);
    }


    float Note(Graphics g, bool draw, float x, float width, float y, string text) { return Note(g, draw, x, width, y, text, Dim); }

    float Note(Graphics g, bool draw, float x, float width, float y, string text, Color c)
    {
        var sz = g.MeasureString(text, fSmall, (int)width);
        if (draw) using (var b = new SolidBrush(c)) g.DrawString(text, fSmall, b, new RectangleF(x, y, width, sz.Height + 2));
        return y + sz.Height + S(12);
    }

    float Choice(Graphics g, bool draw, float x, float width, float y, string label, string[] options, int sel, Action<int> pick)
    {
        if (label != null) { if (draw) Txt(g, Upper(label), fHead, Dim, x, y); y += S(20); }
        var bar = new RectangleF(x, y, width, S(32));
        if (draw) using (var p = Round(bar, S(8))) using (var b = new SolidBrush(Raised)) g.FillPath(b, p);
        float sw = width / options.Length;
        for (int i = 0; i < options.Length; i++)
        {
            var r = new RectangleF(x + i * sw + S(3), y + S(3), sw - S(6), S(26)); int k = i;
            if (draw)
            {
                if (sel == i) using (var p = Round(r, S(6))) using (var b = new SolidBrush(Color.FromArgb(46, Acc))) g.FillPath(b, p);
                else if (Hover(r)) using (var p = Round(r, S(6))) using (var b = new SolidBrush(Color.FromArgb(10, 255, 255, 255))) g.FillPath(b, p);
                Center(g, options[i], sel == i ? fBold : fText, sel == i ? Ink : Dim, r);
            }
            Add(r, () => pick(k), draw);
        }
        return y + S(32) + S(16);
    }

    float Strip(Graphics g, bool draw, float x, float width, float y, string key, string name)
    {
        float sz = S(20), gap = S(7);
        if (draw && name != null) Txt(g, name, fSmall, Dim, x, y + S(1));
        float sx = x + (name != null ? g.MeasureString(name, fSmall).Width + S(8) : 0), sy = y;
        Color cur = w.ColorOf(key);
        foreach (var c in Swatches)
        {
            if (sx + sz > x + width) { sx = x + (name != null ? g.MeasureString(name, fSmall).Width + S(8) : 0); sy += sz + gap; }
            var r = new RectangleF(sx, sy, sz, sz); Color col = c;
            if (draw)
            {
                using (var b = new SolidBrush(c)) g.FillEllipse(b, r);
                if (c.ToArgb() == cur.ToArgb()) using (var p = new Pen(Ink, 2 * d)) g.DrawEllipse(p, Inflate(r, S(3)));
                else if (Hover(r)) using (var p = new Pen(Color.FromArgb(120, Ink), 1.5f * d)) g.DrawEllipse(p, Inflate(r, S(2)));
            }
            Add(r, () => w.SetColor(key, col), draw);
            sx += sz + gap;
        }
        return sy + sz + S(8);
    }

    void Check(Graphics g, RectangleF r, bool on)
    {
        using (var p = Round(r, S(5)))
        {
            if (on) using (var b = new SolidBrush(Acc)) g.FillPath(b, p);
            else using (var pen = new Pen(Hover(Inflate(r, S(4))) ? Ink : Line, 1.5f * d)) g.DrawPath(pen, p);
        }
        if (!on) return;
        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, u = 3.2f * d;
        using (var pen = new Pen(Bg, 2f * d) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            g.DrawLines(pen, new[] { new PointF(cx - u * 1.2f, cy), new PointF(cx - u * 0.3f, cy + u * 0.9f), new PointF(cx + u * 1.3f, cy - u * 1.0f) });
    }

    void Chip(Graphics g, RectangleF r, string text, bool on, bool sectionOn)
    {
        using (var p = Round(r, r.Height / 2))
        {
            if (on) using (var b = new SolidBrush(Color.FromArgb(sectionOn ? 46 : 22, Acc))) g.FillPath(b, p);
            using (var pen = new Pen(on ? Color.FromArgb(sectionOn ? 140 : 70, Acc) : (Hover(r) ? Dim : Line))) g.DrawPath(pen, p);
        }
        Center(g, text, fSmall, on && sectionOn ? Ink : Dim, r);
    }

    void Arrow(Graphics g, RectangleF r, bool up, bool enabled)
    {
        if (enabled && Hover(r)) using (var p = Round(r, S(5))) using (var b = new SolidBrush(Color.FromArgb(16, 255, 255, 255))) g.FillPath(b, p);
        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, a = 4 * d;
        using (var pen = new Pen(enabled ? Ink : Color.FromArgb(50, Ink), 1.6f * d) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            g.DrawLines(pen, up ? new[] { new PointF(cx - a, cy + a / 2), new PointF(cx, cy - a / 2), new PointF(cx + a, cy + a / 2) }
                               : new[] { new PointF(cx - a, cy - a / 2), new PointF(cx, cy + a / 2), new PointF(cx + a, cy - a / 2) });
    }

    static RectangleF Inflate(RectangleF r, float v) { r.Inflate(v, v); return r; }

    static void Txt(Graphics g, string t, Font f, Color c, float x, float y)
    {
        TextRenderer.DrawText(g, t, f, new Point((int)Math.Round(x), (int)Math.Round(y)), c, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }

    static void Center(Graphics g, string t, Font f, Color c, RectangleF r)
    {
        TextRenderer.DrawText(g, t, f, Rectangle.Round(r), c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    static GraphicsPath Round(RectangleF r, float rad) { return MenuLook.Round(r, rad); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { fText.Dispose(); fBold.Dispose(); fSmall.Dispose(); fHead.Dispose(); }
        base.Dispose(disposing);
    }
}
