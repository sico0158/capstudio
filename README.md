# CapStudio

화면을 캡처하고 GIF·MP4로 녹화한 뒤 바로 자르고 변환하는 Windows 앱입니다. 트레이에 상주하고 단축키로 실행합니다.

## 설치

1. [Releases](../../releases/latest)에서 `capstudio-<버전>-win-x64.zip`을 받습니다.
2. 압축을 풀고 `설치.cmd`를 실행합니다. 관리자 권한은 필요 없습니다.
3. 바탕화면의 "CapStudio" 바로가기로 켭니다.

- 지원 환경: Windows 10·11 64비트
- .NET 설치: 불필요
- WebView2 런타임: 없으면 `설치.cmd`가 Microsoft 공식 경로로 설치
- FFmpeg: 녹화와 용량 맞춤 GIF에 필요. 앱의 [설치] 버튼이 앱 전용 폴더에만 다운로드

코드 서명이 없어 Windows SmartScreen 경고가 나올 수 있습니다. 받은 파일이 원본인지는 같이 올린 `.sha256` 값으로 확인합니다.

## 기능

- 캡처: 영역, 창, 전체 화면, 직전 영역, 고정 크기, 3초·5초 지연
- 캡처 편집: 도형, 화살표, 형광펜, 번호, 텍스트, 모자이크, 블러, 지우개, 자르기, 투명 비우기
- 핀 고정: 캡처한 그림을 항상 위에 띄움
- 녹화: GIF, MP4(PC 소리 포함), 일시정지
- 영상·GIF 편집기: 구간 자르기, 중간 구간 삭제, 씬 나누기, 영역 자르기, 텍스트, GIF·MP4·WebM 내보내기
- GIF 용량 맞춤: 5MB, 10MB

자세한 사용법은 [사용법.txt](docs/사용법.txt)에 있습니다.

## 업데이트

이 저장소의 최신 버전 번호만 확인하고, 새 버전이 있으면 실행 창 위에 알립니다. 다운로드와 다시 시작은 버튼을 눌렀을 때만 합니다. 새 버전이 켜지지 않으면 이전 버전으로 되돌립니다.

- 자동 확인 끄기, 프록시, 파일로 업데이트: 앱의 [설정] > 프로그램
- 보내는 정보: 없음(GitHub 공개 주소 조회만 사용)

## 데이터

- 설정·프로젝트·기록: `%LOCALAPPDATA%\CapStudio`
- 설치 폴더: `%LOCALAPPDATA%\Programs\CapStudio`

## 빌드

.NET 8 SDK가 필요합니다.

```
dotnet publish src/CapStudio.csproj -c Release -r win-x64 -o out
```

`out\CapStudio.exe`를 켭니다. 직접 빌드한 앱은 업데이트를 확인하지 않습니다.

## 라이선스

- 이 저장소의 코드: [LICENSE](LICENSE)
- 같이 싣는 라이브러리: [LICENSES.md](LICENSES.md), [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)
