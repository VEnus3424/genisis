using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Clipador
{
    // One monitor, as seen by DXGI: which adapter (GPU) drives it and its index on that adapter.
    // ffmpeg's ddagrab needs exactly this pair: -init_hw_device d3d11va=dx:<Adapter> + output_idx=<Output>.
    class OutputInfo
    {
        public int Adapter;
        public int Output;
        public uint Vendor;
        public string AdapterName;
        public string DeviceName;
        public int Width, Height, Refresh;
        public bool Primary;
        public int Number; // 1-based, as shown to the user

        public string VendorShort
        {
            get
            {
                if (Vendor == 0x8086) return "Intel";
                if (Vendor == 0x10DE) return "NVIDIA";
                if (Vendor == 0x1002 || Vendor == 0x1022) return "AMD";
                return "GPU";
            }
        }

        public override string ToString()
        {
            return Number + ": " + Width + "x" + Height + " @" + Refresh + "Hz - " + AdapterName.Trim() + (Primary ? " (principal)" : "");
        }
    }

    static class Display
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId, DeviceId, SubSysId, Revision;
            public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow; public int LuidHigh;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DXGI_OUTPUT_DESC
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public int Left, Top, Right, Bottom;
            public int AttachedToDesktop;
            public int Rotation;
            public IntPtr Monitor;
        }

        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIFactory1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
            [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 adapter);
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIAdapter1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            [PreserveSig] int EnumOutputs(uint index, out IDXGIOutput output);
            void GetDesc(); void CheckInterfaceSupport();
            [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 desc);
        }

        [ComImport, Guid("ae02eedb-c735-4690-8d52-5a8dc20213aa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIOutput
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            [PreserveSig] int GetDesc(out DXGI_OUTPUT_DESC desc);
        }

        [DllImport("dxgi.dll")]
        static extern int CreateDXGIFactory1(ref Guid riid, out IDXGIFactory1 factory);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public int dmFields;
            public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);

        public static List<OutputInfo> Enumerate()
        {
            List<OutputInfo> list = new List<OutputInfo>();
            Guid iid = typeof(IDXGIFactory1).GUID;
            IDXGIFactory1 factory;
            if (CreateDXGIFactory1(ref iid, out factory) != 0 || factory == null) return list;
            string primary = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.DeviceName : "";
            try
            {
                for (uint a = 0; a < 16; a++)
                {
                    IDXGIAdapter1 adapter;
                    if (factory.EnumAdapters1(a, out adapter) != 0 || adapter == null) break;
                    try
                    {
                        DXGI_ADAPTER_DESC1 ad;
                        adapter.GetDesc1(out ad);
                        if ((ad.Flags & 2) != 0) continue; // software adapter
                        for (uint o = 0; o < 16; o++)
                        {
                            IDXGIOutput output;
                            if (adapter.EnumOutputs(o, out output) != 0 || output == null) break;
                            try
                            {
                                DXGI_OUTPUT_DESC od;
                                output.GetDesc(out od);
                                if (od.AttachedToDesktop == 0) continue;
                                OutputInfo info = new OutputInfo();
                                info.Adapter = (int)a;
                                info.Output = (int)o;
                                info.Vendor = ad.VendorId;
                                info.AdapterName = ad.Description;
                                info.DeviceName = od.DeviceName;
                                info.Width = od.Right - od.Left;
                                info.Height = od.Bottom - od.Top;
                                info.Primary = string.Equals(od.DeviceName, primary, StringComparison.OrdinalIgnoreCase);
                                DEVMODE dm = new DEVMODE();
                                dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                                if (EnumDisplaySettings(od.DeviceName, -1, ref dm))
                                {
                                    info.Refresh = dm.dmDisplayFrequency;
                                    info.Width = dm.dmPelsWidth;
                                    info.Height = dm.dmPelsHeight;
                                }
                                if (info.Refresh <= 1) info.Refresh = 60;
                                list.Add(info);
                            }
                            finally { Marshal.ReleaseComObject(output); }
                        }
                    }
                    finally { Marshal.ReleaseComObject(adapter); }
                }
            }
            finally { Marshal.ReleaseComObject(factory); }
            for (int i = 0; i < list.Count; i++) list[i].Number = i + 1;
            return list;
        }

        public static OutputInfo Pick(List<OutputInfo> list, string want)
        {
            if (list.Count == 0) return null;
            want = (want ?? "").Trim();
            int n;
            if (int.TryParse(want, out n) && n >= 1 && n <= list.Count) return list[n - 1];
            foreach (OutputInfo o in list)
                if (string.Equals(o.DeviceName, want, StringComparison.OrdinalIgnoreCase)) return o;
            foreach (OutputInfo o in list)
                if (o.Primary) return o;
            return list[0];
        }
    }

    class WindowInfo
    {
        public IntPtr Hwnd;
        public string Title, Exe;
        public int W, H;
        public override string ToString()
        {
            string t = Title.Length > 46 ? Title.Substring(0, 45) + "…" : Title;
            return t + "  (" + Exe + ")";
        }
    }

    // Top-level app windows that Windows.Graphics.Capture can record.
    static class WindowFinder
    {
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int idx);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFOEX mi);
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MONITORINFOEX
        {
            public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }

        static readonly string[] Skip = { "explorer.exe", "clipador.exe", "genisis.exe", "textinputhost.exe", "applicationframehost.exe", "shellexperiencehost.exe", "searchhost.exe", "startmenuexperiencehost.exe", "systemsettings.exe" };

        public static List<WindowInfo> List()
        {
            List<WindowInfo> r = new List<WindowInfo>();
            int self = Process.GetCurrentProcess().Id;
            Dictionary<int, string> names = new Dictionary<int, string>();
            EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (!IsWindowVisible(h) || GetWindow(h, 4 /*GW_OWNER*/) != IntPtr.Zero) return true;
                long ex = GetWindowLongPtr(h, -20).ToInt64();
                if ((ex & 0x80) != 0) return true; // WS_EX_TOOLWINDOW
                int cloaked;
                if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                RECT rc;
                if (!GetClientRect(h, out rc) || rc.R - rc.L < 160 || rc.B - rc.T < 120) return true;
                StringBuilder sb = new StringBuilder(256);
                GetWindowText(h, sb, 256);
                if (sb.Length == 0) return true;
                int pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid == self) return true;
                string exe;
                if (!names.TryGetValue(pid, out exe))
                {
                    try { exe = Process.GetProcessById(pid).ProcessName + ".exe"; } catch { exe = ""; }
                    names[pid] = exe;
                }
                if (exe.Length == 0 || Array.IndexOf(Skip, exe.ToLowerInvariant()) >= 0) return true;
                r.Add(new WindowInfo { Hwnd = h, Title = sb.ToString(), Exe = exe, W = rc.R - rc.L, H = rc.B - rc.T });
                return true;
            }, IntPtr.Zero);
            return r;
        }

        // The biggest window of the given executable (games sometimes have small launcher/helper windows).
        public static WindowInfo Find(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return null;
            WindowInfo best = null;
            foreach (WindowInfo w in List())
                if (string.Equals(w.Exe, exe, StringComparison.OrdinalIgnoreCase) && (best == null || w.W * w.H > best.W * best.H)) best = w;
            return best;
        }

        public static bool Alive(IntPtr h) { return h != IntPtr.Zero && IsWindow(h); }

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

        // Short, file-name-safe app name: "Minecraft* 1.21.11" -> "Minecraft", "Rocket League (64-bit, DX11)" -> "Rocket League".
        public static string FriendlyName(string title, string exe)
        {
            string t = title ?? "";
            foreach (string sep in new[] { " - ", " | ", " — ", " – ", "(", "[", "*", ":" })
            {
                int i = t.IndexOf(sep, StringComparison.Ordinal);
                if (i > 0) t = t.Substring(0, i);
            }
            List<string> words = new List<string>();
            foreach (string w in t.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                bool version = w.IndexOf('.') >= 0 && w.IndexOfAny("0123456789".ToCharArray()) >= 0;
                if (!version) words.Add(w);
            }
            t = string.Join(" ", words.ToArray()).Trim();
            if (t.Length < 2 || t.Length > 28)
            {
                t = System.IO.Path.GetFileNameWithoutExtension(exe ?? "");
                if (t.Length > 0) t = char.ToUpperInvariant(t[0]) + t.Substring(1);
            }
            foreach (char ch in System.IO.Path.GetInvalidFileNameChars()) t = t.Replace(ch.ToString(), "");
            return t.Replace("_", " ").Trim();
        }

        // The app in front (the game, when the hotkey is pressed in game). Null for the desktop/shell.
        public static string ForegroundAppName()
        {
            try
            {
                IntPtr h = GetForegroundWindow();
                if (h == IntPtr.Zero) return null;
                int pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid == Process.GetCurrentProcess().Id) return null;
                string exe = Process.GetProcessById(pid).ProcessName + ".exe";
                if (Array.IndexOf(Skip, exe.ToLowerInvariant()) >= 0) return null;
                StringBuilder sb = new StringBuilder(256);
                GetWindowText(h, sb, 256);
                string n = FriendlyName(sb.ToString(), exe);
                return n.Length > 0 ? n : null;
            }
            catch { return null; }
        }

        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);

        // Cheap per-tick check: false if the window is gone; a minimized window reports no size change.
        public static bool SizeOf(IntPtr h, ref int w, ref int hgt)
        {
            if (!Alive(h)) return false;
            RECT rc;
            if (IsIconic(h) || !GetClientRect(h, out rc) || rc.R - rc.L == 0) return true;
            w = rc.R - rc.L; hgt = rc.B - rc.T;
            return true;
        }

        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

        // The window's client area in physical pixels, relative to the monitor showing most of it,
        // clamped to that monitor and rounded to even sizes. False when minimized or gone.
        // Measured per-monitor DPI aware: this process is only system aware, and a 125 % laptop panel
        // would otherwise report scaled coordinates.
        public static bool ClientOnMonitor(IntPtr h, out string device, out int x, out int y, out int w, out int hh, out bool whole)
        {
            device = null; x = y = w = hh = 0; whole = false;
            if (!Alive(h) || IsIconic(h)) return false;
            IntPtr old = IntPtr.Zero;
            try { old = SetThreadDpiAwarenessContext(new IntPtr(-4)); } catch { }
            try
            {
                RECT rc;
                if (!GetClientRect(h, out rc) || rc.R - rc.L < 16 || rc.B - rc.T < 16) return false;
                POINT p = new POINT();
                if (!ClientToScreen(h, ref p)) return false;
                IntPtr m = MonitorFromWindow(h, 2);
                MONITORINFOEX mi = new MONITORINFOEX();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
                if (m == IntPtr.Zero || !GetMonitorInfo(m, ref mi)) return false;
                int l = Math.Max(p.X, mi.rcMonitor.L), t = Math.Max(p.Y, mi.rcMonitor.T);
                int r = Math.Min(p.X + rc.R, mi.rcMonitor.R), b = Math.Min(p.Y + rc.B, mi.rcMonitor.B);
                if (r - l < 16 || b - t < 16) return false;
                device = mi.szDevice;
                x = l - mi.rcMonitor.L; y = t - mi.rcMonitor.T;
                w = (r - l) & ~1; hh = (b - t) & ~1;
                whole = x == 0 && y == 0 && r - l == mi.rcMonitor.R - mi.rcMonitor.L && b - t == mi.rcMonitor.B - mi.rcMonitor.T;
                return true;
            }
            finally { if (old != IntPtr.Zero) try { SetThreadDpiAwarenessContext(old); } catch { } }
        }

        // DXGI output (and so the GPU) showing most of the window.
        public static OutputInfo OutputOf(IntPtr h, List<OutputInfo> outs)
        {
            IntPtr m = MonitorFromWindow(h, 2 /*NEAREST*/);
            MONITORINFOEX mi = new MONITORINFOEX();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
            if (m != IntPtr.Zero && GetMonitorInfo(m, ref mi))
                foreach (OutputInfo o in outs)
                    if (string.Equals(o.DeviceName, mi.szDevice, StringComparison.OrdinalIgnoreCase)) return o;
            return null;
        }
    }
}