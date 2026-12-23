// 교체: 앱이 임시 자리에 복사해 둔 자기 exe를 "--update-swap <계획 파일>"로 켜고 닫힌다. 그 도우미가
//   앱이 끝나길 기다림 → 백업 → 교체 → 새 exe --selftest → 실패하면 백업으로 되돌림 → 앱을 다시 켬
// 교체 중에 컴퓨터가 꺼지면 swap.json이 남고, 다음에 켤 때 Updater.Resume이 되돌리기를 시킨다
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

#nullable disable
namespace ToolUpdate;

/// <summary>도우미에게 넘기는 계획. swap.json도 같은 형식</summary>
public sealed class SwapPlan
{
    public int Pid { get; set; }
    public long Started { get; set; }        // 앱 프로세스를 켠 때(PID가 다시 쓰인 것과 구별)
    public string AppDir { get; set; }
    public string Exe { get; set; }
    public string NewDir { get; set; }       // 검사를 통과한 새 파일 폴더
    public string Root { get; set; }         // <데이터 폴더>/update
    public string Helper { get; set; }       // 도우미 exe
    public string From { get; set; }
    public string To { get; set; }
    public string MarkFile { get; set; }
    public string LogFile { get; set; }
    public List<string> Files { get; set; }  // 새로 놓을 파일
    public List<string> Old { get; set; }    // 지금 깔린 파일
    public List<string> Args { get; set; }   // 다시 켤 때 인자
    public string[] ClearEnv { get; set; }
    public int SelfTestSeconds { get; set; }
    public bool Recover { get; set; }        // 끊긴 교체 되돌리기
    public int Tries { get; set; }
    public string Fault { get; set; }        // 시험용: "copy" 중간에 실패, "die" 중간에 죽음

    public string Backup => Path.Combine(Root, "backup");
    public string Journal => Path.Combine(Root, "swap.json");
    public string Result => Path.Combine(Root, "result.json");
}

public sealed class SwapResult
{
    public bool Ok { get; set; }
    public string From { get; set; }
    public string To { get; set; }
    public string Message { get; set; }
    public DateTimeOffset At { get; set; }
}

public static class Swapper
{
    public const string Arg = "--update-swap";

    /// <summary>이 프로그램 폴더를 교체 중인지 아는 이름표. 도우미가 사는 동안 있음(백업하는 동안 포함)</summary>
    public static string MutexName(string appDir) => "ToolUpdate-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDir)).ToLowerInvariant())))[..16];
    /// <summary>그 폴더의 이름표를 도우미가 잡고 있는지</summary>
    public static bool Held(string dir)
    {
        using var m = new Mutex(false, MutexName(dir)); try { if (!m.WaitOne(0)) return true; } catch (AbandonedMutexException) { }
        m.ReleaseMutex(); return false;
    }
    /// <summary>되돌리지 못한 채 다시 켤 때 붙이는 환경 변수. 바로 또 되돌리려고 하지 않게</summary>
    public const string SkipEnv = "TOOLUPDATE_SKIP_RESUME";

