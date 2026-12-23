// 업데이트 흐름과 상태. 화면은 Snapshot()을 그리고 아래 함수만 부른다
//   확인(시작할 때 한 번, 6시간 캐시, 5초 제한) → 안내 → [업데이트] 눌렀을 때만 다운로드·검사 → [다시 시작] 눌렀을 때만 교체(Swap.cs)
//   스스로 다운로드하거나 창을 닫는 길은 없다
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

#nullable disable
namespace ToolUpdate;

/// <summary>update/state.json: 껐다 켜도 남는 것. 비밀값은 안 적음</summary>
public sealed class UpdateState
{
    public bool Auto { get; set; } = true;
    public string Proxy { get; set; } = "";
    public DateTimeOffset? CheckedAt { get; set; } // 마지막으로 확인을 끝낸 때(실패 포함)
    public DateTimeOffset? OkAt { get; set; }      // 마지막으로 성공한 때(캐시 기준)
    public DateTimeOffset? LimitUntil { get; set; }
    public string Status { get; set; } = "";       // ok·none·offline·limited·error, 빈 글 = 확인한 적 없음
    public string Message { get; set; } = "";
    public ReleaseInfo Latest { get; set; }
    public string SnoozeVersion { get; set; }
    public DateTimeOffset? SnoozeUntil { get; set; }
}

public sealed class Updater
{
    readonly UpdateOptions o; readonly object gate = new(); readonly UpdateState s; readonly PackVersion mine; readonly string root;
    string phase = "idle";          // idle·downloading·verifying·ready·applying·error
    bool checking, hidden;          // hidden = 이번 세션에 [나중에]를 누름
    string error = "", staged;      // staged = 검사를 통과해 교체할 수 있는 버전
    bool stagedFile;                // 파일로 고른 업데이트인지
    long got, total; CancellationTokenSource cts; SwapResult result;

    public Updater(UpdateOptions opt)
    {
        o = opt; root = Path.Combine(o.DataDir, "update");
        s = UpdatePackage.TryRead<UpdateState>(StateFile) ?? new UpdateState();
        if (s.Latest != null && !(s.Latest.ZipName != null && Version.TryParse(s.Latest.Version, out _))) s.Latest = null; // 손으로 고친 상태 파일
        // 꾸러미로 깔린 앱만 업데이트할 수 있음(개발 빌드에는 두 파일이 없음)
        mine = UpdatePackage.TryRead<PackVersion>(UpdatePackage.At(o.AppDir, UpdatePackage.VersionName));
        if (mine != null && (string.IsNullOrEmpty(mine.Name) || string.IsNullOrEmpty(mine.Package) || string.IsNullOrEmpty(mine.Platform) || !UpdatePackage.Installed(o.AppDir).Contains(o.Exe))) mine = null; // 파일 목록이 깨졌으면 백업할 것을 몰라 업데이트하지 않음
        result = UpdatePackage.TryRead<SwapResult>(ResultFile);
    }
    string StateFile => Path.Combine(root, "state.json");
    string ResultFile => Path.Combine(root, "result.json");
    string NewDir => Path.Combine(root, "new");
    string DownDir => Path.Combine(root, "download");
    string Repo => mine?.Repo is { } r && System.Text.RegularExpressions.Regex.IsMatch(r, @"^[A-Za-z0-9-]{1,39}/[A-Za-z0-9._-]{1,100}$") ? r : null;
    bool Newer => s.Latest?.Version is { } v && UpdatePackage.Compare(v, o.Version) > 0;

