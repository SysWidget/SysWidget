// SysWidget - taskbar mode: the widget sits in the Windows taskbar, between the app icons and the tray.
//
// Windows 11 has no supported way to add an element to its taskbar (the old deskbands are gone, and a window
// made a child of the taskbar dies with Explorer). So the widget stays what it always was, a small topmost
// window, and is placed on the taskbar's own rectangle, next to the notification area. A light timer follows
// the taskbar: Explorer restarting, auto-hide, the tray growing, another monitor, a fullscreen app. The
// taskbar itself is only ever read (its window rectangles), never touched, so nothing here can break it.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

sealed partial class WidgetForm
{
    bool tbMode, tbAway, tbVert;                 // on; its taskbar is hidden (auto-hide, restarting); the taskbar is on a side
    int tbEdge = 3;                              // the edge the taskbar is on: 0 left, 1 top, 2 right, 3 bottom
    bool tbLeft, tbScanFailed; int tbSuppressed;                // tbLeft: the strip goes at the left end of the taskbar (icons centred) instead of by the tray
    string tbScreen = "";                        // the monitor whose taskbar it sits on ("" = the main one)
    int tbPreX = int.MinValue, tbPreY = int.MinValue; // where the widget was before, kept in the settings for the way back
    Point tbSpot = new Point(int.MinValue, 0);
    int tbSampleAt, tbLiftPx; Point tbSamplePt;   // the colour is read from the taskbar every ~1.2 s; how far the card floats from the strip
    Color tbColor; bool tbColorKnown; bool tbUserAccent, tbUserLight; // the taskbar's colour; the widget's own theme setting, kept for the way back
    readonly System.Windows.Forms.Timer tbTimer = new System.Windows.Forms.Timer { Interval = 250 };
    static readonly int WM_TASKBARCREATED = Program.RegisterWindowMessage("TaskbarCreated");

    struct TbInfo { public bool Ok, Visible, Vertical; public Rectangle Bar, Tray, Mon; public int Edge; public IntPtr Hwnd; }

    Screen TbScreen()
    {
        if (tbScreen != "") foreach (var sc in Screen.AllScreens) if (sc.DeviceName == tbScreen) return sc;
        return Screen.PrimaryScreen;
    }

