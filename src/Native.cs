using System.Runtime.InteropServices;
using System.Text;

namespace CapStudio;

/// <summary>Win32 호출 모음. 좌표는 전부 물리 픽셀(PerMonitorV2)</summary>
static class W
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int L, T, R, B;
        public int Wd => R - L; public int Ht => B - T;
        public Rectangle ToRect() => Rectangle.FromLTRB(L, T, R, B);
        public override string ToString() => $"{L},{T},{R},{B}";
    }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }

    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int s);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] static extern int DwmInt(IntPtr h, int a, out int v, int s);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int i, int v);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [StructLayout(LayoutKind.Explicit, Size = 40)] struct INPUT { [FieldOffset(0)] public int type; [FieldOffset(8)] public ushort vk; [FieldOffset(12)] public uint flags; } // 64비트 INPUT(키보드)
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] i, int size);
    /// <summary>창을 앞으로 가져올 권한을 얻는다. Windows는 마지막 입력을 낸 프로그램에만 허락하고, WM_HOTKEY 없이 받은 눌림에는 이 권한이 없다.
    /// 아무 일도 안 하는 키(0xE8)를 쓴다. PrintScreen을 삼키면 앞 프로그램에는 Alt만 눌렀다 뗀 것으로 보여 메뉴가 열리는데, 그것도 막는다</summary>
    public static void AllowForeground() => SendInput(2, new[] { new INPUT { type = 1, vk = 0xE8 }, new INPUT { type = 1, vk = 0xE8, flags = 2 } }, 40);
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber(); // 클립보드 내용이 바뀔 때마다 커진다(누가 바꿨든)
    [DllImport("user32.dll")] public static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);

    [StructLayout(LayoutKind.Sequential)] public struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public POINT pt; }
    [StructLayout(LayoutKind.Sequential)] public struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
    [DllImport("user32.dll")] public static extern bool GetCursorInfo(ref CURSORINFO ci);
    [DllImport("user32.dll")] public static extern bool GetIconInfo(IntPtr h, out ICONINFO ii);
    [DllImport("user32.dll")] public static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, int flags);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] public static extern int SelectClipRgn(IntPtr dc, IntPtr rgn);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] public static extern int CombineRgn(IntPtr dst, IntPtr a, IntPtr b, int mode);
    [DllImport("gdi32.dll")] public static extern bool GdiFlush();
    [DllImport("user32.dll")] public static extern bool InvalidateRgn(IntPtr h, IntPtr rgn, bool erase);
    [DllImport("user32.dll")] static extern int GetUpdateRgn(IntPtr h, IntPtr rgn, bool erase);
    [DllImport("gdi32.dll")] static extern unsafe int GetRegionData(IntPtr rgn, int size, void* data);
    /// <summary>창에서 다시 그려야 하는 자리를 겹치지 않는 사각형들로(창 좌표). WM_PAINT를 처리하기 전에 불러야 한다</summary>
    public static unsafe Rectangle[] UpdateRects(IntPtr h)
    {
        var rgn = CreateRectRgn(0, 0, 0, 0);
        try
        {
            if (GetUpdateRgn(h, rgn, false) <= 1) return Array.Empty<Rectangle>(); // 오류 0 · 빈 자리 1
            int size = GetRegionData(rgn, 0, null); if (size <= 32) return Array.Empty<Rectangle>();
            var buf = new byte[size];
            fixed (byte* p = buf)
            {
                if (GetRegionData(rgn, size, p) == 0) return Array.Empty<Rectangle>();
                var l = new Rectangle[((int*)p)[2]]; var r = (RECT*)(p + ((int*)p)[0]); // RGNDATAHEADER: 머리 크기, 종류, 개수, …
                for (int i = 0; i < l.Length; i++) l[i] = r[i].ToRect();
                return l;
            }
        }
        finally { DeleteObject(rgn); }
    }
    [StructLayout(LayoutKind.Sequential)] public struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
    [DllImport("gdi32.dll", SetLastError = true)] public static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr p, IntPtr min, IntPtr max);

    public static readonly IntPtr TOPMOST = new(-1);
    public const uint NOSIZE = 1, NOMOVE = 2, NOZORDER = 4, NOACTIVATE = 0x10, SHOWWINDOW = 0x40;
    public const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    public const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8, WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20;
    public const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4, SW_RESTORE = 9;
    public const int SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;

    /// <summary>보이는 상태지만 DWM이 숨긴 창(다른 가상 데스크톱·일시 중단된 UWP)</summary>
    public static bool Cloaked(IntPtr h) => DwmInt(h, 14, out int v, 4) == 0 && v != 0;
    /// <summary>그림자를 뺀 실제 창 테두리(물리 픽셀). 실패하면 GetWindowRect</summary>
    public static RECT Frame(IntPtr h)
    {
        if (DwmGetWindowAttribute(h, 9, out var r, Marshal.SizeOf<RECT>()) == 0 && r.Wd > 0) return r;
        GetWindowRect(h, out r); return r;
    }
    public static string Title(IntPtr h) { var s = new StringBuilder(512); GetWindowText(h, s, 512); return s.ToString(); }
    /// <summary>이 프로세스가 띄운 보이는 대화상자(#32770) 창. 시험이 자기 대화상자를 닫을 때 쓴다</summary>
    public static List<IntPtr> OwnDialogs()
    {
        var list = new List<IntPtr>(); uint me = (uint)Environment.ProcessId;
        EnumWindows((h, l) => { if (IsWindowVisible(h)) { GetWindowThreadProcessId(h, out uint pid); if (pid == me && Cls(h) == "#32770") list.Add(h); } return true; }, IntPtr.Zero);
        return list;
    }
    public static string Cls(IntPtr h) { var s = new StringBuilder(256); GetClassName(h, s, 256); return s.ToString(); }
    public static void DarkTitle(IntPtr h) { int on = 1; try { DwmSetWindowAttribute(h, 20, ref on, 4); } catch { } }
    public static int DpiAt(Point p)
    {
        try { var m = MonitorFromPoint(new POINT { X = p.X, Y = p.Y }, 2); if (GetDpiForMonitor(m, 0, out uint x, out _) == 0) return (int)x; } catch { }
        return 96;
    }
    /// <summary>쓰지 않는 메모리 쪽을 내려놓는다(트레이 대기 상태로 들어갈 때)</summary>
    public static void TrimMemory()
    {
        try { GC.Collect(2, GCCollectionMode.Aggressive, true, true); GC.WaitForPendingFinalizers(); GC.Collect(); SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1)); } catch { }
    }

    /// <summary>위에서부터 보이는 최상위 창 목록(창 캡처 하이라이트용). 내 프로세스 창·숨은 창·크기 없는 창 제외</summary>
    public static List<(IntPtr h, Rectangle r, string title)> TopWindows()
    {
        var list = new List<(IntPtr, Rectangle, string)>();
        uint me = (uint)Environment.ProcessId;
        EnumWindows((h, l) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h) || Cloaked(h)) return true;
            GetWindowThreadProcessId(h, out uint pid); if (pid == me) return true;
            int ex = GetWindowLong(h, GWL_EXSTYLE);
            if ((ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_TOPMOST) == 0) return true;
            var cls = Cls(h);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow") return true;
            var r = Frame(h).ToRect();
            if (r.Width < 40 || r.Height < 40) return true;
            list.Add((h, r, Title(h)));
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