    void Log(string m) { try { if (o.LogFile != null) File.AppendAllText(o.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} update: {m}\n", Encoding.UTF8); } catch (Exception) { } }
    void Save() { try { Swapper.WriteAtomic(StateFile, JsonSerializer.Serialize(s, UpdatePackage.Json)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log("상태 저장 실패: " + ex.Message); } }

    // ---- 켤 때 ----

    /// <summary>창을 켜기 전에 부름. true면 이번 실행은 그만 끝낼 것: 교체 중이거나(끝나면 다시 켜짐) 끊긴 교체를 되돌리는 도우미를 켰음</summary>
    public static bool Resume(UpdateOptions o)
    {
        var root = Path.Combine(o.DataDir, "update"); var journal = Path.Combine(root, "swap.json");
        void Note(string m) { try { if (o.LogFile != null) File.AppendAllText(o.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} update: {m}\n", Encoding.UTF8); } catch (Exception) { } }
        bool skip = Environment.GetEnvironmentVariable(Swapper.SkipEnv) != null; Environment.SetEnvironmentVariable(Swapper.SkipEnv, null);
        // 도우미가 백업·교체하는 중이면 기록이 아직 없어도 켜지 않음(실행 파일이 잠겨 교체가 실패함). 끝나면 도우미가 다시 켬
        try { if (Swapper.Held(o.AppDir)) return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException) { Note("교체 중인지 확인 못 함: " + ex.Message); }
        if (skip || !File.Exists(journal)) return false;
        SwapPlan p = null;
        try
        {
            p = UpdatePackage.Read<SwapPlan>(journal);
            // 다른 폴더에서 켠 앱이면 그 폴더의 끊긴 교체는 건드리지 않음
            if (!Swapper.SameDir(p.AppDir, o.AppDir))
            {
                // 그 폴더의 실행 파일이 없으면(지우거나 옮김) 되돌릴 방법이 없으므로 기록을 치움. 교체는 이름 바꾸기라 중단돼도 실행 파일은 늘 있음. 드라이브가 빠진 것이면 그대로 둠
                if (!File.Exists(UpdatePackage.At(p.AppDir, p.Exe)) && Directory.Exists(Path.GetPathRoot(Path.GetFullPath(p.AppDir)))) Drop("중단된 업데이트 기록을 정리함 · 프로그램이 이상하면 다시 설치 필요");
                return false;
            }
            // 중단된 뒤 다른 버전을 직접 설치했으면 되돌리지 않음(방금 설치한 파일을 옛 백업으로 덮게 됨)
            if (o.Version != p.From && o.Version != p.To) { Drop(null); return false; }
            if (p.Tries >= 2) { GiveUp(p); return false; }
            p.Tries++; p.Recover = true; p.Fault = null; p.Root = root; p.Args = o.RestartArgs();
            Swapper.WriteAtomic(journal, JsonSerializer.Serialize(p, UpdatePackage.Json));
            var exe = File.Exists(p.Helper) ? p.Helper : UpdatePackage.At(p.Backup, p.Exe); if (!File.Exists(exe)) throw new IOException("도우미 없음");
            Launch(exe, p, Path.Combine(root, "plan.json")).Dispose(); return true;
        }
        catch (Exception ex)
        {
            Note("끊긴 교체 정리 실패: " + ex.Message);
            if (p == null || p.Tries >= 2) GiveUp(p); // 한 번 실패는 다음에 켤 때 다시 해 봄
            else Tell(p, "업데이트가 중단된 상태 · 프로그램을 껐다 켜면 되돌림");
            return false;
        }

        void Drop(string m) { File.Move(journal, journal + ".failed", true); Note("교체 기록을 치움: " + p.AppDir); if (m != null) Tell(p, m); }
        void Tell(SwapPlan q, string m)
        {
            try { Swapper.WriteAtomic(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new SwapResult { From = q?.From, To = q?.To, Message = m, At = DateTimeOffset.UtcNow }, UpdatePackage.Json)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Note(ex.Message); }
        }
        // 더 해 보지 않음: 새 파일과 옛 파일이 섞였을 수 있어 화면에 알림
        void GiveUp(SwapPlan q)
        {
            Note("끊긴 교체를 되돌리지 못함"); Tell(q, "업데이트가 중단된 뒤 되돌리지 못함 · 다시 설치 필요");
            try { File.Move(journal, journal + ".failed", true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Note(ex.Message); }
        }
    }

    /// <summary>첫 화면이 뜬 뒤 한 번 부름. 바로 돌아오고 확인은 뒤에서 함. 실패는 조용히 상태로만 남김</summary>
    public void StartAuto()
    {
        Task.Run(async () =>
        {
            Clean();
            if (mine == null || Repo == null || !s.Auto) return;
            var now = DateTimeOffset.UtcNow;
            if (s.OkAt is { } t && now >= t && now - t < o.CacheFor || s.LimitUntil > now) return;
            await Check(null).ConfigureAwait(false);
        });
    }

    // 지난 업데이트가 남긴 것: 이미 지난 버전의 zip, 반쪽 다운로드, 도우미
    void Clean()
    {
        try
        {
            lock (gate) if (phase != "idle") return;
            if (Swapper.Held(root)) return; // 다른 프로그램 폴더의 도우미가 쓰는 중
            foreach (var d in new[] { NewDir, Path.Combine(root, "helper"), Path.Combine(root, "selftest") }) if (Directory.Exists(d)) Directory.Delete(d, true);
            if (Directory.Exists(DownDir))
                foreach (var f in Directory.GetFiles(DownDir)) if (!Newer || Path.GetFileName(f) != s.Latest.ZipName) File.Delete(f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log("정리: " + ex.Message); }
    }

    // ---- 확인 ----

    /// <summary>GitHub에서 최신 버전을 봄. proxy = 저장 전에 시험할 값(null이면 저장된 값). 결과는 상태에 남고 예외를 안 냄</summary>
    public async Task Check(string proxy)
    {
        lock (gate) { if (checking || mine == null || Repo == null) return; checking = true; }
        var t0 = Stopwatch.StartNew(); string status = "ok", msg = ""; ReleaseInfo found = null; DateTimeOffset? limit = null;
        try
        {
            using var stop = new CancellationTokenSource(o.CheckTimeout); using var c = UpdateNet.Client(proxy ?? s.Proxy);
            try
            {
                using var r = await UpdateNet.Get(c, o, $"{o.ApiBase}/repos/{Repo}/releases/latest", "application/vnd.github+json", stop.Token).ConfigureAwait(false);
                if ((limit = UpdateNet.LimitedUntil(r)) != null) throw new UpdateError("limited", "GitHub 요청 한도 초과");
                if ((int)r.StatusCode == 404) throw new UpdateError("none", "공개된 버전 없음");
                if (!r.IsSuccessStatusCode) throw new UpdateError((int)r.StatusCode == 407 ? "offline" : "error", (int)r.StatusCode == 407 ? "프록시 인증 실패" : "GitHub 응답 오류 " + (int)r.StatusCode);
                found = UpdateNet.Parse(await UpdateNet.Small(r, 2 << 20, stop.Token).ConfigureAwait(false), mine.Package, mine.Platform, o.Token != null);
                if (UpdatePackage.Compare(found.Version, o.Version) > 0 && (found.ZipUrl == null || found.ShaUrl == null)) throw new UpdateError("error", $"{found.Version} 버전의 파일이 아직 없음");
            }
            catch (OperationCanceledException) { throw new UpdateError("offline", "응답 없음"); }
        }
        catch (UpdateError ex) { status = ex.Kind; msg = ex.Message; found = null; }
        catch (Exception ex) { status = "error"; msg = "확인 실패"; Log("확인: " + ex); }
        lock (gate)
        {
            checking = false; s.CheckedAt = DateTimeOffset.UtcNow; s.Status = status; s.Message = msg; s.LimitUntil = limit;
            if (status is "ok" or "none") { s.OkAt = s.CheckedAt; s.Latest = found; } // 연결 실패면 전에 안 최신 버전을 그대로 둠
            Save();
        }
        Log($"확인 {status} {(found?.Version ?? msg)} {t0.ElapsedMilliseconds}ms");
    }

    // ---- 다운로드·검사 ----

    /// <summary>사용자가 [업데이트]를 눌렀을 때만 부름</summary>
    public void Download()
    {
        ReleaseInfo r; CancellationTokenSource mineCts;
        lock (gate)
        {
            if (phase is "downloading" or "verifying" or "applying") return;
            if (!Newer || mine == null) throw new UpdateError("error", "새 버전 없음");
            r = s.Latest; hidden = false; s.SnoozeVersion = null; s.SnoozeUntil = null; Save();
            if (phase == "ready" && staged == r.Version) return;
            Begin("downloading"); total = r.Size; mineCts = cts;
        }
        Task.Run(() => Work(async ct =>
        {
            if (r.ZipUrl == null || r.ShaUrl == null) throw new UpdateError("error", "다운로드할 파일 없음");
            using var c = UpdateNet.Client(s.Proxy); string sha;
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(o.IdleTimeout);
                try
                {
                    using var q = await UpdateNet.Get(c, o, r.ShaUrl, "application/octet-stream", limit.Token).ConfigureAwait(false);
                    if (!q.IsSuccessStatusCode) throw new UpdateError("error", "해시 파일 다운로드 실패 " + (int)q.StatusCode);
                    sha = UpdatePackage.ShaLine(Encoding.UTF8.GetString(await UpdateNet.Small(q, 4096, limit.Token).ConfigureAwait(false)), r.ZipName);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new UpdateError("offline", "다운로드 응답 없음"); }
            }
            if (r.Digest != null && r.Digest != sha) throw new UpdateError("error", "해시 파일이 GitHub 기록과 다름");
            Directory.CreateDirectory(DownDir); var zip = Path.Combine(DownDir, r.ZipName);
            if (File.Exists(zip) && new FileInfo(zip).Length == r.Size && UpdatePackage.Sha(zip) == sha) lock (gate) got = r.Size; // 전에 다 받아 둔 파일
            else await Fetch(c, r, sha, zip, ct).ConfigureAwait(false);
            Stage(zip, r.Version, ct);
        }, mineCts, false));
    }

    async Task Fetch(HttpClient c, ReleaseInfo r, string sha, string zip, CancellationToken ct)
    {
        var part = zip + ".part"; if (r.Size is <= 0 or > (2L << 30)) throw new UpdateError("error", "파일 크기가 올바르지 않음");
        try
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct); idle.CancelAfter(o.IdleTimeout);
            try
            {
                using var q = await UpdateNet.Get(c, o, r.ZipUrl, "application/octet-stream", idle.Token).ConfigureAwait(false);
                if (!q.IsSuccessStatusCode) throw new UpdateError("error", "다운로드 실패 " + (int)q.StatusCode);
                using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); long n = 0;
                using (var src = await q.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false))
                using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var b = new byte[128 << 10];
                    for (int k; (k = await src.ReadAsync(b, idle.Token).ConfigureAwait(false)) > 0;)
                    {
                        idle.CancelAfter(o.IdleTimeout); n += k; if (n > r.Size) throw new UpdateError("error", "파일 크기가 릴리스와 다름");
                        h.AppendData(b, 0, k); await dst.WriteAsync(b.AsMemory(0, k), idle.Token).ConfigureAwait(false); lock (gate) got = n;
                    }
                }
                if (n != r.Size) throw new UpdateError("offline", "다운로드가 중간에 끊김");
                if (Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant() != sha) throw new UpdateError("error", "다운로드한 파일의 해시가 다름");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new UpdateError("offline", "다운로드 응답 없음"); }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException && ex.InnerException is System.Net.Sockets.SocketException || ex is HttpIOException) { throw new UpdateError("offline", "다운로드가 중간에 끊김", ex); }
            File.Move(part, zip, true);
        }
        finally { try { File.Delete(part); } catch (IOException) { } }
    }

