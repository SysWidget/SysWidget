// SysWidget - motion: the liquid move between screen positions, the springy resize and the pop when the widget
// is shown or hidden. Nothing here runs while the widget is at rest: a short timer lives only as long as the
// animation (about half a second), and the widget draws its own frames into a window that follows the shape.
//
// How it works: the picture of the widget before and the picture after the change are taken once. Every frame
// then draws a shape (a rounded panel, or a stretched droplet with a tail) and the two pictures scaled into it,
// cross-faded, and hands the result to UpdateLayeredWindow together with the window's new place.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

sealed partial class WidgetForm
{
    // How much the widget animates: 0 none, 1 basic (soft glides, fades, the island's slide), 2 all (the liquid
    // ball, springs and wobbles on top).
    int motion = 2;
    internal int MotionLevel
    {
        get { return motion; }
        set { motion = Math.Max(0, Math.Min(2, value)); if (motion == 0) { FinishMorph(); FinishSlide(); } SaveSettings(); }
    }
    // Windows' own "Animation effects" switch wins over the setting.
    int Motion { get { return SystemInformation.UIEffectsEnabled ? motion : 0; } }
    bool motionTest; // the self-test turns the morph on to check it

    enum MorphKind { Ball, Resize, PopIn, PopOut, Drop }
    bool morphing;   // pictures are being prepared or played: Render() keeps its hands off the window
    bool mLive;      // the frames are playing (the window is no longer where the form thinks it is)
    MorphKind mKind; bool mSpring;
    readonly FrameTimer morphTimer = new FrameTimer();
    readonly Stopwatch mClock = new Stopwatch();
    double mDur, mTestMs = -1; bool mHiRes;
    Bitmap mOld, mNew; int mOldM, mOldW, mOldH, mNewM, mNewW, mNewH;
    RectangleF mA, mB;           // the panel before and after, on screen
    float mRadA, mRadB, mD, mDFix;      // corner radii, and the ball's diameter
    int mWinW, mWinH;            // the window the frames are drawn in
    Rectangle mFinalWin, mFinalBody;

    float PanelRadius() { return mini && islandStyle ? (Vert ? Math.Min(14 * s, W / 2f) : Math.Max(10 * s, H / 2f)) : 10 * s; }

    // Where the widget's top-left is (or will be, once a running animation lands).
    Point BodyPos { get { return mLive ? mFinalBody.Location : new Point(Left + M, Top + M); } }

    bool MorphReady { get { return IsHandleCreated && canvas != null && (!selfTesting || motionTest); } }

