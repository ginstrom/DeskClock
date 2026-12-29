// DeskClock: a small clock pinned to the upper-left corner of the laptop's built-in screen.
// Build with build.cmd (uses the C# compiler that ships with Windows).
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Program
{
    [STAThread]
    static void Main()
    {
        bool first;
        using (new Mutex(true, "DeskClock.SingleInstance", out first))
        {
            if (!first) return;
            // An unexpected error is logged and the clock keeps running.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Log(e.Exception.ToString());
            Application.Run(new ClockForm());
        }
    }

    static string lastLogged;
    public static void Log(string message)
    {
        if (message == lastLogged) return; // don't fill the disk with a repeating error
        lastLogged = message;
        try
        {
            File.AppendAllText(Path.Combine(Application.StartupPath, "DeskClock.log"),
                DateTime.Now.ToString("s") + " " + message + Environment.NewLine);
        }
        catch { }
    }
}

class Settings
{
    static readonly string FilePath = Path.Combine(Application.StartupPath, "DeskClock.ini");
    public bool Use24Hour, ShowSeconds, AlwaysOnTop;
    public int SizePercent = 100;

    public static Settings Load()
    {
        var s = new Settings();
        try
        {
            if (!File.Exists(FilePath)) return s;
            foreach (string line in File.ReadAllLines(FilePath))
            {
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                int n;
                if (key == "Use24Hour") s.Use24Hour = value == "1";
                else if (key == "ShowSeconds") s.ShowSeconds = value == "1";
                else if (key == "AlwaysOnTop") s.AlwaysOnTop = value == "1";
                else if (key == "SizePercent" && int.TryParse(value, out n)) s.SizePercent = Math.Max(50, Math.Min(400, n));
            }
        }
        catch (Exception e) { Program.Log(e.Message); }
        return s;
    }

    public void Save()
    {
        try
        {
            File.WriteAllLines(FilePath, new[] {
                "Use24Hour=" + (Use24Hour ? 1 : 0), "ShowSeconds=" + (ShowSeconds ? 1 : 0),
                "AlwaysOnTop=" + (AlwaysOnTop ? 1 : 0), "SizePercent=" + SizePercent });
        }
        catch (Exception e) { Program.Log(e.Message); }
    }
}

