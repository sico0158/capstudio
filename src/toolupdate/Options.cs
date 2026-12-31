// toolupdate: C# 창 도구 공용 업데이터 (.NET 8). 도구 csproj가 소스로 포함해 같이 빌드한다. 쓰는 법은 README.md
using System;
using System.Collections.Generic;

#nullable disable
namespace ToolUpdate;

/// <summary>도구가 정해 주는 값. 필수: Exe, AppDir, DataDir, Version, Hold, Release, Close</summary>
public sealed class UpdateOptions
{
    public string Exe;                    // 실행 파일 이름 "EditorViewer.exe"
    public string AppDir;                 // 프로그램 폴더(exe가 있는 곳). version.json·files.json이 있어야 업데이트할 수 있음
    public string DataDir;                // 사용자 데이터 폴더. 이 안의 update/만 씀
    public string Version;                // 지금 버전 "0.4.1"
    public string LogFile;                // 기록 파일(없으면 안 남김)
    public string MarkFile;               // 설치 표식 파일 이름(있으면 새 버전 번호로 고침)
    public string[] Skip = { "설치.cmd", "install.ps1", "install-dir.ps1", "제거.cmd", "uninstall.ps1" }; // 프로그램 폴더에 이미 있을 때만 바꾸는 설치용 파일
    public string[] ClearEnv = Array.Empty<string>(); // 자가 점검 때 지울 환경 변수
    public Func<string> Hold;             // 교체 직전에 부름. 작업 중이면 그 이름("레벨 가져오는 중")을, 아니면 새 작업을 막고 null
    public Action Release;                // 교체를 시작하지 못했을 때 막은 것을 풂
    public Func<string> Busy;             // 지금 작업 중이면 그 이름, 아니면 null (화면 표시용)
    public Action Close;                  // 저장하고 창을 닫음
    public Func<List<string>> RestartArgs = () => new(); // 다시 켤 때 줄 인자
    public Func<string> Token;            // 비공개 저장소용 읽기 토큰(없으면 공개 저장소로 봄)
    public string ApiBase = "https://api.github.com";
    public string[] Hosts = { "api.github.com", "github.com", ".githubusercontent.com" }; // 이 밖으로는 요청하지 않음
    public bool AllowHttp;                // 시험용: 로컬 모의 서버
    public bool Test;                     // 시험용: 교체 중 고장 넣기 허용
    public TimeSpan CheckTimeout = TimeSpan.FromSeconds(5), CacheFor = TimeSpan.FromHours(6), SnoozeFor = TimeSpan.FromDays(3), IdleTimeout = TimeSpan.FromSeconds(30);
    public int SelfTestSeconds = 60;
}

/// <summary>사람에게 그대로 보일 짧은 이유. Kind: offline·limited·none·error·canceled</summary>
public sealed class UpdateError : Exception
{
    public readonly string Kind;
    public UpdateError(string kind, string message, Exception inner = null) : base(message, inner) { Kind = kind; }
}
