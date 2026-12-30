// SysWidget - the animation overlay: a window that shows animation frames through DirectComposition.
//
// The widget itself is a layered window, and Windows refreshes those through a legacy path that tops out at
// about 45-60 frames a second whatever the screen can do. A DirectComposition window (a GPU swap chain with
// per-pixel alpha) isn't held back like that, so while something is animating the frames go to this overlay
// at the screen's own refresh rate, and the real window is made invisible until the animation ends.
//
// No SDK: Direct3D 11, DXGI and DirectComposition are called through their COM tables. If anything is missing
// or fails, Overlay.Broken turns on and the widget keeps using the layered window (slower, but it works). One failure is
// not for good: the overlay is tried again after a pause (see Fail), and given up on only after several close together.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

sealed class Overlay
{
    public static int Frames; public static string Error;
    // A GPU reset, a monitor change or a remote session can fail one frame; that must not end the fast animations until the
    // widget is restarted. Each failure pauses the overlay for longer (2, 8, 18 s) and the fourth in a row, within two minutes, ends it.
    static int failures, retryAt, lastFailAt; static bool dead; static readonly object failGate = new object();
    public static bool Broken { get { lock (failGate) { if (dead) return true; if (failures == 0) return false; return unchecked(Environment.TickCount - retryAt) < 0; } } }
    public static int Failures { get { lock (failGate) return failures; } }
    public static void Fail(string why)
    {
        lock (failGate)
        {
            Error = why; int now = Environment.TickCount;
            if (failures > 0 && unchecked(now - lastFailAt) > 120000) failures = 0; // an old failure is forgotten
            failures++; lastFailAt = now;
            if (failures >= 4) dead = true; else retryAt = unchecked(now + 2000 * failures * failures);
        }
    }
    internal static void ResetForTest() { lock (failGate) { failures = 0; dead = false; retryAt = 0; Error = null; } }
    internal static void ExpireForTest() { lock (failGate) retryAt = unchecked(Environment.TickCount - 1); }