    /// <summary>파일로 업데이트: 손으로 받은 zip. 같은 폴더의 .sha256이 있어야 함</summary>
    public void FromFile(string zip)
    {
        CancellationTokenSource mineCts;
        lock (gate)
        {
            if (mine == null) throw new UpdateError("error", "설치한 앱에서만 업데이트할 수 있음");
            if (phase is "downloading" or "verifying" or "applying") throw new UpdateError("error", "업데이트 진행 중");
            hidden = false; Begin("verifying"); mineCts = cts;
        }
        Task.Run(() => Work(ct =>
        {
            var side = zip + ".sha256"; if (!File.Exists(zip)) throw new UpdateError("error", "파일을 찾을 수 없음");
            if (!File.Exists(side)) throw new UpdateError("error", "같은 폴더에 .sha256 파일이 없음");
            if (new FileInfo(side).Length > 4096) throw new UpdateError("error", "해시 파일 형식이 다름");
            // 검사하는 사이 원본이 바뀌지 않게 우리 폴더로 복사한 것을 검사
            Directory.CreateDirectory(DownDir); var copy = Path.Combine(DownDir, "file.zip"); File.Copy(zip, copy, true);
            try
            {
                if (UpdatePackage.Sha(copy) != UpdatePackage.ShaLine(File.ReadAllText(side), Path.GetFileName(zip))) throw new UpdateError("error", "파일의 해시가 다름");
                Stage(copy, null, ct);
            }
            finally { File.Delete(copy); }
            return Task.CompletedTask;
        }, mineCts, true));
    }