    /// <summary>끊긴 교체 기록(swap.json)이 남아 있으면 그 이유. 새 교체를 시작하면 되돌릴 백업이 지워지므로 거절할 때 씀</summary>
    public static string Pending(string journal, string appDir)
    {
        if (!File.Exists(journal)) return null;
        var dir = UpdatePackage.TryRead<SwapPlan>(journal)?.AppDir;
        return dir == null || SameDir(dir, appDir) ? "중단된 업데이트가 남아 있음 · 프로그램을 껐다 켜면 되돌림" : "다른 폴더에서 중단된 업데이트가 남아 있음 · 그 폴더의 프로그램을 먼저 켜야 함: " + dir;
    }
    public static bool SameDir(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    public static void WriteAtomic(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)); var tmp = file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try { using (var s = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) { s.Write(Encoding.UTF8.GetBytes(text)); s.Flush(true); } Retry(() => File.Move(tmp, file, true)); }
        catch { try { File.Delete(tmp); } catch (IOException) { } throw; }
    }

    // 내용이 디스크에 다 쓰인 뒤 돌아옴: 이름을 바꾼 다음 전원이 꺼져도 빈 파일이 남지 않음
    static void CopyFlush(string from, string to)
    {
        using var a = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var b = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None); a.CopyTo(b); b.Flush(true);
    }

    // 백신이 잠깐 잡고 있는 파일은 기다렸다 다시(약 3초까지)
    static void Retry(Action a)
    {
        for (int n = 0; ; n++) try { a(); return; } catch (Exception ex) when (n < 12 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
    }

    public static int Run(string planFile)
    {
        SwapPlan p; try { p = UpdatePackage.Read<SwapPlan>(planFile); } catch (Exception) { return 2; }
        void Log(string m) { try { if (p.LogFile != null) File.AppendAllText(p.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} update: {m}\n", Encoding.UTF8); } catch (Exception) { } }
        using var mine = new Mutex(false, MutexName(p.AppDir)); bool got; try { got = mine.WaitOne(5000); } catch (AbandonedMutexException) { got = true; }
        if (!got) return 3;
        // 데이터 폴더도 잡음: 같은 데이터 폴더를 쓰는 다른 프로그램 폴더의 앱이 교체에 쓰는 파일을 지우거나 덮지 않게
        using var data = new Mutex(false, MutexName(p.Root)); bool alone; try { alone = data.WaitOne(5000); } catch (AbandonedMutexException) { alone = true; }
        var r = new SwapResult { From = p.From, To = p.To }; bool relaunch = true, skip = false;
        try
        {
            if (!alone) r.Message = "다른 폴더의 프로그램을 업데이트하는 중이라 업데이트하지 않음";
            else if (!WaitExit(p)) { r.Message = "프로그램이 닫히지 않아 업데이트하지 않음"; relaunch = false; }
            else if (!Free(UpdatePackage.At(p.AppDir, p.Exe))) 
            {
                r.Message = p.Recover ? "업데이트가 중단된 상태 · 다른 창을 모두 닫고 다시 켜면 되돌림" : "다른 창이 켜져 있어 업데이트하지 않음";
                if (p.Recover) { skip = true; p.Tries--; WriteAtomic(p.Journal, JsonSerializer.Serialize(p, UpdatePackage.Json)); } // 되돌리기를 해 보지 못했으므로 횟수에서 뺌
            }
            else if (p.Recover) { Rollback(p); r.Message = $"업데이트가 중단되어 {p.From} 버전으로 되돌림"; File.Delete(p.Journal); }
            else r.Ok = Swap(p, r, Log);
        }
        catch (Exception ex) { r.Message ??= "업데이트 실패: " + ex.Message; Log(ex.ToString()); }
        r.At = DateTimeOffset.UtcNow; Log(r.Ok ? $"{p.From} -> {p.To} 교체 완료" : $"{p.From} -> {p.To} 실패: {r.Message}");
        try { WriteAtomic(p.Result, JsonSerializer.Serialize(r, UpdatePackage.Json)); } catch (Exception ex) { Log("result: " + ex.Message); }
        try { if (alone && Directory.Exists(p.NewDir)) Directory.Delete(p.NewDir, true); } catch (Exception) { /* 다음에 켤 때 지움 */ }
        if (alone) data.ReleaseMutex();
        mine.ReleaseMutex(); // 다시 켠 앱이 교체 중으로 보지 않게 먼저 놓음
        if (relaunch) try { Start(p, skip); } catch (Exception ex) { Log("다시 켜기 실패: " + ex.Message); return 1; }
        return r.Ok ? 0 : 1;
    }

    static bool WaitExit(SwapPlan p)
    {
        try
        {
            using var a = Process.GetProcessById(p.Pid);
            if (a.StartTime.ToUniversalTime().Ticks != p.Started) return true; // 다른 프로세스가 같은 번호를 씀
            return a.WaitForExit(60_000);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return true; }
    }

    // 같은 폴더의 exe를 아무도 안 쓰는지(다른 데이터 폴더로 켠 창, 명령줄 가져오기 포함)
    static bool Free(string exe)
    {
        for (int i = 0; ; i++)
        {
            if (!File.Exists(exe)) return true;
            try { using (new FileStream(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { if (i >= 40) return false; Thread.Sleep(250); }
        }
    }

    static bool Swap(SwapPlan p, SwapResult r, Action<string> log)
    {
        if (Pending(p.Journal, p.AppDir) is { } left) { r.Message = left; return false; } // 남은 기록의 백업을 지우지 않음
        // 백업: 지금 깔린 파일과, 새 파일이 덮을 자리에 이미 있는 파일. 다 끝난 뒤에야 기록(swap.json)을 남기고 교체를 시작
        if (Directory.Exists(p.Backup)) Directory.Delete(p.Backup, true);
        foreach (var rel in Kept(p))
        {
            var from = UpdatePackage.At(p.AppDir, rel); if (!File.Exists(from)) continue;
            var to = UpdatePackage.At(p.Backup, rel); Directory.CreateDirectory(Path.GetDirectoryName(to)); Retry(() => CopyFlush(from, to));
            if (UpdatePackage.Sha(from) != UpdatePackage.Sha(to)) throw new IOException("백업 파일이 원본과 다름");
        }
        if (!File.Exists(UpdatePackage.At(p.Backup, p.Exe))) throw new IOException("실행 파일을 백업하지 못함");
        WriteAtomic(p.Journal, JsonSerializer.Serialize(p, UpdatePackage.Json));
        string why = null;
        try
        {
            int n = 0;
            foreach (var rel in p.Files)
            {
                Place(UpdatePackage.At(p.NewDir, rel), UpdatePackage.At(p.AppDir, rel));
                if (++n == p.Files.Count / 2) { if (p.Fault == "copy") throw new IOException("시험 고장"); if (p.Fault == "die") Process.GetCurrentProcess().Kill(); }
            }
            foreach (var rel in p.Old.Except(p.Files, StringComparer.OrdinalIgnoreCase)) { var f = UpdatePackage.At(p.AppDir, rel); if (File.Exists(f)) Retry(() => File.Delete(f)); }
            if (p.MarkFile != null && File.Exists(UpdatePackage.At(p.AppDir, p.MarkFile))) File.WriteAllText(UpdatePackage.At(p.AppDir, p.MarkFile), p.To + "\r\n");
        }
        catch (Exception ex) { why = "파일 교체 실패"; log(ex.ToString()); }
        if (why == null && !SelfTest(p, out var detail)) { why = "새 버전 자가 점검 실패"; log("자가 점검: " + detail); }
        if (why == null) { File.Delete(p.Journal); return true; }
        try { Rollback(p); File.Delete(p.Journal); r.Message = $"{why} · {p.From} 버전으로 되돌림"; }
        catch (Exception ex) { log("되돌리기 실패: " + ex); r.Message = $"{why} · 되돌리기 실패, 다시 설치 필요"; }
        return false;
    }

    static IEnumerable<string> Kept(SwapPlan p) => p.Old.Concat(p.Files).Concat(p.MarkFile == null ? Array.Empty<string>() : new[] { p.MarkFile }).Distinct(StringComparer.OrdinalIgnoreCase);

    // 옆에 다 쓴 뒤 이름을 바꿈: 끊겨도 반쪽 파일이 남지 않음
    static void Place(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)); var tmp = to + ".update-new";
        Retry(() => CopyFlush(from, tmp)); File.SetAttributes(tmp, FileAttributes.Normal); Retry(() => File.Move(tmp, to, true));
    }

    static void Rollback(SwapPlan p)
    {
        if (!File.Exists(UpdatePackage.At(p.Backup, p.Exe))) throw new IOException("백업 없음");
        var had = Kept(p).Where(rel => File.Exists(UpdatePackage.At(p.Backup, rel))).ToList();
        foreach (var rel in had)
        {
            string from = UpdatePackage.At(p.Backup, rel), to = UpdatePackage.At(p.AppDir, rel);
            if (File.Exists(to) && UpdatePackage.Sha(from) == UpdatePackage.Sha(to)) continue; // 안 바뀐 파일은 안 건드림(다른 프로세스가 쓰는 중일 수 있음)
            Place(from, to); if (UpdatePackage.Sha(from) != UpdatePackage.Sha(to)) throw new IOException("되돌린 파일이 백업과 다름: " + rel);
        }
        foreach (var rel in p.Files)
        {
            var f = UpdatePackage.At(p.AppDir, rel); if (File.Exists(f + ".update-new")) File.Delete(f + ".update-new");
            if (!had.Contains(rel, StringComparer.OrdinalIgnoreCase) && File.Exists(f)) Retry(() => File.Delete(f));
        }
    }

    // 새 exe를 창 없이 돌려 "SELFTEST OK <버전>"과 끝 코드 0을 봄. 데이터는 임시 폴더만 씀
    static bool SelfTest(SwapPlan p, out string detail)
    {
        var data = Path.Combine(p.Root, "selftest");
        try
        {
            var psi = new ProcessStartInfo(UpdatePackage.At(p.AppDir, p.Exe)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = p.AppDir };
            psi.ArgumentList.Add("--selftest"); psi.ArgumentList.Add(data);
            foreach (var k in p.ClearEnv ?? Array.Empty<string>()) psi.Environment.Remove(k);
            using var c = Process.Start(psi); var text = new StringBuilder();
            c.OutputDataReceived += (_, e) => { lock (text) if (e.Data != null && text.Length < 20000) text.AppendLine(e.Data); }; c.ErrorDataReceived += (_, _) => { };
            c.BeginOutputReadLine(); c.BeginErrorReadLine();
            if (!c.WaitForExit(Math.Max(5, p.SelfTestSeconds) * 1000)) { c.Kill(true); c.WaitForExit(5000); detail = "시간 초과"; return false; }
            c.WaitForExit(); string o; lock (text) o = text.ToString();
            detail = $"끝 코드 {c.ExitCode} · {o.Trim().Split('\n').Last().Trim()}";
            return c.ExitCode == 0 && o.Split('\n').Any(l => l.Trim() == "SELFTEST OK " + p.To);
        }
        catch (Exception ex) { detail = ex.Message; return false; }
        finally { try { if (Directory.Exists(data)) Directory.Delete(data, true); } catch (Exception) { } }
    }

    static void Start(SwapPlan p, bool skip)
    {
        var psi = new ProcessStartInfo(UpdatePackage.At(p.AppDir, p.Exe)) { UseShellExecute = false, WorkingDirectory = p.AppDir };
        foreach (var a in p.Args ?? new()) psi.ArgumentList.Add(a);
        if (skip) psi.Environment[SkipEnv] = "1"; else psi.Environment.Remove(SkipEnv);
        Process.Start(psi)?.Dispose();
    }
}