    Bitmap Snapshot()
    {
        var ws = WinSize();
        var b = new Bitmap(ws.Width, ws.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(b))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.TranslateTransform(M, M);
            Draw(g);
        }
        return b;
    }

    // Step 1 of a change: remember how the widget looks now and stop Render() from drawing until the change is done.
    bool BeginChange()
    {
        FinishMorph(); FinishSlide(); DropPictures();
        if (!MorphReady) return false;
        bool gpu = !(selfTesting && !benching);
        if (gpu && !OverlayReady) { PrewarmOverlay(); return false; } // the overlay has to be up first, or the window would jump
        CloseIslandNow(); HidePopup();
        if (canvas == null) return false;
        mOld = new Bitmap(canvas.Width, canvas.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(mOld)) { g.CompositingMode = CompositingMode.SourceCopy; g.DrawImageUnscaled(canvas, 0, 0); }
        mOldM = M; mOldW = W; mOldH = H;
        mA = new RectangleF(Left + M, Top + M, W, H); mRadA = PanelRadius();
        if (gpu && !HandoverToOverlay()) { DropPictures(); return false; }
        morphing = true;
        return true;
    }

    void DropPictures()
    {
        if (mOld != null) { mOld.Dispose(); mOld = null; }
        if (mNew != null) { mNew.Dispose(); mNew = null; }
    }

    // Step 2: the change has been made (the form has its final size and place); play the animation to it.
    void EndChange(MorphKind kind, double durationMs)
    {
        mB = new RectangleF(Left + M, Top + M, W, H); mRadB = PanelRadius();
        mFinalWin = new Rectangle(Left, Top, Width, Height); mFinalBody = new Rectangle(Left + M, Top + M, W, H);
        bool same = kind == MorphKind.Ball || kind == MorphKind.Resize
            ? mA == mB : false;
        if (same || !IsHandleCreated)
        {
            morphing = false; DropPictures();
            if (IsHandleCreated) Render();
            return;
        }
        if (kind != MorphKind.PopOut) { UpdateDock(mFinalBody); mNew = Snapshot(); mNewM = M; mNewW = W; mNewH = H; }
        Play(kind, durationMs);
    }

    void Play(MorphKind kind, double durationMs)
    {
        mKind = kind; mDur = durationMs; mSpring = Motion == 2;
        float minDim = Math.Min(Math.Min(mA.Width, mA.Height), Math.Min(mB.Width, mB.Height));
        mD = Math.Min(minDim * 0.95f, Math.Max(22 * s, Math.Min(minDim * 0.7f, 64 * s)));
        if (mDFix > 0) { mD = mDFix; mDFix = 0; }
        float bigW = Math.Max(mA.Width, mB.Width), bigH = Math.Max(mA.Height, mB.Height);
        if (kind == MorphKind.Ball || kind == MorphKind.Drop)
        {
            mWinW = (int)Math.Ceiling(Math.Max(2.8 * mD, 1.25 * bigW)) + 2 * M;
            mWinH = (int)Math.Ceiling(Math.Max(2.8 * mD, 1.25 * bigH)) + 2 * M;
        }
        else { mWinW = (int)Math.Ceiling(1.2 * bigW) + 2 * M; mWinH = (int)Math.Ceiling(1.2 * bigH) + 2 * M; }
        // the overlay covers everything the frames will touch: the window at its start, at its end, and the overshoot between
        Rectangle ra = new Rectangle((int)(mA.X + mA.Width / 2 - mWinW / 2.0), (int)(mA.Y + mA.Height / 2 - mWinH / 2.0), mWinW, mWinH);
        Rectangle rb = new Rectangle((int)(mB.X + mB.Width / 2 - mWinW / 2.0), (int)(mB.Y + mB.Height / 2 - mWinH / 2.0), mWinW, mWinH);
        mOverlayBounds = Rectangle.Union(ra, rb);
        if (kind == MorphKind.Resize) mOverlayBounds.Inflate((int)(0.12 * Math.Max(mOverlayBounds.Width, mOverlayBounds.Height)), (int)(0.12 * Math.Max(mOverlayBounds.Width, mOverlayBounds.Height)));
        if (kind == MorphKind.Drop && ov != null && ov.Active) mOverlayBounds = ov.Bounds; // the drag already has the whole screen
        mLive = true; morphing = true; mRebound = true;
        mClock.Restart();
        if (mTestMs < 0 && !mHiRes) { timeBeginPeriod(1); mHiRes = true; }
        if (mTestMs < 0) morphTimer.Start();
        MorphStep();
    }

    void FinishMorph()
    {
        if (!mLive) return;
        mLive = false; morphTimer.Stop(); mClock.Stop();
        if (mHiRes) { timeEndPeriod(1); mHiRes = false; }
        morphing = false;
        DropPictures();
        if (!IsHandleCreated) return;
        if (mKind == MorphKind.PopOut)
        {
            EndOverlayIfIdle();
            if (hidden) ShowWindow(Handle, 0 /*SW_HIDE*/);
            SetBounds(mFinalWin.X, mFinalWin.Y, mFinalWin.Width, mFinalWin.Height);
            return;
        }
        // The last frame in the window's normal size and place, drawn the usual way.
        pendingWin = mFinalWin;
        try { Render(); } finally { pendingWin = null; }
        presenting = true;
        try { UpdateBounds(); } finally { presenting = false; }
        if (mFinalWin != new Rectangle(Left, Top, Width, Height)) SetBounds(mFinalWin.X, mFinalWin.Y, mFinalWin.Width, mFinalWin.Height);
    }

    void MorphStep()
    {
        if (!mLive) return;
        double ms = mTestMs >= 0 ? mTestMs : mClock.Elapsed.TotalMilliseconds;
        double x = Math.Min(1, ms / mDur);
        MorphFrame(x);
        if (x >= 1) FinishMorph();
    }

    // ---- the maths of the motion
    static double Clamp01(double x) { return x < 0 ? 0 : x > 1 ? 1 : x; }
    static double Lerp(double a, double b, double t) { return a + (b - a) * t; }
    static double Smooth(double a, double b, double x) { x = Clamp01((x - a) / (b - a)); return x * x * (3 - 2 * x); }
    static double Smoother(double x) { x = Clamp01(x); return x * x * x * (x * (x * 6 - 15) + 10); }
    static double SmootherSpeed(double x) { x = Clamp01(x); return 30 * x * x * (x - 1) * (x - 1); }
    static double EaseInOut(double x) { x = Clamp01(x); return x < 0.5 ? 4 * x * x * x : 1 - Math.Pow(-2 * x + 2, 3) / 2; }
    // 0 -> 1 with a few decaying overshoots: a damped spring.
    static double SpringTo(double q, double decay, double freq) { q = Clamp01(q); return q >= 1 ? 1 : 1 - Math.Exp(-decay * q) * Math.Cos(freq * q); }

    static Color Mix(Color a, Color b, double t) { return Color.FromArgb(a.A, (int)Lerp(a.R, b.R, t), (int)Lerp(a.G, b.G, t), (int)Lerp(a.B, b.B, t)); }

    static GraphicsPath RoundRect(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        rad = Math.Max(0, Math.Min(rad, Math.Min(r.Width, r.Height) / 2f));
        if (rad < 0.5f) { p.AddRectangle(r); return p; }
        float d = rad * 2;
        p.AddArc(r.Left, r.Top, d, d, 180, 90); p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    void MorphFrame(double x)
    {
        double cx, cy, w, h, rr, ang = 0, aOld = 0, aNew = 0, ball = 0, fadeAll = 1;
        bool ellipse = false, tail = false; double tx = 0, ty = 0, tr = 0;
        double cAx = mA.X + mA.Width / 2.0, cAy = mA.Y + mA.Height / 2.0, cBx = mB.X + mB.Width / 2.0, cBy = mB.Y + mB.Height / 2.0;
        double wcx, wcy; // the window's centre

        switch (mKind)
        {
            case MorphKind.Ball:
            case MorphKind.Drop:
            {
                double f1 = mKind == MorphKind.Drop ? 0 : 0.22, f2 = mKind == MorphKind.Drop ? 0.3 : 0.74;
                double dist = Math.Sqrt((cBx - cAx) * (cBx - cAx) + (cBy - cAy) * (cBy - cAy));
                if (x < f1) // pull together into a ball
                {
                    double p = x / f1, e = EaseInOut(p);
                    cx = cAx; cy = cAy; w = Lerp(mA.Width, mD, e); h = Lerp(mA.Height, mD, e); rr = Lerp(mRadA, mD / 2, e);
                    ball = e; aOld = 1 - Smooth(0, 0.6, p);
                }
                else if (x < f2) // travel, stretched along the way, with a droplet trailing behind
                {
                    double p = (x - f1) / (f2 - f1), e = Smoother(p);
                    cx = Lerp(cAx, cBx, e); cy = Lerp(cAy, cBy, e);
                    double v = SmootherSpeed(p) * dist / ((f2 - f1) * mDur); // px per ms
                    double k = 0.7 * (1 - Math.Exp(-v / 1.4)), sx = 1 + k, sy = 1 / Math.Pow(sx, 0.8);
                    double wob = 0.05 * Math.Sin(p * 38) * Math.Sin(p * Math.PI);
                    w = mD * sx * (1 + wob); h = mD * sy * (1 - wob); rr = Math.Min(w, h) / 2; ellipse = true; ball = 1;
                    ang = Math.Atan2(cBy - cAy, cBx - cAx) * 180 / Math.PI;
                    double et = Smoother(Math.Max(0, p - 0.17));
                    tx = Lerp(cAx, cBx, et); ty = Lerp(cAy, cBy, et); tr = mD * 0.5 * 0.72 * Math.Min(1, k / 0.45);
                    tail = tr > 1.5;
                }
                else // land and settle like jelly
                {
                    double q = (x - f2) / (1 - f2);
                    double gw = SpringTo(q, 6.5, 10.5), gh = SpringTo(q, 6.5, 13);
                    cx = cBx; cy = cBy; w = mD + (mB.Width - mD) * gw; h = mD + (mB.Height - mD) * gh;
                    rr = Lerp(mD / 2, mRadB, Math.Min(1, q * 1.5)); ball = 1 - Math.Min(1, q * 1.6);
                    aNew = Smooth(0.3, 0.85, q);
                }
                wcx = cx; wcy = cy;
                break;
            }
            case MorphKind.PopIn:
            {
                double q = x, s0 = mD * 0.3;
                double gw = SpringTo(q, 6, 10.5), gh = SpringTo(q, 6, 13.5);
                cx = cAx; cy = cAy; w = s0 + (mB.Width - s0) * gw; h = s0 + (mB.Height - s0) * gh;
                rr = Lerp(s0 / 2, mRadB, Math.Min(1, q * 1.5)); ball = 1 - Math.Min(1, q * 1.6); aNew = Smooth(0.25, 0.8, q);
                fadeAll = Smooth(0, 0.15, q);
                wcx = cx; wcy = cy;
                break;
            }
            case MorphKind.PopOut:
            {
                double p = x, e = p * p, s0 = mD * 0.3;
                cx = cAx; cy = cAy; w = Lerp(mA.Width, s0, e); h = Lerp(mA.Height, s0, e); rr = Lerp(mRadA, s0 / 2, e);
                ball = e; aOld = 1 - Smooth(0, 0.55, p); fadeAll = 1 - Smooth(0.55, 1, p);
                wcx = cx; wcy = cy;
                break;
            }
            default: // Resize: the panel's rectangle goes from the old one to the new one
            {
                double gx, gy, t = x;
                if (mSpring) { gx = SpringTo(x, 7, 9.5); gy = SpringTo(x, 7, 11.5); } else gx = gy = Smoother(x);
                double l = Lerp(mA.Left, mB.Left, gx), r = Lerp(mA.Right, mB.Right, gx), tp = Lerp(mA.Top, mB.Top, gy), bt = Lerp(mA.Bottom, mB.Bottom, gy);
                cx = (l + r) / 2; cy = (tp + bt) / 2; w = r - l; h = bt - tp; rr = Lerp(mRadA, mRadB, Smooth(0, 1, t));
                aOld = 1; aNew = Smooth(0.12, 0.65, t);
                wcx = cx; wcy = cy;
                break;
            }
        }
        if (mTestMs < 0 && !mLive) return;

        int winX = (int)Math.Round(wcx - mWinW / 2.0), winY = (int)Math.Round(wcy - mWinH / 2.0);
        EnsureCanvas(mWinW, mWinH);
        using (var g = Graphics.FromImage(canvas))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float ox = (float)(cx - winX), oy = (float)(cy - winY);

            double oldA = (mOld != null ? aOld : 0) * fadeAll, newA = (mNew != null ? aNew : 0) * fadeAll;
            if (mKind == MorphKind.Resize && newA >= 0.999) oldA = 0;
            double pics = Math.Max(oldA, newA);
            double blobA = Clamp01(1 - pics) * fadeAll;
            if (blobA > 0.004)
            {
                var bc = Mix(panelBg, cCpu, 0.38 * ball);
                using (var path = new GraphicsPath(FillMode.Winding))
                {
                    var head = ellipse ? new GraphicsPath() : RoundRect(new RectangleF(ox - (float)w / 2, oy - (float)h / 2, (float)w, (float)h), (float)rr);
                    if (ellipse)
                    {
                        head.AddEllipse(ox - (float)w / 2, oy - (float)h / 2, (float)w, (float)h);
                        using (var m = new Matrix()) { m.RotateAt((float)ang, new PointF(ox, oy)); head.Transform(m); }
                    }
                    path.AddPath(head, false); head.Dispose();
                    if (tail)
                    {
                        float tcx = (float)(tx - winX), tcy = (float)(ty - winY), r2 = (float)tr, r1 = (float)(h / 2);
                        path.AddEllipse(tcx - r2, tcy - r2, r2 * 2, r2 * 2);
                        float dx = tcx - ox, dy = tcy - oy, d = (float)Math.Sqrt(dx * dx + dy * dy);
                        if (d > Math.Abs(r1 - r2) + 0.5f)
                        {
                            float th = (float)Math.Atan2(dy, dx), al = (float)Math.Acos((r1 - r2) / d);
                            var hull = new[] {
                                new PointF(ox + r1 * (float)Math.Cos(th + al), oy + r1 * (float)Math.Sin(th + al)),
                                new PointF(tcx + r2 * (float)Math.Cos(th + al), tcy + r2 * (float)Math.Sin(th + al)),
                                new PointF(tcx + r2 * (float)Math.Cos(th - al), tcy + r2 * (float)Math.Sin(th - al)),
                                new PointF(ox + r1 * (float)Math.Cos(th - al), oy + r1 * (float)Math.Sin(th - al)) };
                            double area = 0;
                            for (int i = 0; i < 4; i++) { var a = hull[i]; var b = hull[(i + 1) % 4]; area += a.X * b.Y - b.X * a.Y; }
                            if (area < 0) Array.Reverse(hull); // same winding as the ellipses, so the parts add up instead of cancelling
                            path.AddPolygon(hull);
                        }
                    }
                    if (ball > 0.15) // a soft shadow under the drop
                        using (var sp = (GraphicsPath)path.Clone())
                        using (var m = new Matrix())
                        {
                            m.Translate(0, 2.5f * s); sp.Transform(m);
                            using (var sb = new SolidBrush(Color.FromArgb((int)(46 * ball * blobA), 0, 0, 0))) g.FillPath(sb, sp);
                        }
                    using (var br = new SolidBrush(Color.FromArgb((int)Math.Round(bc.A * blobA), bc))) g.FillPath(br, path);
                    if (ball > 0.3) // a little gloss
                    {
                        var st = g.Save();
                        g.TranslateTransform(ox, oy); g.RotateTransform((float)ang);
                        using (var gb = new SolidBrush(Color.FromArgb((int)(40 * ball * blobA), 255, 255, 255)))
                            g.FillEllipse(gb, (float)(-w * 0.30), (float)(-h * 0.36), (float)(w * 0.44), (float)(h * 0.2));
                        g.Restore(st);
                    }
                }
            }
            if (oldA > 0.003) DrawPicture(g, mOld, ox, oy, w / mOldW, h / mOldH, oldA);
            if (newA > 0.003) DrawPicture(g, mNew, ox, oy, w / mNewW, h / mNewH, newA);
        }
        pendingWin = new Rectangle(winX, winY, mWinW, mWinH);
        try { Present(canvas); } finally { pendingWin = null; }
    }

    // The picture, stretched to the shape's size, centred on (ox, oy), with the given opacity.
    static void DrawPicture(Graphics g, Bitmap pic, float ox, float oy, double sx, double sy, double a)
    {
        float pw = (float)(pic.Width * sx), ph = (float)(pic.Height * sy);
        float l = ox - pw / 2, t = oy - ph / 2;
        if (Math.Abs(sx - 1) < 0.002 && Math.Abs(sy - 1) < 0.002) { pw = pic.Width; ph = pic.Height; l = (float)Math.Round(l); t = (float)Math.Round(t); }
        using (var ia = new ImageAttributes())
        {
            var cm = new ColorMatrix { Matrix33 = (float)Clamp01(a) };
            ia.SetColorMatrix(cm); ia.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(pic, new[] { new PointF(l, t), new PointF(l + pw, t), new PointF(l, t + ph) },
                new RectangleF(0, 0, pic.Width, pic.Height), GraphicsUnit.Pixel, ia);
        }
    }

    // ---- "SysWidget.exe --animbench report.txt": plays the island card and the liquid move on screen for a few
    // seconds and writes how fast the frames really came (a second, short-lived widget; nothing is saved).
    internal static bool benching;
    public static int AnimBench(string report)
    {
        selfTesting = true; benching = true; // no settings written, no plugins; the frame timers still tick
        var sb = new System.Text.StringBuilder(); int code = 0;
        try { using (var w = new WidgetForm()) { w.benchDir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(report)); w.Show(); w.RunBench(sb); } }
        catch (Exception ex) { sb.AppendLine("CRASH " + ex); code = 2; }
        System.IO.File.WriteAllText(report, sb.ToString());
        return code != 0 ? code : benchFails > 0 ? 1 : 0; // 0: every check passed
    }

    // The bench is a test: every line that can be judged is a PASS or a FAIL, and the exit code says whether any failed.
    internal static int benchFails, benchChecks; static double lastFps;
    void BenchCheck(System.Text.StringBuilder sb, bool ok, string what) { benchChecks++; if (!ok) benchFails++; sb.AppendLine((ok ? "PASS " : "FAIL ") + what); }

    double fpsFloorDrag() { return 0.6 * FrameTimer.RefreshHz(); }

    // A picture of the screen around the widget (what the compositor really shows), saved next to the report.
    string benchDir;
    void BenchShot(string name, Rectangle area)
    {
        try
        {
            area.Intersect(SystemInformation.VirtualScreen);
            using (var b = new Bitmap(area.Width, area.Height))
            {
                using (var g = Graphics.FromImage(b)) g.CopyFromScreen(area.Location, Point.Empty, area.Size);
                b.Save(System.IO.Path.Combine(benchDir, name + ".png"), ImageFormat.Png);
            }
        }
        catch { }
    }

    static void Pump(int ms) { var sw = Stopwatch.StartNew(); while (sw.ElapsedMilliseconds < ms) { Application.DoEvents(); System.Threading.Thread.Sleep(0); } }

    static string Rate(System.Collections.Generic.List<double> gaps, double totalMs)
    {
        if (gaps.Count == 0) return "no frames";
        var s = new System.Collections.Generic.List<double>(gaps); s.Sort(); double sum = 0; foreach (var g in s) sum += g;
        lastFps = (s.Count + 1) * 1000.0 / totalMs;
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} frames in {1:0} ms = {2:0} fps; gap avg {3:0.0} ms, median {4:0.0}, p95 {5:0.0}, max {6:0.0}",
            s.Count + 1, totalMs, (s.Count + 1) * 1000.0 / totalMs, sum / s.Count, s[s.Count / 2], s[(int)Math.Min(s.Count - 1, s.Count * 0.95)], s[s.Count - 1]);
    }

    static string CostText()
    {
        var c = FrameTimer.Costs; if (c.Count == 0) return ""; var s = new System.Collections.Generic.List<double>(c); c.Clear(); s.Sort(); double sum = 0; foreach (var x in s) sum += x;
        string fl = ""; var f = FrameTimer.Flushes; lock (f) { if (f.Count > 2) { var q = new System.Collections.Generic.List<double>(f); q.Sort(); fl = string.Format(System.Globalization.CultureInfo.InvariantCulture, "; compositor gaps median {0:0.0} ms, p95 {1:0.0}, max {2:0.0}", q[q.Count / 2], q[(int)(q.Count * 0.95)], q[q.Count - 1]); } f.Clear(); }
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, "; work per frame avg {0:0.0} ms, p95 {1:0.0}, max {2:0.0}", sum / s.Count, s[(int)Math.Min(s.Count - 1, s.Count * 0.95)], s[s.Count - 1]) + fl;
    }

    void RunBench(System.Text.StringBuilder sb)
    {
        if (!SystemInformation.UIEffectsEnabled) { sb.AppendLine("SKIPPED: Windows animation effects are off on this PC."); return; }
        double fpsFloor = 0.6 * FrameTimer.RefreshHz(); // the frame rate must be at least this on the widget's own screen
        FrameTimer.Costs = new System.Collections.Generic.List<double>(); FrameTimer.Flushes = new System.Collections.Generic.List<double>();
        PrewarmOverlay(); Pump(900);
        miniPref = true; islandStyle = true; Relayout(); Pump(200);
        var gaps = new System.Collections.Generic.List<double>(); var clock = Stopwatch.StartNew(); double last = -1;
        EventHandler rec = delegate { double n = clock.Elapsed.TotalMilliseconds; if (last >= 0) gaps.Add(n - last); last = n; };
        islandAnim.Tick += rec;
        double t0 = clock.Elapsed.TotalMilliseconds;
        OpenIsland("cpu");
        Pump(150); BenchShot("bench-island-mid", Rectangle.Inflate(new Rectangle(Left, Top, Width, Height), 20, 20));
        for (int i = 0; i < 300 && islandAnim.Enabled; i++) Pump(10);
        Pump(300); BenchShot("bench-island-end", Rectangle.Inflate(new Rectangle(Left, Top, Width, Height), 20, 20));
        sb.AppendLine("Island card opening: " + Rate(gaps, last - t0 > 0 ? last - t0 : 1) + CostText());
        BenchCheck(sb, lastFps >= fpsFloor, "island card opens at " + (int)lastFps + " fps (at least " + (int)fpsFloor + ")");
        islandAnim.Tick -= rec;
        Pump(300);
        gaps.Clear(); last = -1; CloseIsland(); islandAnim.Tick += rec; t0 = clock.Elapsed.TotalMilliseconds;
        for (int i = 0; i < 300 && islandAnim.Enabled; i++) Pump(10);
        sb.AppendLine("Island card closing: " + Rate(gaps, last - t0 > 0 ? last - t0 : 1) + CostText());
        BenchCheck(sb, lastFps >= fpsFloor, "island card closes at " + (int)lastFps + " fps (at least " + (int)fpsFloor + ")");
        islandAnim.Tick -= rec; CloseIslandNow(); Pump(200);
        motionTest = true; motion = 2;
        SnapTo("BC"); Pump(200);
        gaps.Clear(); last = -1; morphTimer.Tick += rec; t0 = clock.Elapsed.TotalMilliseconds;
        var shotArea = new Rectangle(0, 0, 0, 0);
        SnapTo("TC", true);
        shotArea = mOverlayBounds;
        Pump(420); BenchShot("bench-move-mid", shotArea);
        for (int i = 0; i < 400 && mLive; i++) Pump(10);
        Pump(300); BenchShot("bench-move-end", shotArea);
        sb.AppendLine("Liquid move (" + (int)mDur + " ms planned): " + Rate(gaps, last - t0 > 0 ? last - t0 : 1) + CostText());
        BenchCheck(sb, lastFps >= fpsFloor, "liquid move plays at " + (int)lastFps + " fps (at least " + (int)fpsFloor + ")");
        morphTimer.Tick -= rec;
        gaps.Clear(); last = -1; fadeTimer.Tick += rec; t0 = clock.Elapsed.TotalMilliseconds;
        ctTimer.Stop(); FadeTo(0f);
        for (int i = 0; i < 100 && fadeTimer.Enabled; i++) Pump(10);
        sb.AppendLine("Fade under the cursor (140 ms): " + Rate(gaps, last - t0 > 0 ? last - t0 : 1) + CostText());
        BenchCheck(sb, lastFps >= fpsFloor, "fade plays at " + (int)lastFps + " fps (at least " + (int)fpsFloor + ")");
        fadeTimer.Tick -= rec; FadeTo(1f); Pump(300);
        BenchHandover(sb);
        BenchLanding(sb);
        BenchDrag(sb);
        BenchTitle(sb);
        BenchDragMonitors(sb);
        sb.AppendLine("Overlay frames drawn: " + Overlay.Frames + ", broken: " + Overlay.Broken + (Overlay.Error != null ? " " + Overlay.Error : ""));
        sb.AppendLine("Frame timer left running: " + (islandAnim.Enabled || morphTimer.Enabled || fadeTimer.Enabled || slideTimer.Enabled));
        BenchCheck(sb, Overlay.Frames > 0 && Overlay.Failures == 0, "the GPU overlay drew " + Overlay.Frames + " frames and never failed");
        BenchCheck(sb, !(islandAnim.Enabled || morphTimer.Enabled || fadeTimer.Enabled || slideTimer.Enabled || dragTimer.Enabled), "no frame timer left running");
        BenchCheck(sb, !mainHidden && (ov == null || !ov.Active), "the real window is visible again and the overlay is away");
        sb.AppendLine("BENCH RESULT: " + benchChecks + " checks, " + benchFails + " failed");
    }

    void BenchDragMonitors(System.Text.StringBuilder sb)
    {
        foreach (var sc in Screen.AllScreens)
        {
            SnapTo("BC"); Pump(400);
            if (!OverlayReady) { PrewarmOverlay(); for (int i = 0; i < 100 && !OverlayReady; i++) Pump(20); }
            inMove = true; moveStart = Location; hasMoveTarget = false;
            var wa = sc.WorkingArea; var from = Screen.FromPoint(new Point(Left, Top)).WorkingArea;
            benchCursor = new Point(from.Left + from.Width / 2, from.Bottom - 20);
            if (!BeginDragBall()) { sb.AppendLine("Drag on " + sc.DeviceName + ": did not start"); inMove = false; benchCursor = null; continue; }
            var clock4 = Stopwatch.StartNew(); Rectangle lastActual = Rectangle.Empty, lastBounds = Rectangle.Empty; string dev = ""; int ticks = 0; EventHandler cnt = delegate { ticks++; }; dragTimer.Tick += cnt;
            while (clock4.ElapsedMilliseconds < 900)
            {
                double f = Math.Min(1, clock4.ElapsedMilliseconds / 600.0);
                var c = new Point((int)(benchCursor.Value.X + 0), (int)(benchCursor.Value.Y + 0));
                c = new Point((int)((from.Left + from.Width / 2) + ((wa.Right - 30) - (from.Left + from.Width / 2)) * f), (int)((from.Bottom - 20) + ((wa.Bottom - 30) - (from.Bottom - 20)) * f));
                benchCursor = c; moveTarget = new Point(wa.Right - W - M + (int)((1 - f) * 0), wa.Bottom - H - M); if (f < 1) moveTarget = new Point(c.X - W / 2 - M, c.Y - H / 2 - M); hasMoveTarget = true;
                Pump(4); lastBounds = ov.Bounds; lastActual = ov.Actual; dev = dragDev;
            }
            dragTimer.Tick -= cnt;
            sb.AppendLine("Drag to the right edge of " + sc.DeviceName + " " + wa + ": overlay " + lastBounds + " (real window " + lastActual + "), refresh follows " + dev + ", " + ticks + " frames in 900 ms, ghost right edge at " + (moveTarget.X + M + W) + " of " + wa.Right);
            BenchCheck(sb, lastBounds != Rectangle.Empty && lastActual == lastBounds, "drag on " + sc.DeviceName + ": the overlay window got the size it asked for (asked " + lastBounds + ", got " + lastActual + ")");
            BenchCheck(sb, ticks >= 15, "drag on " + sc.DeviceName + ": frames kept coming (" + ticks + " in 900 ms)");
            BenchCheck(sb, moveTarget.X + M + W <= wa.Right + 1 && moveTarget.Y + M + H <= wa.Bottom + 1, "drag on " + sc.DeviceName + ": the landing spot is inside the screen");
            EndDragBall(); for (int i = 0; i < 300 && (mLive || morphing); i++) Pump(10); Pump(150); benchCursor = null;
        }
    }
    void BenchTitle(System.Text.StringBuilder sb)
    {
        SnapTo("BC"); miniPref = true; Relayout(); AutoDirection(); Pump(300);
        OpenIsland("cpu"); for (int i = 0; i < 60 && islandCurH < CardDepth - 1; i++) Pump(20);
        bool ok = islandOpen; int worst = 0; string trail = "";
        foreach (int extra in new[] { 140, 0, 60, 0 })
        {
            benchMiniExtra = extra; TitleRelayout();
            for (int i = 0; i < 40; i++)
            {
                Pump(8);
                bool up = islandOpen && islandTargetH != 0 && islandId == "cpu";
                if (!up) { ok = false; }
                var card = Rectangle.Round(Map(CardCanon(islandA, islandCurH), 0, 0));
                if (islandCurH > 1 && !new Rectangle(Left, Top, Width, Height).Contains(card)) { worst++; }
            }
            trail += " " + extra + ":" + (islandOpen ? "open" : "CLOSED") + "/h=" + (int)islandCurH + "/W=" + W;
        }
        sb.AppendLine("Title width change with the card open: stayed open throughout: " + ok + "; frames with the card outside the window: " + worst + ";" + trail);
        BenchCheck(sb, ok && worst == 0, "the card stays open and inside its window while the song title changes width (frames outside: " + worst + ")");
        benchMiniExtra = 0; CloseIslandNow(); miniPref = false; Relayout(); Pump(200);
    }
    void BenchDrag(System.Text.StringBuilder sb)
    {
        SnapTo("BC"); Pump(400);
        PrewarmOverlay(); for (int i = 0; i < 100 && !OverlayReady; i++) Pump(20);
        inMove = true; moveStart = Location; hasMoveTarget = false;
        var wa = Screen.FromPoint(new Point(Left, Top)).WorkingArea;
        benchCursor = new Point(wa.Left + wa.Width / 2, wa.Bottom - 20);
        bool began = BeginDragBall();
        sb.AppendLine("Drag ball started: " + began + ", overlay asked for " + ov.Bounds + " got " + ov.Actual + " (screen " + SystemInformation.VirtualScreen + ")");
        BenchCheck(sb, began, "the drag ball starts");
        if (!began) { inMove = false; benchCursor = null; return; }
        int ticks = 0; EventHandler cnt = delegate { ticks++; }; dragTimer.Tick += cnt;
        var clock3 = Stopwatch.StartNew(); Rectangle shotR = SystemInformation.VirtualScreen; Point target = Location;
        int ulw0 = ulwCount; long lastR = 0; var fr0 = Overlay.Frames;
        while (clock3.ElapsedMilliseconds < 3200)
        {
            double f = Math.Min(1, clock3.ElapsedMilliseconds / 900.0);
            var c = new Point((int)(wa.Left + wa.Width / 2 + (wa.Left + 30 - (wa.Left + wa.Width / 2)) * f), (int)(wa.Bottom - 20 + (wa.Top + 30 - (wa.Bottom - 20)) * f));
            benchCursor = c; target = new Point(c.X - W / 2 - M, c.Y - H / 2 - M);
            if (f >= 1) target = new Point(wa.Left - M, wa.Top - M);
            moveTarget = target; hasMoveTarget = true; Location = target;
            if (clock3.ElapsedMilliseconds > 500 && clock3.ElapsedMilliseconds < 520) BenchShot("bench-drag-mid", Rectangle.Inflate(new Rectangle(wa.Left, wa.Top, 900, 500), 0, 0));
            if (clock3.ElapsedMilliseconds - lastR > 250) { lastR = clock3.ElapsedMilliseconds; Render(); } // what the widget's own once-a-second refresh does
            Pump(4);
        }
        dragTimer.Tick -= cnt;
        sb.AppendLine("Drag ball: " + ticks + " frames in 3200 ms = " + (ticks * 1000 / 3200) + " fps; real-window pictures drawn during the drag: " + (ulwCount - ulw0) + " (should be 0); overlay pictures " + (Overlay.Frames - fr0) + " for " + ticks + " drag frames (equal means nothing else drew)");
        BenchCheck(sb, ticks * 1000 / 3200 >= fpsFloorDrag(), "the drag runs at " + (ticks * 1000 / 3200) + " fps (at least " + (int)fpsFloorDrag() + ")");
        BenchCheck(sb, ulwCount - ulw0 == 0, "the real window draws nothing during a drag (" + (ulwCount - ulw0) + " pictures)");
        BenchCheck(sb, Math.Abs((Overlay.Frames - fr0) - ticks) <= 2, "only the drag draws on the overlay (" + (Overlay.Frames - fr0) + " pictures for " + ticks + " frames)");
        BenchShot("bench-drag-end", new Rectangle(wa.Left, wa.Top, 900, 500));
        EndDragBall();
        for (int i = 0; i < 300 && (mLive || morphing); i++) Pump(10);
        Pump(250); benchCursor = null;
        sb.AppendLine("Drop: landed at " + Location + ", anchor '" + anchor + "', still morphing: " + (mLive || morphing) + ", overlay idle: " + !dragBall);
        BenchCheck(sb, !(mLive || morphing) && !dragBall && anchor == "" , "the drop ends clean and is free-placed");
    }

    // ---- the animation overlay (see Overlay.cs): frames at the screen's refresh rate instead of the layered window's
    Overlay ov; IntPtr canvasBits; Rectangle mOverlayBounds;
    System.Windows.Forms.Timer ovIdle;

    bool OverlayFrame(Rectangle r)
    {
        if (Overlay.Broken || (selfTesting && !benching) || !(islandAnim.Enabled || mLive || fadeTimer.Enabled || dragBall)) return false;
        try
        {
            if (ov == null) ov = new Overlay();
            if (!ov.Ready) { ov.PrewarmAsync(); return false; } // still starting up: this frame goes the old way
            bool first = !ov.Active, rebound = mLive && mRebound;
            if (first || rebound || !ov.Contains(r))
            {
                Rectangle b = (first || rebound) && mLive ? mOverlayBounds : first ? r : Rectangle.Union(ov.Bounds, r);
                if (!b.Contains(r)) b = Rectangle.Union(b, r);
                ov.Begin(b, Handle); mRebound = false;
            }
            ov.Draw(canvasBits, canvas.Width, canvas.Height, r, Alpha());
            if (ovIdle != null) ovIdle.Stop();
            HideMainWindow();
            return true;
        }
        catch (Exception ex)
        {
            Overlay.Fail(ex.Message); DisposeOverlay();
            return false; // this frame (and every later one) goes through the layered window, which also makes the widget visible again
        }
    }

    // The real window goes invisible while the overlay shows the frames.
    bool mainHidden, mRebound, benchHidBeforeMove;
    void HideMainWindow()
    {
        if (mainHidden) return;
        mainHidden = true;
        var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 0, AlphaFormat = 1 };
        UpdateLayeredAlpha(Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref blend, 2 /*ULW_ALPHA*/);
    }

    bool OverlayReady { get { return ov != null && ov.Ready && !Overlay.Broken && canvasBits != IntPtr.Zero; } }

    // Before the widget is moved or resized, the overlay takes over showing the current picture exactly where it is,
    // so the real window can change place unseen (it used to show its old picture at the new place for a frame).
    bool HandoverToOverlay()
    {
        try
        {
            var r = new Rectangle(Left, Top, Width, Height);
            ov.Begin(r, Handle);
            ov.Draw(canvasBits, canvas.Width, canvas.Height, r, Alpha());
            if (ovIdle != null) ovIdle.Stop();
            HideMainWindow();
            return true;
        }
        catch (Exception ex) { Overlay.Fail(ex.Message); DisposeOverlay(); return false; }
    }

    // The real window has its picture back: take the overlay away, and free its GPU objects after a few quiet seconds.
    void EndOverlayIfIdle()
    {
        if (ov == null || !ov.Active || islandAnim.Enabled || mLive || fadeTimer.Enabled || dragBall) return;
        ov.End(); mainHidden = false;
        KeepOverlay(20000);
    }

    // Frees the overlay's GPU objects after `ms` without an animation.
    void KeepOverlay(int ms)
    {
        if (ovIdle == null) { ovIdle = new System.Windows.Forms.Timer(); ovIdle.Tick += delegate { ovIdle.Stop(); if (ov != null && !ov.Active) { ov.Dispose(); ov = null; } }; }
        ovIdle.Stop(); ovIdle.Interval = ms; ovIdle.Start();
    }

    // An animation is likely soon (the pointer is on the widget, its menu is open): get the overlay ready.
    void PrewarmOverlay()
    {
        if (Overlay.Broken || (selfTesting && !benching) || Motion == 0 || !IsHandleCreated) return;
        int tc = Environment.TickCount;
        if (ov != null && ov.Ready && tc - lastPrewarm < 1000) return; // (called on every mouse move)
        lastPrewarm = tc;
        if (ov == null) ov = new Overlay();
        ov.PrewarmAsync();
        if (!ov.Active) KeepOverlay(20000);
    }

    void DisposeOverlay()
    {
        if (ovIdle != null) ovIdle.Stop();
        mainHidden = false;
        if (ov != null) { try { ov.Dispose(); } catch { } ov = null; }
    }

    // --animbench: does the widget show up at its destination before the animation brings it there? Takes pictures
    // of the destination every few milliseconds right after the move starts and counts the pixels that changed.
    static double Differ(Bitmap a, Bitmap b)
    {
        int n = 0, d = 0;
        for (int y = 0; y < a.Height; y += 3)
            for (int x = 0; x < a.Width; x += 3)
            {
                Color p = a.GetPixel(x, y), q = b.GetPixel(x, y); n++;
                if (Math.Abs(p.R - q.R) + Math.Abs(p.G - q.G) + Math.Abs(p.B - q.B) > 90) d++;
            }
        return n == 0 ? 0 : d / (double)n;
    }

    Bitmap Grab(Rectangle area)
    {
        var b = new Bitmap(area.Width, area.Height);
        using (var g = Graphics.FromImage(b)) g.CopyFromScreen(area.Location, Point.Empty, area.Size);
        return b;
    }

    // One try of the handover check: the pictures of the destination right after the move starts (before the animation gets there).
    double HandoverOnce(string from, string to, out bool hidBefore, out int pics, out double landedDiff)
    {
        SnapTo(to); Pump(200); var dest = Rectangle.Inflate(Body, 6, 6); dest.Intersect(SystemInformation.VirtualScreen);
        SnapTo(from); Pump(400);
        double max = 0;
        using (var baseline = Grab(dest))
        {
            var early = new System.Collections.Generic.List<double>(); var clock2 = Stopwatch.StartNew();
            SnapTo(to, true);
            while (clock2.ElapsedMilliseconds < 160) { using (var now = Grab(dest)) early.Add(Differ(baseline, now)); Pump(2); }
            foreach (var e in early) max = Math.Max(max, e);
            pics = early.Count; hidBefore = benchHidBeforeMove;
            for (int i = 0; i < 400 && mLive; i++) Pump(10);
            Pump(250);
            using (var fin = Grab(dest)) landedDiff = Differ(baseline, fin);
        }
        return max;
    }

    void BenchHandover(System.Text.StringBuilder sb)
    {
        foreach (var mv in new[] { new[] { "BC", "TL" }, new[] { "TC", "MR" }, new[] { "BL", "TR" }, new[] { "MR", "BC" } })
        {
            bool hid, hid2; int pics, pics2; double landed, landed2;
            double max = HandoverOnce(mv[0], mv[1], out hid, out pics, out landed);
            if (max * 100 > 3.0) { double m2 = HandoverOnce(mv[0], mv[1], out hid2, out pics2, out landed2); if (m2 < max) { max = m2; hid = hid2; pics = pics2; landed = landed2; } } // (something else on the screen may have changed just then: look once more)
            sb.AppendLine("Handover " + mv[0] + " -> " + mv[1] + ": largest change at the destination in the first 160 ms = " + (max * 100).ToString("0.0") + "% of its pixels (" + pics + " pictures)");
            sb.AppendLine("   (the overlay was showing and the real window hidden before it moved: " + hid + ")");
            sb.AppendLine("   (after it has landed the destination differs by " + (landed * 100).ToString("0.0") + "%, so the check can see the widget)");
            BenchCheck(sb, max * 100 <= 3.0 && hid, "handover " + mv[0] + " -> " + mv[1] + ": the widget does not show at the destination before it gets there (" + (max * 100).ToString("0.0") + "%, overlay first: " + hid + ")");
            BenchCheck(sb, landed * 100 >= 1.0, "handover " + mv[0] + " -> " + mv[1] + ": the check can see the widget once landed (" + (landed * 100).ToString("0.0") + "%)");
        }
    }

    // After a move the widget must not blink: pictures of the destination from the start of the move until 300 ms after it
    // lands, and none of those taken after landing may differ from the final one.
    void BenchLanding(System.Text.StringBuilder sb)
    {
        foreach (int lvl in new[] { 2, 1 })
        foreach (var mv in new[] { new[] { "BC", "TL" }, new[] { "TL", "BR" }, new[] { "MR", "BL" }, new[] { "TC", "BC" } })
        {
            motion = lvl;
            SnapTo(mv[1]); Pump(250); var dest = Rectangle.Inflate(Body, 6, 6); dest.Intersect(SystemInformation.VirtualScreen);
            SnapTo(mv[0]); Pump(450);
            var frames = new System.Collections.Generic.List<Bitmap>(); var ts = new System.Collections.Generic.List<double>(); var sw = Stopwatch.StartNew(); double landAt = -1;
            SnapTo(mv[1], true);
            while (sw.Elapsed.TotalMilliseconds < 2200)
            {
                frames.Add(Grab(dest)); double t = sw.Elapsed.TotalMilliseconds; ts.Add(t);
                if (landAt < 0 && !mLive && !morphing) landAt = t;
                if (landAt >= 0 && t > landAt + 300) break;
                Pump(1);
            }
            Pump(300);
            int after = 0, bad = 0; double worst = 0;
            using (var fin = Grab(dest))
                for (int i = 0; i < frames.Count; i++)
                {
                    if (landAt < 0 || ts[i] < landAt) continue;
                    after++; double d = Differ(fin, frames[i]); worst = Math.Max(worst, d); if (d > 0.035) bad++; // (the widget missing for a frame would differ by 6% or more; the last settling pixels by 2%)
                }
            foreach (var b in frames) b.Dispose();
            BenchCheck(sb, landAt >= 0 && after > 3 && bad == 0, "landing " + mv[0] + " -> " + mv[1] + " (" + (lvl == 2 ? "all" : "basic") + "): no blink after landing (" + after + " pictures, largest difference " + (worst * 100).ToString("0.0") + "%)");
        }
        motion = 2;
    }
    // ---- dragging: the widget turns into a ball under the pointer, and a ghost outline shows where it will land
    // (snapped to the screen edges, and flipped between row and column if mini mode would flip there).
    // The window itself is still moved by Windows' own drag loop (hidden); only the overlay shows anything.
    bool dragBall, dragDrawing; Point? benchCursor; int lastPrewarm; internal int ulwCount;
    readonly FrameTimer dragTimer = new FrameTimer();
    readonly Stopwatch dragClock = new Stopwatch();
    double dragLast; float dragD, dragPad; PointF ballPos, ballVel; Size dragAlt; bool dragHasAlt; RectangleF dragA;

    Point DragCursor { get { return benchCursor.HasValue ? benchCursor.Value : Cursor.Position; } }

    bool BeginDragBall()
    {
        if (Motion != 2 || locked || !MorphReady || (selfTesting && !benching)) return false;
        if (!OverlayReady) { PrewarmOverlay(); return false; }
        FinishMorph(); CloseIslandNow(); HidePopup(); DropPictures();
        if (canvas == null) return false;
        mOld = new Bitmap(canvas.Width, canvas.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(mOld)) { g.CompositingMode = CompositingMode.SourceCopy; g.DrawImageUnscaled(canvas, 0, 0); }
        mOldM = M; mOldW = W; mOldH = H; mRadA = PanelRadius();
        dragA = new RectangleF(Left + M, Top + M, W, H);
        // the size mini mode would have in the other direction (row <-> column), for the ghost
        dragHasAlt = false;
        if (mini && miniDir == 0)
        {
            int w0 = W, h0 = H; bool v0 = miniVert;
            try { miniVert = !v0; W = MiniWidth(); H = Measure(); dragAlt = new Size(W, H); dragHasAlt = true; }
            finally { miniVert = v0; W = w0; H = h0; }
        }
        float minDim = Math.Min(W, H);
        dragD = Math.Min(minDim * 0.95f, Math.Max(22 * s, Math.Min(minDim * 0.7f, 64 * s)));
        dragPad = 1.3f * dragD + M;
        int big = Math.Max(Math.Max(W, H), dragHasAlt ? Math.Max(dragAlt.Width, dragAlt.Height) : 0);
        int pm = (int)dragPad + 24; // the ghost never leaves the work area, so little more than the screen is needed (a bigger surface costs the compositor every frame)
        try
        {
            var surf0 = DragSurface(Rectangle.Round(dragA));
            FrameTimer.DeviceOverride = Screen.FromRectangle(Rectangle.Round(dragA)).DeviceName; dragDev = FrameTimer.DeviceOverride;
            ov.Begin(surf0, Handle);
        }
        catch (Exception ex) { Overlay.Fail(ex.Message); DisposeOverlay(); DropPictures(); return false; }
        ballPos = new PointF(dragA.X + dragA.Width / 2, dragA.Y + dragA.Height / 2); ballVel = PointF.Empty;
        dragBall = true; dragClock.Restart(); dragLast = 0; dragTimer.Start();
        DragFrame();
        return true;
    }

    // Draws the ball (or the panel shrinking into it) and the ghost for this moment.
    void DragFrame()
    {
        if (!dragBall || !IsHandleCreated) return;
        double now = dragClock.Elapsed.TotalMilliseconds, dtMs = Math.Min(50, Math.Max(0, now - dragLast)); dragLast = now;
        float dt = (float)(dtMs / 1000);
        // where the widget would land if let go now
        Point wl = hasMoveTarget ? moveTarget : new Point(Left, Top);
        var gb = new Rectangle(wl.X + M, wl.Y + M, W, H);
        int gw = W, gh = H; bool gv = Vert;
        if (dragHasAlt)
        {
            var wa = WorkArea(gb);
            bool side = gb.Left <= wa.Left || gb.Right >= wa.Right, edge = gb.Top <= wa.Top || gb.Bottom >= wa.Bottom;
            bool v = side && !edge ? true : edge && !side ? false : miniVert;
            gv = mini && (miniDir == 2 || (miniDir == 0 && v));
            if (v != miniVert)
            {
                gw = dragAlt.Width; gh = dragAlt.Height;
                // the same placement rule Relayout() uses when the size changes
                int x = gb.X + gb.Width / 2 > wa.Left + wa.Width / 2 ? gb.Right - gw : gb.X;
                int y = gb.Bottom >= wa.Bottom ? gb.Bottom - gh : gb.Y;
                var np = ClampTo(new Point(x, y), new Size(gw, gh), wa);
                gb = new Rectangle(np.X, np.Y, gw, gh);
            }
        }
        float gr = mini && islandStyle ? (gv ? Math.Min(14 * s, gw / 2f) : Math.Max(10 * s, gh / 2f)) : 10 * s;

        // the ball follows the pointer like a drop on a spring (never leaving the ghost)
        Point cur = DragCursor;
        float tx = Math.Max(gb.Left, Math.Min(gb.Right, cur.X)), ty = Math.Max(gb.Top, Math.Min(gb.Bottom, cur.Y));
        const float w0 = 48f;
        int n = Math.Max(1, (int)Math.Ceiling(dt / 0.004f)); float h = dt / n;
        for (int i = 0; i < n; i++)
        {
            ballVel.X += (-w0 * w0 * (ballPos.X - tx) - 2 * w0 * ballVel.X) * h; ballPos.X += ballVel.X * h;
            ballVel.Y += (-w0 * w0 * (ballPos.Y - ty) - 2 * w0 * ballVel.Y) * h; ballPos.Y += ballVel.Y * h;
        }
        double e = EaseInOut(now / 200.0), ga = Smooth(0, 1, now / 180.0);
        double cAx = dragA.X + dragA.Width / 2.0, cAy = dragA.Y + dragA.Height / 2.0;
        double cx = Lerp(cAx, ballPos.X, e), cy = Lerp(cAy, ballPos.Y, e);
        double w = Lerp(dragA.Width, dragD, e), hh = Lerp(dragA.Height, dragD, e), rr = Lerp(mRadA, dragD / 2, e);
        double ang = 0; bool ellipse = false, tail = false; float tcx = 0, tcy = 0, tr = 0;
        if (e >= 0.999)
        {
            double spd = Math.Sqrt(ballVel.X * ballVel.X + ballVel.Y * ballVel.Y) / 1000.0; // px per ms
            double k = 0.7 * (1 - Math.Exp(-spd / 1.4)), sx = 1 + k, sy = 1 / Math.Pow(sx, 0.8);
            w = dragD * sx; hh = dragD * sy; ellipse = true; ang = Math.Atan2(ballVel.Y, ballVel.X) * 180 / Math.PI;
            tcx = ballPos.X - ballVel.X * 0.045f; tcy = ballPos.Y - ballVel.Y * 0.045f; tr = (float)(dragD * 0.5 * 0.72 * Math.Min(1, k / 0.45));
            tail = tr > 1.5f;
        }

        // the picture: the ghost's area, plus room around it for the ball
        // the overlay covers one monitor at a time (a window spanning monitors of different scaling gets mapped wrongly)
        var surf = DragSurface(gb);
        if (surf != ov.Bounds)
        {
            try { ov.Begin(surf, Handle); } catch { }
            string dev = Screen.FromRectangle(gb).DeviceName;
            if (dev != dragDev) { dragDev = dev; FrameTimer.DeviceOverride = dev; dragTimer.Stop(); dragTimer.Start(); } // frames follow that monitor's refresh rate
        }
        var reg = Rectangle.Intersect(Rectangle.Inflate(gb, (int)dragPad, (int)dragPad), surf);
        if (reg.Width < 4 || reg.Height < 4) return;
        EnsureCanvas(reg.Width, reg.Height);
        using (var g = Graphics.FromImage(canvas))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var gp = RoundRect(new RectangleF(gb.X - reg.X, gb.Y - reg.Y, gb.Width, gb.Height), gr))
            using (var fb = new SolidBrush(Color.FromArgb((int)(40 * ga), cCpu)))
            using (var pen = new Pen(Color.FromArgb((int)(185 * ga), cCpu), Math.Max(1.5f, 1.6f * s)) { DashStyle = DashStyle.Dash })
            { g.FillPath(fb, gp); g.DrawPath(pen, gp); }
            float ox = (float)(cx - reg.X), oy = (float)(cy - reg.Y);
            double oldA = 1 - Smooth(0, 0.6, e);
            DrawBlob(g, ox, oy, w, hh, rr, ang, ellipse, tail, tcx - reg.X, tcy - reg.Y, tr, e, Clamp01(1 - oldA));
            if (oldA > 0.003 && mOld != null) DrawPicture(g, mOld, ox, oy, w / mOldW, hh / mOldH, oldA);
        }
        pendingWin = reg; dragDrawing = true;
        try { Present(canvas); } finally { pendingWin = null; dragDrawing = false; }
    }

    // The ball: a rounded panel (while the widget is still shrinking) or a stretched drop with a droplet trailing it.
    void DrawBlob(Graphics g, float ox, float oy, double w, double h, double rr, double ang, bool ellipse, bool tail, float tcx, float tcy, float tr, double ball, double blobA)
    {
        if (blobA <= 0.004) return;
        var bc = Mix(panelBg, cCpu, 0.38 * ball);
        using (var path = new GraphicsPath(FillMode.Winding))
        {
            var head = ellipse ? new GraphicsPath() : RoundRect(new RectangleF(ox - (float)w / 2, oy - (float)h / 2, (float)w, (float)h), (float)rr);
            if (ellipse)
            {
                head.AddEllipse(ox - (float)w / 2, oy - (float)h / 2, (float)w, (float)h);
                using (var m = new Matrix()) { m.RotateAt((float)ang, new PointF(ox, oy)); head.Transform(m); }
            }
            path.AddPath(head, false); head.Dispose();
            if (tail)
            {
                float r2 = tr, r1 = (float)(h / 2);
                path.AddEllipse(tcx - r2, tcy - r2, r2 * 2, r2 * 2);
                float dx = tcx - ox, dy = tcy - oy, d = (float)Math.Sqrt(dx * dx + dy * dy);
                if (d > Math.Abs(r1 - r2) + 0.5f)
                {
                    float th = (float)Math.Atan2(dy, dx), al = (float)Math.Acos((r1 - r2) / d);
                    var hull = new[] {
                        new PointF(ox + r1 * (float)Math.Cos(th + al), oy + r1 * (float)Math.Sin(th + al)),
                        new PointF(tcx + r2 * (float)Math.Cos(th + al), tcy + r2 * (float)Math.Sin(th + al)),
                        new PointF(tcx + r2 * (float)Math.Cos(th - al), tcy + r2 * (float)Math.Sin(th - al)),
                        new PointF(ox + r1 * (float)Math.Cos(th - al), oy + r1 * (float)Math.Sin(th - al)) };
                    double area = 0;
                    for (int i = 0; i < 4; i++) { var a = hull[i]; var b = hull[(i + 1) % 4]; area += a.X * b.Y - b.X * a.Y; }
                    if (area < 0) Array.Reverse(hull);
                    path.AddPolygon(hull);
                }
            }
            if (ball > 0.15)
                using (var sp = (GraphicsPath)path.Clone())
                using (var m = new Matrix())
                {
                    m.Translate(0, 2.5f * s); sp.Transform(m);
                    using (var sb = new SolidBrush(Color.FromArgb((int)(46 * ball * blobA), 0, 0, 0))) g.FillPath(sb, sp);
                }
            using (var br = new SolidBrush(Color.FromArgb((int)Math.Round(bc.A * blobA), bc))) g.FillPath(br, path);
            if (ball > 0.3)
            {
                var st = g.Save();
                g.TranslateTransform(ox, oy); g.RotateTransform((float)ang);
                using (var gb2 = new SolidBrush(Color.FromArgb((int)(40 * ball * blobA), 255, 255, 255)))
                    g.FillEllipse(gb2, (float)(-w * 0.30), (float)(-h * 0.36), (float)(w * 0.44), (float)(h * 0.2));
                g.Restore(st);
            }
        }
    }

    string dragDev;
    Rectangle DragSurface(Rectangle ghost) { return Screen.FromRectangle(ghost).Bounds; }

    // Let go: the ball flows into the ghost and becomes the widget again, in whatever shape the drop gave it.
    void EndDragBall()
    {
        dragBall = false; dragTimer.Stop(); FrameTimer.DeviceOverride = null;
        // the real window was kept still (hidden) during the drag: move it now
        if (hasMoveTarget && Location != moveTarget) Location = moveTarget;
        inMove = false; hasMoveTarget = false;
        morphing = true; // nothing is drawn while the layout settles
        DropPictures();
        if (Location != moveStart) { anchor = ""; AutoDirection(); }
        SaveSettings();
        float D = dragD;
        mA = new RectangleF(ballPos.X - D / 2, ballPos.Y - D / 2, D, D); mRadA = D / 2; mDFix = D;
        EndChange(MorphKind.Drop, 420);
    }

    // ---- what starts it

    // Moves to a screen position (one of the nine): a liquid ball on "all", a soft glide on "basic".
    void MoveToAnchor(string a, bool animate)
    {
        int level = animate ? Motion : 0;
        if (level == 0 || !BeginChange()) { ApplyAnchor(a); return; }
        try
        {
            benchHidBeforeMove = mainHidden && ov != null && ov.Active; // (checked by --animbench)
            ApplyAnchor(a);
            double dist = Math.Sqrt(Math.Pow(Left + M + W / 2.0 - (mA.X + mA.Width / 2), 2) + Math.Pow(Top + M + H / 2.0 - (mA.Y + mA.Height / 2), 2));
            if (level == 2) EndChange(MorphKind.Ball, 520 + Math.Min(360, dist * 0.38));
            else EndChange(MorphKind.Resize, 200 + Math.Min(240, dist * 0.12));
        }
        catch { AbortChange(); throw; }
    }

    // Something went wrong between BeginChange and the end of the animation: the widget must not stay invisible (the real
    // window is hidden while the overlay plays) or stop drawing (morphing is on). Put it back and show it as it is.
    void AbortChange()
    {
        try
        {
            if (mLive) FinishMorph();
            morphing = false; DropPictures();
            if (IsHandleCreated) Render();
        }
        catch { }
    }

    // Makes a change to the layout (mini mode, sections added or removed, size) and lets the widget flow into it.
    void ChangeAnimated(Action change)
    {
        if (Motion == 0 || !BeginChange()) { change(); return; }
        try
        {
            change();
            EndChange(MorphKind.Resize, Motion == 2 ? 460 : 240);
        }
        catch { AbortChange(); throw; }
    }
    void RelayoutAnimated() { ChangeAnimated(Relayout); }

    // The widget grows out of a drop when shown; false = not animated (the caller shows it the usual way).
    bool PopIn()
    {
        if (Motion != 2 || !MorphReady || fsHiddenNow) return false;
        FinishMorph();
        mA = new RectangleF(Left + M, Top + M, W, H); mB = mA; mRadA = mRadB = PanelRadius();
        mFinalWin = new Rectangle(Left, Top, Width, Height); mFinalBody = new Rectangle(Left + M, Top + M, W, H);
        try
        {
            UpdateDock(mFinalBody); mNew = Snapshot(); mNewM = M; mNewW = W; mNewH = H;
            Play(MorphKind.PopIn, 520);
        }
        catch { AbortChange(); throw; }
        return true;
    }

    // ...and shrinks into a drop when hidden; the window is hidden when it's gone.
    bool PopOut()
    {
        if (Motion != 2 || !BeginChange()) return false;
        try
        {
            mB = mA; mRadB = mRadA;
            mFinalWin = new Rectangle(Left, Top, Width, Height); mFinalBody = new Rectangle(Left + M, Top + M, W, H);
            Play(MorphKind.PopOut, 260);
        }
        catch { AbortChange(); throw; }
        return true;
    }
}