    // Reads where the taskbar of the chosen monitor is (the main one is Shell_TrayWnd, the others Shell_SecondaryTrayWnd).
    TbInfo FindTaskbar()
    {
        var t = new TbInfo(); var sc = TbScreen(); t.Mon = sc.Bounds;
        var bars = new List<IntPtr>();
        IntPtr w = FindWindow("Shell_TrayWnd", null); if (w != IntPtr.Zero) bars.Add(w);
        w = IntPtr.Zero;
        while (bars.Count < 16 && (w = FindWindowEx(IntPtr.Zero, w, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) bars.Add(w);
        foreach (var h in bars)
        {
            RECT r; if (!GetWindowRect(h, out r)) continue;
            var rc = new Rectangle(r.L, r.T, r.R - r.L, r.B - r.T);
            if (rc.Width <= 0 || rc.Height <= 0 || !rc.IntersectsWith(t.Mon)) continue;
            t.Hwnd = h; t.Bar = rc; t.Vertical = rc.Height > rc.Width;
            var vis = Rectangle.Intersect(rc, t.Mon);
            if (!t.Vertical) { t.Edge = rc.Y + rc.Height / 2 < t.Mon.Y + t.Mon.Height / 2 ? 1 : 3; t.Visible = vis.Height * 2 >= rc.Height; }
            else { t.Edge = rc.X + rc.Width / 2 < t.Mon.X + t.Mon.Width / 2 ? 0 : 2; t.Visible = vis.Width * 2 >= rc.Width; }
            IntPtr tn = FindWindowEx(h, IntPtr.Zero, "TrayNotifyWnd", null); // the tray icons and the clock
            if (tn != IntPtr.Zero && GetWindowRect(tn, out r))
            {
                var tr = new Rectangle(r.L, r.T, r.R - r.L, r.B - r.T);
                if (tr.Width > 0 && tr.Height > 0 && rc.Contains(tr)) t.Tray = tr;
            }
            t.Ok = true;
            break;
        }
        return t;
    }

    // ---- where the icons are. Windows 11's taskbar is drawn by XAML, so its buttons have no windows of their own;
    // UI Automation (what screen readers use) lists them with their rectangles. That is read only when something may
    // have changed (the taskbar says its contents changed, Explorer restarted, the tray moved, every 30 s as a safety
    // net) and on a background thread; between those the widget only does a few window-rectangle reads.
    List<Rectangle> tbIcons;            // every button on the taskbar (null: not known, then only the tray is avoided)
    IntPtr tbIconsBar;                  // the taskbar window they were read from
    volatile int tbScanAt;              // Environment.TickCount of the last request to look again (0: none wanted)
    int tbScanned; bool tbScanning, tbNoRoom;
    internal int tbBurstUntil, tbBurstLast;   // after Explorer restarts its buttons appear a little at a time: look again every second for a few seconds
    internal void TbBurst() { tbBurstUntil = (Environment.TickCount + 6000) | 1; tbBurstLast = Environment.TickCount - 1000; }
    object tbHooked;

    void TbWantScan() { tbScanAt = Environment.TickCount | 1; }

    void TbScan(IntPtr bar)
    {
        if (tbScanning) return;
        tbScanning = true; tbScanned = Environment.TickCount; tbScanAt = 0;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate
        {
            List<Rectangle> list = null;
            try { list = TbIconScanner.Read(bar, this); } catch { }
            try { BeginInvoke((MethodInvoker)delegate { tbScanning = false; bool none = list == null || list.Count == 0; if (TbKeepOld(tbIconsBar == bar ? tbIcons : null, list, ref tbSuppressed)) TbWantScan(); /* a menu or flyout on the taskbar hides its buttons from UI Automation for a moment: keep the last good list and look again */ else { tbIcons = list; tbIconsBar = bar; tbScanFailed = none; } if (tbMode) TbTick(); }); } catch { tbScanning = false; }
        });
    }

    // UI Automation lives in its own class so its assemblies load only when taskbar mode is on.
    static class TbIconScanner
    {
        public static List<Rectangle> Read(IntPtr bar, WidgetForm owner)
        {
            var el = System.Windows.Automation.AutomationElement.FromHandle(bar);
            var ct = System.Windows.Automation.AutomationElement.ControlTypeProperty;
            var cond = new System.Windows.Automation.OrCondition(
                new System.Windows.Automation.PropertyCondition(ct, System.Windows.Automation.ControlType.Button),
                new System.Windows.Automation.PropertyCondition(ct, System.Windows.Automation.ControlType.SplitButton)); // buttons only: a taskbar menu's items must not pass for icons
            var cr = new System.Windows.Automation.CacheRequest();
            cr.Add(System.Windows.Automation.AutomationElement.BoundingRectangleProperty);
            cr.TreeScope = System.Windows.Automation.TreeScope.Element;
            var list = new List<Rectangle>();
            using (cr.Activate())
            {
                foreach (System.Windows.Automation.AutomationElement e in el.FindAll(System.Windows.Automation.TreeScope.Descendants, cond))
                {
                    var r = e.Cached.BoundingRectangle;
                    if (double.IsInfinity(r.Width) || r.Width < 1 || r.Height < 1) continue;
                    list.Add(new Rectangle((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height)));
                }
            }
            if (owner.tbHooked == null || owner.tbIconsBar != bar) Hook(el, owner);
            return list;
        }
        // The taskbar tells us when buttons come or go: that is the cue to look again.
        static void Hook(System.Windows.Automation.AutomationElement el, WidgetForm owner)
        {
            try
            {
                System.Windows.Automation.Automation.RemoveAllEventHandlers();
                System.Windows.Automation.Automation.AddStructureChangedEventHandler(el, System.Windows.Automation.TreeScope.Subtree,
                    new System.Windows.Automation.StructureChangedEventHandler(delegate { owner.TbWantScan(); }));
                owner.tbHooked = el;
            }
            catch { }
        }
        public static void Unhook() { try { System.Windows.Automation.Automation.RemoveAllEventHandlers(); } catch { } }
    }

    // ---- choosing the place. Everything is measured along the taskbar (x for a bottom or top taskbar, y for one on a
    // side): `busy` are the stretches taken by buttons and the tray. The strip goes in the free stretch nearest the tray
    // that is long enough, flush against the tray side of it; icons on the left, in the middle, on the right, or the
    // whole bar mirrored (a right-to-left language) all come out of the same rule. No stretch long enough: -1 (hide).
    internal static int TbPickGap(int barA, int barB, List<int[]> busy, int trayA, int trayB, int len, int margin, bool left = false)
    {
        var iv = new List<int[]>();
        foreach (var b in busy) { int a = Math.Max(barA, b[0] - margin), e = Math.Min(barB, b[1] + margin); if (e > a) iv.Add(new[] { a, e }); }
        iv.Sort((p, q) => p[0].CompareTo(q[0]));
        int cursor = barA, best = -1; double bestDist = double.MaxValue;
        double tray = left ? barA - 100000.0 : trayB > trayA ? (trayA + trayB) / 2.0 : barB; // `left`: the free stretch nearest the start of the bar, flush against its start
        for (int i = 0; i <= iv.Count; i++)
        {
            int gA = cursor, gB = i < iv.Count ? iv[i][0] : barB;
            if (i < iv.Count) cursor = Math.Max(cursor, iv[i][1]); 
            if (gB - gA < len) continue;
            int pos = tray >= gB ? gB - len : tray <= gA ? gA : (int)(tray - len / 2.0);
            double d = Math.Abs(pos + len / 2.0 - tray);
            if (d < bestDist) { bestDist = d; best = pos; }
        }
        return best;
    }

    // ---- fitting. Nothing for the user to press: the full strip goes where it fits (by the tray, or at the left end);
    // where it fits nowhere the same stats become small cells (icon over value); where even those don't fit, the last
    // stats are left out until they do. The choice of stats in the settings is never touched. Decided from the icons'
    // positions, so it follows apps being opened and closed.
    bool tbCompact; readonly HashSet<string> tbSkip = new HashSet<string>(); int tbChooseKey, tbChooseAt;
    internal bool CompactNow { get { return tbMode && tbCompact && !tbVert; } }

    int TbKey(TbInfo t)
    {
        int h = t.Tray.X * 31 + t.Tray.Width * 7 + t.Bar.Width + (tbLeft ? 1 : 0) + (tbScanFailed ? 3 : 0);
        if (tbIcons != null) foreach (var r in tbIcons) h = h * 31 + r.Left * 7 + r.Right;
        return h;
    }

    bool TbChoose(TbInfo t)
    {
        if (t.Vertical || tbIcons == null || tbIconsBar != t.Hwnd || tbScanFailed) return false;
        float k = t.Bar.Height / 48f; if (k < 0.5f) k = 1f;
        int margin = (int)Math.Round(8 * k), trayA = 0, trayB = 0;
        var busy = new List<int[]>();
        if (t.Tray.Width > 0) { trayA = t.Tray.Left; trayB = t.Tray.Right; busy.Add(new[] { trayA, trayB }); }
        else busy.Add(new[] { t.Bar.Right - (int)Math.Round(130 * k), t.Bar.Right });
        foreach (var r in tbIcons) if (r.IntersectsWith(t.Bar) && !(t.Tray.Width > 0 && t.Tray.Contains(r))) busy.Add(new[] { r.Left, r.Right });
        Func<bool> fits = () => TbPickGap(t.Bar.Left, t.Bar.Right, busy, trayA, trayB, MiniWidth(), margin, tbLeft) >= 0;
        bool oc = tbCompact; var os = new HashSet<string>(tbSkip);
        tbSkip.Clear(); tbCompact = false;
        bool ok = fits();
        if (!ok)
        {
            tbCompact = true; ok = fits();
            if (!ok)
            {
                var shown = new List<string>(); foreach (var id in Sections()) if (ShownNow(id, true)) shown.Add(id);
                for (int i = shown.Count - 1; i > 0 && !ok; i--) { tbSkip.Add(shown[i]); ok = fits(); }
            }
        }
        if (!ok) { tbCompact = false; tbSkip.Clear(); } // nothing fits: the strip hides
        return oc != tbCompact || !tbSkip.SetEquals(os);
    }

    // A reading that is empty, or much shorter than the last good one, is what a taskbar menu or flyout causes while it
    // is open (UI Automation then shows the menu's items and no buttons): the last good list stays and the taskbar is
    // read again. A shortfall that lasts (several readings) is taken as real.
    internal static bool TbKeepOld(List<Rectangle> prev, List<Rectangle> next, ref int suppressed)
    {
        bool none = next == null || next.Count == 0, good = prev != null && prev.Count > 0;
        bool shrunk = !none && good && prev.Count >= 4 && next.Count * 2 < prev.Count && suppressed < 4;
        if (shrunk) suppressed++; else suppressed = 0;
        return (none && good) || shrunk;
    }

    // Puts the widget in its place (also after every layout change). False: there is no taskbar to sit on.
    bool PlaceInTaskbar() { return PlaceAt(FindTaskbar(), true); }

    bool PlaceAt(TbInfo t, bool snap)
    {
        if (!t.Ok) return false;
        tbEdge = t.Edge;
        if (!t.Visible) return true; // hidden by auto-hide: the window is hidden too, and stays where it is
        Point body;
        if (!TbCompute(t, out body)) return true; // no room: tbNoRoom is set, the widget hides itself
        TbMoveTo(new Point(body.X - M, body.Y - M), snap);
        return true;
    }

    // Where the panel's top-left goes right now (false: no taskbar, hidden, or no room). For code that sizes the
    // strip itself (a new song title while a card is open) and must not put it anywhere else.
    bool TbBodyNow(out Point body)
    {
        body = Point.Empty; var t = FindTaskbar();
        return t.Ok && t.Visible && TbCompute(t, out body);
    }

    bool TbCompute(TbInfo t, out Point body)
    {
        body = Point.Empty;
        float k = (t.Vertical ? t.Bar.Width : t.Bar.Height) / 48f; if (k < 0.5f) k = 1f; // the taskbar's size relative to 100%
        int margin = (int)Math.Round(8 * k);
        var busy = new List<int[]>();
        Func<Rectangle, int[]> span = r => t.Vertical ? new[] { r.Top, r.Bottom } : new[] { r.Left, r.Right };
        int trayA = 0, trayB = 0;
        if (t.Tray.Width > 0) { var sp = span(t.Tray); trayA = sp[0]; trayB = sp[1]; busy.Add(sp); }
        else busy.Add(t.Vertical ? new[] { t.Bar.Bottom - (int)Math.Round(130 * k), t.Bar.Bottom } : new[] { t.Bar.Right - (int)Math.Round(130 * k), t.Bar.Right }); // no tray found: room for the clock
        if (tbIcons != null && tbIconsBar == t.Hwnd) foreach (var r in tbIcons) if (r.IntersectsWith(t.Bar) && !(t.Tray.Width > 0 && t.Tray.Contains(r))) busy.Add(span(r));
        int len = t.Vertical ? H : W;
        int a = t.Vertical ? t.Bar.Top : t.Bar.Left, b = t.Vertical ? t.Bar.Bottom : t.Bar.Right;
        int pos = tbScanFailed && tbIconsBar == t.Hwnd ? -1 : TbPickGap(a, b, busy, trayA, trayB, len, margin, tbLeft); // icons unreadable: hide rather than guess and cover one
        tbNoRoom = pos < 0;
        if (tbNoRoom) return false;
        body = t.Vertical ? new Point(t.Bar.X + (t.Bar.Width - W) / 2, pos) : new Point(pos, t.Bar.Y + (t.Bar.Height - H) / 2);
        tbLiftPx = (int)Math.Round(((t.Vertical ? t.Bar.Width - W : t.Bar.Height - H) / 2f) + 10 * k); // the card floats a little clear of the taskbar
        tbSamplePt = t.Vertical ? new Point(t.Edge == 0 ? t.Bar.Left + 2 : t.Bar.Right - 3, body.Y + H / 2) : new Point(body.X + W / 2, t.Edge == 1 ? t.Bar.Bottom - 3 : t.Bar.Top + 2);
        return true;
    }

    // ---- moving: a change of place (an app opened and pushed the strip aside) glides there instead of jumping.
    PointF tbPos; Point tbTarget = new Point(int.MinValue, 0); double tbMoveAt;
    readonly FrameTimer tbAnim = new FrameTimer();
    readonly System.Diagnostics.Stopwatch tbClock = System.Diagnostics.Stopwatch.StartNew();

    void TbMoveTo(Point want, bool snap)
    {
        if (want == tbTarget && Location == want) return;
        tbTarget = want;
        bool far = Math.Abs(want.X - Location.X) + Math.Abs(want.Y - Location.Y) > 600 * dpi;
        if (snap || far || !Visible || Motion == 0 || selfTesting || hidden || fsHiddenNow) { tbAnim.Stop(); Location = want; tbPos = want; return; }
        if (!tbAnim.Enabled) { tbPos = Location; tbMoveAt = tbClock.Elapsed.TotalMilliseconds; tbAnim.Start(); }
    }

    void TbGlide()
    {
        double now = tbClock.Elapsed.TotalMilliseconds, dt = Math.Min(50, now - tbMoveAt); tbMoveAt = now;
        float f = 1f - (float)Math.Exp(-dt / 45.0); // ~95% of the way in 0.13 s
        tbPos = new PointF(tbPos.X + (tbTarget.X - tbPos.X) * f, tbPos.Y + (tbTarget.Y - tbPos.Y) * f);
        bool done = Math.Abs(tbTarget.X - tbPos.X) < 0.5f && Math.Abs(tbTarget.Y - tbPos.Y) < 0.5f;
        if (done) { tbAnim.Stop(); tbPos = tbTarget; }
        var p = new Point((int)Math.Round(tbPos.X), (int)Math.Round(tbPos.Y));
        if (p != Location) Location = p;
    }

    // Is the taskbar above the widget in the z-order (it comes to the front when clicked)?
    bool TbAbove(IntPtr bar)
    {
        int guard = 0;
        for (IntPtr w = GetWindow(Handle, GW_HWNDPREV); w != IntPtr.Zero && guard++ < 300; w = GetWindow(w, GW_HWNDPREV)) if (w == bar) return true;
        return false;
    }

    void TbInit()
    {
        tbTimer.Tick += delegate { TbTick(); };
        tbAnim.Tick += delegate { if (tbTarget.X != int.MinValue) TbGlide(); };
        if (!tbMode) return;
        onTop = true;
        tbPreX = posX; tbPreY = posY;
        var t = FindTaskbar();
        if (t.Ok && t.Vertical) { tbVert = true; W = MiniWidth(); H = Measure(); Size = WinSize(); }
        tbUserAccent = accentBg; tbUserLight = lightBg;
        TbWantScan();
        PlaceAt(t, true);
        TbTheme(true);
        tbTimer.Start();
        TbGuardStart();
    }

    // Every 250 ms while in taskbar mode (a few window-rectangle reads): follows the taskbar.
    int tbTrayKey;
    void TbTick()
    {
        if (!tbMode || !IsHandleCreated) return;
        var t = FindTaskbar(); tbBarNow = t.Hwnd;
        if (t.Ok && t.Vertical != tbVert && !islandOpen && !mLive && !morphing) { tbVert = t.Vertical; Relayout(); return; }
        // look at the icons again: the taskbar said so (after things settle), the tray moved, or it has been a while
        int key = t.Tray.X * 31 + t.Tray.Y * 7 + t.Tray.Width + t.Bar.Width * 3;
        if (key != tbTrayKey) { tbTrayKey = key; TbWantScan(); }
        int now = Environment.TickCount, want = tbScanAt;
        if (tbBurstUntil != 0) { if (unchecked(now - tbBurstUntil) > 0) tbBurstUntil = 0; else if (unchecked(now - tbBurstLast) >= 1000) { tbBurstLast = now; TbWantScan(); } }
        if (t.Ok && t.Visible && !tbScanning && ((want != 0 && now - want > 250 && now - tbScanned > 700) || now - tbScanned > 30000 || tbIconsBar != t.Hwnd)) TbScan(t.Hwnd);
        if (!t.Ok) tbIcons = null;
        bool away = !t.Ok || !t.Visible || tbNoRoom;
        if (away != tbAway) { tbAway = away; CheckFullscreen(); }
        else if (away && !hidden && !fsHiddenNow) CheckFullscreen(); // shown by hand while the taskbar is away: back out of sight
        if (inMove || mLive || morphing || sliding || islandOpen) return;
        if (t.Ok && t.Visible)
        {
            int ck = TbKey(t);
            if ((ck != tbChooseKey || unchecked(Environment.TickCount - tbChooseAt) > 2000) && !selfTesting)
            {
                tbChooseKey = ck; tbChooseAt = Environment.TickCount;
                if (TbChoose(t)) { Relayout(); return; }
            }
            PlaceAt(t, false);
            bool nowAway = tbNoRoom;
            if (nowAway != tbAway) { tbAway = nowAway; CheckFullscreen(); }
        }
        if (!away && !hidden && !fsHiddenNow && TbAbove(t.Hwnd)) KeepOnTop();
        if (++tbSampleAt >= 8 && !away && !islandOpen && !tbAnim.Enabled) { tbSampleAt = 0; TbTheme(false); } // follows the taskbar's colour (about every 1.2 s)
    }

    // The strip has no fill of its own in the taskbar: the stats are written straight on it (almost, but not quite,
    // transparent: a layered window passes clicks only through pixels with no alpha at all).
    Color StripFill(float open)
    {
        if (!tbMode) return panelBg;
        return Color.FromArgb(3, panelBg); // no widget shape at all: nothing visible, yet it catches the mouse
    }
    int TbLift { get { return tbMode ? tbLiftPx : 0; } }
    float StripOpen { get { return islandOpen ? Math.Min(1f, islandCurH / (10 * s)) : 0f; } }

    // Grayscale smoothing on the see-through strip (ClearType needs an opaque background).
    TextRenderingHint TextHint { get { return tbMode ? TextRenderingHint.AntiAliasGridFit : TextRenderingHint.ClearTypeGridFit; } }


    // ---- keeping the strip above the taskbar. Clicking the taskbar raises it over every other topmost window,
    // the strip included, until the strip is raised again; a reaction on the UI thread takes a couple of milliseconds,
    // which can be a frame on the screen. So a thread of its own listens for z-order changes (the desktop reports
    // them: EVENT_OBJECT_REORDER) and, the moment the taskbar is above the strip, puts the strip back directly above
    // the taskbar (not above everything: a menu or a flyout stays on top). Nothing here touches Explorer's windows:
    // it only reads their order, and moves our own window. The 250 ms timer stays as a safety net.
    [StructLayout(LayoutKind.Sequential)] struct TbMsg { public IntPtr h; public uint m; public IntPtr w, l; public uint t; public int x, y; }
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] static extern int TbGetMessage(out TbMsg m, IntPtr h, uint a, uint b);
    IntPtr tbMe; WinEventProc tbGuardProc; Thread tbGuard;

