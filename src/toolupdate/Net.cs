// 바깥 접속: 프록시(설정 값 → 환경 변수 → Windows 설정), 주소 제한, 다른 주소로 넘어갈 때 토큰 떼기, GitHub 최신 릴리스 읽기
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

#nullable disable
namespace ToolUpdate;

/// <summary>최신 릴리스 하나. 주소는 받을 때 다시 검사함</summary>
public sealed class ReleaseInfo
{
    public string Version { get; set; }
    public string ZipName { get; set; }
    public string ZipUrl { get; set; }
    public string ShaUrl { get; set; }
    public string Digest { get; set; } // GitHub가 적어 준 SHA-256(없을 수 있음)
    public long Size { get; set; }
}

static class UpdateNet
{
    static readonly Regex ProxyRe = new(@"^(?:(https?)://)?([A-Za-z0-9.\-]+|\[[0-9a-fA-F:]+\]):(\d{1,5})/?$");

    /// <summary>프록시 글 검사. 빈 글이면 null(자동). 계정·비밀번호는 저장하지 않게 받지 않음(Windows 로그인으로 인증)</summary>
    public static Uri Proxy(string text)
    {
        text = (text ?? "").Trim(); if (text.Length == 0) return null;
        if (text.Contains('@')) throw new UpdateError("error", "프록시 주소에 계정을 입력할 수 없음");
        var m = ProxyRe.Match(text);
        if (!m.Success || int.Parse(m.Groups[3].Value) is < 1 or > 65535) throw new UpdateError("error", "프록시 주소는 주소:포트 형식");
        return new Uri($"{(m.Groups[1].Success ? m.Groups[1].Value : "http")}://{m.Groups[2].Value}:{m.Groups[3].Value}");
    }

    public static HttpClient Client(string proxy)
    {
        // HttpClient.DefaultProxy = HTTPS_PROXY 같은 환경 변수, 없으면 Windows 인터넷 설정(자동 구성 스크립트 포함)
        var p = Proxy(proxy);
        IWebProxy use = p != null ? new WebProxy(p) : HttpClient.DefaultProxy;
        var h = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = true, Proxy = use, DefaultProxyCredentials = CredentialCache.DefaultCredentials,
            AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(15),
        };
        return new HttpClient(h, true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static bool Allowed(UpdateOptions o, Uri u)
    {
        if (u.Scheme != "https" && !(o.AllowHttp && u.Scheme == "http")) return false;
        if (u.UserInfo.Length > 0) return false;
        return o.Hosts.Any(h => h.StartsWith('.') ? u.Host.EndsWith(h, StringComparison.OrdinalIgnoreCase) : u.Host.Equals(h, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>GET. 넘어가는 주소마다 허용 목록을 다시 보고, 처음 주소와 서버가 다르면 토큰을 뗌</summary>
    public static async Task<HttpResponseMessage> Get(HttpClient c, UpdateOptions o, string url, string accept, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) throw new UpdateError("error", "다운로드 주소가 올바르지 않음");
        string first = u.Authority, token = o.Token?.Invoke();
        for (int i = 0; ; i++)
        {
            if (!Allowed(o, u)) throw new UpdateError("error", "허용하지 않는 주소: " + u.Host);
            using var q = new HttpRequestMessage(HttpMethod.Get, u);
            q.Headers.UserAgent.ParseAdd("tool-updater"); q.Headers.Accept.ParseAdd(accept);
            if (!string.IsNullOrEmpty(token) && u.Authority == first) q.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            HttpResponseMessage r;
            try { r = await c.SendAsync(q, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false); }
            catch (HttpRequestException ex) { throw Explain(ex); }
            if ((int)r.StatusCode is 301 or 302 or 303 or 307 or 308 && r.Headers.Location is { } to)
            {
                r.Dispose(); if (i >= 5) throw new UpdateError("error", "주소 이동이 너무 많음");
                u = to.IsAbsoluteUri ? to : new Uri(u, to); continue;
            }
            return r;
        }
    }

    public static UpdateError Explain(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException) if (e is AuthenticationException) return new UpdateError("error", "서버 인증서 확인 실패", ex);
        if (ex.Message.Contains("407")) return new UpdateError("offline", "프록시 인증 실패", ex);
        return new UpdateError("offline", "인터넷 연결 안 됨", ex);
    }

    public static async Task<byte[]> Small(HttpResponseMessage r, int max, CancellationToken ct)
    {
        try
        {
            using var s = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false); using var ms = new MemoryStream(); var b = new byte[16 << 10];
            for (int n; (n = await s.ReadAsync(b, ct).ConfigureAwait(false)) > 0;) { ms.Write(b, 0, n); if (ms.Length > max) throw new UpdateError("error", "응답이 너무 큼"); }
            return ms.ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException) { throw Explain(ex); }
    }

    /// <summary>요청 한도에 걸렸으면 풀리는 때</summary>
    public static DateTimeOffset? LimitedUntil(HttpResponseMessage r)
    {
        if ((int)r.StatusCode is not (403 or 429)) return null;
        string H(string k) => r.Headers.TryGetValues(k, out var v) ? v.FirstOrDefault() : null;
        if (int.TryParse(H("Retry-After"), out var sec)) return DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(sec, 1, 86400));
        if (H("X-RateLimit-Remaining") == "0" && long.TryParse(H("X-RateLimit-Reset"), out var at))
        {
            var t = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(at, 0, 253402300799)); var max = DateTimeOffset.UtcNow.AddDays(1);
            return t > max ? max : t;
        }
        return null;
    }

    static readonly Regex Tag = new(@"^v(\d{1,6})\.(\d{1,6})\.(\d{1,6})$");

    /// <summary>GET /repos/{저장소}/releases/latest 답 읽기. 초안·시험판은 GitHub가 이미 뺌</summary>
    public static ReleaseInfo Parse(byte[] json, string package, string platform, bool viaApi)
    {
        try
        {
            using var d = JsonDocument.Parse(json); var root = d.RootElement; var m = Tag.Match(root.GetProperty("tag_name").GetString() ?? "");
            if (!m.Success) throw new UpdateError("error", "릴리스 버전 형식이 다름");
            var v = $"{int.Parse(m.Groups[1].Value)}.{int.Parse(m.Groups[2].Value)}.{int.Parse(m.Groups[3].Value)}"; var zip = $"{package}-{v}-{platform}.zip";
            var info = new ReleaseInfo { Version = v, ZipName = zip };
            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString(); var url = a.GetProperty(viaApi ? "url" : "browser_download_url").GetString();
                if (name == zip)
                {
                    info.ZipUrl = url; info.Size = a.GetProperty("size").GetInt64();
                    if (a.TryGetProperty("digest", out var g) && g.ValueKind == JsonValueKind.String && g.GetString().StartsWith("sha256:", StringComparison.Ordinal)) info.Digest = g.GetString()[7..].ToLowerInvariant();
                }
                else if (name == zip + ".sha256") info.ShaUrl = url;
            }
            return info;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { throw new UpdateError("error", "릴리스 정보를 읽을 수 없음", ex); }
    }
}