// A timer that ticks once per screen refresh (144 times a second on a 144 Hz screen) and only while it's running.
// WinForms' own timer can't: it ticks every 15.6 ms at best, so every animation looked like 64 fps. A helper thread
// sleeps on a high-resolution waitable timer set to the screen's refresh period and asks the UI thread to draw one
// frame; if the UI is still busy with the last one, the tick is dropped rather than queued. Animations run on the
// clock, so a dropped or late tick never slows them down. Nothing runs, and no thread exists, while it's stopped.
sealed class FrameTimer
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmFlush();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr CreateWaitableTimerExW(IntPtr attrs, string name, uint flags, uint access);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool SetWaitableTimer(IntPtr t, ref long due, int period, IntPtr cb, IntPtr arg, bool resume);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [System.Runtime.InteropServices.DllImport("gdi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern IntPtr CreateDC(string driver, string device, string port, IntPtr data);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr dc, int index);

    public event EventHandler Tick;
    internal static Control Owner; // the widget: ticks are handed to its UI thread
    internal static System.Collections.Generic.List<double> Costs;   // --animbench: how long each tick's work took
    internal static System.Collections.Generic.List<double> Flushes; // --animbench: the gaps between ticks
    double lastTick = -1;
    volatile int gen; int counter, pending;

    public bool Enabled { get { return gen != 0; } set { if (value) Start(); else Stop(); } }

    // The refresh rate of the screen the widget is on (60 if Windows doesn't say).
    public static string DeviceOverride; // set while something (a drag) is on another monitor than the widget's window
    internal static int RefreshHz()
    {
        int hz = 0; IntPtr dc = IntPtr.Zero;
        try
        {
            var o = Owner; string dev = DeviceOverride ?? (o != null && o.IsHandleCreated ? Screen.FromHandle(o.Handle).DeviceName : Screen.PrimaryScreen.DeviceName);
            dc = CreateDC("DISPLAY", dev, null, IntPtr.Zero);
            if (dc != IntPtr.Zero) hz = GetDeviceCaps(dc, 116 /*VREFRESH*/);
        }
        catch { }
        finally { if (dc != IntPtr.Zero) DeleteDC(dc); }
        return hz < 30 || hz > 500 ? 60 : hz;
    }

    public void Start()
    {
        if (gen != 0) return;
        int my = gen = ++counter, hz = RefreshHz();
        var t = new System.Threading.Thread(delegate () { Loop(my, hz); }) { IsBackground = true, Name = "SysWidget frames" };
        t.Start();
    }

    public void Stop() { gen = 0; }

    void Loop(int my, int hz)
    {
        // A waitable timer with 100 ns resolution (Windows 10 1803+); without it, wait for the compositor instead.
        IntPtr wt = IntPtr.Zero;
        try { wt = CreateWaitableTimerExW(IntPtr.Zero, null, 0x2 /*HIGH_RESOLUTION*/, 0x1F0003); } catch { }
        long period = (long)Math.Round(Stopwatch.Frequency / (double)hz), next = Stopwatch.GetTimestamp() + period;
        try
        {
            while (gen == my)
            {
                if (wt != IntPtr.Zero)
                {
                    long now = Stopwatch.GetTimestamp();
                    if (next < now) next = now + period / 2; // late (the PC was busy): don't try to catch up
                    long due = -(long)((next - now) * 10000000.0 / Stopwatch.Frequency);
                    SetWaitableTimer(wt, ref due, 0, IntPtr.Zero, IntPtr.Zero, false);
                    WaitForSingleObject(wt, 100);
                    next += period;
                }
                else
                {
                    long t0 = Stopwatch.GetTimestamp(); int hr;
                    try { hr = DwmFlush(); } catch { hr = 1; }
                    if (hr != 0 || (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency < 1) System.Threading.Thread.Sleep(1000 / hz);
                }
                if (gen != my) break;
                var fl = Flushes;
                if (fl != null) { double nowMs = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency; if (lastTick >= 0) lock (fl) fl.Add(nowMs - lastTick); lastTick = nowMs; }
                if (System.Threading.Interlocked.Exchange(ref pending, 1) != 0) continue;
                var o = Owner;
                try { if (o != null && o.IsHandleCreated && !o.IsDisposed) o.BeginInvoke(new MethodInvoker(Fire)); else pending = 0; }
                catch { pending = 0; }
            }
        }
        finally { if (wt != IntPtr.Zero) CloseHandle(wt); }
    }

    void Fire()
    {
        System.Threading.Interlocked.Exchange(ref pending, 0);
        if (gen != 0 && Tick != null && (!WidgetForm.selfTesting || WidgetForm.benching))
        {
            long t0 = Stopwatch.GetTimestamp();
            Tick(this, EventArgs.Empty); // (the self-test steps the animations by hand instead)
            if (Costs != null) Costs.Add((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
        }
    }
}