    void TbGuardStart()
    {
        if (tbGuard != null) return;
        tbMe = Handle; tbGuardProc = TbGuardEvent;
        tbGuard = new Thread(delegate ()
        {
            IntPtr h1 = IntPtr.Zero, h2 = IntPtr.Zero;
            try
            {
                h1 = SetWinEventHook(0x8004 /*EVENT_OBJECT_REORDER*/, 0x8004, IntPtr.Zero, tbGuardProc, 0, 0, 2 /*SKIPOWNPROCESS*/);
                h2 = SetWinEventHook(3 /*EVENT_SYSTEM_FOREGROUND*/, 3, IntPtr.Zero, tbGuardProc, 0, 0, 2);
                TbMsg m; while (TbGetMessage(out m, IntPtr.Zero, 0, 0) > 0) { }
            }
            catch { }
            finally { if (h1 != IntPtr.Zero) UnhookWinEvent(h1); if (h2 != IntPtr.Zero) UnhookWinEvent(h2); }
        }) { IsBackground = true, Name = "SysWidget z-order guard", Priority = ThreadPriority.AboveNormal };
        tbGuard.Start();
    }

    void TbGuardEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            IntPtr bar = tbBarNow, me = tbMe;
            if (!tbMode || bar == IntPtr.Zero || me == IntPtr.Zero || hidden || fsHiddenNow) return;
            bool covered = false; int g = 0;
            for (IntPtr w = GetWindow(me, GW_HWNDPREV); w != IntPtr.Zero && g++ < 300; w = GetWindow(w, GW_HWNDPREV)) if (w == bar) { covered = true; break; }
            if (!covered) return;
            IntPtr above = GetWindow(bar, GW_HWNDPREV); // the window just over the taskbar: we go under that one
            SetWindowPos(me, above == IntPtr.Zero ? HWND_TOPMOST : above, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        catch { }
    }

