// 업데이트 파일(dist.js가 만든 zip) 검사: 해시, 폴더 밖 경로, 파일 목록(files.json) 해시, 이름·버전
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

#nullable disable
namespace ToolUpdate;

public sealed class PackFile
{
    public string Path { get; set; }
    public long Size { get; set; }
    public string Sha256 { get; set; }
}

/// <summary>꾸러미 맨 위 version.json. Repo는 "소유자/이름"(없으면 인터넷 확인을 안 함)</summary>
public sealed class PackVersion
{
    public string Name { get; set; }
    public string Package { get; set; }
    public string Version { get; set; }
    public string Platform { get; set; }
    public string Repo { get; set; }
}

static class UpdatePackage
{
    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public const string ListName = "files.json", VersionName = "version.json";
    const long MaxTotal = 2L << 30;

    public static T Read<T>(string file) => JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json);
    public static T TryRead<T>(string file) where T : class { try { return File.Exists(file) ? Read<T>(file) : null; } catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; } }

    public static string Sha(string file) { using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant(); }

    // 못 쓰는 글자, 빈 마디·"."·"..", 점·빈칸으로 끝나는 마디, 장치 이름
    static readonly Regex BadName = new(@"[<>:""|?*\\\x00-\x1f]|(^|/)(\.{0,2}|[^/]*[. ])(/|$)|(^|/)(con|prn|aux|nul|com\d|lpt\d)(\.[^/]*)?(/|$)", RegexOptions.IgnoreCase);
    /// <summary>프로그램 폴더 안을 가리키는 '/' 상대 경로인지</summary>
    public static bool Safe(string rel) => !string.IsNullOrEmpty(rel) && rel.Length < 240 && !BadName.IsMatch(rel);
    public static string At(string dir, string rel) => Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));

    public static int Compare(string a, string b) => Version.Parse(a).CompareTo(Version.Parse(b));

    /// <summary>.sha256 파일 글에서 해시. 파일 이름이 다르면 거절</summary>
    public static string ShaLine(string text, string zipName)
    {
        var m = Regex.Match(text ?? "", @"^\uFEFF?([0-9a-fA-F]{64})[ \t]+\*?([^\r\n]+?)\s*$");
        if (!m.Success || !m.Groups[2].Value.Equals(zipName, StringComparison.OrdinalIgnoreCase)) throw new UpdateError("error", "해시 파일 형식이 다름");
        return m.Groups[1].Value.ToLowerInvariant();
    }

    static UpdateError Bad(string why) => new("error", "업데이트 파일 오류: " + why);

    /// <summary>zip을 dir에 풀고 전부 검사. 통과하면 버전 정보. want가 있으면 그 버전이어야 함</summary>
    public static PackVersion Unpack(string zip, string dir, UpdateOptions o, PackVersion mine, string want)
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        try
        {
            using var z = ZipFile.OpenRead(zip); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); long total = 0;
            if (z.Entries.Count > 20000) throw Bad("파일이 너무 많음");
            foreach (var e in z.Entries)
            {
                if (!Safe(e.FullName) || !seen.Add(e.FullName)) throw Bad("허용하지 않는 경로");
                if ((total += e.Length) > MaxTotal) throw Bad("파일이 너무 큼");
                var to = At(dir, e.FullName); Directory.CreateDirectory(Path.GetDirectoryName(to));
                e.ExtractToFile(to, false);
            }
        }
        catch (InvalidDataException ex) { throw new UpdateError("error", "업데이트 파일이 손상됨", ex); }
        return Check(dir, o, mine, want);
    }

    /// <summary>푼 폴더 검사(교체 직전에 한 번 더 부름)</summary>
    public static PackVersion Check(string dir, UpdateOptions o, PackVersion mine, string want)
    {
        PackVersion v; List<PackFile> list;
        try { v = Read<PackVersion>(At(dir, VersionName)); list = Read<List<PackFile>>(At(dir, ListName)); }
        catch (Exception ex) when (ex is IOException or JsonException) { throw new UpdateError("error", "업데이트 파일 오류: 버전 정보 없음", ex); }
        if (v == null || list == null || v.Name != mine.Name || v.Package != mine.Package || v.Platform != mine.Platform) throw Bad("다른 프로그램의 파일");
        if (!Regex.IsMatch(v.Version ?? "", @"^\d{1,6}\.\d{1,6}\.\d{1,6}$") || want != null && v.Version != want) throw Bad("버전이 다름");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { VersionName, ListName };
        foreach (var f in list)
        {
            if (f == null || !Safe(f.Path) || !names.Add(f.Path)) throw Bad("파일 목록이 잘못됨");
            var at = At(dir, f.Path); var fi = new FileInfo(at);
            if (!fi.Exists || fi.Length != f.Size || !string.Equals(Sha(at), f.Sha256, StringComparison.OrdinalIgnoreCase)) throw Bad("파일 해시가 다름");
        }
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            if (!names.Contains(Path.GetRelativePath(dir, f).Replace(Path.DirectorySeparatorChar, '/'))) throw Bad("목록에 없는 파일");
        var exe = At(dir, o.Exe); if (!names.Contains(o.Exe) || !File.Exists(exe)) throw Bad("실행 파일 없음");
        var inner = FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0];
        if (inner != v.Version) throw Bad("실행 파일 버전이 다름");
        return v;
    }

    /// <summary>프로그램 폴더에 깔린 파일(files.json 목록 + 목록에 안 든 둘)</summary>
    public static List<string> Installed(string dir)
    {
        var list = (TryRead<List<PackFile>>(At(dir, ListName)) ?? new()).Where(f => f != null && Safe(f.Path)).Select(f => f.Path).ToList();
        list.Add(ListName); list.Add(VersionName); return list;
    }
}
