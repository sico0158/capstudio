# 같이 싣는 실행 환경·라이브러리 라이선스

CapStudio 꾸러미에 같이 싣는 것입니다. 꾸러미 맨 위에 `LICENSES.md`로 실립니다. 실행 환경과 라이브러리는 `CapStudio.exe` 한 파일 안에 묶여 있습니다.

| 이름 | 버전 | 라이선스 | 원문 |
| --- | --- | --- | --- |
| .NET 실행 환경 (Microsoft.NETCore.App, Microsoft.WindowsDesktop.App) | 8.0.25 | MIT | https://github.com/dotnet/runtime/blob/main/LICENSE.TXT |
| Microsoft.Web.WebView2 SDK | 1.0.4402.50 | BSD-3-Clause 형식 (Microsoft) | https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4402.50/License |
| NAudio.Wasapi, NAudio.Core | 2.2.1 | MIT | https://github.com/naudio/NAudio/blob/master/license.txt |
| CUI (화면 색·크기 값) | - | MIT, Copyright (c) 2026 The CUI authors | https://github.com/yappologistic/CUI |
| Pretendard (글꼴, Regular·Medium TTF를 `ui/fonts/`에 실음, 원문 `ui/fonts/Pretendard-LICENSE.txt`) | 1.3.9 | SIL OFL 1.1 | https://github.com/orioncactus/pretendard/blob/main/LICENSE |

- WebView2 런타임은 싣지 않습니다. Windows 10·11에 깔린 Microsoft Edge WebView2 런타임을 쓰고, 없으면 `설치.cmd`가 Microsoft 공식 경로(winget 또는 공식 설치 파일)로 설치합니다.
- FFmpeg는 싣지 않습니다. PC에 설치된 FFmpeg를 찾아 쓰고, 없으면 사용자가 [설치]를 눌렀을 때 gyan.dev essentials 빌드(9.0.2, GPLv3)를 앱 전용 폴더 `%LOCALAPPDATA%\CapStudio\bin\`에만 받습니다. 받은 파일은 고정해 둔 SHA-256과 같을 때만 쓰고, 라이선스 원문은 같은 폴더 `FFMPEG-LICENSE.txt`에 둡니다. 원문: https://www.gyan.dev/ffmpeg/builds/ , https://www.ffmpeg.org/legal.html
- 편집기 화면(`ui/editor.html`, `ui/mux.html`, `ui/mux.js`)은 GIF Studio Desktop 4.1.2에서 옮긴 것입니다. GIF Studio는 CapStudio 제작자가 직접 만든 앱이라 제3자 라이선스 표기 대상이 아닙니다.
- 화면 스타일 `ui/cui.css`는 CUI의 색·크기·시간 값을 옮겨 직접 작성한 파일입니다. CUI 코드는 싣지 않습니다.
- 라이선스 원문은 `THIRD-PARTY-NOTICES.txt`에 있습니다.