    IntPtr tbBarNow; // the taskbar window, for the z-order guard

    // ---- colours: in the taskbar the widget wears the taskbar's own colour (accent, dark, light, whatever Windows
    // shows), read from a pixel of the taskbar itself; the theme in the settings is for the floating widget only.
    [System.Runtime.InteropServices.DllImport("gdi32.dll", EntryPoint = "GetPixel")] static extern uint TbGetPixel(IntPtr dc, int x, int y);
    bool TbSample(out Color c)
    {
        c = Color.Empty; IntPtr dc = GetDC(IntPtr.Zero); if (dc == IntPtr.Zero) return false;
        try { uint v = TbGetPixel(dc, tbSamplePt.X, tbSamplePt.Y); if (v == 0xFFFFFFFF) return false; c = Color.FromArgb((int)(v & 0xFF), (int)((v >> 8) & 0xFF), (int)((v >> 16) & 0xFF)); return true; }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }

    void TbTheme(bool force)
    {
        Color c; if (!TbSample(out c)) return;
        if (!force && tbColorKnown && Math.Abs(c.R - tbColor.R) + Math.Abs(c.G - tbColor.G) + Math.Abs(c.B - tbColor.B) < 12) return;
        tbColor = Color.FromArgb(255, c); tbColorKnown = true;
        accentBg = false; lightBg = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 150;
        UpdateInk(); UpdatePanelColor();
    }

