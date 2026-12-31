namespace CapStudio;

static partial class TestRunner
{
    /// <summary>PrintScreen 직접 받기: 실제 키 대신 키 이벤트 순서를 그대로 넣어 판정한다(숨은 데스크톱은 OS 키 입력을 거부함)</summary>
    static void PrintKeys()
    {
        const uint PRT = PrintKeyHook.VK_SNAPSHOT; const int LCTRL = 0x11, HANJA = PrintKeyHook.VK_HANJA, SHIFT = 0x10, ALT = 0x12, WIN = 0x5B;
        Check("단축키 글 해석: Ctrl+PrintScreen", Hotkey.TryParse("Ctrl+PrintScreen", out uint m, out uint vk) && m == Hotkey.MOD_CTRL && vk == PRT, $"{m} {vk:X}");
        var down = new HashSet<int>(); var fired = new List<int>(); var miss = new List<uint>();
        var k = new PrintKeyHook(new() { [Hotkey.MOD_CTRL] = 1, [Hotkey.MOD_CTRL | Hotkey.MOD_SHIFT] = 5 }, fired.Add, miss.Add, down.Contains);
        // 보조 키를 누른 채 PrintScreen을 눌렀다 뗀다 → (연 단축키, 눌림 삼킴, 뗌 삼킴)
        string Tap(params int[] mods) { down.Clear(); foreach (var x in mods) down.Add(x); fired.Clear(); bool a = k.OnKey(PRT, true), b = k.OnKey(PRT, false); return $"{string.Join(",", fired)}|{a}|{b}"; }
        var left = Tap(LCTRL); var right = Tap(HANJA); var cs = Tap(LCTRL, SHIFT);
        Check("PrintScreen: 왼쪽 Ctrl·오른쪽 Ctrl(한자 키) 모두 단축키를 열고 키를 삼킴", left == "1|True|True" && right == "1|True|True" && cs == "5|True|True", $"{left} {right} {cs}");
        miss.Clear(); var none = Tap(); var alt = Tap(ALT); var win = Tap(WIN); var sh = Tap(SHIFT, ALT);
        Check("PrintScreen: 다른 조합(그냥·Alt·Win·Shift+Alt)은 Windows로 그대로 넘김", new[] { none, alt, win, sh }.All(x => x == "|False|False") && miss.Count == 4, $"{none} {alt} {win} {sh}");
        var ca = Tap(LCTRL, ALT); var csa = Tap(LCTRL, SHIFT, ALT); var firedBoth = new List<int>();
        var both = new PrintKeyHook(new() { [Hotkey.MOD_CTRL] = 1, [Hotkey.MOD_CTRL | Hotkey.MOD_ALT] = 2 }, firedBoth.Add, miss.Add, vk => vk is LCTRL or ALT); both.OnKey(PRT, true);
        Check("PrintScreen: 키보드가 Alt를 붙여 보내도 Ctrl 조합을 엶, Ctrl+Alt 단축키가 따로 있으면 그것이 먼저", ca == "1|True|True" && csa == "5|True|True" && string.Join(",", firedBoth) == "2", $"{ca} {csa} {string.Join(",", firedBoth)}");
        down.Clear(); down.Add(LCTRL); fired.Clear(); bool rep = k.OnKey(PRT, true) && k.OnKey(PRT, true) && k.OnKey(PRT, true); down.Clear(); bool up = k.OnKey(PRT, false); bool other = k.OnKey(0x41, true);
        Check("PrintScreen: 누르고 있어도 한 번만, Ctrl을 먼저 떼도 뗌까지 삼킴, 다른 키는 안 건드림", rep && up && !other && fired.Count == 1, $"{fired.Count} {rep} {up} {other}");
        down.Add(LCTRL); fired.Clear(); bool early = k.OnKey(PRT, false); int n0 = fired.Count; k.since -= 2000; bool late = k.OnKey(PRT, false);
        Check("PrintScreen: 뗌만 오는 PC에서도 열림, 막 건 직후의 뗌은 무시", !early && n0 == 0 && late && fired.Count == 1, $"{early} {n0} {late} {fired.Count}");
        // 설정 → 등록 → 직접 받기 연결
        var keep = new Dictionary<string, string>(Store.S.hotkeys); bool noKeys = Program.NoHotkeys;
        try
        {
            Program.NoHotkeys = false; TrayHost.TestRegister = () => true; var t = App.Tray;
            Store.S.hotkeys.Clear(); t.RegisterHotkeys(); bool def = t.PrintKeyOn;
            Store.S.hotkeys["region"] = "Ctrl+PrintScreen"; t.RegisterHotkeys(); bool set = t.PrintKeyOn;
            t.SuspendHotkeys(true); bool paused = t.PrintKeyOn; t.SuspendHotkeys(false); bool back = t.PrintKeyOn;
            TrayHost.TestRegister = () => false; t.RegisterHotkeys(); bool taken = t.PrintKeyOn; // 다른 프로그램이 쓰는 조합은 뺏지 않는다
            Check("PrintScreen 직접 받기: 그 단축키가 있을 때만 켬, 키 입력 중·등록 실패면 끔", !def && set && !paused && back && !taken, $"기본 {def} 지정 {set} 입력 중 {paused} 끝난 뒤 {back} 등록 실패 {taken}");
        }
        finally { TrayHost.TestRegister = null; Program.NoHotkeys = noKeys; Store.S.hotkeys = keep; App.Tray.RegisterHotkeys(); }
        // 실제 훅 걸기·풀기(이 데스크톱에만 걸림)
        var h = new PrintKeyHook(new() { [Hotkey.MOD_CTRL] = 1 }, _ => { }, _ => { }); bool on = h.Start(), alive = h.Alive; h.Stop();
        Check("PrintScreen: 키 입력 받기 걸기·풀기, 풀면 스레드가 끝남", on && alive && !h.Alive, $"{on} {alive} {h.Alive}");
    }
}