class ClockForm : Form
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const int Margin96 = 16; // gap from the screen corner, before display scaling

    readonly Settings settings = Settings.Load();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly Native.WinEventProc foregroundChanged;
    readonly IntPtr hook;
    string laptopDevice;
    int lastLookup;
    string drawnKey;
    bool shown, raised;

    public ClockForm()
    {
        Text = "DeskClock";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        ContextMenuStrip = BuildMenu();
        foregroundChanged = delegate { UpdateClock(false); };
        hook = Native.SetWinEventHook(3, 3, IntPtr.Zero, foregroundChanged, 0, 0, 0); // EVENT_SYSTEM_FOREGROUND
        timer.Tick += delegate { UpdateClock(false); };
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams p = base.CreateParams;
            p.ExStyle |= 0x80000 | 0x80 | 0x8000000; // LAYERED, TOOLWINDOW (no Alt+Tab), NOACTIVATE
            return p;
        }
    }

    // Visibility is handled by SetWindowPos in UpdateClock; the form itself is never shown by WinForms.
    protected override void SetVisibleCore(bool value)
    {
        if (!IsHandleCreated)
        {
            CreateHandle();
            UpdateClock(true);
        }
        base.SetVisibleCore(false);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        const int DisplayChange = 0x7E, SettingChange = 0x1A, TimeChange = 0x1E, DpiChanged = 0x2E0;
        if (timer != null && (m.Msg == DisplayChange || m.Msg == SettingChange || m.Msg == TimeChange || m.Msg == DpiChanged))
        {
            if (m.Msg == TimeChange) TimeZoneInfo.ClearCachedData();
            UpdateClock(true);
        }
    }

    // Runs every second and after any display change: redraws if needed, and puts the clock back in its corner.
    void UpdateClock(bool lookUpDisplay)
    {
        if (!IsHandleCreated) return;
        timer.Interval = 1000 - DateTime.Now.Millisecond + 5;
        timer.Start();

        if (lookUpDisplay || laptopDevice == null || Environment.TickCount - lastLookup > 10000)
        {
            laptopDevice = Native.FindBuiltInDisplay();
            lastLookup = Environment.TickCount;
        }
        Rectangle work;
        int dpi;
        if (laptopDevice == null || !Native.GetMonitor(laptopDevice, out work, out dpi))
        {
            // Laptop screen is off (for example, lid closed). Hide until it comes back.
            laptopDevice = null;
            if (shown) Native.ShowWindow(Handle, 0);
            shown = false;
            return;
        }

        int margin = Margin96 * dpi / 96;
        var corner = new Point(work.Left + margin, work.Top + margin);
        Draw(corner, dpi / 96f * settings.SizePercent / 100f);
        KeepInPlace(corner);
    }

    void KeepInPlace(Point corner)
    {
        // Win+D raises the desktop over ordinary windows; float above it until something else is active.
        bool desktopActive = Native.IsDesktop(Native.GetForegroundWindow());
        bool wantRaised = settings.AlwaysOnTop || (desktopActive && (raised || Native.DesktopIsAbove(Handle)));
        Native.RECT r;
        Native.GetWindowRect(Handle, out r);
        bool moved = r.Left != corner.X || r.Top != corner.Y;
        bool isTop = (Native.GetWindowLong(Handle, -20) & 8) != 0;
        if (shown && !moved && wantRaised == raised && isTop == wantRaised && Native.IsWindowVisible(Handle)) return;

        const uint NoSize = 1, NoActivate = 0x10, ShowIt = 0x40, NoOwnerZ = 0x200;
        uint flags = NoSize | NoActivate | ShowIt | NoOwnerZ;
        if (!wantRaised) Native.SetWindowPos(Handle, new IntPtr(-2), corner.X, corner.Y, 0, 0, flags); // drop topmost
        Native.SetWindowPos(Handle, new IntPtr(wantRaised ? -1 : 1), corner.X, corner.Y, 0, 0, flags);
        raised = wantRaised;
        shown = true;
    }

    void Draw(Point corner, float scale)
    {
        DateTime now = DateTime.Now;
        string time = now.ToString((settings.Use24Hour ? "HH:mm" : "h:mm") + (settings.ShowSeconds ? ":ss" : ""));
        string suffix = settings.Use24Hour ? "" : now.ToString("tt");
        string date = now.ToString("dddd, MMMM d");
        string key = time + suffix + date + scale;
        if (key == drawnKey) return;

        using (var timeFont = new Font("Segoe UI Light", 56 * scale, GraphicsUnit.Pixel))
        using (var suffixFont = new Font("Segoe UI", 20 * scale, GraphicsUnit.Pixel))
        using (var dateFont = new Font("Segoe UI", 19 * scale, GraphicsUnit.Pixel))
        using (var format = new StringFormat(StringFormat.GenericTypographic))
        {
            SizeF timeSize, suffixSize, dateSize;
            using (var probe = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(probe))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                // Measure with every digit as 0 so the panel doesn't change width each second.
                var steady = new StringBuilder(time);
                for (int i = 0; i < steady.Length; i++) if (char.IsDigit(steady[i])) steady[i] = '0';
                timeSize = g.MeasureString(steady.ToString(), timeFont, PointF.Empty, format);
                suffixSize = suffix == "" ? SizeF.Empty : g.MeasureString(suffix, suffixFont, PointF.Empty, format);
                dateSize = g.MeasureString(date, dateFont, PointF.Empty, format);
            }
            float pad = 18 * scale, gap = suffix == "" ? 0 : 8 * scale;
            float width = Math.Max(timeSize.Width + gap + suffixSize.Width, dateSize.Width) + pad * 2;
            float dateTop = 6 * scale + timeSize.Height - 4 * scale;
            float height = dateTop + dateSize.Height + 14 * scale;
            using (var bmp = new Bitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                using (GraphicsPath panel = RoundedRect(new RectangleF(0, 0, bmp.Width - 1, bmp.Height - 1), 10 * scale))
                using (var back = new SolidBrush(Color.FromArgb(150, 16, 18, 22)))
                using (var dim = new SolidBrush(Color.FromArgb(215, 255, 255, 255)))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAlias;
                    g.FillPath(back, panel);
                    g.DrawString(time, timeFont, Brushes.White, pad, 6 * scale, format);
                    // Line AM/PM up with the baseline of the time.
                    float baseline = 6 * scale + Ascent(timeFont);
                    float timeWidth = settings.ShowSeconds ? timeSize.Width
                        : g.MeasureString(time, timeFont, PointF.Empty, format).Width;
                    g.DrawString(suffix, suffixFont, dim, pad + timeWidth + gap, baseline - Ascent(suffixFont), format);
                    g.DrawString(date, dateFont, dim, pad, dateTop, format);
                }
                if (Native.Paint(Handle, bmp, corner)) { drawnKey = key; }
            }
        }
    }

    static float Ascent(Font f)
    {
        return f.Size * f.FontFamily.GetCellAscent(f.Style) / f.FontFamily.GetEmHeight(f.Style);
    }

    static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        AddToggle(menu, "24-hour time", () => settings.Use24Hour, v => settings.Use24Hour = v);
        AddToggle(menu, "Show seconds", () => settings.ShowSeconds, v => settings.ShowSeconds = v);
        AddToggle(menu, "Always on top", () => settings.AlwaysOnTop, v => settings.AlwaysOnTop = v);
        var size = new ToolStripMenuItem("Size");
        foreach (int percent in new[] { 75, 100, 125, 150, 200 })
        {
            int p = percent;
            AddToggle(size.DropDown, p + "%", () => settings.SizePercent == p, v => settings.SizePercent = p);
        }
        size.DropDownOpening += delegate { UpdateChecks(size.DropDown); };
        menu.Items.Add(size);
        menu.Items.Add(new ToolStripSeparator());
        AddToggle(menu, "Start with Windows", StartsWithWindows, SetStartWithWindows);
        menu.Items.Add("Exit", null, delegate { Application.Exit(); });
        menu.Opening += delegate { UpdateChecks(menu); };
        return menu;
    }

    void AddToggle(ToolStrip menu, string text, Func<bool> get, Action<bool> set)
    {
        var item = new ToolStripMenuItem(text);
        item.Tag = get;
        item.Click += delegate { set(!get()); settings.Save(); UpdateClock(false); };
        menu.Items.Add(item);
    }

    static void UpdateChecks(ToolStrip menu)
    {
        foreach (ToolStripItem i in menu.Items)
        {
            var get = i.Tag as Func<bool>;
            if (get != null) ((ToolStripMenuItem)i).Checked = get();
        }
    }

    static bool StartsWithWindows()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
            return k != null && k.GetValue("DeskClock") != null;
    }

    static void SetStartWithWindows(bool on)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (on) k.SetValue("DeskClock", "\"" + Application.ExecutablePath + "\"");
            else k.DeleteValue("DeskClock", false);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Dispose(); Native.UnhookWinEvent(hook); }
        base.Dispose(disposing);
    }
}