    void TbGiveBackTheme() { accentBg = tbUserAccent; lightBg = tbUserLight; tbColorKnown = false; UpdateInk(); UpdatePanelColor(); }

    // The icon in the menu: off -> the main monitor's taskbar -> each other monitor's taskbar -> off.
    void CycleTaskbar()
    {
        // each taskbar twice: first with the strip by the tray, then at the left end (for centred icons)
        var order = new List<string> { Screen.PrimaryScreen.DeviceName };
        foreach (var sc in Screen.AllScreens) if (!sc.Primary) order.Add(sc.DeviceName);
        int i = tbMode ? order.IndexOf(TbScreen().DeviceName) * 2 + (tbLeft ? 1 : 0) : -1;
        if (i + 1 < order.Count * 2) SetTaskbarMode(true, order[(i + 1) / 2], (i + 1) % 2 == 1); else SetTaskbarMode(false, "", false);
    }

    bool tbSuspended; // taskbar mode is on, but a fullscreen app is in front: the widget floats as the mini widget meanwhile

    void SetTaskbarMode(bool on, string screen, bool left = false, bool suspend = false)
    {
        tbSuspended = suspend;
        if (!IsHandleCreated) { tbMode = on; tbScreen = screen; tbLeft = left; return; }
        CloseIslandNow();
        ChangeAnimated(delegate
        {
            if (on && !tbMode) { tbPreX = BodyPos.X; tbPreY = BodyPos.Y; fsEdge = false; onTop = true; tbUserAccent = accentBg; tbUserLight = lightBg; }
            bool wasOn = tbMode;
            tbMode = on; tbScreen = screen; tbLeft = left; tbScanFailed = false; tbCompact = false; tbSkip.Clear(); tbChooseKey = 0; tbAway = false; tbVert = false; tbSpot = new Point(int.MinValue, 0);
            tbTimer.Enabled = on; tbAnim.Stop(); tbIcons = null; tbHooked = null; tbNoRoom = false; if (on) { TbWantScan(); TbGuardStart(); } else TbIconScanner.Unhook();
            if (on) { var t = FindTaskbar(); if (t.Ok && t.Vertical) tbVert = true; }
            if (!on && wasOn) TbGiveBackTheme();
            Relayout();
            if (on) TbTheme(true);
            if (!on)
            {
                if (anchor == "") { PlaceBody(ValidPosition(tbPreX, tbPreY)); AutoDirection(); }
                CheckFullscreen();
                Render();
            }
        });
        SetOnTop(true);
        SaveSettings();
    }

