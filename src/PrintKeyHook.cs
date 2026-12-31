using System.Runtime.InteropServices;

namespace CapStudio;

/// <summary>
/// PrintScreen이 든 단축키를 키 입력 단계에서 직접 받는다. PrintScreen 단축키가 있을 때만 켠다.
/// RegisterHotKey만으로는 눌러도 안 오는 경우가 있다
///  - 스크린샷 키가 Alt+PrintScreen을 한꺼번에 보내는 키보드가 있다(실측 사례). Ctrl과 누르면 Ctrl+Alt+PrintScreen으로 온다
///  - 한국어 키보드 종류 1은 오른쪽 Ctrl을 한자 키(VK_HANJA)로 보내 Ctrl 조합으로 치지 않는다
///  - Windows나 다른 캡처 프로그램이 PrintScreen을 먼저 가져갈 수 있다
/// 여기서 처리한 눌림은 삼켜서 WM_HOTKEY가 겹쳐 오지 않는다. 이 훅이 못 받는 상황(관리자 권한 창 등)은 RegisterHotKey가 받는다
/// </summary>
sealed class PrintKeyHook
{
    public const int VK_SNAPSHOT = 0x2C, VK_HANJA = 0x19;
    const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104, WM_QUIT = 0x12;

    readonly Dictionary<uint, int> map;   // 조합(MOD_*) → 단축키 번호
    readonly Action<int> pressed;         // 훅 스레드에서 부른다. 오래 걸리는 일을 하지 않는다
    readonly Action<uint> missed;         // PrintScreen은 왔지만 맞는 조합이 아닐 때
    readonly Func<int, bool> isDown;
    bool held, swallowed; internal long since = Environment.TickCount64; // 건 시각
    Thread thread; uint threadId; IntPtr hook; HookProc proc;

    public PrintKeyHook(Dictionary<uint, int> map, Action<int> pressed, Action<uint> missed, Func<int, bool> isDown = null)
    { this.map = map; this.pressed = pressed; this.missed = missed; this.isDown = isDown ?? (vk => GetAsyncKeyState(vk) < 0); }

    /// <summary>지금 눌린 보조 키. 오른쪽 Ctrl이 한자 키로 들어오는 키보드도 Ctrl로 센다</summary>
    uint Mods() => (isDown(0x11) || isDown(VK_HANJA) ? Hotkey.MOD_CTRL : 0) | (isDown(0x12) ? Hotkey.MOD_ALT : 0) | (isDown(0x10) ? Hotkey.MOD_SHIFT : 0) | (isDown(0x5B) || isDown(0x5C) ? Hotkey.MOD_WIN : 0);

    /// <summary>키 하나를 처리한다. 참이면 다른 프로그램에 넘기지 않는다</summary>
    public bool OnKey(uint vk, bool down)
    {
        if (vk != VK_SNAPSHOT) return false;
        if (!down)
        {
            if (held) { bool s = swallowed; held = swallowed = false; return s; }
            // 누름 없이 뗌만 오는 PC: 뗌을 눌림으로 친다. 막 걸었을 때의 뗌은 설정에서 이 조합을 입력하고 손을 뗀 것이라 넘긴다
            return Environment.TickCount64 - since >= 1500 && Fire();
        }
        if (held) return swallowed; // 누르고 있는 동안의 반복
        held = true; return swallowed = Fire();
    }
    bool Fire()
    {
        var mods = Mods();
        // 똑같은 조합이 먼저. 없으면 키보드가 붙인 Alt를 빼고 다시 찾는다
        if (map.TryGetValue(mods, out int n) || map.TryGetValue(mods & ~Hotkey.MOD_ALT, out n)) { pressed(n); return true; }
        missed(mods); return false;
    }

    /// <summary>전용 스레드에서 훅을 건다(화면 스레드가 바쁠 때 키 입력이 늦어지지 않게)</summary>
    public bool Start()
    {
        using var ready = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            threadId = GetCurrentThreadId();
            proc = (code, w, l) =>
            {
                try { if (code >= 0 && OnKey((uint)Marshal.ReadInt32(l), w is WM_KEYDOWN or WM_SYSKEYDOWN)) return 1; } catch { }
                return CallNextHookEx(IntPtr.Zero, code, w, l);
            };
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // 메시지 큐를 먼저 만들어 Stop의 WM_QUIT를 놓치지 않는다
            hook = SetWindowsHookEx(13, proc, GetModuleHandle(null), 0); ready.Set();
            if (hook == IntPtr.Zero) return;
            while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
            UnhookWindowsHookEx(hook);
        }) { IsBackground = true, Name = "print-key", Priority = ThreadPriority.AboveNormal };
        thread.Start(); ready.Wait();
        return hook != IntPtr.Zero;
    }
    public void Stop() { if (hook == IntPtr.Zero) return; PostThreadMessage(threadId, WM_QUIT, 0, 0); thread.Join(1000); hook = IntPtr.Zero; }
    public bool Alive => thread is { IsAlive: true };

    delegate nint HookProc(int code, nint w, nint l);
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public nint w, l; public uint time; public int x, y; }
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc p, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(IntPtr h, int code, nint w, nint l);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
    [DllImport("user32.dll")] static extern bool PeekMessage(out MSG m, IntPtr h, uint a, uint b, uint remove);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, nint w, nint l);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string n);
}