    // ---- COM through the vtable
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnQI(IntPtr self, ref Guid iid, out IntPtr obj);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint FnRelease(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnGetAdapter(IntPtr self, out IntPtr adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnGetParent(IntPtr self, ref Guid iid, out IntPtr parent);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnCreateSwapChain(IntPtr self, IntPtr device, ref SwapDesc desc, IntPtr restrictTo, out IntPtr sc);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnPresent(IntPtr self, uint sync, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnGetBuffer(IntPtr self, uint index, ref Guid iid, out IntPtr surface);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnResize(IntPtr self, uint count, uint w, uint h, uint format, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void FnUpdateSub(IntPtr self, IntPtr res, uint sub, ref Box box, IntPtr data, uint rowPitch, uint depthPitch);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnCommit(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnCreateTarget(IntPtr self, IntPtr hwnd, int topmost, out IntPtr target);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnCreateVisual(IntPtr self, out IntPtr visual);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnSetRoot(IntPtr self, IntPtr visual);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnSetContent(IntPtr self, IntPtr content);

    [StructLayout(LayoutKind.Sequential)] struct SwapDesc { public uint Width, Height, Format; public int Stereo; public uint SampleCount, SampleQuality, Usage, BufferCount, Scaling, SwapEffect, AlphaMode, Flags; }
    [StructLayout(LayoutKind.Sequential)] struct Box { public uint Left, Top, Front, Right, Bottom, Back; }

    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint nLevels, uint sdk, out IntPtr device, out int level, out IntPtr context);
    [DllImport("dcomp.dll")] static extern int DCompositionCreateDevice(IntPtr dxgiDevice, ref Guid iid, out IntPtr device);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    static T Fn<T>(IntPtr obj, int slot) where T : class
    {
        IntPtr vtbl = Marshal.ReadIntPtr(obj);
        return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size), typeof(T)) as T;
    }
    static void Ok(int hr, string what) { if (hr < 0) throw new InvalidOperationException(what + " failed: 0x" + hr.ToString("X8")); }
    static void Release(ref IntPtr p) { if (p != IntPtr.Zero) { try { Fn<FnRelease>(p, 2)(p); } catch { } p = IntPtr.Zero; } }

    static Guid IidDxgiDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    static Guid IidFactory2 = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
    static Guid IidTexture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    static Guid IidDCompDevice = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3");

    // ---- the window: click-through, never activated, no redirection bitmap (the GPU surface is the picture)
    sealed class Wnd : Form
    {
        public Wnd() { FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; Text = "SysWidget animation"; }
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 /*LAYERED*/ | 0x20 /*TRANSPARENT*/ | 0x80 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/ | 0x00200000 /*NOREDIRECTIONBITMAP*/; return cp; }
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) { m.Result = (IntPtr)(-1); return; }  // WM_NCHITTEST: HTTRANSPARENT
            if (m.Msg == 0x24) { base.WndProc(ref m); int big = 32000; for (int i = 2; i <= 3; i++) Marshal.WriteInt32(m.LParam, i * 4, big); for (int i = 8; i <= 9; i++) Marshal.WriteInt32(m.LParam, i * 4, big); return; } // WM_GETMINMAXINFO: Windows would shrink a window larger than the screen, cutting the drawing
            if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; }     // WM_MOUSEACTIVATE: MA_NOACTIVATE
            base.WndProc(ref m);
        }
    }

    Wnd wnd; IntPtr dev, ctx, dxgiDev, factory, swap, dcomp, target, visual;
    uint swW, swH; public Rectangle Bounds; public bool Active;
    readonly Rectangle[] last = new Rectangle[2]; int frame;
    IntPtr zero; int zeroBytes, scratchBytes; IntPtr scratchBits; Bitmap scratch;
    FnUpdateSub update; FnPresent present; FnGetBuffer getBuffer; FnCommit commit;

    public Rectangle Actual { get { return wnd != null && wnd.IsHandleCreated ? wnd.Bounds : Rectangle.Empty; } }
    public bool Contains(Rectangle r) { return Active && Bounds.Contains(r); }

    // Setting up Direct3D takes a few hundred milliseconds, so it's started in the background as soon as an
    // animation is likely (the pointer on the widget, its menu open); until it's ready, animations use the layered window.
    readonly object gate = new object(); volatile bool built, warming;
    public bool Ready { get { return built; } }
    public void PrewarmAsync()
    {
        if (built || warming) return;
        warming = true;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate { try { Build(); } catch (Exception ex) { Fail(ex.Message); try { Dispose(); } catch { } } finally { warming = false; }
            // the window is made on the UI thread, ahead of the first frame
            try { var o = FrameTimer.Owner; if (o != null && o.IsHandleCreated && !Broken) o.BeginInvoke(new MethodInvoker(delegate { try { if (built) EnsureWindow(); } catch (Exception ex) { Fail(ex.Message); } })); } catch { }
        });
    }

    void Build() { lock (gate) { BuildLocked(); } }

    void BuildLocked()
    {
        if (dev != IntPtr.Zero) return;
        int level;
        Ok(D3D11CreateDevice(IntPtr.Zero, 1 /*HARDWARE*/, IntPtr.Zero, 0x20 /*BGRA_SUPPORT*/, IntPtr.Zero, 0, 7, out dev, out level, out ctx), "D3D11CreateDevice");
        Ok(Fn<FnQI>(dev, 0)(dev, ref IidDxgiDevice, out dxgiDev), "QueryInterface(IDXGIDevice)");
        IntPtr adapter;
        Ok(Fn<FnGetAdapter>(dxgiDev, 7)(dxgiDev, out adapter), "GetAdapter");
        try { Ok(Fn<FnGetParent>(adapter, 6)(adapter, ref IidFactory2, out factory), "GetParent(IDXGIFactory2)"); } finally { Release(ref adapter); }
        Ok(DCompositionCreateDevice(dxgiDev, ref IidDCompDevice, out dcomp), "DCompositionCreateDevice");
        commit = Fn<FnCommit>(dcomp, 3);
        update = Fn<FnUpdateSub>(ctx, 48);
        built = true;
    }

    // The window and its composition target (hidden until the first frame). UI thread only.
    public void EnsureWindow()
    {
        Build();
        if (wnd != null) return;
        wnd = new Wnd();
        IntPtr h = wnd.Handle; // creates the window without showing it
        SetLayeredWindowAttributes(h, 0, 255, 2 /*LWA_ALPHA*/);
        IntPtr t;
        Ok(Fn<FnCreateTarget>(dcomp, 6)(dcomp, h, 1, out t), "CreateTargetForHwnd"); target = t;
        Ok(Fn<FnCreateVisual>(dcomp, 7)(dcomp, out t), "CreateVisual"); visual = t;
        Ok(Fn<FnSetRoot>(target, 3)(target, visual), "SetRoot");
    }

    // Starts (or restarts, for a different area) showing frames: the overlay covers `bounds`, just above `main`.
    public void Begin(Rectangle bounds, IntPtr main)
    {
        Build();
        bool resize = !Active || bounds != Bounds || bounds.Width != (int)swW || bounds.Height != (int)swH; // (a moved surface starts clean: its old picture would be in the wrong place)
        EnsureWindow();
        // (the window is moved and shown last, below: its old picture must be gone from the surface before it can appear in a new place)
        if (resize)
        {
            if (swap == IntPtr.Zero)
            {
                var d = new SwapDesc { Width = (uint)bounds.Width, Height = (uint)bounds.Height, Format = 87 /*B8G8R8A8*/, SampleCount = 1, Usage = 0x20 /*RENDER_TARGET_OUTPUT*/, BufferCount = 2, Scaling = 0, SwapEffect = 3 /*FLIP_SEQUENTIAL*/, AlphaMode = 1 /*PREMULTIPLIED*/ };
                Ok(Fn<FnCreateSwapChain>(factory, 24)(factory, dev, ref d, IntPtr.Zero, out swap), "CreateSwapChainForComposition");
                getBuffer = Fn<FnGetBuffer>(swap, 9); present = Fn<FnPresent>(swap, 8);
                Ok(Fn<FnSetContent>(visual, 15)(visual, swap), "SetContent");
            }
            else Ok(Fn<FnResize>(swap, 13)(swap, 2, (uint)bounds.Width, (uint)bounds.Height, 0, 0), "ResizeBuffers");
            swW = (uint)bounds.Width; swH = (uint)bounds.Height;
            last[0] = last[1] = Rectangle.Empty; frame = 0;
        }
        Bounds = bounds; Active = true;
        Ok(commit(dcomp), "Commit");
        // z-order: directly above the widget (topmost if it is)
        bool topmost = ((long)GetWindowLongPtr(main, -20) & 0x8L /*WS_EX_TOPMOST*/) != 0;
        IntPtr above = topmost ? (IntPtr)(-1) : GetWindow(main, 3 /*GW_HWNDPREV*/);
        if (!topmost && above == IntPtr.Zero) above = IntPtr.Zero; // HWND_TOP
        SetWindowPos(wnd.Handle, above, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010 /*NOACTIVATE*/ | 0x0040 /*SHOWWINDOW*/);
    }

    // Puts one frame (premultiplied BGRA pixels, w x h) at `at` on the screen; alpha < 255 fades it.
    public void Draw(IntPtr bits, int w, int h, Rectangle at, byte alpha)
    {
        if (!Active) return;
        int bx = at.X - Bounds.X, by = at.Y - Bounds.Y;
        IntPtr data = bits; int pitch = w * 4;
        if (alpha < 255)
        {
            int need = w * h * 4;
            if (scratch == null || scratch.Width != w || scratch.Height != h)
            {
                if (scratch != null) scratch.Dispose();
                if (scratchBits != IntPtr.Zero && scratchBytes < need) { Marshal.FreeHGlobal(scratchBits); scratchBits = IntPtr.Zero; }
                if (scratchBits == IntPtr.Zero) { scratchBits = Marshal.AllocHGlobal(need); scratchBytes = need; }
                scratch = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, scratchBits);
            }
            using (var src = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, bits))
            using (var g = Graphics.FromImage(scratch))
            using (var ia = new ImageAttributes())
            {
                g.CompositingMode = CompositingMode.SourceCopy; g.Clear(Color.Transparent);
                ia.SetColorMatrix(new ColorMatrix { Matrix33 = alpha / 255f });
                g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, w, h, GraphicsUnit.Pixel, ia);
            }
            data = scratchBits;
        }
        int p = frame++ & 1;
        IntPtr tex;
        Guid iid = IidTexture2D;
        Ok(getBuffer(swap, 0, ref iid, out tex), "GetBuffer");
        try
        {
            // wipe what this buffer showed two frames ago, then lay the new picture on it
            var old = last[p];
            if (!old.IsEmpty && !(old == new Rectangle(bx, by, w, h)))
            {
                old.Intersect(new Rectangle(0, 0, (int)swW, (int)swH));
                if (!old.IsEmpty)
                {
                    int zb = old.Width * old.Height * 4;
                    if (zero == IntPtr.Zero || zeroBytes < zb)
                    {
                        if (zero != IntPtr.Zero) Marshal.FreeHGlobal(zero);
                        zero = Marshal.AllocHGlobal(zb); zeroBytes = zb;
                        byte[] z = new byte[Math.Min(zb, 1 << 20)];
                        for (int o = 0; o < zb; o += z.Length) Marshal.Copy(z, 0, zero + o, Math.Min(z.Length, zb - o));
                    }
                    var ob = new Box { Left = (uint)old.Left, Top = (uint)old.Top, Right = (uint)old.Right, Bottom = (uint)old.Bottom, Front = 0, Back = 1 };
                    update(ctx, tex, 0, ref ob, zero, (uint)(old.Width * 4), 0);
                }
            }
            var nb = new Rectangle(bx, by, w, h); nb.Intersect(new Rectangle(0, 0, (int)swW, (int)swH));
            if (!nb.IsEmpty)
            {
                // the part of the picture that lies inside the surface
                IntPtr src0 = data + (nb.Y - by) * pitch + (nb.X - bx) * 4;
                var b = new Box { Left = (uint)nb.Left, Top = (uint)nb.Top, Right = (uint)nb.Right, Bottom = (uint)nb.Bottom, Front = 0, Back = 1 };
                update(ctx, tex, 0, ref b, src0, (uint)pitch, 0);
            }
            last[p] = nb;
        }
        finally { Release(ref tex); }
        Ok(present(swap, 0, 0), "Present"); Frames++;
    }

    // The animation is over: hide the window (the device stays around for a moment, in case another one follows).
    public void End()
    {
        if (!Active) return;
        Active = false;
        if (wnd != null) SetWindowPos(wnd.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0002 | 0x0001 | 0x0010 | 0x0080 /*NOMOVE|NOSIZE|NOACTIVATE|HIDEWINDOW*/);
        last[0] = last[1] = Rectangle.Empty;
    }

    public void Dispose() { lock (gate) { DisposeLocked(); } }

    void DisposeLocked()
    {
        Active = false; built = false;
        Release(ref visual); Release(ref target); Release(ref swap); Release(ref dcomp); Release(ref factory); Release(ref dxgiDev); Release(ref ctx); Release(ref dev);
        if (wnd != null) { try { wnd.Close(); wnd.Dispose(); } catch { } wnd = null; }
        if (scratch != null) { scratch.Dispose(); scratch = null; }
        if (scratchBits != IntPtr.Zero) { Marshal.FreeHGlobal(scratchBits); scratchBits = IntPtr.Zero; }
        if (zero != IntPtr.Zero) { Marshal.FreeHGlobal(zero); zero = IntPtr.Zero; }
        swW = swH = 0; update = null; present = null; getBuffer = null; commit = null;
    }
}
