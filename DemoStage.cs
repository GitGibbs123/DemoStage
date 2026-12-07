// DemoStage: a launcher and presentation stage for scrcpy.
// Shows a fullscreen branded background with a phone frame, and places a stock
// scrcpy window inside the frame. scrcpy itself is not modified.
//
// Written in plain C# 5 so it also compiles with the csc.exe that ships with Windows
// (see build.cmd).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace DemoStage
{
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("shcore.dll")] public static extern int SetProcessDpiAwareness(int value);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")] static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int index, IntPtr value);
        [DllImport("user32.dll", EntryPoint = "SetWindowLong")] static extern int SetWindowLong32(IntPtr hWnd, int index, int value);
        [DllImport("user32.dll")] public static extern int SetWindowRgn(IntPtr hWnd, IntPtr rgn, bool redraw);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int ew, int eh);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
        [DllImport("gdi32.dll")] public static extern int GetRgnBox(IntPtr rgn, out RECT box);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
        [DllImport("user32.dll")] public static extern int GetWindowRgn(IntPtr hWnd, IntPtr rgn);

        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        public const int WM_HOTKEY = 0x0312;

        // Job object: children assigned to it are killed when this process ends, however it ends.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attrs, string name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, int size);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [StructLayout(LayoutKind.Sequential)]
        struct JobBasicLimits
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct JobExtendedLimits
        {
            public JobBasicLimits Basic;
            public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        static IntPtr killJob = IntPtr.Zero;
        static bool killJobTried;

        // Ties a child process to this app's life. Returns false (and logs) if Windows refuses.
        public static bool KillWithMe(System.Diagnostics.Process p)
        {
            try
            {
                if (!killJobTried)
                {
                    killJobTried = true;
                    IntPtr job = CreateJobObject(IntPtr.Zero, null);
                    if (job != IntPtr.Zero)
                    {
                        JobExtendedLimits lim = new JobExtendedLimits();
                        lim.Basic.LimitFlags = 0x2000;   // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                        int size = Marshal.SizeOf(typeof(JobExtendedLimits));
                        IntPtr buf = Marshal.AllocHGlobal(size);
                        try
                        {
                            Marshal.StructureToPtr(lim, buf, false);
                            if (SetInformationJobObject(job, 9, buf, size)) killJob = job;
                            else Program.Log("job object: SetInformationJobObject failed, error " + Marshal.GetLastWin32Error());
                        }
                        finally { Marshal.FreeHGlobal(buf); }
                    }
                    else Program.Log("job object: CreateJobObject failed");
                }
                if (killJob == IntPtr.Zero) return false;
                if (AssignProcessToJobObject(killJob, p.Handle)) return true;
                Program.Log("job object: AssignProcessToJobObject failed, error " + Marshal.GetLastWin32Error());
            }
            catch (Exception ex) { Program.Log("job object: " + ex.Message); }
            return false;
        }

        public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10;
        public const int SW_HIDE = 0, SW_SHOWNA = 8;
        public const uint WM_CLOSE = 0x10;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")] static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int index);
        [DllImport("user32.dll", EntryPoint = "GetWindowLong")] static extern int GetWindowLong32(IntPtr hWnd, int index);
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT r);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref POINT p);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        public const int SW_RESTORE = 9;
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hWnd);

        public const int GWL_STYLE = -16, GWL_OWNER = -8;
        public const long WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000;
        public const uint SWP_FRAMECHANGED = 0x20;
        public const int SW_SHOWNORMAL = 1;

        public static IntPtr GetLong(IntPtr h, int index)
        {
            if (IntPtr.Size == 8) return GetWindowLongPtr64(h, index);
            return new IntPtr(GetWindowLong32(h, index));
        }

        public static void SetLong(IntPtr h, int index, IntPtr value)
        {
            if (IntPtr.Size == 8) SetWindowLongPtr64(h, index, value);
            else SetWindowLong32(h, index, value.ToInt32());
        }

        // Finds a visible top-level window from another app whose title contains `part`.
        public static IntPtr FindByTitle(string part, out string fullTitle)
        {
            IntPtr found = IntPtr.Zero;
            string foundTitle = "";
            if (part == null || part.Trim().Length == 0) { fullTitle = ""; return found; }
            string want = part.Trim().ToLowerInvariant();
            uint me = (uint)Process.GetCurrentProcess().Id;
            StringBuilder sb = new StringBuilder(512);
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!IsWindowVisible(h)) return true;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid == me) return true;
                sb.Length = 0;
                GetWindowText(h, sb, sb.Capacity);
                string t = sb.ToString();
                if (t.Length == 0 || t.ToLowerInvariant().IndexOf(want) < 0) return true;
                found = h;
                foundTitle = t;
                return false;
            }, IntPtr.Zero);
            fullTitle = foundTitle;
            return found;
        }

        // Titles of other apps' visible windows, for the picker.
        public static List<string> WindowTitles()
        {
            List<string> o = new List<string>();
            uint me = (uint)Process.GetCurrentProcess().Id;
            StringBuilder sb = new StringBuilder(512);
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!IsWindowVisible(h)) return true;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid == me) return true;
                RECT r;
                if (!GetWindowRect(h, out r) || r.Right - r.Left < 80 || r.Bottom - r.Top < 80) return true;
                sb.Length = 0;
                GetWindowText(h, sb, sb.Capacity);
                string t = sb.ToString().Trim();
                if (t.Length > 0 && t != "Program Manager" && !o.Contains(t)) o.Add(t);
                return true;
            }, IntPtr.Zero);
            return o;
        }

        public static void SetOwner(IntPtr child, IntPtr owner)
        {
            const int GWL_HWNDPARENT = -8;
            if (IntPtr.Size == 8) SetWindowLongPtr64(child, GWL_HWNDPARENT, owner);
            else SetWindowLong32(child, GWL_HWNDPARENT, owner.ToInt32());
        }

        // Drawing a see-through window (touch marks over the phone).
        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
        [DllImport("user32.dll", SetLastError = true)] public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);

        public static void EnableDpiAwareness()
        {
            try { SetProcessDpiAwareness(2); return; } catch { }
            try { SetProcessDPIAware(); } catch { }
        }
    }

    static class Paths
    {
        public static string Root
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DemoStage"); }
        }
        public static string Assets { get { return Path.Combine(Root, "assets"); } }
        public static string Presets { get { return Path.Combine(Root, "presets"); } }
        public static string SettingsFile { get { return Path.Combine(Root, "settings.ini"); } }

        public static void Ensure()
        {
            Directory.CreateDirectory(Assets);
            Directory.CreateDirectory(Presets);
        }
    }

    class Settings
    {
        // Look (saved in presets)
        public string LeftLogo = "";
        public string RightLogo = "";
        public string BgImage = "";
        public int BgMode = 1;                                   // index into Renderer.ThemeNames: 0 solid, 1 gradient, 2 image, 3-8 built in, 9 customer color
        public Color ColorA = ColorTranslator.FromHtml("#27304F");
        public Color ColorB = ColorTranslator.FromHtml("#2F8F9D");
        public int Frame = 0;                                    // 0 black, 1 graphite, 2 silver, 3 white, 4 none
        public int PhoneScale = 86;                              // percent of screen height
        public int LogoScale = 55;                               // percent of side area width
        public bool LeftShow = true;
        public bool RightShow = true;
        public string Caption = "";
        public int PhonePos = 1;                                 // 0 left, 1 center, 2 right
        public int Bezel = 1;                                    // 0 thin, 1 standard, 2 thick
        public bool Cutout = false;
        public bool LeftCard = false;
        public bool RightCard = true;

        // Machine (not part of a preset)
        public string Monitor = "";
        public string ScrcpyPath = "";
        public string ExtraArgs = "";
        public float LastAspect = 0.45f;
        public string LastPreset = "";
        public bool Fullscreen = false;
        public int Source = 0;                                   // 0 Android via scrcpy, 1 another app's window (iPhone via AirPlay receiver)
        public string WindowTitle = "";
        public int Shape = 0;                                    // 0 iPhone portrait, 1 iPhone landscape, 2 match the window
        public bool HideTitle = true;
        public bool StayAwake = true;
        public int Touches = 0;                                  // 0 off, 1 Android's own small dots, 2 big marks drawn by DemoStage
        public bool AutoReconnect = true;
        public bool Record = false;
        public string ReceiverPath = "";                         // where the AirPlay receiver app lives, learned when it is seen running
        public bool Simple = true;                               // launcher shows the short view

        // Title text used to find the mirror window. Blank means "find the AirPlay window".
        public string MirrorTitle { get { return WindowTitle.Trim().Length > 0 ? WindowTitle.Trim() : "AirPlay"; } }

        static string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }

        public void Save(string path, bool lookOnly)
        {
            List<string> o = new List<string>();
            o.Add("LeftLogo=" + Images.ToToken(LeftLogo));
            o.Add("RightLogo=" + Images.ToToken(RightLogo));
            o.Add("BgImage=" + Images.ToToken(BgImage));
            o.Add("BgMode=" + BgMode);
            o.Add("ColorA=" + Hex(ColorA));
            o.Add("ColorB=" + Hex(ColorB));
            o.Add("Frame=" + Frame);
            o.Add("PhoneScale=" + PhoneScale);
            o.Add("LogoScale=" + LogoScale);
            o.Add("LeftShow=" + (LeftShow ? "1" : "0"));
            o.Add("RightShow=" + (RightShow ? "1" : "0"));
            o.Add("Caption=" + Caption);
            o.Add("PhonePos=" + PhonePos);
            o.Add("Bezel=" + Bezel);
            o.Add("Cutout=" + (Cutout ? "1" : "0"));
            o.Add("LeftCard=" + (LeftCard ? "1" : "0"));
            o.Add("RightCard=" + (RightCard ? "1" : "0"));
            if (!lookOnly)
            {
                o.Add("Monitor=" + Monitor);
                o.Add("ScrcpyPath=" + ScrcpyPath);
                o.Add("ExtraArgs=" + ExtraArgs);
                o.Add("LastAspect=" + LastAspect.ToString(CultureInfo.InvariantCulture));
                o.Add("LastPreset=" + LastPreset);
                o.Add("Fullscreen=" + (Fullscreen ? "1" : "0"));
                o.Add("Source=" + Source);
                o.Add("WindowTitle=" + WindowTitle);
                o.Add("Shape=" + Shape);
                o.Add("HideTitle=" + (HideTitle ? "1" : "0"));
                o.Add("StayAwake=" + (StayAwake ? "1" : "0"));
                o.Add("Touches=" + Touches);
                o.Add("AutoReconnect=" + (AutoReconnect ? "1" : "0"));
                o.Add("Record=" + (Record ? "1" : "0"));
                o.Add("Simple=" + (Simple ? "1" : "0"));
                o.Add("ReceiverPath=" + ReceiverPath);
            }
            try { File.WriteAllLines(path, o.ToArray()); } catch { }
        }

        static int ToInt(string v, int fallback, int min, int max)
        {
            int n;
            if (!int.TryParse(v, out n)) return fallback;
            return Math.Max(min, Math.Min(max, n));
        }

        public void Load(string path)
        {
            string[] lines;
            try { lines = File.ReadAllLines(path); } catch { return; }
            foreach (string line in lines)
            {
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                string k = line.Substring(0, i).Trim();
                string v = line.Substring(i + 1);
                try
                {
                    switch (k)
                    {
                        case "LeftLogo": LeftLogo = Images.FromToken(v); break;
                        case "RightLogo": RightLogo = Images.FromToken(v); break;
                        case "BgImage": BgImage = Images.FromToken(v); break;
                        case "BgMode": BgMode = ToInt(v, 1, 0, 9); break;
                        case "ColorA": ColorA = ColorTranslator.FromHtml(v); break;
                        case "ColorB": ColorB = ColorTranslator.FromHtml(v); break;
                        case "Frame": Frame = ToInt(v, 0, 0, 4); break;
                        case "PhoneScale": PhoneScale = ToInt(v, 86, 40, 98); break;
                        case "LogoScale": LogoScale = ToInt(v, 55, 10, 100); break;
                        case "LogoCard": LeftCard = RightCard = v == "1"; break;
                        case "LeftShow": LeftShow = v == "1"; break;
                        case "RightShow": RightShow = v == "1"; break;
                        case "LeftCard": LeftCard = v == "1"; break;
                        case "RightCard": RightCard = v == "1"; break;
                        case "Monitor": Monitor = v; break;
                        case "ScrcpyPath": ScrcpyPath = v; break;
                        case "ExtraArgs": ExtraArgs = v; break;
                        case "LastAspect":
                            float f;
                            if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f) && f > 0.2f && f < 5f) LastAspect = f;
                            break;
                        case "LastPreset": LastPreset = v; break;
                        case "Fullscreen": Fullscreen = v == "1"; break;
                        case "Source": Source = ToInt(v, 0, 0, 1); break;
                        case "WindowTitle": WindowTitle = v; break;
                        case "Shape": Shape = ToInt(v, 0, 0, 2); break;
                        case "HideTitle": HideTitle = v == "1"; break;
                        case "StayAwake": StayAwake = v == "1"; break;
                        case "ShowTouches": Touches = v == "1" ? 1 : 0; break;   // before 1.1: on/off for Android's dots
                        case "Touches": Touches = ToInt(v, 0, 0, 2); break;
                        case "AutoReconnect": AutoReconnect = v == "1"; break;
                        case "Record": Record = v == "1"; break;
                        case "Simple": Simple = v == "1"; break;
                        case "ReceiverPath": ReceiverPath = v; break;
                        case "Caption": Caption = v; break;
                        case "PhonePos": PhonePos = ToInt(v, 1, 0, 2); break;
                        case "Bezel": Bezel = ToInt(v, 1, 0, 2); break;
                        case "Cutout": Cutout = v == "1"; break;
                    }
                }
                catch { }
            }
        }
    }

    static class Images
    {
        static Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        public static Bitmap Get(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            Bitmap b;
            if (cache.TryGetValue(path, out b)) return b;
            b = LoadCopy(path);
            if (b != null) cache[path] = b;   // a failed load is retried next time (the file may appear later)
            return b;
        }

        static Dictionary<string, bool> light = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        // True when an image is mostly white or very pale (so it needs a dark backing to be seen).
        public static bool IsLight(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            bool v;
            if (light.TryGetValue(path, out v)) return v;
            v = false;
            Bitmap src = Get(path);
            if (src != null)
            {
                try
                {
                    using (Bitmap small = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(small)) g.DrawImage(src, 0, 0, 32, 32);
                        long sum = 0, n = 0;
                        for (int y = 0; y < 32; y++)
                            for (int x = 0; x < 32; x++)
                            {
                                Color px = small.GetPixel(x, y);
                                if (px.A < 100) continue;
                                sum += (px.R * 299 + px.G * 587 + px.B * 114) / 1000;
                                n++;
                            }
                        v = n > 0 && sum / n > 185;
                    }
                }
                catch { }
            }
            light[path] = v;
            return v;
        }

        // What gets written to settings: a token that survives moving the folder or changing PC.
        public static string ToToken(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try
            {
                if (path.StartsWith(Paths.Assets + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return "assets:" + path.Substring(Paths.Assets.Length + 1);
            }
            catch { }
            return path;
        }

        // The reverse. If an absolute path is gone, look for the same file name in the assets folder before giving up.
        public static string FromToken(string v)
        {
            if (string.IsNullOrEmpty(v)) return "";
            if (v.StartsWith("assets:", StringComparison.Ordinal)) return Path.Combine(Paths.Assets, v.Substring(7));
            try
            {
                if (File.Exists(v)) return v;
                string name = Path.GetFileName(v);
                if (name.Length > 0)
                {
                    string a = Path.Combine(Paths.Assets, name);
                    if (File.Exists(a)) return a;
                }
            }
            catch { }
            return v;
        }

        static Dictionary<string, Color> dominant =new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);

        // The most prominent saturated color in an image (a logo's brand color). Color.Empty if it has none.
        public static Color Dominant(string path)
        {
            if (string.IsNullOrEmpty(path)) return Color.Empty;
            Color c;
            if (dominant.TryGetValue(path, out c)) return c;
            c = Color.Empty;
            Bitmap src = Get(path);
            if (src != null)
            {
                try
                {
                    using (Bitmap small = new Bitmap(48, 48, PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(small)) g.DrawImage(src, 0, 0, 48, 48);
                        double[] wt = new double[24], rr = new double[24], gg = new double[24], bb = new double[24];
                        for (int y = 0; y < 48; y++)
                            for (int x = 0; x < 48; x++)
                            {
                                Color px = small.GetPixel(x, y);
                                if (px.A < 128) continue;
                                float sat = px.GetSaturation(), br = px.GetBrightness();
                                if (sat < 0.25f || br < 0.15f || br > 0.85f) continue;
                                int bin = Math.Min(23, (int)(px.GetHue() / 15f));
                                wt[bin] += sat; rr[bin] += px.R * sat; gg[bin] += px.G * sat; bb[bin] += px.B * sat;
                            }
                        int best = 0;
                        for (int i = 1; i < 24; i++) if (wt[i] > wt[best]) best = i;
                        if (wt[best] > 4)
                            c = Color.FromArgb((int)(rr[best] / wt[best]), (int)(gg[best] / wt[best]), (int)(bb[best] / wt[best]));
                    }
                }
                catch { }
            }
            dominant[path] = c;
            return c;
        }

        // Loads without keeping the file locked.
        public static Bitmap LoadCopy(string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (Image img = Image.FromStream(fs))
                {
                    Bitmap copy = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
                    using (Graphics g = Graphics.FromImage(copy)) g.DrawImage(img, 0, 0, img.Width, img.Height);
                    return copy;
                }
            }
            catch { return null; }
        }

        // Copies a dropped image into the app's own folder so presets keep working
        // even if the original file is moved or deleted. Returns "" if unreadable.
        public static string Import(string source)
        {
            Bitmap test = LoadCopy(source);
            if (test == null) return "";
            test.Dispose();
            try
            {
                Paths.Ensure();
                string name = Path.GetFileNameWithoutExtension(source) + "_" + DateTime.Now.Ticks.ToString("x") + Path.GetExtension(source);
                string dest = Path.Combine(Paths.Assets, name);
                File.Copy(source, dest, true);
                return dest;
            }
            catch { return source; }
        }
    }

    struct StageLayout
    {
        public Rectangle Screen;   // where the phone picture goes
        public int Bezel;
        public int Radius;         // corner radius of the phone picture
        public RectangleF Caption; // where the caption text goes (empty if none)
        public Rectangle Hole;     // camera cutout (empty if none)
    }

    static class Renderer
    {
        public static readonly string[] ThemeNames = new string[] {
            "Solid color", "Gradient", "Image", "Charcoal", "Slate", "Soft glow",
            "Storm", "Mist", "Sand", "Customer color (from customer logo)" };

        // The order the lists show them in: your own colors first (so it is obvious the look can be customized),
        // then the built-in ones, then the two that depend on a file you supply.
        // Settings store the index into ThemeNames, so this can change without touching saved looks.
        public static readonly int[] ThemeOrder = new int[] { 1, 0, 3, 4, 5, 6, 7, 8, 9, 2 };

        public static string[] OrderedThemeNames()
        {
            string[] o = new string[ThemeOrder.Length];
            for (int i = 0; i < o.Length; i++) o[i] = ThemeNames[ThemeOrder[i]];
            return o;
        }

        public static StageLayout Compute(int W, int H, Settings s, float aspect)
        {
            if (aspect < 0.2f || aspect > 5f) aspect = 0.45f;
            bool framed = s.Frame != 4;
            double k = framed ? (s.Bezel == 0 ? 0.02 : s.Bezel == 2 ? 0.055 : 0.035) : 0.0;
            double bezelUnit = k * Math.Min(aspect, 1.0);
            bool cap = s.Caption.Trim().Length > 0;
            double capH = cap ? H * 0.09 : 0;
            double areaH = H - capH;
            double availH = Math.Min(H * s.PhoneScale / 100.0, areaH * 0.95);
            double availW = s.PhonePos == 1 ? W * 0.90 : W * 0.46;
            double f = Math.Min(availH / (1.0 + 2 * bezelUnit), availW / (aspect + 2 * bezelUnit));
            int sh = Math.Max(2, (int)Math.Round(f));
            int sw = Math.Max(2, (int)Math.Round(f * aspect));
            StageLayout L = new StageLayout();
            L.Bezel = framed ? Math.Max(2, (int)Math.Round(f * bezelUnit)) : 0;
            L.Radius = (int)Math.Round(Math.Min(sw, sh) * (framed ? 0.075 : 0.045));
            double cx = W * (s.PhonePos == 0 ? 0.27 : s.PhonePos == 2 ? 0.73 : 0.5);
            int top = (int)Math.Round((areaH - sh) / 2.0);
            if (cap) top = Math.Max(L.Bezel + (int)(H * 0.02), top);
            L.Screen = new Rectangle((int)Math.Round(cx - sw / 2.0), top, sw, sh);
            if (cap)
            {
                float bottom = L.Screen.Bottom + L.Bezel;
                float half = (float)Math.Min(cx, W - cx) - W * 0.02f;
                L.Caption = new RectangleF((float)cx - half, bottom, half * 2, H - bottom);
            }
            if (s.Cutout && framed && sh > sw)
            {
                int d = Math.Max(6, (int)Math.Round(sw * 0.058));
                L.Hole = new Rectangle(L.Screen.X + (sw - d) / 2, L.Screen.Y + (int)Math.Round(sw * 0.045), d, d);
            }
            return L;
        }

        public static GraphicsPath Rounded(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Max(0.5f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        static void FillRounded(Graphics g, Brush b, RectangleF r, float radius)
        {
            using (GraphicsPath p = Rounded(r, radius)) g.FillPath(b, p);
        }

        static void Shadow(Graphics g, RectangleF r, float radius, float spread, int alpha)
        {
            const int steps = 14;
            using (SolidBrush b = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0)))
            {
                for (int i = steps; i >= 1; i--)
                {
                    float e = spread * i / steps;
                    RectangleF rr = new RectangleF(r.X - e, r.Y - e + spread * 0.35f, r.Width + 2 * e, r.Height + 2 * e);
                    FillRounded(g, b, rr, radius + e);
                }
            }
        }

        static void DrawBackground(Graphics g, int W, int H, Settings s)
        {
            Rectangle all = new Rectangle(0, 0, W, H);
            Bitmap img = s.BgMode == 2 ? Images.Get(s.BgImage) : null;
            if (img != null)
            {
                // Cover the screen, cropping the overflow evenly.
                double scale = Math.Max((double)W / img.Width, (double)H / img.Height);
                float dw = (float)(img.Width * scale), dh = (float)(img.Height * scale);
                g.Clear(Color.Black);
                g.DrawImage(img, (W - dw) / 2f, (H - dh) / 2f, dw, dh);
                return;
            }
            if (s.BgMode == 9)
            {
                Color c = Images.Dominant(s.RightLogo);
                if (c.IsEmpty) c = Hex("#4A5868");
                using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(-1, -1, W + 2, H + 2), Scale(c, 0.26), Scale(c, 0.66), 35f))
                    g.FillRectangle(b, all);
                return;
            }
            if (s.BgMode >= 3)
            {
                DrawBuiltIn(g, W, H, s.BgMode);
                return;
            }
            if (s.BgMode == 1)
            {
                using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(-1, -1, W + 2, H + 2), s.ColorA, s.ColorB, 35f))
                    g.FillRectangle(b, all);
                return;
            }
            g.Clear(s.ColorA);
        }

        static Color Hex(string h) { return ColorTranslator.FromHtml(h); }
        static Color Scale(Color c, double f) { return Color.FromArgb((int)(c.R * f), (int)(c.G * f), (int)(c.B * f)); }

        static void Vertical(Graphics g, int W, int H, string[] colors, float[] stops)
        {
            Rectangle r = new Rectangle(0, -1, W, H + 2);
            using (LinearGradientBrush b = new LinearGradientBrush(r, Color.Black, Color.White, 90f))
            {
                ColorBlend cb = new ColorBlend(colors.Length);
                for (int i = 0; i < colors.Length; i++) { cb.Colors[i] = Hex(colors[i]); cb.Positions[i] = stops[i]; }
                b.InterpolationColors = cb;
                g.FillRectangle(b, 0, 0, W, H);
            }
        }

        static void Diagonal(Graphics g, int W, int H, string from, string to)
        {
            using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(-1, -1, W + 2, H + 2), Hex(from), Hex(to), 35f))
                g.FillRectangle(b, 0, 0, W, H);
        }

        // The built-in neutral backgrounds: two flat darks, a dark with a soft
        // center light, and three two-color gradients.
        static void DrawBuiltIn(Graphics g, int W, int H, int mode)
        {
            if (mode == 3) { g.Clear(Hex("#1B1C1F")); return; }
            if (mode == 4) { g.Clear(Hex("#2F3A46")); return; }
            if (mode == 6) { Diagonal(g, W, H, "#1F2630", "#4A5868"); return; }
            if (mode == 7) { Diagonal(g, W, H, "#F1F3F5", "#C7CDD4"); return; }
            if (mode == 8) { Diagonal(g, W, H, "#EFE9DF", "#CDBFAA"); return; }

            using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(-1, -1, W + 2, H + 2), Color.Black, Color.White, 45f))
            {
                ColorBlend cb = new ColorBlend(3);
                cb.Colors = new Color[] { Hex("#121316"), Hex("#1B1C1F"), Hex("#121316") };
                cb.Positions = new float[] { 0f, 0.52f, 1f };
                b.InterpolationColors = cb;
                g.FillRectangle(b, 0, 0, W, H);
            }
            float rx = W * 0.30f, ry = H * 0.62f;
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(W / 2f - rx, H / 2f - ry, rx * 2, ry * 2);
                using (PathGradientBrush pb = new PathGradientBrush(p))
                {
                    pb.CenterColor = Color.FromArgb(54, 140, 150, 165);
                    pb.SurroundColors = new Color[] { Color.FromArgb(0, 140, 150, 165) };
                    g.FillPath(pb, p);
                }
            }
        }

        // Draws a logo centered in `area`. refH is the stage height, used so the size slider behaves the same everywhere.
        static void DrawLogo(Graphics g, Bitmap img, RectangleF area, Settings s, int refH, bool card)
        {
            if (img == null || area.Width < 20 || area.Height < 20) return;
            float maxW = area.Width * s.LogoScale / 100f;
            float maxH = Math.Min(refH * 0.5f * s.LogoScale / 100f, area.Height * 0.86f);
            float pad = card ? Math.Min(maxW, maxH) * 0.12f : 0f;
            float boxW = maxW - 2 * pad, boxH = maxH - 2 * pad;
            if (boxW < 4 || boxH < 4) return;
            float scale = Math.Min(boxW / img.Width, boxH / img.Height);
            float w = img.Width * scale, h = img.Height * scale;
            float x = area.X + (area.Width - w) / 2f, y = area.Y + (area.Height - h) / 2f;
            if (card)
            {
                RectangleF plate = new RectangleF(x - pad, y - pad, w + 2 * pad, h + 2 * pad);
                Shadow(g, plate, pad * 0.8f, pad * 0.9f, 5);
                using (SolidBrush b = new SolidBrush(Color.White)) FillRounded(g, b, plate, pad * 0.8f);
            }
            g.DrawImage(img, x, y, w, h);
        }

        // bmp is the bitmap being drawn on (used to pick a readable caption color); may be null.
        public static void Draw(Graphics g, Bitmap bmp, int W, int H, Settings s, StageLayout L, string status, bool blank, bool preview)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;

            DrawBackground(g, W, H, s);

            Color captionColor = Color.White;
            if (bmp != null && !L.Caption.IsEmpty)
            {
                try
                {
                    g.Flush();
                    int px = Math.Max(0, Math.Min(W - 1, (int)(L.Caption.X + L.Caption.Width / 2)));
                    int py = Math.Max(0, Math.Min(H - 1, (int)(L.Caption.Y + L.Caption.Height / 2)));
                    Color c = bmp.GetPixel(px, py);
                    if ((c.R * 299 + c.G * 587 + c.B * 114) / 1000 > 150) captionColor = Hex("#1B1C1F");
                }
                catch { }
            }

            RectangleF screen = L.Screen;
            RectangleF body = RectangleF.Inflate(screen, L.Bezel, L.Bezel);
            float bodyRadius = L.Radius + L.Bezel;

            if (s.Frame != 4)
            {
                Color fill, edge;
                switch (s.Frame)
                {
                    case 1: fill = Color.FromArgb(0x2E, 0x30, 0x35); edge = Color.FromArgb(0x63, 0x66, 0x6D); break;
                    case 2: fill = Color.FromArgb(0xC6, 0xC9, 0xCE); edge = Color.FromArgb(0xF3, 0xF4, 0xF6); break;
                    case 3: fill = Color.FromArgb(0xF3, 0xF3, 0xF1); edge = Color.FromArgb(0xC9, 0xC9, 0xC6); break;
                    default: fill = Color.FromArgb(0x12, 0x13, 0x15); edge = Color.FromArgb(0x44, 0x46, 0x4B); break;
                }
                Shadow(g, body, bodyRadius, Math.Max(L.Bezel, screen.Width * 0.03f) * 2.6f, 6);

                // Side buttons, portrait only.
                if (screen.Height > screen.Width)
                {
                    float bw = Math.Max(2f, screen.Width * 0.01f);
                    using (SolidBrush b = new SolidBrush(edge))
                    {
                        FillRounded(g, b, new RectangleF(body.Right - bw * 0.4f, body.Y + body.Height * 0.20f, bw * 1.4f, body.Height * 0.10f), bw * 0.5f);
                        FillRounded(g, b, new RectangleF(body.Right - bw * 0.4f, body.Y + body.Height * 0.34f, bw * 1.4f, body.Height * 0.06f), bw * 0.5f);
                    }
                }
                using (SolidBrush b = new SolidBrush(fill)) FillRounded(g, b, body, bodyRadius);
                using (GraphicsPath p = Rounded(body, bodyRadius))
                using (Pen pen = new Pen(edge, Math.Max(1f, L.Bezel * 0.12f)))
                    g.DrawPath(pen, p);
            }
            else
            {
                Shadow(g, screen, L.Radius, Math.Min(screen.Width, screen.Height) * 0.05f, 5);
            }

            Color screenFill = blank ? Hex("#16171A") : preview ? Color.FromArgb(0x1E, 0x22, 0x2A) : Color.Black;
            using (SolidBrush b = new SolidBrush(screenFill)) FillRounded(g, b, screen, L.Radius);

            if (blank)
            {
                string markPath = s.LeftShow && s.LeftLogo.Length > 0 ? s.LeftLogo : s.RightLogo;
                Bitmap mark = Images.Get(markPath);
                RectangleF inner = RectangleF.Inflate(screen, -screen.Width * 0.12f, -screen.Height * 0.2f);
                if (mark != null)
                {
                    float sc = Math.Min(inner.Width / mark.Width, inner.Height / mark.Height);
                    float mw = mark.Width * sc, mh = mark.Height * sc;
                    float mx = inner.X + (inner.Width - mw) / 2f, my = inner.Y + (inner.Height - mh) / 2f;
                    if (!Images.IsLight(markPath))
                    {
                        // A dark logo would vanish on the dark blank screen, so it gets a white plate (a pale one does not need it).
                        float pad = Math.Min(mw, mh) * 0.35f;
                        using (SolidBrush b = new SolidBrush(Color.White))
                            FillRounded(g, b, new RectangleF(mx - pad, my - pad, mw + 2 * pad, mh + 2 * pad), pad * 0.6f);
                    }
                    g.DrawImage(mark, mx, my, mw, mh);
                }
            }
            else if (!string.IsNullOrEmpty(status))
            {
                float size = Math.Max(7f, Math.Min(screen.Width, screen.Height) / 24f);
                using (Font font = new Font("Segoe UI", size, FontStyle.Regular, GraphicsUnit.Pixel))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0xA8, 0xAC, 0xB3)))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString(status, font, b, RectangleF.Inflate(screen, -screen.Width * 0.08f, -screen.Height * 0.05f), sf);
                }
            }

            if (preview && !L.Hole.IsEmpty)
                using (SolidBrush b = new SolidBrush(Color.Black)) g.FillEllipse(b, L.Hole);

            // Logos. Phone centered: one each side. Phone off-center: both stacked in the open side.
            float margin = W * 0.03f;
            Bitmap li = s.LeftShow ? Images.Get(s.LeftLogo) : null;
            Bitmap ri = s.RightShow ? Images.Get(s.RightLogo) : null;
            if (s.PhonePos == 1)
            {
                RectangleF left = new RectangleF(margin, body.Top, body.Left - 2 * margin, body.Height);
                RectangleF right = new RectangleF(body.Right + margin, body.Top, W - body.Right - 2 * margin, body.Height);
                DrawLogo(g, li, left, s, H, s.LeftCard);
                DrawLogo(g, ri, right, s, H, s.RightCard);
            }
            else
            {
                RectangleF open = s.PhonePos == 0
                    ? new RectangleF(body.Right + margin, body.Top, W - body.Right - 2 * margin, body.Height)
                    : new RectangleF(margin, body.Top, body.Left - 2 * margin, body.Height);
                if (li != null && ri != null)
                {
                    float gap = open.Height * 0.06f, half = (open.Height * 0.7f - gap) / 2f, y0 = open.Y + open.Height * 0.15f;
                    DrawLogo(g, li, new RectangleF(open.X, y0, open.Width, half), s, H, s.LeftCard);
                    DrawLogo(g, ri, new RectangleF(open.X, y0 + half + gap, open.Width, half), s, H, s.RightCard);
                }
                else
                {
                    DrawLogo(g, li, open, s, H, s.LeftCard);
                    DrawLogo(g, ri, open, s, H, s.RightCard);
                }
            }

            if (!L.Caption.IsEmpty)
            {
                float size = Math.Max(8f, H * 0.036f);
                using (Font font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
                using (SolidBrush b = new SolidBrush(captionColor))
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    g.DrawString(s.Caption.Trim(), font, b, L.Caption, sf);
                }
            }
        }

        public static Bitmap Render(int W, int H, Settings s, float aspect, string status, bool blank, bool preview, out StageLayout L)
        {
            L = Compute(W, H, s, aspect);
            Bitmap bmp = new Bitmap(Math.Max(1, W), Math.Max(1, H), PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp)) Draw(g, bmp, W, H, s, L, status, blank, preview);
            return bmp;
        }
    }

    // Checks the phone connection before a demo. Returns true when everything is ready.
    static class Preflight
    {
        // adb that came with scrcpy, else the one on PATH.
        public static string AdbPath(string scrcpyPath)
        {
            try
            {
                string adb = Path.Combine(Path.GetDirectoryName(scrcpyPath), "adb.exe");
                if (File.Exists(adb)) return adb;
            }
            catch { }
            return "adb";
        }

        static string Run(string exe, string args, int ms)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exe;
                psi.Arguments = args;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                try { psi.WorkingDirectory = Path.GetDirectoryName(exe); } catch { }
                StringBuilder sb = new StringBuilder();
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    DataReceivedEventHandler h = delegate(object o, DataReceivedEventArgs e) { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                    p.OutputDataReceived += h;
                    p.ErrorDataReceived += h;
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(ms)) { try { p.Kill(); } catch { } return null; }
                    p.WaitForExit(1500);   // lets the output readers finish; bounded in case a child holds the pipe
                }
                lock (sb) return sb.ToString();
            }
            catch { return null; }
        }

        public static bool Check(string scrcpyPath, out string report)
        {
            List<string> o = new List<string>();
            bool ok = true;
            if (string.IsNullOrEmpty(scrcpyPath) || !File.Exists(scrcpyPath))
            {
                report = LauncherForm.MissingScrcpy;
                return false;
            }
            string ver = Run(scrcpyPath, "--version", 6000);
            if (ver != null && ver.Trim().Length > 0)
            {
                string first = ver.Trim().Split('\n')[0].Trim();
                int lt = first.IndexOf('<');
                if (lt > 0) first = first.Substring(0, lt).Trim();
                o.Add("OK    " + first);
            }
            else { o.Add("FIX   scrcpy did not start."); ok = false; }

            string adb = AdbPath(scrcpyPath);
            string list = Run(adb, "devices -l", 12000);
            if (list == null)
            {
                o.Add("FIX   adb did not respond. Unplug and replug the phone, then check again.");
                report = string.Join("\r\n", o.ToArray());
                return false;
            }
            List<string[]> devs = new List<string[]>();
            bool header = false;
            foreach (string raw in list.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("List of devices")) { header = true; continue; }
                if (!header || line.Length == 0 || line.StartsWith("*")) continue;
                string[] t = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (t.Length >= 2) devs.Add(t);
            }
            string ready = "";
            if (devs.Count == 0)
            {
                o.Add("FIX   No phone found.");
                o.Add("1. Plug in with a data cable (not charge-only) and unlock the phone.");
                o.Add("2. First time on this phone: Settings, About phone, tap Build number 7 times.");
                o.Add("3. Then Settings, System, Developer options, turn on USB debugging.");
                o.Add("4. Replug and tap Allow on the phone.");
                ok = false;
            }
            foreach (string[] t in devs)
            {
                string model = "Phone";
                foreach (string part in t) if (part.StartsWith("model:")) model = part.Substring(6).Replace('_', ' ');
                bool wifi = t[0].IndexOf(':') >= 0 || t[0].IndexOf("_adb-tls") >= 0;
                if (t[1] == "device")
                {
                    o.Add("OK    " + model + " connected over " + (wifi ? "Wi-Fi" : "USB"));
                    if (ready.Length == 0) ready = t[0];
                }
                else if (t[1] == "unauthorized")
                {
                    o.Add("FIX   Phone found but not approved. Unlock it and tap Allow on the USB debugging prompt.");
                    ok = false;
                }
                else
                {
                    o.Add("FIX   Phone is " + t[1] + ". Unplug and replug the cable.");
                    ok = false;
                }
            }
            if (ready.Length > 0)
            {
                string power = Run(adb, "-s " + ready + " shell dumpsys power", 10000);
                if (power != null && power.IndexOf("mWakefulness=") >= 0)
                {
                    if (power.IndexOf("mWakefulness=Awake") >= 0) o.Add("OK    Phone screen is on");
                    else o.Add("NOTE  Phone screen is off. It wakes on launch; unlock it first.");
                }
            }
            if (ok && ready.Length > 0) o.Add("Ready to launch.");
            report = string.Join("\r\n", o.ToArray());
            return ok && ready.Length > 0;
        }
    }

    // Sits on top of a borrowed window and repaints the stage over everything except the phone screen.
    // This hides the other app's title bar and borders and gives the picture rounded corners,
    // without changing anything about the other app's window.
    class MaskForm : Form
    {
        Bitmap art;

        public MaskForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000;   // no taskbar entry, never takes focus
                return cp;
            }
        }

        // bounds: where the mask goes on screen. picture: the stage artwork for that same area.
        // hole: the phone screen, relative to the mask, left see-through.
        public void Place(Rectangle bounds, Bitmap picture, Rectangle hole, int radius)
        {
            Bitmap old = art;
            art = picture;
            if (old != null) old.Dispose();
            Bounds = bounds;
            using (GraphicsPath p = new GraphicsPath(FillMode.Alternate))
            {
                p.AddRectangle(new Rectangle(0, 0, bounds.Width, bounds.Height));
                using (GraphicsPath r = Renderer.Rounded(hole, radius)) p.AddPath(r, false);
                Region = new Region(p);
            }
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (art != null) e.Graphics.DrawImageUnscaled(art, 0, 0);
            else e.Graphics.Clear(Color.Black);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && art != null) { art.Dispose(); art = null; }
            base.Dispose(disposing);
        }
    }

    // A small black dot floated over the phone picture to mimic a camera cutout. Clicks pass through it.
    class HoleForm : Form
    {
        public HoleForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            Opacity = 0.99;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x20 | 0x80 | 0x08000000;   // click-through, no taskbar entry, never takes focus
                return cp;
            }
        }

        public void Place(Rectangle r)
        {
            Bounds = r;
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(0, 0, r.Width, r.Height);
                Region = new Region(p);
            }
        }
    }

    // Reads finger touches straight from the phone's touch screen (adb shell getevent), so the stage
    // can draw them big enough to see on a projector. Runs on its own threads; the stage collects
    // what it found with Take(). Coordinates are 0..1 in the touch panel's own (upright) orientation.
    class TouchFeed
    {
        public struct Touch { public int Slot; public float X, Y; public bool Down; }

        readonly string adb, prefix;
        readonly object gate = new object();
        List<Touch> pending = new List<Touch>();
        Process proc;
        volatile bool stopped;
        public volatile int Orientation;          // 0 upright, 1 turned left, 2 upside down, 3 turned right
        public volatile bool PanelLandscape;      // the touch panel's own long side is horizontal (tablets)
        public volatile bool Running;             // a touch screen was found and is being read

        public TouchFeed(string adbPath, string serial)
        {
            adb = adbPath;
            prefix = serial.Length > 0 ? "-s " + serial + " " : "";
        }

        // Runs adb and returns what it printed, or null. Waits for the end of the output, not only for adb to exit,
        // but never longer than a moment more: a newly started adb server can hold the pipe open.
        public static string Capture(string exe, string args, int ms)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exe;
                psi.Arguments = args;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                try { psi.WorkingDirectory = Path.GetDirectoryName(exe); } catch { }
                StringBuilder sb = new StringBuilder();
                using (System.Threading.ManualResetEvent done = new System.Threading.ManualResetEvent(false))
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.OutputDataReceived += delegate(object o, DataReceivedEventArgs e)
                    {
                        if (e.Data == null) { try { done.Set(); } catch { } }
                        else lock (sb) sb.AppendLine(e.Data);
                    };
                    p.ErrorDataReceived += delegate { };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(ms)) { try { p.Kill(); } catch { } return null; }
                    done.WaitOne(1500);
                }
                lock (sb) return sb.ToString();
            }
            catch { return null; }
        }

        public void Start()
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate { try { Read(); } catch (Exception ex) { Program.Log("taps: " + ex.Message); } });
            QueryOrientation();
        }

        public void Stop()
        {
            stopped = true;
            Running = false;
            Process p = proc;
            proc = null;
            if (p != null) System.Threading.ThreadPool.QueueUserWorkItem(delegate { try { if (!p.HasExited) p.Kill(); } catch { } try { p.Dispose(); } catch { } });
        }

        public List<Touch> Take()
        {
            lock (gate)
            {
                if (pending.Count == 0) return null;
                List<Touch> t = pending;
                pending = new List<Touch>();
                return t;
            }
        }

        // Asks the phone which way its screen is turned. Called at start and whenever the picture rotates.
        public void QueryOrientation()
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                string o = Capture(adb, prefix + "shell dumpsys input", 8000);
                if (o == null || stopped) return;
                // Android 9 and later: "Viewport INTERNAL: displayId=0, ... orientation=1, ...". Older: "SurfaceOrientation: 1".
                System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(o, @"Viewport INTERNAL:[^\n]*?orientation=(\d)");
                if (!m.Success) m = System.Text.RegularExpressions.Regex.Match(o, @"SurfaceOrientation:\s*(\d)");
                if (m.Success) Orientation = int.Parse(m.Groups[1].Value) & 3;
            });
        }

        // Finds the touch screen and its coordinate range, then follows its events.
        void Read()
        {
            string info = Capture(adb, prefix + "shell getevent -lp", 10000);
            if (info == null || stopped) { Program.Log("taps: getevent -lp gave nothing"); return; }
            string dev = "", best = "", name = "", bestName = "";
            int minX = 0, maxX = 0, minY = 0, maxY = 0, bx0 = 0, bx1 = 0, by0 = 0, by1 = 0;
            bool hasX = false, hasY = false;
            System.Text.RegularExpressions.Regex abs = new System.Text.RegularExpressions.Regex(@"ABS_MT_POSITION_([XY])\S*\s*:\s*value\s*-?\d+,\s*min\s*(-?\d+),\s*max\s*(-?\d+)");
            MethodInvoker close = delegate
            {
                // Prefer a device that says it is a touch screen; otherwise take the first with X and Y.
                if (dev.Length > 0 && hasX && hasY && maxX > minX && maxY > minY
                    && (best.Length == 0 || (bestName.IndexOf("touch", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf("touch", StringComparison.OrdinalIgnoreCase) >= 0)))
                {
                    best = dev; bestName = name; bx0 = minX; bx1 = maxX; by0 = minY; by1 = maxY;
                }
            };
            foreach (string raw in info.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("add device"))
                {
                    close();
                    int c = line.IndexOf(": ");
                    dev = c > 0 ? line.Substring(c + 2).Trim() : "";
                    name = ""; hasX = hasY = false;
                    continue;
                }
                if (line.StartsWith("name:")) { name = line.Substring(5).Trim().Trim('"'); continue; }
                System.Text.RegularExpressions.Match m = abs.Match(line);
                if (!m.Success) continue;
                int lo = int.Parse(m.Groups[2].Value), hi = int.Parse(m.Groups[3].Value);
                if (m.Groups[1].Value == "X") { hasX = true; minX = lo; maxX = hi; }
                else { hasY = true; minY = lo; maxY = hi; }
            }
            close();
            if (best.Length == 0) { Program.Log("taps: no touch screen found"); return; }
            Program.Log("taps: reading " + best + " \"" + bestName + "\" x " + bx0 + ".." + bx1 + " y " + by0 + ".." + by1);
            PanelLandscape = (bx1 - bx0) > (by1 - by0);

            // -tt gives getevent a terminal, so it sends each line at once instead of in 4 KB batches.
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = adb;
            psi.Arguments = prefix + "shell -t -t getevent -l " + best;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.RedirectStandardInput = true;
            try { psi.WorkingDirectory = Path.GetDirectoryName(adb); } catch { }
            Process p = new Process();
            p.StartInfo = psi;
            p.ErrorDataReceived += delegate { };
            p.Start();
            Native.KillWithMe(p);
            p.BeginErrorReadLine();
            proc = p;
            if (stopped) { Stop(); return; }
            Running = true;

            // Multi-touch protocol B: each finger has a slot; a tracking id of -1 lifts it; SYN_REPORT ends a frame.
            const int Slots = 10;
            float[] x = new float[Slots], y = new float[Slots];
            bool[] down = new bool[Slots], dirty = new bool[Slots];
            int slot = 0;
            float sx = 1f / Math.Max(1, bx1 - bx0), sy = 1f / Math.Max(1, by1 - by0);
            string l;
            while (!stopped && (l = p.StandardOutput.ReadLine()) != null)
            {
                string[] t = l.Trim().Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (t.Length < 3) continue;
                if (t[0] == "EV_SYN" && t[1] == "SYN_REPORT")
                {
                    List<Touch> frame = null;
                    for (int i = 0; i < Slots; i++)
                    {
                        if (!dirty[i]) continue;
                        dirty[i] = false;
                        Touch tt = new Touch();
                        tt.Slot = i; tt.X = x[i]; tt.Y = y[i]; tt.Down = down[i];
                        if (frame == null) frame = new List<Touch>();
                        frame.Add(tt);
                    }
                    if (frame != null) lock (gate) { pending.AddRange(frame); if (pending.Count > 400) pending.RemoveRange(0, pending.Count - 400); }
                    continue;
                }
                if (t[0] == "EV_KEY" && t[1] == "BTN_TOUCH" && t[2] == "UP")
                {
                    for (int i = 0; i < Slots; i++) if (down[i]) { down[i] = false; dirty[i] = true; }
                    continue;
                }
                if (t[0] != "EV_ABS") continue;
                uint v;
                if (!uint.TryParse(t[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) continue;
                int iv = unchecked((int)v);
                switch (t[1])
                {
                    case "ABS_MT_SLOT": slot = Math.Max(0, Math.Min(Slots - 1, iv)); break;
                    case "ABS_MT_TRACKING_ID": down[slot] = iv != -1; dirty[slot] = true; break;
                    case "ABS_MT_POSITION_X": x[slot] = Math.Max(0f, Math.Min(1f, (iv - bx0) * sx)); dirty[slot] = true; break;
                    case "ABS_MT_POSITION_Y": y[slot] = Math.Max(0f, Math.Min(1f, (iv - by0) * sy)); dirty[slot] = true; break;
                }
            }
            Running = false;
            if (!stopped) Program.Log("taps: getevent ended");
        }
    }

    // A see-through, click-through layer over the phone screen that draws big touch marks:
    // a dot under each finger, a short trail when it moves, and a ripple when it lifts.
    class TapLayer : Form
    {
        class Mark
        {
            public int Key;
            public PointF P;
            public DateTime Born, Up = DateTime.MinValue;
            public List<PointF> Trail = new List<PointF>();
            public List<DateTime> TrailAt = new List<DateTime>();
        }

        List<Mark> marks = new List<Mark>();
        Timer anim;
        int radius;
        bool drawnEmpty = true;

        const double GrowMs = 90, RippleMs = 520, TrailMs = 260;

        public TapLayer()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            anim = new Timer();
            anim.Interval = 15;
            anim.Tick += delegate { Draw(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x08000000;   // layered, click-through, no taskbar entry, never takes focus
                return cp;
            }
        }

        // r: the phone screen on the desktop. corner: its corner radius, so marks stay inside the screen.
        public void Place(Rectangle r, int corner)
        {
            if (r == Bounds && corner == radius) return;
            radius = corner;
            Bounds = r;
            drawnEmpty = false;
            Draw();
        }

        // x, y: 0..1 across the phone screen as shown. key: one per finger (or the mouse).
        public void Touch(int key, float x, float y, bool down)
        {
            PointF p = new PointF(x * Width, y * Height);
            DateTime now = DateTime.Now;
            Mark m = null;
            foreach (Mark k in marks) if (k.Key == key && k.Up == DateTime.MinValue) { m = k; break; }
            if (m == null)
            {
                if (!down) return;
                m = new Mark();
                m.Key = key;
                m.Born = now;
                marks.Add(m);
            }
            else if (Distance(m.P, p) > 1f)
            {
                m.Trail.Add(m.P);
                m.TrailAt.Add(now);
            }
            m.P = p;
            if (!down) m.Up = now;
            if (!anim.Enabled) anim.Start();
        }

        public void Clear()
        {
            marks.Clear();
            Draw();
        }

        static float Distance(PointF a, PointF b) { float dx = a.X - b.X, dy = a.Y - b.Y; return (float)Math.Sqrt(dx * dx + dy * dy); }

        void Draw()
        {
            if (!IsHandleCreated || Width < 4 || Height < 4) return;
            DateTime now = DateTime.Now;
            marks.RemoveAll(delegate(Mark k) { return k.Up != DateTime.MinValue && (now - k.Up).TotalMilliseconds > RippleMs; });
            if (marks.Count == 0)
            {
                anim.Stop();
                if (drawnEmpty) return;
            }
            float r = Math.Max(16f, Math.Min(Width, Height) * 0.085f);
            using (Bitmap b = new Bitmap(Width, Height, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    using (GraphicsPath clip = Renderer.Rounded(new RectangleF(0, 0, Width, Height), radius)) g.SetClip(clip);
                    foreach (Mark m in marks) DrawMark(g, m, now, r);
                }
                Push(b);
            }
            drawnEmpty = marks.Count == 0;
        }

        static void DrawMark(Graphics g, Mark m, DateTime now, float r)
        {
            // Trail: recent positions, thinner and fainter with age.
            while (m.TrailAt.Count > 0 && (now - m.TrailAt[0]).TotalMilliseconds > TrailMs) { m.TrailAt.RemoveAt(0); m.Trail.RemoveAt(0); }
            for (int i = 0; i < m.Trail.Count; i++)
            {
                PointF a = m.Trail[i], c = i + 1 < m.Trail.Count ? m.Trail[i + 1] : m.P;
                float life = 1f - (float)((now - m.TrailAt[i]).TotalMilliseconds / TrailMs);
                if (life <= 0) continue;
                using (Pen p = new Pen(Color.FromArgb((int)(110 * life), 20, 20, 24), r * 0.9f * life))
                {
                    g.DrawLine(p, a, c);   // flat ends, so the pieces do not overlap into darker beads
                }
            }

            float scale = 1f, alpha = 1f;
            double age = (now - m.Born).TotalMilliseconds;
            if (age < GrowMs) scale = 0.6f + 0.4f * (float)(age / GrowMs);
            if (m.Up != DateTime.MinValue)
            {
                float t = (float)Math.Min(1.0, (now - m.Up).TotalMilliseconds / RippleMs);
                float ease = 1f - (1f - t) * (1f - t);
                // Ripple: a ring that grows from the finger and fades.
                float rr = r * (1f + 1.6f * ease);
                int ra = (int)(235 * (1f - t));
                if (ra > 0)
                {
                    RectangleF ring = new RectangleF(m.P.X - rr, m.P.Y - rr, rr * 2, rr * 2);
                    using (Pen halo = new Pen(Color.FromArgb(ra * 60 / 100, 0, 0, 0), r * 0.16f + 4f)) g.DrawEllipse(halo, ring);
                    using (Pen pen = new Pen(Color.FromArgb(ra, 255, 255, 255), r * 0.16f)) g.DrawEllipse(pen, ring);
                }
                alpha = Math.Max(0f, 1f - t * 2.5f);   // the dot itself fades quickly
                if (alpha <= 0) return;
            }
            float d = r * scale;
            RectangleF dot = new RectangleF(m.P.X - d, m.P.Y - d, d * 2, d * 2);
            // A dark see-through center with a white edge and a dark outline: visible on light and dark apps alike.
            using (SolidBrush fill = new SolidBrush(Color.FromArgb((int)(95 * alpha), 20, 20, 24))) g.FillEllipse(fill, dot);
            using (Pen halo = new Pen(Color.FromArgb((int)(150 * alpha), 0, 0, 0), r * 0.13f + 4f)) g.DrawEllipse(halo, dot);
            using (Pen pen = new Pen(Color.FromArgb((int)(245 * alpha), 255, 255, 255), r * 0.13f)) g.DrawEllipse(pen, dot);
        }

        // Hands the picture, with its transparency, to Windows.
        void Push(Bitmap b)
        {
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            IntPtr mem = Native.CreateCompatibleDC(screen);
            IntPtr hb = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                hb = b.GetHbitmap(Color.FromArgb(0));
                old = Native.SelectObject(mem, hb);
                Native.SIZE size = new Native.SIZE(); size.cx = b.Width; size.cy = b.Height;
                Native.POINT src = new Native.POINT();
                Native.POINT dst = new Native.POINT(); dst.X = Left; dst.Y = Top;
                Native.BLENDFUNCTION blend = new Native.BLENDFUNCTION();
                blend.BlendOp = 0; blend.SourceConstantAlpha = 255; blend.AlphaFormat = 1;   // AC_SRC_ALPHA
                Native.UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2);   // ULW_ALPHA
            }
            catch (Exception ex) { Program.Log("taps draw: " + ex.Message); }
            finally
            {
                if (old != IntPtr.Zero) Native.SelectObject(mem, old);
                if (hb != IntPtr.Zero) Native.DeleteObject(hb);
                Native.DeleteDC(mem);
                Native.ReleaseDC(IntPtr.Zero, screen);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { anim.Stop(); anim.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // A box you can drop an image on, or click to browse.
    class DropTile : Control
    {
        public string Caption = "";
        public string PathValue = "";
        public bool Dark;          // styled for the dark launcher view
        public event EventHandler Changed;

        public DropTile()
        {
            AllowDrop = true;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        Rectangle ClearRect { get { int n = Math.Max(16, Height / 5); int m = Dark ? 6 : 3; return new Rectangle(Width - n - m, m, n, n); } }

        void Set(string path)
        {
            PathValue = path;
            Invalidate();
            if (Changed != null) Changed(this, EventArgs.Empty);
        }

        void TryImport(string file)
        {
            string p = Images.Import(file);
            if (p.Length == 0)
            {
                MessageBox.Show(FindForm(), "That file could not be read as an image. Use a PNG or JPG.", "DemoStage", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Set(p);
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length > 0) TryImport(files[0]);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (!Enabled) return;
            if (PathValue.Length > 0 && ClearRect.Contains(e.Location)) { Set(""); return; }
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = Caption;
                d.Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*";
                if (d.ShowDialog(FindForm()) == DialogResult.OK) TryImport(d.FileName);
            }
        }

        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        void PaintDark(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Back);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            Bitmap img = Images.Get(PathValue);
            using (GraphicsPath p = Renderer.Rounded(r, 10f))
            {
                // A logo sits on white so dark marks stay readable; the empty state is a dashed drop target.
                Color back = img == null ? Ui.Card : Images.IsLight(PathValue) ? Color.FromArgb(0x3A, 0x3A, 0x3F) : Color.White;
                using (SolidBrush b = new SolidBrush(back)) g.FillPath(b, p);
                using (Pen pen = new Pen(Ui.Line))
                {
                    if (img == null) pen.DashStyle = DashStyle.Dash;
                    g.DrawPath(pen, p);
                }
            }
            if (img != null)
            {
                float pad = Height * 0.16f;
                float scale = Math.Min((Width - 2 * pad) / img.Width, (Height - 2 * pad) / img.Height);
                float w = img.Width * scale, h = img.Height * scale;
                g.DrawImage(img, (Width - w) / 2f, (Height - h) / 2f, w, h);
                Rectangle c = ClearRect;
                using (SolidBrush b = new SolidBrush(Color.FromArgb(215, 30, 30, 32))) g.FillEllipse(b, c);
                using (Pen pen = new Pen(Color.White, 1.6f))
                {
                    int m = c.Width / 3;
                    g.DrawLine(pen, c.Left + m, c.Top + m, c.Right - m, c.Bottom - m);
                    g.DrawLine(pen, c.Right - m, c.Top + m, c.Left + m, c.Bottom - m);
                }
            }
            else
            {
                using (SolidBrush b = new SolidBrush(Ui.Muted))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString(Caption + "\nDrop an image, or click to choose", Font, b, new RectangleF(0, 0, Width, Height), sf);
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            if (Dark) { PaintDark(g); return; }
            g.Clear(Enabled ? Color.FromArgb(0x8B, 0x90, 0x98) : Color.FromArgb(0xC4, 0xC6, 0xCA));
            Bitmap img = Images.Get(PathValue);
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                if (img != null)
                {
                    float pad = Height * 0.12f;
                    float scale = Math.Min((Width - 2 * pad) / img.Width, (Height - 2 * pad) / img.Height);
                    float w = img.Width * scale, h = img.Height * scale;
                    g.DrawImage(img, (Width - w) / 2f, (Height - h) / 2f, w, h);
                    Rectangle c = ClearRect;
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(200, 30, 30, 30))) g.FillRectangle(b, c);
                    using (Pen pen = new Pen(Color.White, 1.6f))
                    {
                        int m = c.Width / 4;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.DrawLine(pen, c.Left + m, c.Top + m, c.Right - m, c.Bottom - m);
                        g.DrawLine(pen, c.Right - m, c.Top + m, c.Left + m, c.Bottom - m);
                    }
                }
                else
                {
                    using (SolidBrush b = new SolidBrush(Color.White))
                        g.DrawString(Caption + "\nDrop image or click", Font, b, new RectangleF(0, 0, Width, Height), sf);
                }
            }
            using (Pen pen = new Pen(Color.FromArgb(0x5C, 0x61, 0x69))) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
    }

    // Colors for the dark launcher view.
    static class Ui
    {
        public static readonly Color Back = Color.FromArgb(0x16, 0x16, 0x18);
        public static readonly Color Card = Color.FromArgb(0x24, 0x24, 0x27);
        public static readonly Color CardHover = Color.FromArgb(0x2E, 0x2E, 0x32);
        public static readonly Color Line = Color.FromArgb(0x3A, 0x3A, 0x3F);
        public static readonly Color Text = Color.FromArgb(0xF2, 0xF2, 0xF3);
        public static readonly Color Muted = Color.FromArgb(0x9A, 0x9A, 0xA0);
        public static readonly Color Accent = Color.FromArgb(0x0A, 0x84, 0xFF);
        public static readonly Color AccentHover = Color.FromArgb(0x3B, 0x9B, 0xFF);
        public static readonly Color Good = Color.FromArgb(0x5F, 0xD8, 0x8E);
        public static readonly Color Bad = Color.FromArgb(0xFF, 0x8F, 0x80);

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        // Asks Windows 11 to round a borderless window's corners. Ignored where unsupported.
        // Gives a menu or dropdown list the launcher's look, with the rounded window corners Windows 11 offers.
        public static void StyleMenu(ToolStripDropDown m)
        {
            m.Renderer = new DarkMenuRenderer();
            m.BackColor = Card;
            m.Font = new Font("Segoe UI", 9.75f);
            m.Padding = new Padding(3, 5, 3, 5);
            m.Opened += delegate { try { RoundCorners(m.Handle); DarkTitleBar(m.Handle, true); } catch { } };
        }

        public static void RoundCorners(IntPtr h)
        {
            try { int v = 2; DwmSetWindowAttribute(h, 33, ref v, 4); } catch { }
        }

        // Asks Windows to draw the window's title bar dark. Ignored where unsupported.
        public static void DarkTitleBar(IntPtr h, bool on)
        {
            try { int v = on ? 1 : 0; DwmSetWindowAttribute(h, 20, ref v, 4); } catch { }
            // Windows 11: set the caption, border and title text colors too, or the Windows accent color shows through.
            try
            {
                int unset = unchecked((int)0xFFFFFFFF);
                int caption = on ? ColorRef(Back) : unset, border = on ? ColorRef(Line) : unset, text = on ? ColorRef(Text) : unset;
                DwmSetWindowAttribute(h, 35, ref caption, 4);
                DwmSetWindowAttribute(h, 34, ref border, 4);
                DwmSetWindowAttribute(h, 36, ref text, 4);
            }
            catch { }
        }

        static int ColorRef(Color c) { return c.R | (c.G << 8) | (c.B << 16); }
    }

    // Dark, rounded right-click and dropdown menus.
    class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Ui.Card; } }
        public override Color ImageMarginGradientBegin { get { return Ui.Card; } }
        public override Color ImageMarginGradientMiddle { get { return Ui.Card; } }
        public override Color ImageMarginGradientEnd { get { return Ui.Card; } }
        public override Color MenuBorder { get { return Ui.Line; } }
        public override Color MenuItemBorder { get { return Ui.CardHover; } }
        public override Color MenuItemSelected { get { return Ui.CardHover; } }
        public override Color MenuItemSelectedGradientBegin { get { return Ui.CardHover; } }
        public override Color MenuItemSelectedGradientEnd { get { return Ui.CardHover; } }
        public override Color MenuItemPressedGradientBegin { get { return Ui.CardHover; } }
        public override Color MenuItemPressedGradientEnd { get { return Ui.CardHover; } }
        public override Color SeparatorDark { get { return Ui.Line; } }
        public override Color SeparatorLight { get { return Ui.Line; } }
    }

    // Draws every menu and dropdown list in the launcher's style: rounded hover, soft separators, muted shortcuts.
    class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(Ui.Card); }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled || !(e.Item.Selected || e.Item.Pressed)) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = Renderer.Rounded(new RectangleF(3, 1, e.Item.Width - 6, e.Item.Height - 2), 6f))
            using (SolidBrush b = new SolidBrush(Ui.CardHover))
                e.Graphics.FillPath(b, p);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (Pen p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, 10, y, e.Item.Width - 10, y);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            // The shortcut hint on the right is drawn quieter than the command.
            ToolStripMenuItem mi = e.Item as ToolStripMenuItem;
            bool hint = mi != null && !string.IsNullOrEmpty(mi.ShortcutKeyDisplayString) && e.Text == mi.ShortcutKeyDisplayString;
            e.TextColor = hint ? Ui.Muted : Ui.Text;
            // Center the text in the row; by default it sits a few pixels high once the rows are padded.
            e.TextRectangle = new Rectangle(e.TextRectangle.X, 0, e.TextRectangle.Width, e.Item.Height);
            e.TextFormat = (e.TextFormat & ~(TextFormatFlags.Top | TextFormatFlags.Bottom)) | TextFormatFlags.VerticalCenter;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            Rectangle r = e.ArrowRectangle;
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, a = 3.5f;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen p = new Pen(Ui.Muted, 1.6f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                e.Graphics.DrawLines(p, new PointF[] { new PointF(cx - a / 2, cy - a), new PointF(cx + a / 2, cy), new PointF(cx - a / 2, cy + a) });
            }
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle r = e.ImageRectangle;
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen p = new Pen(Ui.Accent, 1.9f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                e.Graphics.DrawLines(p, new PointF[] { new PointF(cx - 4.5f, cy + 0.5f), new PointF(cx - 1.2f, cy + 3.6f), new PointF(cx + 4.8f, cy - 3.4f) });
            }
        }
    }

    // A rounded, flat button. Primary = the filled accent button.
    class FlatBtn : Control
    {
        public bool Primary;
        bool hover, down;

        public FlatBtn()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            BackColor = Ui.Back;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Back);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            float radius = Math.Min(Height / 2f, Height * 0.32f);
            Color fill = Primary ? (hover ? Ui.AccentHover : Ui.Accent) : (hover ? Ui.CardHover : Ui.Card);
            if (down) fill = ControlPaint.Dark(fill, 0.05f);
            if (!Enabled) fill = Ui.Card;
            using (GraphicsPath p = Renderer.Rounded(r, radius))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                if (!Primary) using (Pen pen = new Pen(Ui.Line)) g.DrawPath(pen, p);
            }
            using (SolidBrush b = new SolidBrush(Enabled ? (Primary ? Color.White : Ui.Text) : Ui.Muted))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(Text, Font, b, new RectangleF(0, 0, Width, Height), sf);
            }
        }
    }

    // A dark check box.
    class Check : Control
    {
        bool on;
        public event EventHandler CheckedChanged;

        public Check()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            BackColor = Ui.Back;
        }

        public bool Checked
        {
            get { return on; }
            set
            {
                if (on == value) return;
                on = value;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnMouseClick(MouseEventArgs e) { Checked = !on; base.OnMouseClick(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Back);
            float n = Math.Min(Height - 4, Font.Height * 0.95f);
            RectangleF box = new RectangleF(1, (Height - n) / 2f, n, n);
            using (GraphicsPath p = Renderer.Rounded(box, n * 0.25f))
            {
                Color fill = on ? (Enabled ? Ui.Accent : Ui.Line) : Ui.Card;
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                if (!on) using (Pen pen = new Pen(Ui.Line)) g.DrawPath(pen, p);
            }
            if (on)
                using (Pen pen = new Pen(Color.White, Math.Max(1.6f, n * 0.13f)))
                    g.DrawLines(pen, new PointF[] {
                        new PointF(box.X + n * 0.24f, box.Y + n * 0.52f), new PointF(box.X + n * 0.43f, box.Y + n * 0.72f), new PointF(box.X + n * 0.78f, box.Y + n * 0.30f) });
            using (SolidBrush b = new SolidBrush(Enabled ? Ui.Text : Ui.Muted))
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
            {
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(Text, Font, b, new RectangleF(n + 7, 0, Width - n - 7, Height), sf);
            }
        }
    }

    // A dark slider.
    class Slider : Control
    {
        public int Minimum = 0, Maximum = 100;
        int val;
        bool drag;
        public event EventHandler ValueChanged;

        public Slider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            BackColor = Ui.Back;
        }

        public int Value
        {
            get { return val; }
            set
            {
                int v = Math.Max(Minimum, Math.Min(Maximum, value));
                if (v == val) return;
                val = v;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        float Knob { get { return Height * 0.32f; } }

        void SetFromX(int x)
        {
            float k = Knob, span = Math.Max(1f, Width - 2 * k);
            float t = Math.Max(0f, Math.Min(1f, (x - k) / span));
            Value = Minimum + (int)Math.Round(t * (Maximum - Minimum));
        }

        protected override void OnMouseDown(MouseEventArgs e) { drag = true; SetFromX(e.X); base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (drag) SetFromX(e.X); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { drag = false; base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Back);
            float k = Knob, cy = Height / 2f, th = Math.Max(3f, Height * 0.16f);
            float t = Maximum > Minimum ? (float)(val - Minimum) / (Maximum - Minimum) : 0f;
            float x = k + t * (Width - 2 * k);
            using (SolidBrush b = new SolidBrush(Ui.Line))
            using (GraphicsPath p = Renderer.Rounded(new RectangleF(k, cy - th / 2, Width - 2 * k, th), th / 2)) g.FillPath(b, p);
            if (x - k > 1)
                using (SolidBrush b = new SolidBrush(Ui.Accent))
                using (GraphicsPath p = Renderer.Rounded(new RectangleF(k, cy - th / 2, x - k, th), th / 2)) g.FillPath(b, p);
            using (SolidBrush b = new SolidBrush(Color.White)) g.FillEllipse(b, x - k, cy - k, k * 2, k * 2);
        }
    }

    // A color you can type as a hex code (#1B1C1F) or pick by clicking the swatch.
    class HexField : Control
    {
        TextBox box = new TextBox();
        Color color = Color.Black;
        bool internalEdit;
        public event EventHandler Changed;

        public HexField()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Back;
            box.BorderStyle = BorderStyle.None;
            box.BackColor = Ui.Card;
            box.ForeColor = Ui.Text;
            box.MaxLength = 9;
            box.CharacterCasing = CharacterCasing.Upper;
            box.TextChanged += delegate
            {
                if (internalEdit) return;
                Color c;
                if (TryParse(box.Text, out c))
                {
                    color = c;
                    Invalidate();
                    if (Changed != null) Changed(this, EventArgs.Empty);
                }
            };
            box.Leave += delegate { ShowHex(); };
            Controls.Add(box);
        }

        public static bool TryParse(string text, out Color c)
        {
            c = Color.Black;
            string t = (text ?? "").Trim().TrimStart('#');
            if (t.Length == 3) t = "" + t[0] + t[0] + t[1] + t[1] + t[2] + t[2];
            if (t.Length != 6) return false;
            int v;
            if (!int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return false;
            c = Color.FromArgb((v >> 16) & 255, (v >> 8) & 255, v & 255);
            return true;
        }

        void ShowHex()
        {
            internalEdit = true;
            box.Text = "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2");
            internalEdit = false;
        }

        public Color Value
        {
            get { return color; }
            set { color = value; ShowHex(); Invalidate(); }
        }

        Rectangle Swatch { get { int n = Height - 10; return new Rectangle(5, 5, n, n); } }

        void Arrange()
        {
            box.Font = Font;
            int x = Height + 1;
            box.SetBounds(x, Math.Max(1, (Height - box.PreferredHeight) / 2), Math.Max(10, Width - x - 6), box.PreferredHeight);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Arrange(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); box.Enabled = Enabled; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.X > Height) { box.Focus(); return; }
            // The preview follows the picker while it is open; Cancel puts the old color back.
            Color before = color;
            Color? picked = ColorPick.Ask(FindForm(), color, delegate(Color c)
            {
                Value = c;
                if (Changed != null) Changed(this, EventArgs.Empty);
            });
            Value = picked.HasValue ? picked.Value : before;
            if (Changed != null) Changed(this, EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Back);
            using (GraphicsPath p = Renderer.Rounded(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Height * 0.28f))
            {
                using (SolidBrush b = new SolidBrush(Ui.Card)) g.FillPath(b, p);
                using (Pen pen = new Pen(Ui.Line)) g.DrawPath(pen, p);
            }
            Rectangle sw = Swatch;
            using (GraphicsPath p = Renderer.Rounded(sw, sw.Height * 0.3f))
            {
                using (SolidBrush b = new SolidBrush(color)) g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(90, 255, 255, 255))) g.DrawPath(pen, p);
            }
        }
    }

    // A dark, rounded text box.
    class TextField : Control
    {
        TextBox box = new TextBox();
        public new event EventHandler TextChanged;

        public TextField()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Back;
            Cursor = Cursors.IBeam;
            box.BorderStyle = BorderStyle.None;
            box.BackColor = Ui.Card;
            box.ForeColor = Ui.Text;
            box.TextChanged += delegate { if (TextChanged != null) TextChanged(this, EventArgs.Empty); };
            Controls.Add(box);
        }

        public new string Text
        {
            get { return box.Text; }
            set { box.Text = value ?? ""; }
        }

        public void SelectAll() { box.Focus(); box.SelectAll(); }
        public TextBox Inner { get { return box; } }

        void Arrange()
        {
            box.Font = Font;
            int pad = (int)(Height * 0.3f);
            box.SetBounds(pad, Math.Max(1, (Height - box.PreferredHeight) / 2), Math.Max(10, Width - 2 * pad), box.PreferredHeight);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Arrange(); }
        protected override void OnMouseClick(MouseEventArgs e) { box.Focus(); base.OnMouseClick(e); }
        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            box.Enabled = Enabled;
            box.BackColor = Ui.Card;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Back);
            using (GraphicsPath p = Renderer.Rounded(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Height * 0.28f))
            {
                using (SolidBrush b = new SolidBrush(Ui.Card)) g.FillPath(b, p);
                using (Pen pen = new Pen(Ui.Line)) g.DrawPath(pen, p);
            }
        }
    }

    // A small dark dialog that asks for one line of text. Returns null if cancelled.
    // The color picker's main area: a saturation and brightness square with a hue strip under it.
    class ColorArea : Control
    {
        public float Hue, Sat, Val = 1f;   // hue 0..360, the others 0..1
        public event EventHandler Changed;
        int drag;                          // 0 none, 1 square, 2 hue strip

        public ColorArea()
        {
            Cursor = Cursors.Cross;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        int StripH { get { return Math.Max(12, Height / 11); } }
        Rectangle SquareRect { get { return new Rectangle(0, 0, Width, Height - StripH - Math.Max(6, Height / 20)); } }
        Rectangle StripRect { get { return new Rectangle(0, Height - StripH, Width, StripH); } }

        public static Color FromHsv(float h, float s, float v)
        {
            h = ((h % 360f) + 360f) % 360f;
            float c = v * s, x = c * (1 - Math.Abs((h / 60f) % 2 - 1)), m = v - c;
            float r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; }
            else if (h < 120) { r = x; g = c; }
            else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; }
            else if (h < 300) { r = x; b = c; }
            else { r = c; b = x; }
            return Color.FromArgb((int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
        }

        public Color Value
        {
            get { return FromHsv(Hue, Sat, Val); }
            set
            {
                float max = Math.Max(value.R, Math.Max(value.G, value.B)) / 255f;
                float min = Math.Min(value.R, Math.Min(value.G, value.B)) / 255f;
                Val = max;
                Sat = max <= 0f ? 0f : (max - min) / max;
                if (max - min > 0.002f) Hue = value.GetHue();   // a gray keeps the hue the strip was on
                Invalidate();
            }
        }

        void Pick(Point p)
        {
            if (drag == 1)
            {
                Rectangle r = SquareRect;
                Sat = Math.Max(0f, Math.Min(1f, (p.X - r.X) / (float)Math.Max(1, r.Width - 1)));
                Val = 1f - Math.Max(0f, Math.Min(1f, (p.Y - r.Y) / (float)Math.Max(1, r.Height - 1)));
            }
            else if (drag == 2)
            {
                Hue = 359.9f * Math.Max(0f, Math.Min(1f, p.X / (float)Math.Max(1, Width - 1)));
            }
            else return;
            Invalidate();
            if (Changed != null) Changed(this, EventArgs.Empty);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            drag = e.Y >= StripRect.Y - 3 ? 2 : 1;
            Pick(e.Location);
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (drag != 0) Pick(e.Location); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = 0; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Back);

            Rectangle sq = SquareRect, st = StripRect;
            Rectangle wide = Rectangle.Inflate(sq, 1, 1);
            GraphicsState state = g.Save();
            using (GraphicsPath clip = Renderer.Rounded(sq, 8f))
            {
                g.SetClip(clip);
                using (SolidBrush b = new SolidBrush(FromHsv(Hue, 1f, 1f))) g.FillRectangle(b, sq);
                using (LinearGradientBrush b = new LinearGradientBrush(wide, Color.White, Color.FromArgb(0, 255, 255, 255), 0f)) g.FillRectangle(b, sq);
                using (LinearGradientBrush b = new LinearGradientBrush(wide, Color.FromArgb(0, 0, 0, 0), Color.Black, 90f)) g.FillRectangle(b, sq);
            }
            g.Restore(state);

            state = g.Save();
            using (GraphicsPath clip = Renderer.Rounded(st, st.Height / 2f))
            {
                g.SetClip(clip);
                using (LinearGradientBrush b = new LinearGradientBrush(Rectangle.Inflate(st, 1, 1), Color.Red, Color.Red, 0f))
                {
                    ColorBlend cb = new ColorBlend(7);
                    for (int i = 0; i < 7; i++) { cb.Colors[i] = FromHsv(i * 60f, 1f, 1f); cb.Positions[i] = i / 6f; }
                    b.InterpolationColors = cb;
                    g.FillRectangle(b, st);
                }
            }
            g.Restore(state);

            // Markers: a ring on the square, a pill on the strip.
            float mx = sq.X + Sat * (sq.Width - 1), my = sq.Y + (1f - Val) * (sq.Height - 1);
            float rad = Math.Max(5f, Height / 28f);
            using (Pen dark = new Pen(Color.FromArgb(150, 0, 0, 0), 3.4f))
            using (Pen white = new Pen(Color.White, 1.8f))
            {
                g.DrawEllipse(dark, mx - rad, my - rad, rad * 2, rad * 2);
                g.DrawEllipse(white, mx - rad, my - rad, rad * 2, rad * 2);
                float hx = st.X + Hue / 360f * (st.Width - 1), hw = Math.Max(3f, st.Height * 0.3f);
                RectangleF pill = new RectangleF(hx - hw, st.Y - 2, hw * 2, st.Height + 4);
                using (GraphicsPath p = Renderer.Rounded(pill, hw))
                {
                    g.DrawPath(dark, p);
                    using (SolidBrush b = new SolidBrush(FromHsv(Hue, 1f, 1f))) g.FillPath(b, p);
                    g.DrawPath(white, p);
                }
            }
        }
    }

    // A small rounded block of one color: a quick pick in the color picker, or its "now" preview.
    class ColorChip : Control
    {
        public Color Fill = Color.Black;

        public ColorChip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Back);
            using (GraphicsPath p = Renderer.Rounded(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Math.Min(Width, Height) * 0.28f))
            {
                using (SolidBrush b = new SolidBrush(Fill)) g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(70, 255, 255, 255))) g.DrawPath(pen, p);
            }
        }
    }

    // The color picker window, styled like the rest of the launcher.
    static class ColorPick
    {
        static readonly string[] Quick = new string[] {
            "#1B1C1F", "#2F3A46", "#4A5868", "#C7CDD4", "#F1F3F5", "#FFFFFF",
            "#0A84FF", "#1F9D8B", "#5FD88E", "#F3A712", "#E4572E", "#8E7CC3" };

        static string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }

        // Returns the chosen color, or null if cancelled. `live` is called on every change so the preview can follow.
        public static Color? Ask(IWin32Window owner, Color initial, Action<Color> live)
        {
            using (Form f = new Form())
            {
                f.Text = "Pick a color";
                // Hooked up before anything creates the window handle, or the dark title bar is never applied.
                f.HandleCreated += delegate { Ui.DarkTitleBar(f.Handle, true); };
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterParent;
                f.MinimizeBox = false;
                f.MaximizeBox = false;
                f.ShowInTaskbar = false;
                f.BackColor = Ui.Back;
                f.Font = new Font("Segoe UI", 9.5f);
                float k;
                using (Graphics g = f.CreateGraphics()) k = g.DpiX / 96f;
                f.ClientSize = new Size((int)(316 * k), (int)(366 * k));

                ColorArea area = new ColorArea();
                area.SetBounds((int)(16 * k), (int)(16 * k), (int)(284 * k), (int)(204 * k));
                area.Value = initial;
                f.Controls.Add(area);

                TextField hex = new TextField();
                hex.SetBounds((int)(16 * k), (int)(266 * k), (int)(136 * k), (int)(34 * k));
                hex.Inner.MaxLength = 9;
                hex.Inner.CharacterCasing = CharacterCasing.Upper;
                hex.Text = Hex(initial);
                f.Controls.Add(hex);

                ColorChip now = new ColorChip();
                now.Fill = initial;
                now.SetBounds((int)(160 * k), (int)(266 * k), (int)(140 * k), (int)(34 * k));
                f.Controls.Add(now);

                Color current = initial;
                bool syncing = false;
                // from: 0 the color area, 1 the hex box, 2 a quick pick
                Action<Color, int> set = delegate(Color c, int from)
                {
                    if (syncing) return;
                    syncing = true;
                    current = c;
                    if (from != 0) area.Value = c;
                    if (from != 1) hex.Text = Hex(c);
                    now.Fill = c;
                    now.Invalidate();
                    syncing = false;
                    if (live != null) live(c);
                };
                area.Changed += delegate { set(area.Value, 0); };
                hex.TextChanged += delegate
                {
                    Color c;
                    if (HexField.TryParse(hex.Text, out c)) set(c, 1);
                };

                float step = (284 - 12 * 19) / 11f + 19;
                for (int i = 0; i < Quick.Length; i++)
                {
                    Color qc = ColorTranslator.FromHtml(Quick[i]);
                    ColorChip chip = new ColorChip();
                    chip.Fill = qc;
                    chip.Cursor = Cursors.Hand;
                    chip.SetBounds((int)((16 + i * step) * k), (int)(234 * k), (int)(19 * k), (int)(19 * k));
                    chip.Click += delegate { set(qc, 2); };
                    f.Controls.Add(chip);
                }

                FlatBtn ok = new FlatBtn();
                ok.Primary = true;
                ok.Text = "OK";
                ok.SetBounds((int)(200 * k), (int)(316 * k), (int)(100 * k), (int)(36 * k));
                FlatBtn cancel = new FlatBtn();
                cancel.Text = "Cancel";
                cancel.SetBounds((int)(92 * k), (int)(316 * k), (int)(100 * k), (int)(36 * k));
                ok.Click += delegate { f.DialogResult = DialogResult.OK; };
                cancel.Click += delegate { f.DialogResult = DialogResult.Cancel; };
                hex.Inner.KeyDown += delegate(object o, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; f.DialogResult = DialogResult.OK; }
                    if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; f.DialogResult = DialogResult.Cancel; }
                };
                f.Controls.Add(ok);
                f.Controls.Add(cancel);
                if (f.ShowDialog(owner) != DialogResult.OK) return null;
                return current;
            }
        }
    }

    static class Prompt
    {
        public static string Ask(IWin32Window owner, string title, string label, string initial)
        {
            using (Form f = new Form())
            {
                f.Text = title;
                // Hooked up before anything creates the window handle, or the dark title bar is never applied.
                f.HandleCreated += delegate { Ui.DarkTitleBar(f.Handle, true); };
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterParent;
                f.MinimizeBox = false;
                f.MaximizeBox = false;
                f.ShowInTaskbar = false;
                f.BackColor = Ui.Back;
                f.Font = new Font("Segoe UI", 9.5f);
                float k;
                using (Graphics g = f.CreateGraphics()) k = g.DpiX / 96f;
                f.ClientSize = new Size((int)(440 * k), (int)(142 * k));
                Label l = new Label();
                l.Text = label;
                l.ForeColor = Ui.Muted;
                l.SetBounds((int)(16 * k), (int)(14 * k), (int)(408 * k), (int)(20 * k));
                TextField t = new TextField();
                t.SetBounds((int)(16 * k), (int)(40 * k), (int)(408 * k), (int)(34 * k));
                t.Text = initial ?? "";
                FlatBtn ok = new FlatBtn();
                ok.Primary = true;
                ok.Text = "OK";
                ok.SetBounds((int)(324 * k), (int)(92 * k), (int)(100 * k), (int)(36 * k));
                FlatBtn cancel = new FlatBtn();
                cancel.Text = "Cancel";
                cancel.SetBounds((int)(216 * k), (int)(92 * k), (int)(100 * k), (int)(36 * k));
                ok.Click += delegate { f.DialogResult = DialogResult.OK; };
                cancel.Click += delegate { f.DialogResult = DialogResult.Cancel; };
                t.Inner.KeyDown += delegate(object o, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; f.DialogResult = DialogResult.OK; }
                    if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; f.DialogResult = DialogResult.Cancel; }
                };
                f.Controls.Add(l);
                f.Controls.Add(t);
                f.Controls.Add(ok);
                f.Controls.Add(cancel);
                f.Shown += delegate { t.SelectAll(); };
                return f.ShowDialog(owner) == DialogResult.OK ? t.Text.Trim() : null;
            }
        }
    }

    // The built-in guide.
    static class HelpWindow
    {
        static Form open;

        public static void Show(Form owner)
        {
            if (open != null && !open.IsDisposed) { open.Activate(); return; }
            Form f = new Form();
            open = f;
            f.Text = "DemoStage help";
            f.KeyPreview = true;
            f.KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; f.Close(); } };
            f.Icon = owner.Icon;
            f.StartPosition = FormStartPosition.CenterParent;
            f.BackColor = Ui.Back;
            f.MinimizeBox = false;
            float k;
            using (Graphics g = f.CreateGraphics()) k = g.DpiX / 96f;
            f.ClientSize = new Size((int)(620 * k), (int)(640 * k));
            f.MinimumSize = new Size((int)(420 * k), (int)(360 * k));
            RichTextBox t = new RichTextBox();
            t.ReadOnly = true;
            t.BorderStyle = BorderStyle.None;
            t.BackColor = Ui.Back;
            t.ForeColor = Ui.Text;
            t.Font = new Font("Segoe UI", 10f);
            t.DetectUrls = true;
            t.LinkClicked += delegate(object o, LinkClickedEventArgs e) { try { Process.Start(e.LinkText); } catch { } };
            t.TabStop = false;
            Panel pad = new Panel();
            pad.Dock = DockStyle.Fill;
            pad.Padding = new Padding((int)(22 * k), (int)(16 * k), (int)(8 * k), (int)(12 * k));
            pad.BackColor = Ui.Back;
            t.Dock = DockStyle.Fill;
            pad.Controls.Add(t);
            f.Controls.Add(pad);
            Fill(t);
            f.HandleCreated += delegate { Ui.DarkTitleBar(f.Handle, true); };
            f.Shown += delegate { t.Select(0, 0); t.ScrollToCaret(); };
            f.Show(owner);
        }

        static void H(RichTextBox t, string text)
        {
            t.SelectionStart = t.TextLength;
            t.SelectionFont = new Font("Segoe UI Semibold", 12.5f);
            t.SelectionColor = Color.White;
            t.AppendText((t.TextLength > 0 ? "\n" : "") + text + "\n");
        }

        static void P(RichTextBox t, string text)
        {
            t.SelectionStart = t.TextLength;
            t.SelectionFont = new Font("Segoe UI", 10f);
            t.SelectionColor = Ui.Text;
            t.AppendText(text + "\n");
        }

        static void Fill(RichTextBox t)
        {
            H(t, "Quick start");
            P(t, Program.ShowIphone ? "1. Pick your phone type: Android or iPhone." : "1. Plug in your Android phone.");
            P(t, "2. Drop the customer's logo on the Customer logo tile.");
            P(t, "3. Pick a background.");
            P(t, "4. Click Check phone. Fix anything it flags.");
            P(t, "5. Click Launch. The stage opens with your phone in the frame.");
            P(t, "Tip: launch 15 minutes before a call and leave it running. Minimize it until you need it.");

            H(t, "Android: first-time setup");
            P(t, "Android mirroring uses a free app called scrcpy.");
            P(t, "1. Get scrcpy. Download the Windows zip from https://github.com/Genymobile/scrcpy/releases and unzip it next to DemoStage.exe, or anywhere on your PATH. DemoStage finds it by itself; if it does not, open More options, click Find scrcpy, and choose scrcpy.exe.");
            P(t, "2. On the phone: Settings, About phone, tap Build number 7 times.");
            P(t, "3. Settings, System, Developer options, turn on USB debugging.");
            P(t, "4. Plug the phone into the PC with a data cable (not a charge-only cable).");
            P(t, "5. Unlock the phone and tap Allow on the USB debugging prompt. Tick Always allow.");
            P(t, "After that, Android needs no setup. Plug in and Launch.");

            if (Program.ShowIphone)
            {
                H(t, "iPhone: first-time setup");
                P(t, "iPhone uses Screen Mirroring over Wi-Fi. The PC needs a free receiver app called uxplay-windows.");
                P(t, "1. Download uxplay-windows from https://github.com/leapbtw/uxplay-windows/releases and run it once. Approve the Windows admin prompt (one time only).");
                P(t, "2. Put the iPhone on the same Wi-Fi as the PC.");
                P(t, "3. On the iPhone: swipe down from the top-right corner, tap Screen Mirroring, pick uxplay-windows.");
                P(t, "After that, DemoStage starts the receiver for you. You only do step 3 each time.");
                P(t, "iPhone is view only (you tap on the phone itself) and a little laggier than Android.");
            }
            else
            {
                H(t, "iPhone (optional)");
                P(t, "iPhone mirroring needs a free AirPlay receiver, UxPlay, which was not found on this PC. Install uxplay-windows from https://github.com/leapbtw/uxplay-windows/releases, run it once, then restart DemoStage. The iPhone choice appears once it is found.");
            }

            H(t, "On the stage");
            P(t, "Right-click the background to change the background, logos, phone position or caption live.");
            P(t, "Ctrl+Alt+P blanks the phone (hides it behind your logo). Press again to bring it back.");
            P(t, "Ctrl+Alt+G saves a screenshot to Pictures, DemoStage.");
            P(t, "F11 switches full screen. F5 reconnects the phone. Esc leaves full screen. Close the stage with its X button or Alt+F4.");
            P(t, "Closing the stage brings you back here.");

            H(t, "Saved looks");
            P(t, "Set up a customer's logo and background once, click Save, and name it. Pick it from Saved look next time.");

            H(t, "If something goes wrong");
            P(t, "Click Check phone first. It tells you what is wrong and how to fix it.");
            P(t, "Android, no phone found: try another cable or USB port. Many cables only charge.");
            P(t, "Android, phone found but not approved: unlock the phone and tap Allow.");
            if (Program.ShowIphone)
            {
                P(t, "iPhone, uxplay-windows not listed under Screen Mirroring: check both are on the same Wi-Fi. Guest and hotel Wi-Fi often block this, and a VPN on the PC can too.");
                P(t, "iPhone, picture frozen right after connecting: stop mirroring on the phone and start it again.");
            }
            P(t, "White logo you cannot see: untick White card behind it, or pick a darker background.");

            H(t, "Good to know");
            P(t, "Always share your whole screen in the meeting, not a single window.");
            P(t, "More options has everything else: frame color, phone size, caption, recording, which display to use.");
        }
    }

    // Corner handle that resizes the launcher. The form decides what a drag means.
    class SizeGrip : Control
    {
        public event EventHandler Begin;
        public event EventHandler Drag;
        public event EventHandler End;
        bool down;

        public SizeGrip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Cursor = Cursors.SizeNWSE;
            BackColor = Ui.Back;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            down = true; Capture = true;
            if (Begin != null) Begin(this, EventArgs.Empty);
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (down && Drag != null) Drag(this, EventArgs.Empty);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool was = down;
            down = false; Capture = false;
            if (was && End != null) End(this, EventArgs.Empty);
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Ui.Back);
            int n = Math.Min(Width, Height);
            using (Pen p = new Pen(Ui.Line, Math.Max(1f, n / 12f)))
            {
                for (int i = 1; i <= 3; i++)
                {
                    int o = n * i / 4;
                    e.Graphics.DrawLine(p, Width - 2, Height - o - 1, Width - o - 1, Height - 2);
                }
            }
        }
    }

    // The launcher's own title bar: drag to move, with minimize and close.
    class TitleBar : Control
    {
        int hot = -1;   // 0 minimize, 1 close, 2 help
        public event EventHandler HelpClicked;
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        public TitleBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Back;
        }

        int BtnW { get { return (int)(Height * 1.35f); } }
        int HelpW { get { return (int)(Height * 2.3f); } }
        int HitTest(Point p)
        {
            if (p.X >= Width - BtnW) return 1;
            if (p.X >= Width - 2 * BtnW) return 0;
            if (p.X >= Width - 2 * BtnW - HelpW) return 2;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = HitTest(e.Location);
            if (h != hot) { hot = h; Invalidate(); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Form f = FindForm();
            if (f == null || e.Button != MouseButtons.Left) return;
            int h = HitTest(e.Location);
            if (h == 1) { f.Close(); return; }
            if (h == 0) { f.WindowState = FormWindowState.Minimized; return; }
            if (h == 2) { if (HelpClicked != null) HelpClicked(this, EventArgs.Empty); return; }
            try { ReleaseCapture(); SendMessage(f.Handle, 0xA1, new IntPtr(2), IntPtr.Zero); } catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Ui.Back);
            Form f = FindForm();
            int x = (int)(Height * 0.4f);
            if (f != null && f.Icon != null)
            {
                int n = (int)(Height * 0.5f);
                try { using (Bitmap b = f.Icon.ToBitmap()) g.DrawImage(b, x, (Height - n) / 2, n, n); } catch { }
                x += n + (int)(Height * 0.25f);
            }
            using (SolidBrush b = new SolidBrush(Ui.Muted))
            using (StringFormat sf = new StringFormat())
            {
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString((f != null ? f.Text : "") + "   v" + Program.Version, Font, b, new RectangleF(x, 0, Width - x - 2 * BtnW - HelpW, Height), sf);
            }
            int w = BtnW;
            // "? Help"
            Rectangle rHelp = new Rectangle(Width - 2 * w - HelpW, 0, HelpW, Height);
            if (hot == 2) using (SolidBrush b = new SolidBrush(Ui.CardHover)) g.FillRectangle(b, rHelp);
            float q = Height * 0.5f;
            RectangleF circle = new RectangleF(rHelp.X + Height * 0.3f, (Height - q) / 2f, q, q);
            using (Pen pen = new Pen(hot == 2 ? Ui.Text : Ui.Muted, 1.2f)) g.DrawEllipse(pen, circle);
            using (SolidBrush b = new SolidBrush(hot == 2 ? Ui.Text : Ui.Muted))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                using (Font small = new Font(Font.FontFamily, Font.Size * 0.85f, FontStyle.Bold)) g.DrawString("?", small, b, circle, sf);
                sf.Alignment = StringAlignment.Near;
                g.DrawString("Help", Font, b, new RectangleF(circle.Right + Height * 0.15f, 0, HelpW, Height), sf);
            }
            Rectangle rMin = new Rectangle(Width - 2 * w, 0, w, Height), rClose = new Rectangle(Width - w, 0, w, Height);
            if (hot == 0) using (SolidBrush b = new SolidBrush(Ui.CardHover)) g.FillRectangle(b, rMin);
            if (hot == 1) using (SolidBrush b = new SolidBrush(Color.FromArgb(0xD9, 0x3B, 0x30))) g.FillRectangle(b, rClose);
            float a = Height * 0.14f;
            using (Pen pen = new Pen(hot == 0 ? Ui.Text : Ui.Muted, 1.3f))
                g.DrawLine(pen, rMin.X + w / 2f - a, Height / 2f, rMin.X + w / 2f + a, Height / 2f);
            using (Pen pen = new Pen(hot == 1 ? Color.White : Ui.Muted, 1.3f))
            {
                float cx = rClose.X + w / 2f, cy = Height / 2f;
                g.DrawLine(pen, cx - a, cy - a, cx + a, cy + a);
                g.DrawLine(pen, cx + a, cy - a, cx - a, cy + a);
            }
        }
    }

    // A rounded dropdown: shows the current choice, opens a dark menu to change it.
    class Picker : Control
    {
        public List<string> Items = new List<string>();
        int index = -1;
        public string Placeholder = "";
        public event EventHandler Changed;
        public event EventHandler SelectedIndexChanged;
        public event EventHandler Opening;   // raised just before the list opens, to refresh the items
        bool hover;

        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        public Picker()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            BackColor = Ui.Back;
        }

        public int SelectedIndex
        {
            get { return index; }
            set { index = value; Invalidate(); }
        }

        public string SelectedText { get { return index >= 0 && index < Items.Count ? Items[index] : ""; } }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (Opening != null) Opening(this, EventArgs.Empty);
            if (Items.Count == 0) return;
            ContextMenuStrip m = new ContextMenuStrip();
            Ui.StyleMenu(m);
            m.ShowImageMargin = false;
            m.Font = Font;
            m.MinimumSize = new Size(Width, 0);
            for (int i = 0; i < Items.Count; i++)
            {
                int at = i;
                ToolStripMenuItem it = new ToolStripMenuItem(Items[i]);
                it.ForeColor = Ui.Text;
                it.Padding = new Padding(6, 6, 6, 6);
                it.Click += delegate
                {
                    index = at;
                    Invalidate();
                    if (Changed != null) Changed(this, EventArgs.Empty);
                    if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
                };
                m.Items.Add(it);
            }
            m.Show(this, new Point(0, Height + 2));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Back);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            using (GraphicsPath p = Renderer.Rounded(r, Height * 0.28f))
            {
                using (SolidBrush b = new SolidBrush(hover ? Ui.CardHover : Ui.Card)) g.FillPath(b, p);
                using (Pen pen = new Pen(Ui.Line)) g.DrawPath(pen, p);
            }
            string text = SelectedText.Length > 0 ? SelectedText : Placeholder;
            using (SolidBrush b = new SolidBrush(SelectedText.Length > 0 && Enabled ? Ui.Text : Ui.Muted))
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
            {
                sf.LineAlignment = StringAlignment.Center;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                g.DrawString(text, Font, b, new RectangleF(Height * 0.35f, 0, Width - Height * 1.2f, Height), sf);
            }
            float cx = Width - Height * 0.5f, cy = Height / 2f, a = Height * 0.12f;
            using (Pen pen = new Pen(Ui.Muted, 1.6f))
                g.DrawLines(pen, new PointF[] { new PointF(cx - a, cy - a / 2), new PointF(cx, cy + a / 2), new PointF(cx + a, cy - a / 2) });
        }
    }

    class PreviewPanel : Control
    {
        public Settings S;
        public float ScreenAspect = 16f / 9f;
        public int Corner = 0;   // rounded corner size; the corners are filled with the parent's color

        public PreviewPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (S == null) return;
            // Render at 2x and scale down so thin lines stay smooth.
            int w = Width * 2, h = Height * 2;
            StageLayout L;
            using (Bitmap bmp = Renderer.Render(w, h, S, S.LastAspect, "Phone", false, true, out L))
            {
                e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                e.Graphics.DrawImage(bmp, 0, 0, Width, Height);
            }
            if (Corner > 0)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath p = new GraphicsPath(FillMode.Alternate))
                {
                    p.AddRectangle(new Rectangle(-1, -1, Width + 2, Height + 2));
                    using (GraphicsPath r = Renderer.Rounded(new RectangleF(0, 0, Width, Height), Corner)) p.AddPath(r, false);
                    using (SolidBrush b = new SolidBrush(Parent != null ? Parent.BackColor : Ui.Back)) e.Graphics.FillPath(b, p);
                }
            }
        }
    }

    class LauncherForm : Form
    {
        Settings s = new Settings();
        float dpi = 1f;
        bool loading;
        StageForm stage;

        const int TitleH = 34;
        Panel host;
        TitleBar bar;
        Picker presetBox;
        Picker bgBox, frameBox, monitorBox;
        HexField simpleA, simpleB;
        Label simplePresetCaps;
        const int GroupH = 112;
        Panel androidPanel, iosPanel, slideIn, slideOut;
        Timer slide;
        int slideAt;
        Check simpleLShow, simpleLCard, simpleRShow, simpleRCard;
        FlatBtn simpleSave;
        DropTile leftTile, rightTile, bgTile;
        Panel simplePanel;
        Picker simpleSrc, simplePreset, simpleBg;
        DropTile simpleLogo, simpleYour, simpleBgTile;
        PreviewPanel simplePreview;
        LinkLabel simpleCheck;
        FlatBtn simpleLaunch, simpleCheckBtn;
        Picker winBox;
        Picker srcBox, shapeBox;
        Check hideTitleBox;
        Check awakeBox, reconnectBox, cutoutBox, recordBox;
        Picker touchBox;
        Picker posBox, bezelBox;
        TextField captionBox;
        LinkLabel checkLabel;
        FlatBtn checkBtn;
        Check fullBox, leftCardBox, rightCardBox, leftShowBox, rightShowBox;
        Slider logoBar, phoneBar;
        HexField colorA, colorB;
        FlatBtn launchBtn;
        TextField extraBox;
        Label scrcpyLabel, receiverLabel;
        PreviewPanel preview;

        int S(int v) { return (int)Math.Round(v * dpi); }

        Label AddLabel(string text, int x, int y, int w)
        {
            Label l = new Label();
            l.Text = text;
            l.ForeColor = Ui.Muted;
            l.SetBounds(S(x), S(y), S(w), S(18));
            host.Controls.Add(l);
            return l;
        }

        FlatBtn AddButton(string text, int x, int y, int w, int h, EventHandler click)
        {
            FlatBtn b = new FlatBtn();
            b.Text = text;
            b.SetBounds(S(x), S(y), S(w), S(h + 2));
            b.Click += click;
            host.Controls.Add(b);
            return b;
        }

        Picker AddPicker(int x, int y, int w, string[] items)
        {
            Picker c = new Picker();
            c.SetBounds(S(x), S(y), S(w), S(28));
            if (items != null) c.Items.AddRange(items);
            host.Controls.Add(c);
            return c;
        }

        Slider AddBar(int x, int y, int w, int min, int max)
        {
            Slider t = new Slider();
            t.Minimum = min;
            t.Maximum = max;
            t.SetBounds(S(x), S(y), S(w), S(28));
            host.Controls.Add(t);
            return t;
        }

        DropTile AddTile(string caption, int x, int y, int w, int h)
        {
            DropTile t = new DropTile();
            t.Caption = caption;
            t.Dark = true;
            t.SetBounds(S(x), S(y), S(w), S(h));
            host.Controls.Add(t);
            return t;
        }

        TextField AddText(int x, int y, int w)
        {
            TextField t = new TextField();
            t.SetBounds(S(x), S(y), S(w), S(28));
            host.Controls.Add(t);
            return t;
        }

        HexField AddHex(int x, int y, int w)
        {
            HexField f = new HexField();
            f.SetBounds(S(x), S(y), S(w), S(28));
            host.Controls.Add(f);
            return f;
        }

        // Borderless window with our own title bar; keep taskbar minimize and a drop shadow.
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= 0x20000 | 0x80000;
                cp.ClassStyle |= 0x20000;
                return cp;
            }
        }

        // Sizes the window around a content area of w x h.
        void SizeTo(int w, int h)
        {
            int t = S(TitleH);
            ClientSize = new Size(w + 2, h + t + 1);
            bar.SetBounds(1, 1, w, t - 1);
            host.SetBounds(1, t, w, h);
            PlaceGrip();
        }

        void PlaceGrip()
        {
            if (grip == null) return;
            int g = S(16);
            grip.SetBounds(ClientSize.Width - g, ClientSize.Height - g, g, g);
            grip.BringToFront();
        }

        // ----- resizing: drag the corner grip and the whole layout zooms with the window -----
        SizeGrip grip;
        Point gripStart;
        float gripScale, gripW, gripH, gripPending;
        Bitmap snap;          // picture of the launcher taken when a resize starts
        bool resizingUi;

        // While dragging only the window frame changes and the snapshot is stretched to fit: cheap and smooth.
        // The real layout is rescaled once, when the mouse is released.
        void GripBegin()
        {
            try
            {
                gripStart = Cursor.Position;
                gripScale = gripPending = dpi; gripW = ClientSize.Width; gripH = ClientSize.Height;
                if (snap != null) snap.Dispose();
                snap = new Bitmap(ClientSize.Width, ClientSize.Height);
                DrawToBitmap(snap, new Rectangle(0, 0, snap.Width, snap.Height));
                resizingUi = true;
                bar.Visible = false;
                host.Visible = false;
                Invalidate();
            }
            catch (Exception ex) { Program.Log("resize begin: " + ex.Message); resizingUi = false; bar.Visible = true; host.Visible = true; }
        }

        void GripDrag()
        {
            if (!resizingUi) return;
            try
            {
                Point p = Cursor.Position;
                float f = 1f + ((p.X - gripStart.X) / gripW + (p.Y - gripStart.Y) / gripH) / 2f;
                Rectangle work = Screen.FromControl(this).WorkingArea;
                float ns = Math.Max(0.6f, Math.Min(2.5f, gripScale * f));
                ns = Math.Min(ns, FitScale(ns, work));
                gripPending = ns;
                Size want = new Size((int)Math.Round(gripW * ns / gripScale), (int)Math.Round(gripH * ns / gripScale));
                if (want == ClientSize) return;
                ClientSize = want;
                PlaceGrip();
                Invalidate();
            }
            catch (Exception ex) { Program.Log("resize: " + ex.Message); }
        }

        void GripEnd()
        {
            if (!resizingUi) return;
            resizingUi = false;
            try
            {
                ApplyScale(gripPending);
                KeepOnScreen(Screen.FromControl(this).WorkingArea);
            }
            catch (Exception ex) { Program.Log("resize end: " + ex.Message); }
            bar.Visible = true;
            host.Visible = true;
            if (snap != null) { snap.Dispose(); snap = null; }
            PlaceGrip();
            Invalidate(true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (resizingUi && snap != null)
            {
                e.Graphics.InterpolationMode = InterpolationMode.Bilinear;
                e.Graphics.DrawImage(snap, 0, 0, ClientSize.Width, ClientSize.Height);
                return;
            }
            base.OnPaint(e);
        }

        // ----- moving between monitors with different scaling -----
        // The layout is absolute pixels computed from `dpi`. When Windows reports a new scaling
        // (WM_DPICHANGED), or the window would not fit its screen, every control and font is scaled by
        // the same ratio so nothing is cut off.

        static Font ScaledFont(Font f, float r, Dictionary<string, Font> made)
        {
            float size = Math.Max(4f, f.Size * r);
            string key = f.Name + "|" + size.ToString("0.00", CultureInfo.InvariantCulture) + "|" + (int)f.Style;
            Font n;
            if (!made.TryGetValue(key, out n)) { n = new Font(f.FontFamily, size, f.Style); made[key] = n; }
            return n;
        }

        void ScaleTree(Control parent, float r, Dictionary<string, Font> made)
        {
            foreach (Control c in parent.Controls)
            {
                c.SetBounds((int)Math.Round(c.Left * r), (int)Math.Round(c.Top * r), (int)Math.Round(c.Width * r), (int)Math.Round(c.Height * r));
                ScaleTree(c, r, made);                 // before our own font: children may inherit it
                c.Font = ScaledFont(c.Font, r, made);
            }
        }

        void ApplyScale(float ns)
        {
            float r = ns / dpi;
            if (Math.Abs(r - 1f) < 0.005f) return;
            Dictionary<string, Font> made = new Dictionary<string, Font>();
            SuspendLayout();
            try
            {
                ScaleTree(this, r, made);              // children first: they may inherit the form's font
                Font = ScaledFont(Font, r, made);
                dpi = ns;
                preview.Corner = S(12);
                if (simplePreview != null) simplePreview.Corner = S(12);
                SizeTo(host.Width, host.Height);
            }
            finally { ResumeLayout(true); }
            Invalidate(true);
        }

        public void TestScale(float absolute) { ApplyScale(absolute); }

        // The largest scale (up to `want`) at which the whole window fits a screen's usable area.
        float FitScale(float want, Rectangle work)
        {
            float unitW = (host.Width + 2) / dpi, unitH = (host.Height + S(TitleH) + 1) / dpi;
            float fit = Math.Min(0.96f * work.Width / unitW, 0.96f * work.Height / unitH);
            return Math.Max(0.6f, Math.Min(want, fit));
        }

        void KeepOnScreen(Rectangle work)
        {
            int x = Math.Max(work.Left, Math.Min(Left, work.Right - Width));
            int y = Math.Max(work.Top, Math.Min(Top, work.Bottom - Height));
            if (x != Left || y != Top) Location = new Point(x, y);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                Rectangle work = Screen.FromControl(this).WorkingArea;
                float fit = FitScale(dpi, work);
                if (fit < dpi - 0.005f)
                {
                    ApplyScale(fit);
                    Location = new Point(work.Left + (work.Width - Width) / 2, work.Top + (work.Height - Height) / 2);
                    KeepOnScreen(work);
                }
            }
            catch (Exception ex) { Program.Log("fit to screen: " + ex.Message); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02E0 && m.LParam != IntPtr.Zero)   // WM_DPICHANGED
            {
                try
                {
                    Native.RECT sr = (Native.RECT)Marshal.PtrToStructure(m.LParam, typeof(Native.RECT));
                    Rectangle sug = Rectangle.FromLTRB(sr.Left, sr.Top, sr.Right, sr.Bottom);
                    Rectangle work = Screen.FromRectangle(sug).WorkingArea;
                    float ns = (int)(m.WParam.ToInt64() & 0xFFFF) / 96f;
                    Program.Log("launcher: scaling now " + (int)(ns * 100) + "%");
                    ApplyScale(FitScale(ns, work));
                    Location = sug.Location;
                    KeepOnScreen(work);
                }
                catch (Exception ex) { Program.Log("dpi change: " + ex.Message); }
                return;
            }
            base.WndProc(ref m);
        }

        public LauncherForm()
        {
            Paths.Ensure();
            s.Load(Paths.SettingsFile);
            s.ScrcpyPath = FindScrcpy(s.ScrcpyPath);
            // The iPhone choice only appears when an AirPlay receiver (UxPlay) is installed or already running.
            string rx = FindReceiver();
            if (rx.Length > 0) s.ReceiverPath = rx;
            Program.ShowIphone = rx.Length > 0 || ReceiverRunning();
            if (!Program.ShowIphone) s.Source = 0;   // an old setting must not leave the launcher on a hidden choice

            Text = "DemoStage";
            Font = new Font("Segoe UI", 9f);
            using (Graphics g = CreateGraphics()) dpi = g.DpiX / 96f;
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Ui.Line;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            bar = new TitleBar();
            bar.Font = Font;
            bar.HelpClicked += delegate { HelpWindow.Show(this); };
            Controls.Add(bar);
            host = new Panel();
            host.BackColor = Ui.Back;
            host.ForeColor = Ui.Text;
            Controls.Add(host);
            grip = new SizeGrip();
            grip.Begin += delegate { GripBegin(); };
            grip.Drag += delegate { GripDrag(); };
            grip.End += delegate { GripEnd(); };
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            Controls.Add(grip);
            SizeTo(S(1000), S(716));

            // ----- left column: same order as the simple view (phone, logos, background, saved look) -----
            AddLabel("Phone", 16, 14, 330);
            srcBox = AddPicker(16, 34, 330, Program.ShowIphone ? new string[] { "Android", "iPhone / other app (Screen Mirroring)" } : new string[] { "Android" });

            AddLabel("Logos", 16, 74, 330);
            leftTile = AddTile("Your logo", 16, 94, 160, 128);
            rightTile = AddTile("Customer logo", 186, 94, 160, 128);
            leftShowBox = AddCheck("Show", 16, 228, 60);
            leftCardBox = AddCheck("White card", 78, 228, 98);
            rightShowBox = AddCheck("Show", 186, 228, 60);
            rightCardBox = AddCheck("White card", 248, 228, 98);

            AddLabel("Logo size", 16, 265, 96);
            logoBar = AddBar(112, 260, 234, 10, 100);

            AddLabel("Background", 16, 298, 330);
            bgBox = AddPicker(16, 318, 330, Renderer.OrderedThemeNames());
            // The row under it shows what the chosen background needs: hex colors, or the image tile.
            colorA = AddHex(16, 354, 160);
            colorB = AddHex(186, 354, 160);
            bgTile = AddTile("Background image", 16, 352, 330, 60);

            AddLabel("Phone frame", 16, 424, 160);
            frameBox = AddPicker(16, 444, 160, new string[] { "Black", "Graphite", "Silver", "White", "No frame" });
            AddLabel("Bezel", 186, 424, 160);
            bezelBox = AddPicker(186, 444, 160, new string[] { "Thin", "Standard", "Thick" });

            AddLabel("Phone size", 16, 487, 96);
            phoneBar = AddBar(112, 482, 234, 40, 98);

            AddLabel("Show on display", 16, 520, 330);
            monitorBox = AddPicker(16, 540, 330, null);

            AddLabel("Saved look", 16, 582, 330);
            presetBox = AddPicker(16, 602, 170, null);
            presetBox.Placeholder = "None saved yet";
            AddButton("Save as...", 192, 602, 82, 26, delegate { SavePreset(); });
            AddButton("Delete", 280, 602, 66, 26, delegate { DeletePreset(); });

            // ----- right column: preview, then what shows on stage, then per-phone options -----
            preview = new PreviewPanel();
            preview.S = s;
            preview.Corner = S(12);
            host.Controls.Add(preview);

            AddLabel("Caption under the phone", 362, 378, 300);
            captionBox = AddText(362, 398, 300);
            AddLabel("Phone position", 680, 378, 140);
            posBox = AddPicker(680, 398, 140, new string[] { "Left", "Center", "Right" });
            cutoutBox = AddCheck("Camera cutout", 836, 401, 148);

            // Options for the chosen phone type. Only one group shows; switching phones slides one shut and the other open.
            Label a1 = AddLabel("Android options", 362, 440, 300);
            awakeBox = AddCheck("Keep phone awake", 362, 460, 148);
            reconnectBox = AddCheck("Auto-reconnect", 512, 460, 122);
            recordBox = AddCheck("Record video", 636, 460, 114);
            touchBox = AddPicker(756, 457, 228, TouchNames);
            Label a2 = AddLabel("Extra scrcpy options", 362, 495, 130);
            extraBox = AddText(494, 490, 490);
            scrcpyLabel = AddLabel("", 362, 529, 486);
            scrcpyLabel.AutoEllipsis = true;
            FlatBtn locate = AddButton("Find scrcpy...", 854, 523, 130, 26, delegate { LocateScrcpy(); });
            androidPanel = MakeGroup(362, 440, 622, GroupH, a1, awakeBox, touchBox, reconnectBox, recordBox, a2, extraBox, scrcpyLabel, locate);

            Label i1 = AddLabel("iPhone / other app options", 362, 440, 300);
            winBox = AddPicker(362, 460, 300, null);
            winBox.Opening += delegate { FillWindows(); };
            shapeBox = AddPicker(680, 460, 140, new string[] { "iPhone upright", "iPhone sideways", "Match the window" });
            hideTitleBox = AddCheck("Crop its title bar", 836, 463, 148);
            Label i2 = AddLabel("On the iPhone: open Control Center, tap Screen Mirroring, pick uxplay-windows.", 362, 499, 622);
            receiverLabel = AddLabel("", 362, 529, 456);
            receiverLabel.AutoEllipsis = true;
            FlatBtn locRx = AddButton("Find uxplay-windows...", 824, 523, 160, 26, delegate { LocateReceiver(); });
            iosPanel = MakeGroup(362, 440, 622, GroupH, i1, winBox, shapeBox, hideTitleBox, i2, receiverLabel, locRx);

            slide = new Timer();
            slide.Interval = 15;
            slide.Tick += delegate { SlideStep(); };

            checkLabel = new LinkLabel();
            StyleStatus(checkLabel);
            checkLabel.Text = "Click Check phone before a call. On the stage, right-click the background for live controls; Ctrl+Alt+P blanks the phone, Ctrl+Alt+G saves a screenshot.";
            checkLabel.SetBounds(S(362), S(562), S(622), S(84));
            host.Controls.Add(checkLabel);

            // ----- bottom bar: same places as the simple view -----
            AddButton("Simple view", 16, 664, 122, 34, delegate { SetSimple(true); });
            checkBtn = AddButton("Check phone", 144, 664, 122, 34, delegate { RunCheck(); });
            fullBox = AddCheck("Start full screen (F11 switches)", 362, 672, 300);
            launchBtn = AddButton("Launch", 784, 656, 200, 44, delegate { Launch(); });
            launchBtn.Primary = true;
            launchBtn.Font = new Font("Segoe UI Semibold", 12.5f);

            fullBox.Checked = s.Fullscreen;
            srcBox.SelectedIndex = s.Source;
            shapeBox.SelectedIndex = s.Shape;
            hideTitleBox.Checked = s.HideTitle;
            fullBox.CheckedChanged += delegate { s.Fullscreen = fullBox.Checked; };

            foreach (Screen sc in Screen.AllScreens)
                monitorBox.Items.Add(DescribeScreen(sc));
            int mi = 0;
            for (int i = 0; i < Screen.AllScreens.Length; i++)
                if (Screen.AllScreens[i].DeviceName == s.Monitor) mi = i;
            monitorBox.SelectedIndex = mi;

            RefreshPresetList();
            SettingsToUi();

            leftTile.Changed += delegate { s.LeftLogo = leftTile.PathValue; Changed(); };
            rightTile.Changed += delegate { s.RightLogo = rightTile.PathValue; Changed(); };
            bgTile.Changed += delegate
            {
                s.BgImage = bgTile.PathValue;
                if (s.BgImage.Length > 0 && !loading) { s.BgMode = 2; SettingsToUi(); }
                Changed();
            };
            colorA.Changed += delegate { if (!loading) { s.ColorA = colorA.Value; simpleA.Value = s.ColorA; Changed(); } };
            colorB.Changed += delegate { if (!loading) { s.ColorB = colorB.Value; simpleB.Value = s.ColorB; Changed(); } };
            leftShowBox.CheckedChanged += delegate { s.LeftShow = leftShowBox.Checked; Changed(); };
            rightShowBox.CheckedChanged += delegate { s.RightShow = rightShowBox.Checked; Changed(); };
            leftCardBox.CheckedChanged += delegate { s.LeftCard = leftCardBox.Checked; Changed(); };
            rightCardBox.CheckedChanged += delegate { s.RightCard = rightCardBox.Checked; Changed(); };
            logoBar.ValueChanged += delegate { s.LogoScale = logoBar.Value; Changed(); };
            phoneBar.ValueChanged += delegate { s.PhoneScale = phoneBar.Value; Changed(); };
            bgBox.SelectedIndexChanged += delegate { if (!loading && bgBox.SelectedIndex >= 0) { s.BgMode = Renderer.ThemeOrder[bgBox.SelectedIndex]; SettingsToUi(); Changed(); } };
            frameBox.SelectedIndexChanged += delegate { s.Frame = frameBox.SelectedIndex; Changed(); };
            monitorBox.SelectedIndexChanged += delegate { LayoutPreview(); };
            presetBox.SelectedIndexChanged += delegate { if (!loading && presetBox.SelectedIndex >= 0) LoadPreset(presetBox.SelectedText); };
            srcBox.SelectedIndexChanged += delegate { if (!loading) { s.Source = srcBox.SelectedIndex; SourceChanged(); } };
            winBox.SelectedIndexChanged += delegate
            {
                if (loading) return;
                s.WindowTitle = winBox.SelectedIndex <= 0 ? "" : winBox.SelectedText;
            };
            shapeBox.SelectedIndexChanged += delegate { if (!loading) { s.Shape = shapeBox.SelectedIndex; SourceChanged(); } };
            hideTitleBox.CheckedChanged += delegate { if (!loading) s.HideTitle = hideTitleBox.Checked; };
            captionBox.TextChanged += delegate { if (!loading) { s.Caption = captionBox.Text; Changed(); } };
            posBox.SelectedIndexChanged += delegate { if (!loading) { s.PhonePos = posBox.SelectedIndex; Changed(); } };
            bezelBox.SelectedIndexChanged += delegate { if (!loading) { s.Bezel = bezelBox.SelectedIndex; Changed(); } };
            cutoutBox.CheckedChanged += delegate { if (!loading) { s.Cutout = cutoutBox.Checked; Changed(); } };
            awakeBox.CheckedChanged += delegate { if (!loading) s.StayAwake = awakeBox.Checked; };
            touchBox.SelectedIndexChanged += delegate { if (!loading) s.Touches = touchBox.SelectedIndex; };
            reconnectBox.CheckedChanged += delegate { if (!loading) s.AutoReconnect = reconnectBox.Checked; };
            recordBox.CheckedChanged += delegate { if (!loading) s.Record = recordBox.Checked; };

            BuildSimple();
            RefreshPresetList();
            LayoutPreview();
            SettingsToUi();
            SetSimple(s.Simple);
            ShowDependencies();
        }

        // The short view: pick the phone, drop the customer logo, pick a background, launch.
        // Everything else keeps its saved value.
        void BuildSimple()
        {
            simplePanel = new Panel();
            simplePanel.SetBounds(0, 0, S(780), S(634));
            simplePanel.BackColor = Ui.Back;
            host.Controls.Add(simplePanel);
            simplePanel.BringToFront();
            Font body = new Font("Segoe UI", 9.5f);
            Font small = new Font("Segoe UI Semibold", 7.5f);

            Label title = new Label();
            title.Text = "DemoStage";
            title.Font = new Font("Segoe UI Semibold", 17f);
            title.ForeColor = Ui.Text;
            title.SetBounds(S(22), S(16), S(250), S(38));
            simplePanel.Controls.Add(title);

            simplePanel.Controls.Add(Caps("PHONE", 24, 66, small));
            simpleSrc = new Picker();
            simpleSrc.Font = body;
            simpleSrc.Items.AddRange(Program.ShowIphone ? new string[] { "Android", "iPhone / other app (Screen Mirroring)" } : new string[] { "Android" });
            simpleSrc.SetBounds(S(24), S(84), S(250), S(36));
            simplePanel.Controls.Add(simpleSrc);

            simplePanel.Controls.Add(Caps("CUSTOMER LOGO", 24, 134, small));
            simpleLogo = new DropTile();
            simpleLogo.Dark = true;
            simpleLogo.Font = body;
            simpleLogo.Caption = "Customer logo";
            simpleLogo.SetBounds(S(24), S(152), S(250), S(64));
            simplePanel.Controls.Add(simpleLogo);

            simpleRShow = SimpleCheck("Show", 24, 222, 70, body);
            simpleRCard = SimpleCheck("White card behind it", 100, 222, 174, body);
            simpleRShow.CheckedChanged += delegate { if (!loading) { s.RightShow = simpleRShow.Checked; SettingsToUi(); } };
            simpleRCard.CheckedChanged += delegate { if (!loading) { s.RightCard = simpleRCard.Checked; SettingsToUi(); } };

            simplePanel.Controls.Add(Caps("YOUR LOGO", 24, 256, small));
            simpleYour = new DropTile();
            simpleYour.Dark = true;
            simpleYour.Font = body;
            simpleYour.Caption = "Your logo";
            simpleYour.SetBounds(S(24), S(274), S(250), S(64));
            simplePanel.Controls.Add(simpleYour);

            simpleLShow = SimpleCheck("Show", 24, 344, 70, body);
            simpleLCard = SimpleCheck("White card behind it", 100, 344, 174, body);
            simpleLShow.CheckedChanged += delegate { if (!loading) { s.LeftShow = simpleLShow.Checked; SettingsToUi(); } };
            simpleLCard.CheckedChanged += delegate { if (!loading) { s.LeftCard = simpleLCard.Checked; SettingsToUi(); } };
            simpleYour.Changed += delegate
            {
                if (loading) return;
                s.LeftLogo = simpleYour.PathValue;
                if (s.LeftLogo.Length > 0)
                {
                    s.LeftShow = true;
                    s.LeftCard = !Images.IsLight(s.LeftLogo);   // pale logos go straight on the background
                }
                SettingsToUi();
            };

            simplePanel.Controls.Add(Caps("BACKGROUND", 24, 378, small));
            simpleBg = new Picker();
            simpleBg.Font = body;
            simpleBg.SetBounds(S(24), S(396), S(250), S(36));
            simplePanel.Controls.Add(simpleBg);

            simpleA = new HexField();
            simpleA.Font = body;
            simpleA.SetBounds(S(24), S(440), S(122), S(34));
            simplePanel.Controls.Add(simpleA);
            simpleB = new HexField();
            simpleB.Font = body;
            simpleB.SetBounds(S(152), S(440), S(122), S(34));
            simplePanel.Controls.Add(simpleB);
            simpleBgTile = new DropTile();
            simpleBgTile.Dark = true;
            simpleBgTile.Font = body;
            simpleBgTile.Caption = "Background image";
            simpleBgTile.SetBounds(S(24), S(440), S(250), S(56));
            simplePanel.Controls.Add(simpleBgTile);
            simpleBgTile.Changed += delegate { if (!loading) { s.BgImage = simpleBgTile.PathValue; SettingsToUi(); } };
            simpleA.Changed += delegate { if (!loading) { s.ColorA = simpleA.Value; colorA.Value = s.ColorA; Changed(); } };
            simpleB.Changed += delegate { if (!loading) { s.ColorB = simpleB.Value; colorB.Value = s.ColorB; Changed(); } };

            simplePresetCaps = Caps("SAVED LOOK", 24, 320, small);
            simplePanel.Controls.Add(simplePresetCaps);
            simplePreset = new Picker();
            simplePreset.Font = body;
            simplePreset.Placeholder = "None saved yet";
            simplePreset.SetBounds(S(24), S(338), S(176), S(36));
            simplePanel.Controls.Add(simplePreset);
            simpleSave = new FlatBtn();
            simpleSave.Text = "Save";
            simpleSave.Font = body;
            simpleSave.SetBounds(S(206), S(338), S(68), S(36));
            simpleSave.Click += delegate { SavePreset(); };
            simplePanel.Controls.Add(simpleSave);

            FlatBtn more = new FlatBtn();
            more.Text = "More options";
            more.Font = body;
            more.SetBounds(S(24), S(576), S(122), S(36));
            more.Click += delegate { SetSimple(false); };
            simplePanel.Controls.Add(more);

            simpleCheckBtn = new FlatBtn();
            simpleCheckBtn.Text = "Check phone";
            simpleCheckBtn.Font = body;
            simpleCheckBtn.SetBounds(S(152), S(576), S(122), S(36));
            simpleCheckBtn.Click += delegate { RunCheck(); };
            simplePanel.Controls.Add(simpleCheckBtn);

            simplePreview = new PreviewPanel();
            simplePreview.S = s;
            simplePreview.Corner = S(12);
            simplePreview.SetBounds(S(300), S(24), S(456), S(256));
            simplePanel.Controls.Add(simplePreview);

            simpleCheck = new LinkLabel();
            StyleStatus(simpleCheck);
            simpleCheck.Text = "Click Check phone before a call to confirm everything is connected.";
            simpleCheck.Font = body;
            simpleCheck.ForeColor = Ui.Muted;
            simpleCheck.SetBounds(S(300), S(292), S(456), S(104));
            simplePanel.Controls.Add(simpleCheck);

            simpleLaunch = new FlatBtn();
            simpleLaunch.Primary = true;
            simpleLaunch.Text = "Launch";
            simpleLaunch.Font = new Font("Segoe UI Semibold", 12.5f);
            simpleLaunch.SetBounds(S(556), S(568), S(200), S(46));
            simpleLaunch.Click += delegate { Launch(); };
            simplePanel.Controls.Add(simpleLaunch);

            simpleSrc.Changed += delegate { if (!loading) { s.Source = simpleSrc.SelectedIndex; SettingsToUi(); } };
            simpleLogo.Changed += delegate
            {
                if (loading) return;
                s.RightLogo = simpleLogo.PathValue;
                if (s.RightLogo.Length > 0)
                {
                    s.RightShow = true;
                    s.RightCard = !Images.IsLight(s.RightLogo);   // pale logos go straight on the background
                }
                SettingsToUi();
            };
            simpleBg.Changed += delegate
            {
                if (loading || simpleBg.SelectedIndex < 0 || simpleBg.SelectedIndex >= simpleBgModes.Count) return;
                s.BgMode = simpleBgModes[simpleBg.SelectedIndex];
                SettingsToUi();
            };
            simplePreset.Changed += delegate
            {
                if (loading || simplePreset.SelectedIndex < 0) return;
                LoadPreset(simplePreset.SelectedText);
            };
        }

        List<int> simpleBgModes = new List<int>();

        // Shows the hex color boxes or the image tile only for the backgrounds that use them, and closes the gap otherwise.
        void LayoutSimple()
        {
            bool a = s.BgMode == 0 || s.BgMode == 1, b = s.BgMode == 1;
            simpleA.Visible = a;
            simpleB.Visible = b;
            simpleBgTile.Visible = s.BgMode == 2;
            int shift = a ? 44 : s.BgMode == 2 ? 64 : 0;
            simplePresetCaps.Top = S(446 + shift);
            simplePreset.Top = S(464 + shift);
            simpleSave.Top = S(464 + shift);
        }

        // Fills the simple view's background list.
        void FillSimpleBackgrounds()
        {
            simpleBg.Items.Clear();
            simpleBgModes.Clear();
            foreach (int i in Renderer.ThemeOrder)
            {
                simpleBg.Items.Add(i == 9 ? "Customer color" : Renderer.ThemeNames[i]);
                simpleBgModes.Add(i);
            }
            simpleBg.SelectedIndex = simpleBgModes.IndexOf(s.BgMode);
        }

        Check SimpleCheck(string text, int x, int y, int w, Font f)
        {
            Check c = new Check();
            c.Text = text;
            c.Font = f;
            c.SetBounds(S(x), S(y), S(w), S(24));
            simplePanel.Controls.Add(c);
            return c;
        }

        Label Caps(string text, int x, int y, Font f)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = f;
            l.ForeColor = Ui.Muted;
            l.SetBounds(S(x), S(y), S(250), S(16));
            return l;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Ui.RoundCorners(Handle);
        }

        Label MakeLabel(string text, int x, int y, int w)
        {
            Label l = new Label();
            l.Text = text;
            l.SetBounds(S(x), S(y), S(w), S(18));
            return l;
        }

        void SetSimple(bool on)
        {
            s.Simple = on;
            simplePanel.Visible = on;
            if (on) SizeTo(S(780), S(634)); else SizeTo(S(1000), S(716));
            if (on) simplePanel.BringToFront();
        }

        public static readonly string[] TouchNames = new string[] { "Touches: hidden", "Touches: small dots", "Touches: big rings" };

        public const string MissingScrcpy = "FIX   scrcpy was not found. DemoStage needs it to show an Android phone.\r\n1. Download the Windows zip from https://github.com/Genymobile/scrcpy/releases\r\n2. Unzip it next to DemoStage.exe, or anywhere on your PATH.\r\n3. Start DemoStage again, or open More options and click Find scrcpy.";
        const string MissingUxPlay = "Click Check phone before a call.\r\niPhone mirroring is off because UxPlay was not found (optional). To add it, install uxplay-windows from https://github.com/leapbtw/uxplay-windows/releases and start DemoStage again.";

        bool HaveScrcpy { get { return s.ScrcpyPath.Length > 0 && File.Exists(s.ScrcpyPath); } }

        // Says at startup what is missing and where to get it. scrcpy is required; UxPlay only adds the iPhone choice.
        void ShowDependencies()
        {
            if (!HaveScrcpy) ShowCheck(MissingScrcpy, false);
            else if (!Program.ShowIphone) ShowCheck(MissingUxPlay, null);
        }

        // The status lines can carry download links, so they are link labels with the links switched off by default.
        static void StyleStatus(LinkLabel l)
        {
            l.LinkArea = new LinkArea(0, 0);
            l.LinkColor = Ui.Accent;
            l.ActiveLinkColor = Ui.AccentHover;
            l.VisitedLinkColor = Ui.Accent;
            l.LinkBehavior = LinkBehavior.HoverUnderline;
            l.ForeColor = Ui.Muted;
            l.LinkClicked += delegate(object o, LinkLabelLinkClickedEventArgs e)
            {
                try { Process.Start(e.Link.LinkData as string); } catch { }
            };
        }

        // Sets a status line and turns every https address in it into a link.
        static void SetStatus(LinkLabel l, string text, Color c)
        {
            l.Links.Clear();
            l.Text = text;
            l.ForeColor = c;
            int at = 0;
            while ((at = text.IndexOf("https://", at, StringComparison.Ordinal)) >= 0)
            {
                int end = at;
                while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
                l.Links.Add(at, end - at, text.Substring(at, end - at));
                at = end;
            }
        }

        void ShowCheck(string text, bool? ok)
        {
            Color c = ok == null ? Ui.Muted : ok.Value ? Ui.Good : Ui.Bad;
            SetStatus(checkLabel, text, c);
            SetStatus(simpleCheck, text, c);
        }

        // True if an AirPlay receiver is running. Also remembers where uxplay-windows lives so we can start it next time.
        bool ReceiverRunning()
        {
            bool running = false;
            try
            {
                foreach (Process p in Process.GetProcesses())
                {
                    string n = "";
                    try { n = p.ProcessName.ToLowerInvariant(); } catch { }
                    bool ux = n.IndexOf("uxplay") >= 0;
                    if (!ux && n.IndexOf("airserver") < 0 && n.IndexOf("reflector") < 0 && n.IndexOf("airplay") < 0) continue;
                    running = true;
                    if (ux && n.IndexOf("beacon") < 0)
                    {
                        try
                        {
                            string path = p.MainModule.FileName;
                            if (n == "uxplay-windows" || s.ReceiverPath.Length == 0) s.ReceiverPath = path;
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return running;
        }

        static readonly string[] ReceiverNames = new string[] { "uxplay-windows.exe", "uxplay.exe" };

        // First match for a receiver exe in a folder, or in a folder below it whose name contains "uxplay" (two levels).
        static string ReceiverIn(string root)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return "";
            foreach (string name in ReceiverNames)
            {
                string direct = Path.Combine(root, name);
                if (File.Exists(direct)) return direct;
            }
            string[] subs;
            try { subs = Directory.GetDirectories(root); } catch { return ""; }
            foreach (string sub in subs)
            {
                if (Path.GetFileName(sub).ToLowerInvariant().IndexOf("uxplay") < 0) continue;
                foreach (string name in ReceiverNames)
                {
                    string hit = Path.Combine(sub, name);
                    if (File.Exists(hit)) return hit;
                    try
                    {
                        foreach (string deeper in Directory.GetDirectories(sub))
                        {
                            hit = Path.Combine(deeper, name);
                            if (File.Exists(hit)) return hit;
                        }
                    }
                    catch { }
                }
            }
            return "";
        }

        // Looks for UxPlay: inside this app's folder, then PATH, then where it was last seen, then the usual install folders.
        string FindReceiver()
        {
            try
            {
                string hit = ReceiverIn(AppDomain.CurrentDomain.BaseDirectory);
                if (hit.Length > 0) return hit;
                string env = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (string part in env.Split(Path.PathSeparator))
                {
                    if (part.Trim().Length == 0) continue;
                    foreach (string name in ReceiverNames)
                    {
                        try
                        {
                            string p = Path.Combine(part.Trim(), name);
                            if (File.Exists(p)) return p;
                        }
                        catch { }
                    }
                }
                if (s.ReceiverPath.Length > 0 && File.Exists(s.ReceiverPath)) return s.ReceiverPath;
                List<string> roots = new List<string>();
                roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
                roots.Add(Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? "");
                roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));
                roots.Add(Path.GetPathRoot(Environment.SystemDirectory) ?? "");
                roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
                foreach (string root in roots)
                {
                    hit = ReceiverIn(root);
                    if (hit.Length > 0) return hit;
                }
            }
            catch { }
            return "";
        }

        // Makes sure the AirPlay receiver is running, starting it if we know where it is.
        // Returns 0 = already running, 1 = just started it, 2 = could not find it.
        int EnsureReceiver()
        {
            if (ReceiverRunning()) return 0;
            string path = FindReceiver();
            if (path.Length == 0) return 2;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(path);
                psi.WorkingDirectory = Path.GetDirectoryName(path);
                psi.UseShellExecute = true;
                Process.Start(psi);
                s.ReceiverPath = path;
                Program.Log("receiver: started " + path);
                return 1;
            }
            catch (Exception ex)
            {
                Program.Log("receiver: could not start " + path + ": " + ex.Message);
                return 2;
            }
        }

        void LocateReceiver()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Choose uxplay-windows.exe (inside the uxplay-windows folder you downloaded)";
                d.Filter = "uxplay-windows.exe|uxplay-windows.exe|Programs|*.exe";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                s.ReceiverPath = d.FileName;
                SettingsToUi();
                ShowCheck("AirPlay app set to " + d.FileName + "\r\nClick Check phone.", null);
            }
        }

        Check AddCheck(string text, int x, int y, int w)
        {
            Check c = new Check();
            c.Text = text;
            c.SetBounds(S(x), S(y), S(w), S(22));
            host.Controls.Add(c);
            return c;
        }

        // Moves controls into a panel placed at (x, y), keeping them where they were on screen.
        Panel MakeGroup(int x, int y, int w, int h, params Control[] items)
        {
            Panel p = new Panel();
            p.BackColor = Ui.Back;
            p.SetBounds(S(x), S(y), S(w), S(h));
            host.Controls.Add(p);
            foreach (Control c in items)
            {
                Point at = c.Location;
                host.Controls.Remove(c);
                c.Location = new Point(at.X - p.Left, at.Y - p.Top);
                p.Controls.Add(c);
            }
            return p;
        }

        // Shows the option group for the chosen phone type. With animate, the old group slides shut as the new one opens.
        void ShowGroup(bool iphone, bool animate)
        {
            Panel inP = iphone ? iosPanel : androidPanel, outP = iphone ? androidPanel : iosPanel;
            int top = S(440), full = S(GroupH);
            if (slide.Enabled) slide.Stop();
            if (!animate || !Visible || !outP.Visible)
            {
                outP.Visible = false;
                inP.SetBounds(inP.Left, top, inP.Width, full);
                inP.Visible = true;
                return;
            }
            slideIn = inP;
            slideOut = outP;
            slideAt = 0;
            inP.SetBounds(inP.Left, top + full, inP.Width, 0);
            inP.Visible = true;
            slide.Start();
        }

        void SlideStep()
        {
            const int steps = 12;
            slideAt++;
            double t = Math.Min(1.0, slideAt / (double)steps);
            double eased = 1 - Math.Pow(1 - t, 3);
            int top = S(440), full = S(GroupH);
            int outH = (int)Math.Round(full * (1 - eased));
            slideOut.Height = outH;
            slideIn.SetBounds(slideIn.Left, top + outH, slideIn.Width, full - outH);
            if (t >= 1.0)
            {
                slide.Stop();
                slideOut.Visible = false;
                slideOut.SetBounds(slideOut.Left, top, slideOut.Width, full);
                slideIn.SetBounds(slideIn.Left, top, slideIn.Width, full);
            }
        }

        // Lists the open app windows, with "find AirPlay automatically" first.
        void FillWindows()
        {
            bool was = loading;
            loading = true;
            winBox.Items.Clear();
            winBox.Items.Add("Find the AirPlay window automatically");
            try { foreach (string t in Native.WindowTitles()) winBox.Items.Add(t); } catch { }
            string want = s.WindowTitle.Trim();
            if (want.Length == 0) winBox.SelectedIndex = 0;
            else
            {
                if (!winBox.Items.Contains(want)) winBox.Items.Add(want);
                winBox.SelectedIndex = winBox.Items.IndexOf(want);
            }
            loading = was;
        }

        // Enables the controls that apply to the chosen source and keeps the preview's phone shape in step.
        void SourceChanged()
        {
            bool other = s.Source == 1;
            ShowGroup(other, !loading);
            if (other && s.Shape == 0) s.LastAspect = 9f / 19.5f;
            if (other && s.Shape == 1) s.LastAspect = 19.5f / 9f;
            FillWindows();
            if (preview != null) preview.Invalidate();
            if (simplePreview != null) simplePreview.Invalidate();
        }

        void RunCheck()
        {
            if (s.Source == 1)
            {
                string full = "";
                IntPtr h = IntPtr.Zero;
                try { h = Native.FindByTitle(s.MirrorTitle, out full); } catch { }
                if (h != IntPtr.Zero)
                {
                    ReceiverRunning();
                    SettingsToUi();
                    ShowCheck("OK    iPhone is mirroring (" + full + ").\r\nReady to launch.", true);
                }
                else
                {
                    int r = EnsureReceiver();
                    SettingsToUi();
                    if (r == 2)
                    {
                        ShowCheck("FIX   The AirPlay receiver (uxplay-windows) is not running and I could not find it.\r\n1. Start uxplay-windows yourself once, then click Check phone. DemoStage will remember where it is.\r\n2. Or open More options and click Find uxplay-windows.\r\nNot installed yet? Click Help at the top for setup steps.", false);
                        return;
                    }
                    if (r == 1)
                    {
                        ShowCheck("OK    Started the AirPlay receiver for you.\r\nNow on the iPhone:\r\n1. Make sure it is on the same Wi-Fi as this PC.\r\n2. Swipe down from the top-right corner.\r\n3. Tap Screen Mirroring and pick uxplay-windows.\r\nThen click Check phone again, or just Launch.", null);
                        return;
                    }
                    ShowCheck("FIX   The receiver is running, but the iPhone is not mirroring yet.\r\n1. Put the iPhone on the same Wi-Fi as this PC.\r\n2. Swipe down from the top-right corner of the iPhone.\r\n3. Tap Screen Mirroring and pick uxplay-windows.\r\n4. Click Check phone again.", false);
                }
                return;
            }
            checkBtn.Enabled = false;
            simpleCheckBtn.Enabled = false;
            ShowCheck("Checking...", null);
            string path = s.ScrcpyPath;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                string report;
                bool ok;
                try { ok = Preflight.Check(path, out report); }
                catch (Exception ex) { ok = false; report = "FIX   " + ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        ShowCheck(report, ok);
                        checkBtn.Enabled = true;
                        simpleCheckBtn.Enabled = true;
                    });
                }
                catch { }
            });
        }

        static string DescribeScreen(Screen sc)
        {
            int n = Array.IndexOf(Screen.AllScreens, sc) + 1;
            return "Display " + n + "  (" + sc.Bounds.Width + " x " + sc.Bounds.Height + ")" + (sc.Primary ? "  main" : "");
        }

        Screen SelectedScreen()
        {
            Screen[] all = Screen.AllScreens;
            int i = monitorBox.SelectedIndex;
            if (i < 0 || i >= all.Length) return Screen.PrimaryScreen;
            return all[i];
        }

        void LayoutPreview()
        {
            Rectangle b = SelectedScreen().Bounds;
            float aspect = b.Height > 0 ? (float)b.Width / b.Height : 16f / 9f;
            int w = 622, h = (int)(w / aspect);
            if (h > 350) { h = 350; w = (int)(h * aspect); }
            preview.SetBounds(S(362 + (622 - w) / 2), S(16), S(w), S(h));
            preview.Invalidate();
        }

        static Color Contrast(Color c)
        {
            return (c.R * 299 + c.G * 587 + c.B * 114) / 1000 > 140 ? Color.Black : Color.White;
        }

        void SettingsToUi()
        {
            loading = true;
            leftTile.PathValue = s.LeftLogo;
            rightTile.PathValue = s.RightLogo;
            bgTile.PathValue = s.BgImage;
            leftShowBox.Checked = s.LeftShow;
            rightShowBox.Checked = s.RightShow;
            leftCardBox.Checked = s.LeftCard;
            rightCardBox.Checked = s.RightCard;
            logoBar.Value = Math.Max(logoBar.Minimum, Math.Min(logoBar.Maximum, s.LogoScale));
            phoneBar.Value = Math.Max(phoneBar.Minimum, Math.Min(phoneBar.Maximum, s.PhoneScale));
            bgBox.SelectedIndex = Array.IndexOf(Renderer.ThemeOrder, s.BgMode);
            frameBox.SelectedIndex = s.Frame;
            extraBox.Text = s.ExtraArgs;
            captionBox.Text = s.Caption;
            posBox.SelectedIndex = s.PhonePos;
            bezelBox.SelectedIndex = s.Bezel;
            cutoutBox.Checked = s.Cutout;
            awakeBox.Checked = s.StayAwake;
            touchBox.SelectedIndex = s.Touches;
            reconnectBox.Checked = s.AutoReconnect;
            recordBox.Checked = s.Record;
            fullBox.Checked = s.Fullscreen;
            if (simplePanel != null)
            {
                simpleSrc.SelectedIndex = s.Source;
                FillSimpleBackgrounds();
                simpleA.Value = s.ColorA;
                simpleB.Value = s.ColorB;
                simpleLShow.Checked = s.LeftShow;
                simpleLCard.Checked = s.LeftCard;
                simpleRShow.Checked = s.RightShow;
                simpleRCard.Checked = s.RightCard;
                simpleYour.PathValue = s.LeftLogo;
                simpleYour.Invalidate();
                simpleBgTile.PathValue = s.BgImage;
                simpleBgTile.Invalidate();
                LayoutSimple();
                simpleLogo.PathValue = s.RightLogo;
                simpleLogo.Invalidate();
                simplePreview.Invalidate();
            }
            colorA.Value = s.ColorA;
            colorB.Value = s.ColorB;
            colorA.Visible = s.BgMode < 2;
            colorB.Visible = s.BgMode == 1;
            bgTile.Visible = s.BgMode == 2;
            scrcpyLabel.Text = s.ScrcpyPath.Length > 0
                ? "scrcpy app: " + s.ScrcpyPath
                : "scrcpy not found. Download it, then click Find scrcpy and choose scrcpy.exe.";
            receiverLabel.Text = s.ReceiverPath.Length > 0 && File.Exists(s.ReceiverPath)
                ? "AirPlay app: " + s.ReceiverPath
                : "AirPlay app not found yet. Click Find uxplay-windows and choose the .exe.";
            leftTile.Invalidate();
            rightTile.Invalidate();
            bgTile.Invalidate();
            loading = false;
            SourceChanged();
        }

        void Changed()
        {
            if (loading) return;
            if (simplePreview != null) simplePreview.Invalidate();
            preview.Invalidate();
        }

        // ---- presets ----

        static string SafeName(string name)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in name.Trim())
                sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
            return sb.ToString();
        }

        void RefreshPresetList()
        {
            bool was = loading;
            loading = true;
            List<string> names = new List<string>();
            try
            {
                string[] files = Directory.GetFiles(Paths.Presets, "*.ini");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (string f in files) names.Add(Path.GetFileNameWithoutExtension(f));
            }
            catch { }
            int at = -1;
            for (int i = 0; i < names.Count; i++)
                if (string.Equals(names[i], s.LastPreset, StringComparison.OrdinalIgnoreCase)) at = i;
            Picker[] both = new Picker[] { presetBox, simplePreset };
            foreach (Picker pk in both)
            {
                if (pk == null) continue;
                pk.Items.Clear();
                pk.Items.AddRange(names);
                pk.Placeholder = names.Count > 0 ? "Choose a saved look" : "None saved yet";
                pk.SelectedIndex = at;
            }
            loading = was;
        }

        // Saves the current look under a name you type (overwrites if the name exists).
        void SavePreset()
        {
            string typed = Prompt.Ask(this, "Save this look", "Name it, for example the customer name", s.LastPreset);
            if (typed == null) return;
            string name = SafeName(typed);
            if (name.Length == 0) return;
            s.Save(Path.Combine(Paths.Presets, name + ".ini"), true);
            s.LastPreset = name;
            RefreshPresetList();
        }

        void LoadPreset(string name)
        {
            string file = Path.Combine(Paths.Presets, SafeName(name) + ".ini");
            if (!File.Exists(file)) return;
            s.Load(file);
            s.LastPreset = name;
            SettingsToUi();
            RefreshPresetList();
        }

        void DeletePreset()
        {
            string name = SafeName(presetBox.SelectedText);
            string file = Path.Combine(Paths.Presets, name + ".ini");
            if (name.Length == 0 || !File.Exists(file))
            {
                MessageBox.Show(this, "Pick a saved look first, then click Delete.", "DemoStage", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(this, "Delete the saved look \"" + name + "\"?", "DemoStage", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try { File.Delete(file); } catch { }
            s.LastPreset = "";
            RefreshPresetList();
        }

        // ---- scrcpy ----

        static string FindScrcpy(string saved)
        {
            try
            {
                // A copy inside the app folder wins, then PATH, then a file chosen earlier with Find scrcpy.
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                string p = Path.Combine(dir, "scrcpy.exe");
                if (File.Exists(p)) return p;
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    p = Path.Combine(sub, "scrcpy.exe");
                    if (File.Exists(p)) return p;
                }
                string env = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (string part in env.Split(Path.PathSeparator))
                {
                    if (part.Trim().Length == 0) continue;
                    try
                    {
                        p = Path.Combine(part.Trim(), "scrcpy.exe");
                        if (File.Exists(p)) return p;
                    }
                    catch { }
                }
                if (!string.IsNullOrEmpty(saved) && File.Exists(saved)) return saved;
            }
            catch { }
            return "";
        }

        void LocateScrcpy()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Choose scrcpy.exe (inside the scrcpy folder you downloaded)";
                d.Filter = "scrcpy.exe|scrcpy.exe|Programs|*.exe";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                s.ScrcpyPath = d.FileName;
                SettingsToUi();
            }
        }

        void Persist()
        {
            s.ExtraArgs = extraBox.Text.Trim();
            s.Monitor = SelectedScreen().DeviceName;
            s.Save(Paths.SettingsFile, false);
        }

        void Launch()
        {
            if (stage != null) return;
            if (s.Source == 1) EnsureReceiver();   // start the AirPlay receiver if it is not already running
            if (s.Source == 0 && !HaveScrcpy)
            {
                s.ScrcpyPath = FindScrcpy(s.ScrcpyPath);   // it may have been installed since the launcher opened
                SettingsToUi();
                if (!HaveScrcpy) { ShowCheck(MissingScrcpy, false); return; }
            }
            Persist();
            stage = new StageForm(s, SelectedScreen());
            stage.Icon = Icon;
            stage.FormClosed += delegate
            {
                stage = null;
                s.Save(Paths.SettingsFile, false);
                SettingsToUi();
                Show();
                Activate();
                preview.Invalidate();
            };
            Hide();
            stage.Show();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            Persist();
            base.OnFormClosing(e);
        }
    }

    // The fullscreen backdrop. Owns and positions the scrcpy window.
    class StageForm : Form
    {
        Settings s;
        Process proc;
        IntPtr phone = IntPtr.Zero;
        float aspect;
        StageLayout layout;
        Bitmap cache;
        string status = "";
        string title;
        Timer timer;
        Rectangle target;
        int reapply;
        DateTime started;
        bool slowNoted;
        string serial = "";
        List<string> log = new List<string>();
        Screen home;
        bool full;
        bool blank;
        HoleForm hole;
        DateTime lastExit = DateTime.MinValue;
        string recordFile = "";
        ContextMenuStrip menu;
        bool adopted;                 // phone is another app's window we borrowed (not scrcpy)
        IntPtr origOwner;
        Native.RECT origRect;
        bool tied;                    // borrowed window is owned by the stage (falls back to false if the app objects)
        int heals;                    // times we had to un-minimize the borrowed window
        MaskForm mask;                // covers a borrowed window's title bar and borders
        bool regionLogged;
        bool f11Hot;
        int regionTries;
        bool wasFull;
        int refreshTicks;
        DateTime lastUnfull = DateTime.MinValue;
        Rectangle expected;           // where the phone window's outer edge should be
        TapLayer taps;                // big touch marks over the phone screen
        TouchFeed feed;               // the phone's touch screen, read over adb
        Timer tapTimer;
        bool mouseDown, mouseWas;     // a mouse press that started on the phone picture
        bool launchedDots;            // scrcpy was started with --show-touches (it puts the setting back itself)
        int dotsBefore = -1;          // the phone's own show_touches value before we changed it live; -1 if we did not
        bool dotsAsked;
        int cropW, cropH;             // title bar and border size hidden by cropping a borrowed window

        public StageForm(Settings settings, Screen screen)
        {
            s = settings;
            aspect = s.LastAspect;
            title = "DemoStagePhone" + Process.GetCurrentProcess().Id;
            Text = "DemoStage";
            home = screen;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(480, 360);
            SetFullscreen(s.Fullscreen);
            BackColor = Color.Black;
            KeyPreview = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);

            menu = new ContextMenuStrip();
            Ui.StyleMenu(menu);
            menu.Opening += delegate { BuildMenu(); };
            BuildMenu();
            ContextMenuStrip = menu;

            timer = new Timer();
            timer.Interval = 250;
            timer.Tick += delegate { Tick(); };

            tapTimer = new Timer();
            tapTimer.Interval = 15;
            tapTimer.Tick += delegate { try { TickTaps(); } catch (Exception ex) { tapTimer.Stop(); Program.Log("ERROR in taps " + ex); } };
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            StartPhone();
            timer.Start();
        }

        ToolStripMenuItem Item(string text, bool check, EventHandler click) { return Item(text, "", check, click); }

        ToolStripMenuItem Item(string text, string shortcut, bool check, EventHandler click)
        {
            ToolStripMenuItem it = new ToolStripMenuItem(text, null, click);
            it.Checked = check;
            it.ForeColor = Ui.Text;
            it.Padding = new Padding(2, 5, 2, 5);
            if (shortcut.Length > 0) it.ShortcutKeyDisplayString = shortcut;
            return it;
        }

        // Rebuilt each time it opens so the check marks match the current look.
        void BuildMenu()
        {
            menu.Items.Clear();
            menu.Items.Add(Item("Blank the phone", "Ctrl+Alt+P", blank, delegate { SetBlank(!blank); }));
            menu.Items.Add(Item("Save screenshot", "Ctrl+Alt+G", false, delegate { ScreenshotSoon(); }));
            menu.Items.Add("-");

            ToolStripMenuItem bg = new ToolStripMenuItem("Background");
            bg.ForeColor = Ui.Text;
            bg.Padding = new Padding(2, 5, 2, 5);
            Ui.StyleMenu(bg.DropDown);
            foreach (int i in Renderer.ThemeOrder)
            {
                int mode = i;
                if (mode == 2 && s.BgImage.Length == 0) continue;
                bg.DropDownItems.Add(Item(Renderer.ThemeNames[i], s.BgMode == mode, delegate { s.BgMode = mode; Relook(); }));
            }
            menu.Items.Add(bg);

            ToolStripMenuItem pos = new ToolStripMenuItem("Phone position");
            pos.ForeColor = Ui.Text;
            pos.Padding = new Padding(2, 5, 2, 5);
            Ui.StyleMenu(pos.DropDown);
            string[] names = new string[] { "Left", "Center", "Right" };
            for (int i = 0; i < 3; i++)
            {
                int v = i;
                pos.DropDownItems.Add(Item(names[i], s.PhonePos == v, delegate { s.PhonePos = v; Relook(); }));
            }
            menu.Items.Add(pos);

            menu.Items.Add(Item("Show your logo", s.LeftShow, delegate { s.LeftShow = !s.LeftShow; Relook(); }));
            menu.Items.Add(Item("Show customer logo", s.RightShow, delegate { s.RightShow = !s.RightShow; Relook(); }));
            menu.Items.Add(Item("Caption...", false, delegate { EditCaption(); }));
            if (s.Source == 0)
            {
                ToolStripMenuItem tm = new ToolStripMenuItem("Touches");
                tm.ForeColor = Ui.Text;
                tm.Padding = new Padding(2, 5, 2, 5);
                Ui.StyleMenu(tm.DropDown);
                string[] tn = new string[] { "Hidden", "Small dots (Android's own)", "Big rings" };
                for (int i = 0; i < 3; i++)
                {
                    int v = i;
                    tm.DropDownItems.Add(Item(tn[i], s.Touches == v, delegate { SetTouches(v); }));
                }
                menu.Items.Add(tm);
            }
            menu.Items.Add("-");
            menu.Items.Add(Item("Reconnect phone", "F5", false, delegate { StartPhone(); }));
            menu.Items.Add(Item("Full screen", "F11", full, delegate { SetFullscreen(!full); }));
            menu.Items.Add(Item("Minimize", false, delegate { WindowState = FormWindowState.Minimized; }));
            menu.Items.Add("-");
            menu.Items.Add(Item("Back to launcher", false, delegate { Close(); }));
        }

        // Redraws the stage after a live change and moves the phone to match.
        void Relook()
        {
            reapply = 0;
            Rebuild();
            ApplyPhone();
        }

        void EditCaption()
        {
            string t = Prompt.Ask(this, "Caption", "Text shown under the phone (leave empty for none)", s.Caption);
            if (t == null) return;
            s.Caption = t;
            Relook();
        }

        void SetBlank(bool on)
        {
            blank = on;
            Rebuild();
            if (phone != IntPtr.Zero)
            {
                if (on) Native.ShowWindow(phone, Native.SW_HIDE);
                else if (WindowState != FormWindowState.Minimized)
                {
                    Native.ShowWindow(phone, Native.SW_SHOWNA);
                    reapply = 0;
                }
            }
            ApplyPhone();
        }

        void ScreenshotSoon()
        {
            // Wait a moment so the right-click menu is gone before capturing.
            Timer t = new Timer();
            t.Interval = 350;
            t.Tick += delegate { t.Stop(); t.Dispose(); Screenshot(); };
            t.Start();
        }

        void Screenshot()
        {
            try
            {
                Rectangle r = RectangleToScreen(ClientRectangle);
                if (r.Width < 10 || r.Height < 10) return;
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "DemoStage");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "stage-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                using (Bitmap b = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                    b.Save(file, ImageFormat.Png);
                }
                Text = "DemoStage   (screenshot saved to Pictures\\DemoStage)";
            }
            catch { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Program.StageOpen = true;
            try
            {
                Ui.DarkTitleBar(Handle, true);
                // Not B or S: screen annotation tools commonly take Ctrl+Alt+B and Ctrl+Alt+S.
                LogHotKey(1, Keys.P, "Ctrl+Alt+P blank phone");
                LogHotKey(2, Keys.G, "Ctrl+Alt+G screenshot");
            }
            catch (Exception ex) { Program.Log("hotkeys: " + ex.Message); }
        }

        // Registers Ctrl+Alt+key and logs the outcome. Never shows a dialog: the screen may be shared.
        void LogHotKey(int id, Keys key, string what)
        {
            bool ok = Native.RegisterHotKey(Handle, id, 0x0001 | 0x0002, (uint)key);
            if (ok) Program.Log("hotkey ok: " + what);
            else Program.Log("hotkey FAILED (another app owns it): " + what + " win32 error " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            try { Native.UnregisterHotKey(Handle, 1); Native.UnregisterHotKey(Handle, 2); Native.UnregisterHotKey(Handle, 3); Native.UnregisterHotKey(Handle, 4); Native.UnregisterHotKey(Handle, 5); } catch { }
            f11Hot = false;
            Program.StageOpen = false;
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == 1) SetBlank(!blank);
                if (id == 2) Screenshot();
                if (id >= 3 && id <= 5) SetFullscreen(!full);
                return;
            }
            base.WndProc(ref m);
        }

        // Shows, moves or hides the mask over a borrowed window.
        void PlaceMask()
        {
            try
            {
                bool want = adopted && s.HideTitle && phone != IntPtr.Zero && !blank && cache != null
                    && WindowState != FormWindowState.Minimized;
                if (mask != null && (mask.IsDisposed || !mask.IsHandleCreated))
                {
                    // The mask is owned by the borrowed window, so it goes away with it. Make a new one.
                    try { mask.Dispose(); } catch { }
                    mask = null;
                }
                if (!want)
                {
                    if (mask != null)
                    {
                        Native.SetOwner(mask.Handle, IntPtr.Zero);
                        if (mask.Visible) mask.Hide();
                    }
                    return;
                }
                Point origin = PointToScreen(Point.Empty);
                // Cover the whole borrowed window plus a small margin, but stay inside the stage.
                Rectangle outer = Rectangle.Inflate(new Rectangle(expected.X - origin.X, expected.Y - origin.Y, expected.Width, expected.Height), 2, 2);
                outer.Intersect(new Rectangle(0, 0, cache.Width, cache.Height));
                if (outer.Width < 4 || outer.Height < 4) return;
                Bitmap piece = cache.Clone(outer, cache.PixelFormat);
                Rectangle hole = new Rectangle(layout.Screen.X - outer.X, layout.Screen.Y - outer.Y, layout.Screen.Width, layout.Screen.Height);
                if (mask == null) mask = new MaskForm();
                mask.Place(new Rectangle(origin.X + outer.X, origin.Y + outer.Y, outer.Width, outer.Height), piece, hole, layout.Radius);
                if (!mask.Visible) mask.Show();
                Native.SetOwner(mask.Handle, phone);
                Native.SetWindowPos(mask.Handle, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }
            catch (Exception ex) { Program.Log("mask: " + ex.Message); }
        }

        void PlaceHole()
        {
            PlaceMask();
            try
            {
                bool want = phone != IntPtr.Zero && !blank && !layout.Hole.IsEmpty && WindowState != FormWindowState.Minimized;
                if (!want)
                {
                    if (hole != null && !hole.IsDisposed && hole.IsHandleCreated)
                    {
                        Native.SetOwner(hole.Handle, IntPtr.Zero);
                        if (hole.Visible) hole.Hide();
                    }
                    return;
                }
                if (hole != null && (hole.IsDisposed || !hole.IsHandleCreated))
                {
                    // The dot is owned by the phone window, so it is destroyed with it. Make a new one.
                    try { hole.Dispose(); } catch { }
                    hole = null;
                }
                if (hole == null) hole = new HoleForm();
                Point origin = PointToScreen(Point.Empty);
                hole.Place(new Rectangle(origin.X + layout.Hole.X, origin.Y + layout.Hole.Y, layout.Hole.Width, layout.Hole.Height));
                if (!hole.Visible) hole.Show();
                Native.SetOwner(hole.Handle, phone);
                Native.SetWindowPos(hole.Handle, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }
            catch { }
            finally { UpdateTaps(); }
        }

        // ---- touches ----

        // Switches how touches show, live. Android's dots are a phone setting, changed over adb;
        // big rings are drawn by DemoStage over the phone picture.
        void SetTouches(int v)
        {
            int was = s.Touches;
            s.Touches = v;
            if (s.Source == 0 && proc != null && (was == 1) != (v == 1)) SetDots(v == 1);
            UpdateTaps();
        }

        string AdbPrefix { get { return serial.Length > 0 ? "-s " + serial + " " : ""; } }

        void SetDots(bool on)
        {
            string adb = Preflight.AdbPath(s.ScrcpyPath), pre = AdbPrefix;
            // Remember the phone's own value once, so it can be put back when the stage is done with the phone.
            // Not needed when scrcpy turned the dots on: it puts the value back itself when it closes.
            bool remember = !launchedDots && !dotsAsked;
            if (remember) dotsAsked = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                if (remember)
                {
                    string cur = TouchFeed.Capture(adb, pre + "shell settings get system show_touches", 6000);
                    int b;
                    dotsBefore = cur != null && int.TryParse(cur.Trim(), out b) ? b : 0;
                }
                TouchFeed.Capture(adb, pre + "shell settings put system show_touches " + (on ? "1" : "0"), 6000);
            });
        }

        // Puts back the phone's dots setting if it was changed live. sync: wait for it (closing).
        void RestoreDots(bool sync)
        {
            int before = dotsBefore;
            bool asked = dotsAsked;
            dotsBefore = -1;
            dotsAsked = false;
            if (!asked || s.Source != 0) return;
            string adb = Preflight.AdbPath(s.ScrcpyPath), pre = AdbPrefix;
            System.Threading.WaitCallback put = delegate { TouchFeed.Capture(adb, pre + "shell settings put system show_touches " + Math.Max(0, before), 6000); };
            if (sync) put(null);
            else System.Threading.ThreadPool.QueueUserWorkItem(put);
        }

        // Starts or stops reading the phone's touch screen, and shows, moves or hides the layer the rings are drawn on.
        void UpdateTaps()
        {
            try
            {
                bool read = s.Touches == 2 && s.Source == 0 && proc != null;
                bool show = read && phone != IntPtr.Zero && !blank && WindowState != FormWindowState.Minimized && target.Width > 8 && target.Height > 8;
                if (read && feed == null)
                {
                    feed = new TouchFeed(Preflight.AdbPath(s.ScrcpyPath), serial);
                    feed.Start();
                }
                if (!read && feed != null) { feed.Stop(); feed = null; }
                if (taps != null && (taps.IsDisposed || !taps.IsHandleCreated))
                {
                    // The layer is owned by the phone window, so it goes away with it. Make a new one.
                    try { taps.Dispose(); } catch { }
                    taps = null;
                }
                if (!show)
                {
                    mouseDown = false;
                    if (taps != null)
                    {
                        taps.Clear();
                        Native.SetOwner(taps.Handle, IntPtr.Zero);
                        if (taps.Visible) taps.Hide();
                    }
                    if (feed == null) tapTimer.Stop();
                    else if (!tapTimer.Enabled) tapTimer.Start();   // keeps the queue empty while hidden
                    return;
                }
                if (taps == null) taps = new TapLayer();
                if (!taps.Visible) taps.Show();
                taps.Place(target, layout.Radius);
                Native.SetOwner(taps.Handle, phone);
                Native.SetWindowPos(taps.Handle, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                if (!tapTimer.Enabled) tapTimer.Start();
            }
            catch (Exception ex) { Program.Log("taps: " + ex.Message); }
        }

        void TickTaps()
        {
            bool shown = taps != null && !taps.IsDisposed && taps.IsHandleCreated && taps.Visible;
            if (feed != null)
            {
                List<TouchFeed.Touch> got = feed.Take();
                if (got != null && shown)
                {
                    // The touch panel reports positions as if the phone were upright. Turn them to match the screen.
                    // If the phone's answer is out of date (the picture just rotated), go by the picture's shape.
                    int o = feed.Orientation;
                    bool wide = aspect > 1f;
                    if (wide != (feed.PanelLandscape ^ ((o & 1) == 1))) o = wide != feed.PanelLandscape ? 1 : 0;
                    foreach (TouchFeed.Touch t in got)
                    {
                        float x, y;
                        switch (o)
                        {
                            case 1: x = t.Y; y = 1f - t.X; break;
                            case 2: x = 1f - t.X; y = 1f - t.Y; break;
                            case 3: x = 1f - t.Y; y = t.X; break;
                            default: x = t.X; y = t.Y; break;
                        }
                        taps.Touch(t.Slot, x, y, t.Down);
                    }
                }
            }
            if (!shown) return;

            // Mouse clicks on the phone picture: scrcpy passes them to the phone, but its touch screen never sees them.
            int vk = Native.GetSystemMetrics(23) != 0 ? 2 : 1;   // SM_SWAPBUTTON: left-handed mouse
            bool pressed = (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
            Native.POINT c;
            if (!Native.GetCursorPos(out c)) return;
            float mx = (c.X - target.X) / (float)target.Width, my = (c.Y - target.Y) / (float)target.Height;
            if (pressed && !mouseWas && target.Contains(c.X, c.Y) && Native.WindowFromPoint(c) == phone) mouseDown = true;
            mouseWas = pressed;
            if (!mouseDown) return;
            taps.Touch(-1, Math.Max(0f, Math.Min(1f, mx)), Math.Max(0f, Math.Min(1f, my)), pressed);
            if (!pressed) mouseDown = false;
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (cache == null) e.Graphics.Clear(Color.Black);
            else if (cache.Width == ClientSize.Width && cache.Height == ClientSize.Height) e.Graphics.DrawImageUnscaled(cache, 0, 0);
            else e.Graphics.DrawImage(cache, 0, 0, ClientSize.Width, ClientSize.Height);   // mid-drag: stretch the old picture
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F5) StartPhone();
            if (e.KeyCode == Keys.F11) SetFullscreen(!full);
            if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; if (full) SetFullscreen(false); return; }   // never closes the stage
            base.OnKeyDown(e);
        }

        // Windowed: a normal title bar you can drag, resize, minimize and close.
        // Full screen: borderless, covering the whole display.
        void SetFullscreen(bool on)
        {
            full = on;
            s.Fullscreen = on;
            Screen sc = IsHandleCreated ? Screen.FromControl(this) : home;
            if (on)
            {
                WindowState = FormWindowState.Normal;
                FormBorderStyle = FormBorderStyle.None;
                Bounds = sc.Bounds;
            }
            else
            {
                Rectangle w = sc.WorkingArea;
                WindowState = FormWindowState.Normal;
                FormBorderStyle = FormBorderStyle.Sizable;
                Bounds = new Rectangle(w.X + w.Width / 10, w.Y + w.Height / 10, w.Width * 8 / 10, w.Height * 8 / 10);
                WindowState = FormWindowState.Maximized;
            }
            if (IsHandleCreated)
            {
                if (phone != IntPtr.Zero) Native.SetOwner(phone, Handle);
                reapply = 0;
                Rebuild();
                ApplyPhone();
            }
        }

        void UpdateTarget()
        {
            Point origin = PointToScreen(Point.Empty);
            target = new Rectangle(origin.X + layout.Screen.X, origin.Y + layout.Screen.Y, layout.Screen.Width, layout.Screen.Height);
        }

        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            if (!IsHandleCreated || WindowState == FormWindowState.Minimized || cache == null) return;
            UpdateTarget();
            reapply = 0;
            ApplyPhone();
        }

        void Rebuild()
        {
            Size c = ClientSize;
            if (c.Width < 10 || c.Height < 10) return;
            Bitmap old = cache;
            cache = Renderer.Render(c.Width, c.Height, s, aspect, status, blank, false, out layout);
            if (old != null) old.Dispose();
            UpdateTarget();
            Invalidate();
        }

        void SetStatus(string text)
        {
            status = text;
            Rebuild();
        }

        void StartPhone() { StartPhone(false); }

        // quiet: keep whatever message is showing (used by auto-reconnect so the error stays readable).
        int startGen;

        void StartPhone(bool quiet)
        {
            // The old scrcpy is stopped off the UI thread; the new one starts once it is gone.
            // A newer request (or closing the stage) cancels a launch that is still waiting.
            int gen = ++startGen;
            lastExit = DateTime.MinValue;
            StopPhone(false, delegate { if (gen == startGen && !IsDisposed) LaunchPhone(quiet); });
        }

        void LaunchPhone(bool quiet)
        {
            lock (log) log.Clear();
            slowNoted = quiet;
            started = DateTime.Now;
            if (s.Source == 1)
            {
                // Nothing to start: Tick looks for the other app's window and borrows it.
                lastExit = DateTime.MinValue;
                SetStatus(WaitingText());
                return;
            }
            if (!quiet) SetStatus("Connecting to phone...");

            string args = "--pause-on-exit=false --window-title=" + title + " --window-borderless"
                + " --window-x=" + target.X + " --window-y=" + target.Y + " --window-height=" + target.Height;
            if (serial.Length > 0) args += " --serial=" + serial;
            if (s.StayAwake) args += " --stay-awake";
            launchedDots = s.Touches == 1;
            if (launchedDots) args += " --show-touches";
            recordFile = "";
            if (s.Record)
            {
                try
                {
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "DemoStage");
                    Directory.CreateDirectory(dir);
                    recordFile = Path.Combine(dir, "demo-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".mp4");
                    args += " --record=\"" + recordFile + "\"";
                }
                catch { recordFile = ""; }
            }
            if (s.ExtraArgs.Trim().Length > 0) args += " " + s.ExtraArgs.Trim();

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = s.ScrcpyPath;
                psi.Arguments = args;
                psi.WorkingDirectory = Path.GetDirectoryName(s.ScrcpyPath);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.RedirectStandardInput = true;
                Process p = new Process();
                p.StartInfo = psi;
                p.OutputDataReceived += OnOutput;
                p.ErrorDataReceived += OnOutput;
                p.Start();
                Native.KillWithMe(p);   // scrcpy must not outlive Demo Stage
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                try { p.StandardInput.Close(); } catch { }
                proc = p;
            }
            catch (Exception ex)
            {
                proc = null;
                SetStatus("Could not start scrcpy.\n\n" + ex.Message);
            }
        }

        string WaitingText()
        {
            return "Waiting for the iPhone.\n\nOn the iPhone: swipe down from the top-right corner, tap Screen Mirroring, and pick uxplay-windows.\n\nThe PC needs uxplay-windows running, on the same Wi-Fi as the phone.";
        }

        // Borrows another app's window: ties it to the stage and fits its content area in the frame.
        // The window's own styles are left alone; its title bar and borders are cropped out of view.
        void AdoptWindow(IntPtr h)
        {
            origOwner = Native.GetLong(h, Native.GWL_OWNER);
            if (Native.IsIconic(h) || Native.IsZoomed(h)) Native.ShowWindow(h, Native.SW_RESTORE);
            Native.GetWindowRect(h, out origRect);
            Program.Log("adopt: style=0x" + Native.GetLong(h, Native.GWL_STYLE).ToInt64().ToString("X") + " rect=" + origRect.Left + "," + origRect.Top + "," + origRect.Right + "," + origRect.Bottom);
            heals = 0;
            regionLogged = false;
            tied = true;
            Native.SetOwner(h, Handle);
            phone = h;
            adopted = true;
            if (s.Shape == 0) aspect = 9f / 19.5f;
            else if (s.Shape == 1) aspect = 19.5f / 9f;
            else
            {
                Size c = ContentSize(h);
                if (c.Width > 0 && c.Height > 0) aspect = (float)c.Width / c.Height;
            }
            s.LastAspect = aspect;
            reapply = 0;
            SetStatus("");
            ApplyPhone();
            if (blank) Native.ShowWindow(phone, Native.SW_HIDE);
        }

        // Size of a window's content area (without title bar and borders).
        Size ContentSize(IntPtr h)
        {
            Native.RECT c;
            if (Native.GetClientRect(h, out c)) return new Size(c.Right - c.Left, c.Bottom - c.Top);
            return Size.Empty;
        }

        // Gives a borrowed window back the way it was. The other app keeps running.
        void ReleaseWindow(IntPtr h)
        {
            adopted = false;
            try
            {
                if (h == IntPtr.Zero || !Native.IsWindow(h)) return;
                Native.SetWindowRgn(h, IntPtr.Zero, true);
                if (tied) Native.SetOwner(h, origOwner);
                Native.ShowWindow(h, Native.SW_SHOWNA);
                Native.SetWindowPos(h, IntPtr.Zero, origRect.Left, origRect.Top, origRect.Right - origRect.Left, origRect.Bottom - origRect.Top,
                    Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            }
            catch { }
            tied = false;
        }

        void TickAdopt()
        {
            if (WindowState == FormWindowState.Minimized) return;
            if (phone == IntPtr.Zero)
            {
                string full;
                IntPtr h = Native.FindByTitle(s.MirrorTitle, out full);
                if (h != IntPtr.Zero) AdoptWindow(h);
                return;
            }
            if (!Native.IsWindow(phone))
            {
                // The other app closed its window (mirroring stopped). Wait for it to come back.
                phone = IntPtr.Zero;
                adopted = false;
                tied = false;
                PlaceHole();
                SetStatus(WaitingText());
                return;
            }
            if (blank) return;

            if (Native.IsIconic(phone))
            {
                // Something minimized the borrowed window. Bring it back, and stop tying it to the stage
                // in case that is what the other app objects to.
                heals++;
                Program.Log("adopt: window was minimized, heal " + heals + (tied ? ", untying" : ""));
                if (heals > 6) return;
                if (tied) { Native.SetOwner(phone, origOwner); tied = false; }
                Native.ShowWindow(phone, Native.SW_RESTORE);
                reapply = 0;
                ApplyPhone();
                return;
            }
            // Keep the mask above the phone (clicking the phone can lift it over the mask).
            if (mask != null && !mask.IsDisposed && mask.IsHandleCreated && mask.Visible)
            {
                IntPtr fg = Native.GetForegroundWindow();
                if (fg == phone || fg == Handle)
                    Native.SetWindowPos(mask.Handle, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }
            // When not tied, keep the phone above the stage ourselves.
            if (!tied && Native.GetForegroundWindow() == Handle)
                Native.SetWindowPos(phone, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);

            Native.RECT r;
            if (!Native.GetWindowRect(phone, out r)) return;
            int w = r.Right - r.Left, hh = r.Bottom - r.Top;
            if (w <= 0 || hh <= 0) return;
            if (s.Shape == 2)
            {
                int cw = w - cropW, ch = hh - cropH;
                if (cw > 0 && ch > 0)
                {
                    float a = (float)cw / ch;
                    if (Math.Abs(a - aspect) / aspect > 0.03f)
                    {
                        aspect = a;
                        s.LastAspect = a;
                        reapply = 0;
                        Rebuild();
                        ApplyPhone();
                        return;
                    }
                }
            }
            if (r.Left != expected.X || r.Top != expected.Y || w != expected.Width || hh != expected.Height)
            {
                if (reapply < 8) { reapply++; ApplyPhone(); }
            }
            else reapply = 0;
        }

        void OnOutput(object sender, DataReceivedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Data)) return;
            lock (log)
            {
                log.Add(e.Data.Trim());
                if (log.Count > 40) log.RemoveAt(0);
            }
        }

        string ErrorText()
        {
            StringBuilder sb = new StringBuilder("Phone not connected.\n\nPlug it in, then right-click the background and choose Reconnect phone.");
            lock (log)
            {
                List<string> errs = new List<string>();
                foreach (string l in log)
                    if (l.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase) || l.StartsWith("adb", StringComparison.OrdinalIgnoreCase)) errs.Add(l);
                int from = Math.Max(0, errs.Count - 3);
                if (errs.Count > 0) sb.Append("\n");
                for (int i = from; i < errs.Count; i++) sb.Append("\n" + errs[i]);
            }
            return sb.ToString();
        }

        string FirstOfMultiple()
        {
            lock (log)
            {
                bool multiple = false;
                foreach (string l in log)
                {
                    if (l.IndexOf("Multiple (", StringComparison.OrdinalIgnoreCase) >= 0) { multiple = true; continue; }
                    int i = l.IndexOf("-->");
                    if (!multiple || i < 0) continue;
                    string[] parts = l.Substring(i + 3).Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2 && parts[0].StartsWith("(")) return parts[1];
                }
            }
            return "";
        }

        string LogTail()
        {
            StringBuilder sb = new StringBuilder();
            lock (log)
            {
                int from = Math.Max(0, log.Count - 4);
                if (log.Count > 0) sb.Append("\n");
                for (int i = from; i < log.Count; i++) sb.Append("\n" + log[i]);
            }
            return sb.ToString();
        }

        IntPtr FindPhoneWindow()
        {
            if (proc == null) return IntPtr.Zero;
            IntPtr found = IntPtr.Zero;
            StringBuilder sb = new StringBuilder(256);
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h)) return true;
                sb.Length = 0;
                Native.GetWindowText(h, sb, sb.Capacity);
                if (sb.ToString() != title) return true;
                // Only the window of the scrcpy we started, not one that is still closing.
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                try { if (pid != (uint)proc.Id) return true; } catch { return true; }
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        void ApplyPhone()
        {
            if (phone == IntPtr.Zero) { PlaceHole(); return; }
            int d = layout.Radius * 2;
            if (adopted && s.HideTitle)
            {
                // Work out how much of the window is title bar and border, then size and place the window
                // so only its content shows through a cut-out the size of the phone screen.
                int offL = 0, offT = 0;
                cropW = 0; cropH = 0;
                Native.RECT wr, cr;
                Native.POINT o = new Native.POINT();
                if (Native.GetWindowRect(phone, out wr) && Native.GetClientRect(phone, out cr) && Native.ClientToScreen(phone, ref o))
                {
                    offL = Math.Max(0, o.X - wr.Left);
                    offT = Math.Max(0, o.Y - wr.Top);
                    cropW = Math.Max(0, (wr.Right - wr.Left) - (cr.Right - cr.Left));
                    cropH = Math.Max(0, (wr.Bottom - wr.Top) - (cr.Bottom - cr.Top));
                }
                expected = new Rectangle(target.X - offL, target.Y - offT, target.Width + cropW, target.Height + cropH);
                Native.SetWindowPos(phone, IntPtr.Zero, expected.X, expected.Y, expected.Width, expected.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                IntPtr rgn = Native.CreateRoundRectRgn(offL, offT, offL + target.Width + 1, offT + target.Height + 1, d, d);
                int ok = rgn != IntPtr.Zero ? Native.SetWindowRgn(phone, rgn, true) : -1;
                if (!regionLogged)
                {
                    regionLogged = true;
                    Program.Log("adopt: crop off=" + offL + "," + offT + " extra=" + cropW + "," + cropH + " region=" + ok + " expected=" + expected);
                }
                PlaceHole();
                return;
            }
            cropW = 0; cropH = 0;
            expected = target;
            Native.SetWindowPos(phone, IntPtr.Zero, target.X, target.Y, target.Width, target.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            // Moving the stage does not change the phone's size, so the rounded outline stays as it is.
            if (d > 0 && !(rgnPhone == phone && rgnSize == target.Size && rgnRadius == d))
            {
                IntPtr rgn = Native.CreateRoundRectRgn(0, 0, target.Width + 1, target.Height + 1, d, d);
                if (rgn != IntPtr.Zero && Native.SetWindowRgn(phone, rgn, true) != 0)
                {
                    rgnPhone = phone; rgnSize = target.Size; rgnRadius = d;
                }
            }
            PlaceHole();
        }

        IntPtr rgnPhone = IntPtr.Zero;   // which window, size and radius the current outline was made for
        Size rgnSize;
        int rgnRadius;

        // The mirror apps have their own F11 (scrcpy goes full screen by itself). While the phone
        // picture has the keyboard, take F11 so it switches the stage instead. Released as soon as
        // another app is in front, so F11 keeps working in browsers and slides.
        void GuardF11()
        {
            bool want = false;
            try { want = phone != IntPtr.Zero && IsHandleCreated && Native.GetForegroundWindow() == phone; } catch { }
            if (want == f11Hot) return;
            try
            {
                if (want)
                {
                    f11Hot = Native.RegisterHotKey(Handle, 3, 0, (uint)Keys.F11);
                    Native.RegisterHotKey(Handle, 4, 0x0001, (uint)Keys.F);   // Alt+F, scrcpy's other full screen key
                    Native.RegisterHotKey(Handle, 5, 0x0008, (uint)Keys.F);   // Win+F, same
                }
                else
                {
                    Native.UnregisterHotKey(Handle, 3); Native.UnregisterHotKey(Handle, 4); Native.UnregisterHotKey(Handle, 5);
                    f11Hot = false;
                }
            }
            catch { f11Hot = false; }
        }

        // Take the keys the moment the phone picture gets the keyboard, not on the next timer tick.
        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            try { if (IsHandleCreated) BeginInvoke((MethodInvoker)delegate { GuardF11(); }); } catch { }
        }

        // After the mirror app has been full screen, Windows can keep showing it with square corners
        // even though the rounded outline is still set. Clear the outline and set it again.
        void RefreshRegion()
        {
            try
            {
                rgnPhone = IntPtr.Zero;   // force ApplyPhone to set the outline again
                Native.SetWindowRgn(phone, IntPtr.Zero, true);
                Native.SetWindowPos(phone, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | 0x20);
                ApplyPhone();
            }
            catch { }
        }

        // True when the mirror window has made itself full screen (covers its whole display).
        bool PhoneFillsDisplay(Native.RECT r)
        {
            try
            {
                Rectangle b = Screen.FromHandle(phone).Bounds;
                return r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom;
            }
            catch { return false; }
        }

        // True when the mirror window still has the rounded outline we gave it.
        bool RegionOk()
        {
            if (layout.Radius <= 0) return true;
            IntPtr tmp = Native.CreateRectRgn(0, 0, 0, 0);
            if (tmp == IntPtr.Zero) return true;
            try
            {
                if (Native.GetWindowRgn(phone, tmp) == 0) return false;
                Native.RECT box;
                Native.GetRgnBox(tmp, out box);
                return Math.Abs((box.Right - box.Left) - target.Width) <= 2 && Math.Abs((box.Bottom - box.Top) - target.Height) <= 2;
            }
            catch { return true; }
            finally { Native.DeleteObject(tmp); }
        }

        string lastTickFault = "";

        // The timer never lets an exception out: a fault here would otherwise repeat four times a second.
        void Tick()
        {
            try { TickCore(); lastTickFault = ""; }
            catch (Exception ex)
            {
                string key = ex.GetType().Name + ": " + ex.Message;
                if (key == lastTickFault) return;   // same fault again: already logged and shown
                lastTickFault = key;
                Program.Log("ERROR in stage tick " + ex);
                try { SetStatus("Something went wrong with the phone window.\n\nRight-click the background and choose Reconnect phone."); } catch { }
            }
        }

        void TickCore()
        {
            GuardF11();
            if (s.Source == 1) { TickAdopt(); return; }
            if (proc == null)
            {
                // scrcpy is not running: try again every few seconds if asked to.
                if (s.AutoReconnect && lastExit != DateTime.MinValue && (DateTime.Now - lastExit).TotalSeconds > 3
                    && WindowState != FormWindowState.Minimized)
                {
                    lastExit = DateTime.MinValue;
                    StartPhone(true);
                }
                return;
            }
            bool exited;
            try { exited = proc.HasExited; } catch { exited = true; }
            if (exited)
            {
                try { proc.Dispose(); } catch { }
                proc = null;
                phone = IntPtr.Zero;
                string pick = serial.Length == 0 ? FirstOfMultiple() : "";
                if (pick.Length > 0)
                {
                    // The same phone can be listed twice (for example twice over Wi-Fi). Pick the first.
                    serial = pick;
                    StartPhone();
                    return;
                }
                lastExit = DateTime.Now;
                PlaceHole();
                SetStatus(ErrorText());
                return;
            }
            if (WindowState == FormWindowState.Minimized) return;

            if (phone == IntPtr.Zero)
            {
                IntPtr h = FindPhoneWindow();
                if (h == IntPtr.Zero)
                {
                    if (!slowNoted && (DateTime.Now - started).TotalSeconds > 12)
                    {
                        slowNoted = true;
                        SetStatus("Still waiting for the phone.\n\nCheck the connection, unlock the phone, and allow USB debugging if it asks." + LogTail());
                    }
                    return;
                }
                phone = h;
                Native.SetOwner(phone, Handle);
                Native.RECT r0;
                if (Native.GetWindowRect(phone, out r0))
                {
                    int w0 = r0.Right - r0.Left, h0 = r0.Bottom - r0.Top;
                    if (w0 > 0 && h0 > 0) aspect = (float)w0 / h0;
                }
                s.LastAspect = aspect;
                reapply = 0;
                SetStatus("");
                ApplyPhone();
                if (blank) Native.ShowWindow(phone, Native.SW_HIDE);
                else Native.SetForegroundWindow(phone);
                return;
            }

            if (!Native.IsWindow(phone)) { phone = IntPtr.Zero; PlaceHole(); return; }
            if (blank) return;
            Native.RECT r;
            if (!Native.GetWindowRect(phone, out r)) return;
            int w = r.Right - r.Left, hh = r.Bottom - r.Top;
            if (w <= 0 || hh <= 0) return;
            if (PhoneFillsDisplay(r))
            {
                // scrcpy went full screen on its own (F11 or Alt+F reached it). That is not a rotation:
                // keep the frame as it is and ask scrcpy to switch back.
                if ((DateTime.Now - lastUnfull).TotalSeconds > 1.5)
                {
                    lastUnfull = DateTime.Now;
                    Program.Log("mirror went full screen by itself; switching it back");
                    Native.PostMessage(phone, 0x0100, new IntPtr(0x7A), new IntPtr(0x00570001));
                    Native.PostMessage(phone, 0x0101, new IntPtr(0x7A), new IntPtr(unchecked((int)0xC0570001)));
                }
                wasFull = true;
                return;
            }
            if (wasFull) { wasFull = false; refreshTicks = 9; }
            if (refreshTicks > 0)
            {
                refreshTicks--;
                if (refreshTicks % 3 == 0)
                {
                    RefreshRegion();
                    Program.Log("mirror back from full screen; outline reset, size " + w + "x" + hh + " want " + target.Width + "x" + target.Height + " style=0x" + Native.GetLong(phone, -16).ToInt64().ToString("X"));
                }
            }
            float a = (float)w / hh;
            if (Math.Abs(a - aspect) / aspect > 0.03f)
            {
                // The phone rotated (scrcpy resized its own window): refit the frame.
                if (feed != null) feed.QueryOrientation();
                aspect = a;
                s.LastAspect = a;
                reapply = 0;
                Rebuild();
                ApplyPhone();
                return;
            }
            if (r.Left != target.X || r.Top != target.Y || w != target.Width || hh != target.Height)
            {
                if (reapply < 8) { reapply++; ApplyPhone(); }
            }
            else
            {
                reapply = 0;
                if (RegionOk()) regionTries = 0;
                else if (regionTries < 8) { regionTries++; rgnPhone = IntPtr.Zero; ApplyPhone(); }
            }
        }

        bool resizing;   // the user is dragging the window edge

        protected override void OnResizeBegin(EventArgs e) { base.OnResizeBegin(e); resizing = true; }

        // While dragging, the old picture is stretched to fit (see OnPaint). One real render happens at the end.
        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            resizing = false;
            if (!IsHandleCreated || WindowState == FormWindowState.Minimized) return;
            reapply = 0;
            Rebuild();
            ApplyPhone();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (resizing) { Invalidate(); return; }
            if (phone == IntPtr.Zero)
            {
                if (IsHandleCreated && WindowState != FormWindowState.Minimized && cache != null) Rebuild();
                return;
            }
            if (WindowState == FormWindowState.Minimized)
            {
                Native.ShowWindow(phone, Native.SW_HIDE);
                PlaceHole();
            }
            else
            {
                if (!blank) Native.ShowWindow(phone, Native.SW_SHOWNA);
                reapply = 0;
                Rebuild();
                ApplyPhone();
            }
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (phone != IntPtr.Zero)
                Native.SetWindowPos(phone, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        // sync: wait here for scrcpy to exit (used when closing, so a recording is finished before we go).
        // Otherwise the wait runs on a worker thread and `after` runs on the UI thread when scrcpy is gone.
        void StopPhone(bool sync, MethodInvoker after)
        {
            Process p = proc;
            proc = null;
            IntPtr h = phone;
            phone = IntPtr.Zero;
            PlaceHole();
            if (adopted) ReleaseWindow(h);
            RestoreDots(sync);
            if (p == null) { if (after != null) after(); return; }
            // A recording needs a clean exit to be playable, so give it longer.
            int wait = recordFile.Length > 0 ? 6000 : 1500;
            if (sync)
            {
                StopProcess(p, h, wait);
                if (after != null) after();
                return;
            }
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                StopProcess(p, h, wait);
                try { BeginInvoke((MethodInvoker)delegate { if (after != null) after(); }); } catch { }
            });
        }

        static void StopProcess(Process p, IntPtr h, int wait)
        {
            try
            {
                if (!p.HasExited)
                {
                    // Ask nicely first so scrcpy can restore phone settings it changed.
                    if (h != IntPtr.Zero) Native.PostMessage(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    if (h == IntPtr.Zero || !p.WaitForExit(wait)) p.Kill();
                }
            }
            catch { }
            try { p.Dispose(); } catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            timer.Stop();
            lastExit = DateTime.MinValue;
            startGen++;
            StopPhone(true, null);
            try { if (hole != null) { hole.Close(); hole = null; } } catch { }
            try { if (mask != null) { mask.Close(); mask = null; } } catch { }
            tapTimer.Stop();
            if (feed != null) { feed.Stop(); feed = null; }
            try { if (taps != null) { taps.Close(); taps = null; } } catch { }
            base.OnFormClosing(e);
        }
    }

    static class Program
    {
        public const string Version = "1.0";

        // True when an AirPlay receiver (UxPlay) was found at startup. Without one the iPhone choice is hidden.
        public static bool ShowIphone;

        [STAThread]
        static int Main(string[] args)
        {
            // Test hook: DemoStage.exe --render out.png 1920 1080 [settings.ini]
            if (args.Length >= 4 && args[0] == "--render")
            {
                Settings s = new Settings();
                if (args.Length >= 5) s.Load(args[4]);
                StageLayout L;
                using (Bitmap b = Renderer.Render(int.Parse(args[2]), int.Parse(args[3]), s, s.LastAspect, "Connecting to phone...", args.Length >= 6 && args[5] == "blank", args.Length >= 6 && args[5] == "preview", out L))
                    b.Save(args[1], ImageFormat.Png);
                return 0;
            }

            // Test hook: DemoStage.exe --picker #4A5868   (opens the color picker on its own)
            if (args.Length >= 2 && args[0] == "--picker")
            {
                Native.EnableDpiAwareness();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Color start;
                HexField.TryParse(args[1], out start);
                ColorPick.Ask(null, start, null);
                return 0;
            }

            // Test hook: DemoStage.exe --dpi-test 1.5 out.png   (launcher as if moved to a 150% monitor)
            if (args.Length >= 3 && args[0] == "--dpi-test")
            {
                Native.EnableDpiAwareness();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                LauncherForm tf = new LauncherForm();
                tf.StartPosition = FormStartPosition.Manual;
                tf.Location = new Point(20, 20);
                tf.Show();
                Application.DoEvents();
                tf.TestScale(float.Parse(args[1], CultureInfo.InvariantCulture));
                Application.DoEvents();
                using (Bitmap tb = new Bitmap(tf.Width, tf.Height))
                {
                    tf.DrawToBitmap(tb, new Rectangle(0, 0, tf.Width, tf.Height));
                    tb.Save(args[2], ImageFormat.Png);
                }
                tf.Dispose();
                return 0;
            }

            RotateLogs();
            Log("started " + DateTime.Now + " v" + Version + " clr=" + Environment.Version + " os=" + Environment.OSVersion);
            AppDomain.CurrentDomain.UnhandledException += delegate(object o, UnhandledExceptionEventArgs e) { Fail(e.ExceptionObject as Exception); };
            Application.ThreadException += delegate(object o, System.Threading.ThreadExceptionEventArgs e) { Fail(e.Exception); };
            try
            {
                Native.EnableDpiAwareness();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Log("creating launcher");
                LauncherForm f = new LauncherForm();
                Log("launcher created");
                Application.Run(f);
                return 0;
            }
            catch (Exception ex)
            {
                Fail(ex);
                return 1;
            }
        }

        static string LogFile
        {
            get { return Path.Combine(Path.GetTempPath(), "DemoStage-log.txt"); }
        }

        static string AppLogFile
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DemoStage-log.txt"); }
        }

        // Each run starts a fresh log; the previous run's log is kept once as *.old.txt.
        static void RotateLogs()
        {
            foreach (string f in new string[] { LogFile, AppLogFile })
            {
                try
                {
                    if (!File.Exists(f)) continue;
                    File.Copy(f, Path.ChangeExtension(f, ".old.txt"), true);
                    File.Delete(f);
                }
                catch { }
            }
        }

        static long logBytes;
        const long LogLimit = 2000000;   // a fault that repeats must not fill the disk

        public static void Log(string line)
        {
            if (logBytes > LogLimit) return;
            logBytes += line.Length + 12;
            if (logBytes > LogLimit) line = "log limit reached; further lines are dropped";
            try { File.AppendAllText(LogFile, line + Environment.NewLine); } catch { }
            // Also keep a copy next to the app so it is easy to find.
            try { File.AppendAllText(AppLogFile, DateTime.Now.ToString("HH:mm:ss ") + line + Environment.NewLine); } catch { }
        }

        // True while a stage window exists. The screen may be shared with a customer, so no dialogs then.
        public static volatile bool StageOpen;
        static bool failShowing;

        static void Fail(Exception ex)
        {
            string text = ex == null ? "Unknown error" : ex.ToString();
            Log("ERROR " + text);
            if (StageOpen || failShowing) return;
            failShowing = true;
            try { MessageBox.Show(text + "\n\nSaved to " + LogFile, "DemoStage hit an error", MessageBoxButtons.OK, MessageBoxIcon.Error); } catch { }
            failShowing = false;
        }
    }
}