    // Anything that puts the widget somewhere else (the position picker) leaves taskbar mode first.
    void LeaveTaskbar()
    {
        if (!tbMode) return;
        tbMode = false; tbAway = false; TbGiveBackTheme(); tbTimer.Stop(); tbAnim.Stop(); tbIcons = null; TbIconScanner.Unhook(); tbHooked = null;
        Relayout();
        if (anchor == "") PlaceBody(ValidPosition(tbPreX, tbPreY));
        CheckFullscreen();
    }

    // Is the pointer over the open island in taskbar mode: the strip, the card, or the gap straight between them
    // (so moving up from a stat into its card keeps it open). Anything else on the taskbar, such as the tray's
    // arrow beside the strip, is outside, even where the card is wide enough to stand above it.
    bool TbOverIsland(Point p)
    {
        var cr = Rectangle.Round(Map(CardCanon(islandA, islandCurH), 0, 0)); var h = islandHome;
        if (h.Contains(p) || cr.Contains(p)) return true;
        Rectangle gap = Rectangle.Empty;
        if (!IslandVert)
        {
            int l = Math.Max(cr.Left, h.Left), r = Math.Min(cr.Right, h.Right);
            if (cr.Bottom <= h.Top) gap = new Rectangle(l, cr.Bottom, r - l, h.Top - cr.Bottom);
            else if (cr.Top >= h.Bottom) gap = new Rectangle(l, h.Bottom, r - l, cr.Top - h.Bottom);
        }
        else
        {
            int t = Math.Max(cr.Top, h.Top), b = Math.Min(cr.Bottom, h.Bottom);
            if (cr.Right <= h.Left) gap = new Rectangle(cr.Right, t, h.Left - cr.Right, b - t);
            else if (cr.Left >= h.Right) gap = new Rectangle(h.Right, t, cr.Left - h.Right, b - t);
        }
        return gap.Width > 0 && gap.Height > 0 && gap.Contains(p);
    }