static class Native
{
    public delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time);
    delegate bool MonitorProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int W, H; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEX
    {
        public int Size; public RECT Monitor, Work; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct PATH_INFO // DISPLAYCONFIG_PATH_INFO, 72 bytes
    {
        public long SourceAdapter; public uint SourceId, SourceMode, SourceStatus;
        public long TargetAdapter; public uint TargetId, TargetMode, OutputTechnology, Rotation, Scaling,
            RefreshNumerator, RefreshDenominator, ScanLine; public int Available; public uint TargetStatus;
        public uint Flags;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SOURCE_NAME // DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public uint Type, Size, AdapterLow; public int AdapterHigh; public uint Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [DllImport("user32")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32")] public static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32")] public static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
    [DllImport("user32")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc proc, IntPtr data);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFOEX info);
    [DllImport("shcore")] static extern int GetDpiForMonitor(IntPtr m, int type, out uint x, out uint y);
    [DllImport("user32")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32")] static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] PATH_INFO[] p, ref uint modes, IntPtr m, IntPtr topology);
    [DllImport("user32")] static extern int DisplayConfigGetDeviceInfo(ref SOURCE_NAME name);
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("user32")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pos, ref SIZE size, IntPtr src, ref POINT srcPos, int key, ref BLEND blend, int flags);
    [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr obj);

    // Returns the current \\.\DISPLAYn name of the laptop's own panel, or null if it is off.
    // Goes by connection type, because the number and position can change.
    public static string FindBuiltInDisplay()
    {
        const uint ActiveOnly = 2;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint paths, modes;
            if (GetDisplayConfigBufferSizes(ActiveOnly, out paths, out modes) != 0) return null;
            var list = new PATH_INFO[paths];
            IntPtr modeBuffer = Marshal.AllocHGlobal((int)modes * 64 + 64); // DISPLAYCONFIG_MODE_INFO is 64 bytes
            int result;
            try { result = QueryDisplayConfig(ActiveOnly, ref paths, list, ref modes, modeBuffer, IntPtr.Zero); }
            finally { Marshal.FreeHGlobal(modeBuffer); }
            if (result == 122) continue; // displays changed between the two calls
            if (result != 0) return null;
            for (int i = 0; i < paths; i++)
            {
                uint t = list[i].OutputTechnology;
                if (t != 0x80000000 && t != 6 && t != 11 && t != 13) continue; // INTERNAL, LVDS, embedded DP, embedded UDI
                var name = new SOURCE_NAME();
                name.Type = 1;
                name.Size = (uint)Marshal.SizeOf(typeof(SOURCE_NAME));
                name.AdapterLow = (uint)list[i].SourceAdapter;
                name.AdapterHigh = (int)(list[i].SourceAdapter >> 32);
                name.Id = list[i].SourceId;
                if (DisplayConfigGetDeviceInfo(ref name) == 0) return name.Device;
            }
            return null;
        }
        return null;
    }

    public static bool GetMonitor(string device, out Rectangle work, out int dpi)
    {
        Rectangle found = Rectangle.Empty;
        int foundDpi = 0;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr m, IntPtr dc, IntPtr rect, IntPtr data)
        {
            var info = new MONITORINFOEX();
            info.Size = Marshal.SizeOf(typeof(MONITORINFOEX));
            if (!GetMonitorInfo(m, ref info) || info.Device != device) return true;
            uint x, y;
            foundDpi = GetDpiForMonitor(m, 0, out x, out y) == 0 ? (int)x : 96;
            found = Rectangle.FromLTRB(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);
            return false;
        }, IntPtr.Zero);
        work = found;
        dpi = foundDpi;
        return foundDpi != 0;
    }

    public static bool IsDesktop(IntPtr h)
    {
        var s = new StringBuilder(64);
        GetClassName(h, s, 64);
        string c = s.ToString();
        return c == "Progman" || c == "WorkerW";
    }

    public static bool DesktopIsAbove(IntPtr h)
    {
        for (int i = 0; i < 5000 && (h = GetWindow(h, 3)) != IntPtr.Zero; i++) // GW_HWNDPREV
            if (IsWindowVisible(h) && IsDesktop(h)) return true;
        return false;
    }

    public static bool Paint(IntPtr h, Bitmap bmp, Point at)
    {
        IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen);
        IntPtr image = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(dc, image);
        try
        {
            var pos = new POINT { X = at.X, Y = at.Y };
            var size = new SIZE { W = bmp.Width, H = bmp.Height };
            var zero = new POINT();
            var blend = new BLEND { Alpha = 255, Format = 1 };
            return UpdateLayeredWindow(h, screen, ref pos, ref size, dc, ref zero, 0, ref blend, 2);
        }
        finally
        {
            SelectObject(dc, old);
            DeleteObject(image);
            DeleteDC(dc);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }
}