    void Begin(string p) { cts?.Dispose(); cts = new CancellationTokenSource(); phase = p; error = ""; staged = null; stagedFile = false; got = 0; total = 0; }

    async Task Work(Func<CancellationToken, Task> run, CancellationTokenSource c, bool file)
    {
        try { await run(c.Token).ConfigureAwait(false); lock (gate) stagedFile = file; }
        catch (Exception ex)
        {
            bool canceled = c.IsCancellationRequested;
            lock (gate) { phase = canceled ? "idle" : "error"; error = canceled ? "" : ex is UpdateError u ? u.Message : ex is IOException or UnauthorizedAccessException ? "파일을 저장할 수 없음" : "업데이트 실패"; }
            Log(canceled ? "다운로드 취소" : "실패: " + (ex is UpdateError ? ex.Message : ex.ToString()));
        }
    }

    void Stage(string zip, string want, CancellationToken ct)
    {
        lock (gate) phase = "verifying";
        if (Swapper.Held(root)) throw new UpdateError("error", "다른 폴더의 프로그램을 업데이트하는 중");
        var v = UpdatePackage.Unpack(zip, NewDir, o, mine, want); ct.ThrowIfCancellationRequested();
        if (UpdatePackage.Compare(v.Version, o.Version) <= 0) throw new UpdateError("error", $"지금 버전({o.Version})보다 새 버전이 아님");
        lock (gate) { staged = v.Version; phase = "ready"; }
        Log($"{v.Version} 준비됨");
    }