    // Self-test: the pointer's path in taskbar mode with a narrow strip (so the card is wider than it).
    void TestTaskbarHover(TestLog log)
    {
        var savedMini = new HashSet<string>(hiddenMini); bool oldMini = miniPref, oldTb = tbMode; int oldDir = miniDir;
        try
        {
            tbMode = true; miniPref = true; miniDir = 1; hiddenMini.Clear(); Relayout();
            var ids = new List<string>(); foreach (var id in Sections()) if (IsLive(id)) ids.Add(id);
            if (ids.Count < 2) { log.Line("taskbar hover: not checked (fewer than two stats)"); return; }
            for (int i = 2; i < ids.Count; i++) hiddenMini.Add(ids[i]);
            Relayout();
            string last = ids[1];
            OpenIsland(last); RunAnimation(new List<double>());
            var h = islandHome; var cr = Rectangle.Round(Map(CardCanon(islandA, islandCurH), 0, 0));
            RectangleF seg; sectionRects.TryGetValue(last, out seg);
            int midY = h.Y + h.Height / 2;
            log.Check(OverWidget(new Point(h.X + (int)(seg.X + seg.Width / 2), midY)), "taskbar hover: over the stat keeps the card open");
            log.Check(OverWidget(new Point(cr.X + cr.Width / 2, cr.Y + cr.Height / 2)), "taskbar hover: over the card keeps it open");
            if (!IslandVert && cr.Bottom < h.Top) log.Check(OverWidget(new Point(Math.Max(cr.Left, h.Left) + 4, (cr.Bottom + h.Top) / 2)), "taskbar hover: crossing the gap from the stat to the card keeps it open");
            if (cr.Right > h.Right + 6) log.Check(!OverWidget(new Point(h.Right + 6, midY)), "taskbar hover: the tray beside the strip (under the card's width) is outside");
            else log.Warn("taskbar hover: card not wider than the strip on the right, tray check skipped");
            if (cr.Left < h.Left - 6) log.Check(!OverWidget(new Point(h.Left - 6, midY)), "taskbar hover: the icons beside the strip (under the card's width) are outside");
            CloseIslandNow();
        }
        finally { CloseIslandNow(); tbMode = oldTb; miniPref = oldMini; miniDir = oldDir; hiddenMini.Clear(); foreach (var x in savedMini) hiddenMini.Add(x); Relayout(); }
    }

    // ---- self-test: the same rule on made-up taskbars (1920 wide, 48 high, a 281 px tray at the right), so every
    // icon alignment is checked without touching the real taskbar's settings.
    void RunTaskbarTests(TestLog log)
    {
        TestTaskbarHover(log);
        Func<int, int, int[]> r = (a, b) => new[] { a, b };
        int W0 = 1920, trayA = 1639, trayB = 1920, len = 380, m = 8;
        Func<List<int[]>, int> pick = busy => { busy.Add(r(trayA, trayB)); return TbPickGap(0, W0, busy, trayA, trayB, len, m); };
        Func<int, int, int, List<int[]>> icons = (start, count, step) => { var l = new List<int[]>(); for (int i = 0; i < count; i++) l.Add(r(start + i * step, start + i * step + 44)); return l; };
        int p;
        Func<List<int[]>, int[], List<int[]>> with = (l, x) => { l.Add(x); return l; };
        // left aligned: Start + 6 apps on the left; the strip sits flush against the tray
        p = pick(icons(0, 8, 44)); log.Check(p == trayA - m - len, "taskbar, icons left: flush against the tray (" + p + ")");
        // centred: 8 icons around the middle
        p = pick(icons(960 - 4 * 44, 8, 44)); log.Check(p == trayA - m - len, "taskbar, icons centred: flush against the tray (" + p + ")");
        // centred with many apps: the icons reach right up to the strip's place; it must not overlap one
        var many = icons(960 - 14 * 44, 28, 44); p = pick(many);
        bool clear = true; if (p >= 0) foreach (var b in many) if (p < b[1] + m && p + len > b[0] - m) clear = false;
        log.Check(p < 0 || clear, "taskbar, crowded centre: never over an icon (" + p + ")");
        // icons on the right (pushed against the tray): the strip takes the free stretch on the left, none on top of icons
        var right = icons(trayA - 10 * 44 - m, 10, 44); p = pick(right);
        clear = true; if (p >= 0) foreach (var b in right) if (p < b[1] + m && p + len > b[0] - m) clear = false;
        log.Check(p >= 0 && clear && p + len <= right[0][0], "taskbar, icons right: strip in the free stretch beside them (" + p + ")");
        // mirrored (right-to-left language): the tray is at the left, the icons run from the right
        var mir = icons(W0 - 8 * 44, 8, 44); mir.Add(r(0, 281));
        p = TbPickGap(0, W0, mir, 0, 281, len, m); log.Check(p == 281 + m, "taskbar, mirrored: flush against the tray on the left (" + p + ")");
        // no stretch long enough anywhere: nothing fits, the widget hides rather than cover an icon
        p = pick(icons(0, 40, 44)); log.Check(p < 0, "taskbar, full: no room reported (" + p + ")");
        // strip wanted at the left end: centred icons leave the stretch before them free, flush against the bar's start
        p = TbPickGap(0, W0, with(icons(960 - 4 * 44, 8, 44), r(trayA, trayB)), trayA, trayB, len, m, true); log.Check(p == 0, "taskbar, left end, icons centred: flush at the start (" + p + ")");
        // left wanted, icons also on the left: the first free stretch after them
        p = TbPickGap(0, W0, with(icons(0, 8, 44), r(trayA, trayB)), trayA, trayB, len, m, true); log.Check(p == 7 * 44 + 44 + m, "taskbar, left end, icons left: right after them (" + p + ")");
        // no icon list known: only the tray is avoided
        p = pick(new List<int[]>()); log.Check(p == trayA - m - len, "taskbar, icons unknown: flush against the tray (" + p + ")");
        // a taskbar on a side works the same way along y
        p = TbPickGap(0, 1080, new List<int[]> { r(0, 400), r(800, 1080) }, 800, 1080, 300, m); log.Check(p == 800 - m - 300, "taskbar on a side: along y (" + p + ")");
        // a taskbar menu open (UI Automation: no buttons, or just the menu's items): the icon list is kept
        var prevIcons = new List<Rectangle>(); for (int i = 0; i < 17; i++) prevIcons.Add(new Rectangle(i * 44, 1032, 44, 48));
        int sup = 0;
        log.Check(TbKeepOld(prevIcons, new List<Rectangle>(), ref sup), "taskbar menu open: an empty reading keeps the icon list");
        log.Check(TbKeepOld(prevIcons, new List<Rectangle> { new Rectangle(1300, 900, 160, 40), new Rectangle(1300, 940, 160, 40) }, ref sup), "taskbar menu open: a reading of just the menu items keeps the icon list");
        sup = 0; var one = new List<Rectangle>(prevIcons); one.RemoveAt(5);
        log.Check(!TbKeepOld(prevIcons, one, ref sup), "taskbar: a closed app's button is taken as it is");
        log.Check(!TbKeepOld(null, new List<Rectangle>(), ref sup), "taskbar: nothing known yet, nothing to keep");
        // the small cells are narrower than the full strip and fit a taskbar's height
        bool omode = tbMode, ocmp = tbCompact; tbMode = true; tbCompact = false; int wFull = MiniWidth(); tbCompact = true; int wCmp = MiniWidth(), hCmp = Measure(); tbMode = omode; tbCompact = ocmp;
        log.Check(wCmp > 0 && wCmp < wFull, "taskbar, compact cells are narrower than the full strip (" + wCmp + " < " + wFull + ")");
        log.Check(hCmp > 0 && hCmp <= 44 * s, "taskbar, compact cells fit a taskbar's height (" + hCmp + ")");
        // the live taskbar of this PC: a place is found, inside the bar, clear of every button
        var t = FindTaskbar();
        if (t.Ok && t.Visible && !t.Vertical)
        {
            var icns = TbIconScanner.Read(t.Hwnd, this); tbIcons = icns; tbIconsBar = t.Hwnd;
            log.Check(icns.Count > 0, "taskbar, live: " + icns.Count + " buttons read");
            var busy = new List<int[]>(); foreach (var ic in icns) busy.Add(r(ic.Left, ic.Right));
            int a = t.Tray.Width > 0 ? t.Tray.Left : t.Bar.Right - 130, live = TbPickGap(t.Bar.Left, t.Bar.Right, busy, t.Tray.Left, t.Tray.Right, W, m);
            log.Check(live == -1 || (live >= t.Bar.Left && live + W <= t.Bar.Right), "taskbar, live: a place inside the bar, or none when the strip fits nowhere (" + live + " of " + t.Bar.Width + ")");
            tbIcons = null; TbIconScanner.Unhook();
        }
        else log.Line("taskbar, live: not checked (" + (t.Ok ? "hidden or on a side" : "no taskbar") + ")");
    }