    public void Cancel() { lock (gate) if (phase == "downloading") cts?.Cancel(); }

    /// <summary>[나중에]: 이번 세션 내내, 그리고 며칠 동안 이 버전 안내를 숨김. 더 새 버전이 나오면 다시 안내</summary>
    public void Later()
    {
        lock (gate)
        {
            if (phase is "downloading" or "verifying" or "applying") return;
            hidden = true; if (phase == "error") { phase = "idle"; error = ""; }
            if (Newer) { s.SnoozeVersion = s.Latest.Version; s.SnoozeUntil = DateTimeOffset.UtcNow + o.SnoozeFor; }
            Save(); Log("나중에 " + s.SnoozeVersion);
        }
    }

    public void Configure(bool? auto, string proxy)
    {
        if (proxy != null) UpdateNet.Proxy(proxy); // 형식이 틀리면 저장하지 않음
        lock (gate) { if (auto is { } a) s.Auto = a; if (proxy != null) s.Proxy = proxy.Trim(); Save(); }
    }

    public void Ack() { lock (gate) result = null; try { File.Delete(ResultFile); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    // ---- 교체 ----

    /// <summary>[다시 시작]: 작업 중이면 거절. 도우미를 켠 뒤 창을 닫게 함</summary>
    public void Apply()
    {
        lock (gate) { if (phase != "ready") throw new UpdateError("error", "준비된 업데이트 없음"); phase = "applying"; }
        bool held = false; Process helperRun;
        try
        {
            if (o.Hold() is { } busy) throw new UpdateError("busy", busy);
            held = true;
            if (Swapper.Pending(Path.Combine(root, "swap.json"), o.AppDir) is { } left) throw new UpdateError("error", left);
            UpdatePackage.Check(NewDir, o, mine, staged); // 다운로드한 뒤 시간이 지났을 수 있어 다시 검사
            var now = UpdatePackage.Installed(o.AppDir); var files = UpdatePackage.Installed(NewDir);
            files.RemoveAll(f => o.Skip.Contains(f, StringComparer.OrdinalIgnoreCase) && !File.Exists(UpdatePackage.At(o.AppDir, f)));
            if (!now.Contains(o.Exe)) throw new UpdateError("error", "설치된 파일 목록을 읽을 수 없음 · 다시 설치 필요");
            // 새 버전에 처음 생기는 이름을 사용자가 이미 쓰고 있으면 덮지 않음
            var mineToo = files.FirstOrDefault(f => !now.Contains(f, StringComparer.OrdinalIgnoreCase) && File.Exists(UpdatePackage.At(o.AppDir, f)) && UpdatePackage.Sha(UpdatePackage.At(o.AppDir, f)) != UpdatePackage.Sha(UpdatePackage.At(NewDir, f)));
            if (mineToo != null) throw new UpdateError("error", "프로그램 폴더에 같은 이름의 다른 파일이 있음: " + mineToo);
            Writable(o.AppDir);
            var dir = Path.Combine(root, "helper"); Directory.CreateDirectory(dir); var helper = Path.Combine(dir, o.Exe);
            File.Copy(UpdatePackage.At(o.AppDir, o.Exe), helper, true);
            var plan = new SwapPlan
            {
                AppDir = o.AppDir, Exe = o.Exe, NewDir = NewDir, Root = root, Helper = helper, From = o.Version, To = staged, MarkFile = o.MarkFile, LogFile = o.LogFile, Files = files, Old = now,
                Args = o.RestartArgs(), ClearEnv = o.ClearEnv, SelfTestSeconds = o.SelfTestSeconds, Fault = o.Test ? Environment.GetEnvironmentVariable("TOOLUPDATE_FAULT") : null,
            };
            helperRun = Launch(helper, plan, Path.Combine(root, "plan.json"));
        }
        catch (Exception ex)
        {
            if (held) o.Release();
            bool busy = ex is UpdateError { Kind: "busy" };
            lock (gate) { phase = busy ? "ready" : "error"; if (!busy) { staged = null; error = ex is UpdateError ? ex.Message : "프로그램 폴더에 쓸 수 없음"; } }
            Log("적용 안 함: " + ex.Message); throw ex as UpdateError ?? new UpdateError("error", "프로그램 폴더에 쓸 수 없음", ex);
        }
        Log($"적용 시작 {o.Version} -> {staged}"); o.Close();
        // 창이 끝내 안 닫혀 도우미가 먼저 그만두면(60초) 멈춰 있지 않고 다시 쓸 수 있게 함
        Task.Run(() =>
        {
            using (helperRun) helperRun.WaitForExit();
            lock (gate) { phase = "error"; staged = null; error = UpdatePackage.TryRead<SwapResult>(ResultFile)?.Message ?? "업데이트 실패"; }
            o.Release(); Log("적용 안 됨: " + error);
        });
    }

    static void Writable(string dir)
    {
        var f = Path.Combine(dir, ".update-write-test"); File.WriteAllText(f, ""); File.Delete(f);
    }

    static Process Launch(string exe, SwapPlan p, string file)
    {
        using (var me = Process.GetCurrentProcess()) { p.Pid = me.Id; p.Started = me.StartTime.ToUniversalTime().Ticks; }
        Swapper.WriteAtomic(file, JsonSerializer.Serialize(p, UpdatePackage.Json));
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = p.Root };
        psi.ArgumentList.Add(Swapper.Arg); psi.ArgumentList.Add(file); return Process.Start(psi) ?? throw new IOException("도우미를 켤 수 없음");
    }

    // ---- 화면에 줄 상태 ----
    public JsonObject Snapshot()
    {
        lock (gate)
        {
            bool snoozed = hidden || Newer && s.SnoozeVersion == s.Latest.Version && s.SnoozeUntil > DateTimeOffset.UtcNow;
            bool show = mine != null && phase switch { "idle" => Newer && !snoozed, "ready" or "error" => !hidden, _ => true };
            string at(DateTimeOffset? t) => t?.ToLocalTime().ToString("yyyy-MM-dd'T'HH:mm:sszzz");
            return new JsonObject
            {
                ["supported"] = mine != null, ["online"] = mine != null && Repo != null, ["current"] = o.Version, ["repo"] = Repo,
                ["auto"] = s.Auto, ["proxy"] = s.Proxy, ["checking"] = checking, ["checkedAt"] = at(s.CheckedAt), ["status"] = s.Status, ["message"] = s.Message,
                ["latest"] = s.Latest?.Version, ["hasNew"] = mine != null && Newer, ["size"] = s.Latest?.Size ?? 0,
                ["phase"] = phase, ["got"] = got, ["total"] = total, ["staged"] = staged, ["fromFile"] = stagedFile, ["error"] = error, ["busy"] = o.Busy?.Invoke(),
                ["banner"] = show,
                ["result"] = result == null ? null : new JsonObject { ["ok"] = result.Ok, ["from"] = result.From, ["to"] = result.To, ["message"] = result.Message },
            };
        }
    }
}