    // ---- pictures (--shots): the strip and its card on a red, a dark and a light taskbar, for checking the look.
    void TaskbarShots(string dir)
    {
        bool oldMini = miniPref; int oldDir = miniDir;
        bool fpsHidden = hiddenMini.Add("fps"); // the FPS counter needs admin rights and would read "error" in a plain run
        var names = new[] { "red", "dark", "light" };
        var colors = new[] { Color.FromArgb(86, 10, 16), Color.FromArgb(32, 32, 32), Color.FromArgb(243, 243, 243) };
        try
        {
            for (int i = 0; i < names.Length; i++)
            {
                var c = colors[i];
                tbMode = true; tbColor = c; tbColorKnown = true; accentBg = false; lightBg = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 150;
                UpdateInk(); UpdatePanelColor();
                miniPref = true; tbCompact = false; Relayout();
                for (int pass = 0; pass < 3; pass++)
                {
                    if (pass == 1) { OpenIsland("ram"); RunAnimation(new List<double>()); var w = Stopwatch.StartNew(); while (Ms(w) < 900) { Application.DoEvents(); Thread.Sleep(20); } BuildIslandContent(); }
                    if (pass == 2) { tbCompact = true; Relayout(); }
                    Render();
                    var home = Body; var win = WinRect; int bar = (int)Math.Round(48 * s);
                    int barTop = home.Y - win.Y - (bar - H) / 2;
                    int pad = (int)(180 * s); // room on the left for the stand-in app buttons, so none sit under the strip
                    using (var bmp = new Bitmap(pad + canvas.Width, Math.Max(canvas.Height, barTop + bar + 2), PixelFormat.Format32bppArgb))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.FromArgb(70, 82, 110));
                        using (var b = new SolidBrush(c)) g.FillRectangle(b, 0, barTop, bmp.Width, bmp.Height - barTop);
                        using (var b = new SolidBrush(lightBg ? Color.FromArgb(90, 90, 100) : Color.FromArgb(200, 200, 210)))
                            for (int k = 0; k < 4; k++) g.FillRectangle(b, 6 + k * (int)(40 * s), barTop + (bar - (int)(24 * s)) / 2, (int)(24 * s), (int)(24 * s));
                        g.DrawImage(canvas, pad, 0);
                        bmp.Save(Path.Combine(dir, "taskbar-" + names[i] + (pass == 1 ? "-card" : pass == 2 ? "-compact" : "") + ".png"), ImageFormat.Png);
                    }
                    if (pass == 1) CloseIslandNow();
                }
            }
        }
        finally { if (fpsHidden) hiddenMini.Remove("fps"); tbCompact = false; tbMode = false; tbColorKnown = false; miniPref = oldMini; miniDir = oldDir; SetThemeQuiet(0); Relayout(); }
    }
}
