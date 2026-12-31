# CapStudio 설치: 이 폴더(푼 꾸러미)의 CapStudio 파일을 설치 폴더(기본 %LOCALAPPDATA%\Programs\CapStudio, 바꿀 수 있음)에 복사하고 바탕화면·시작 메뉴 바로가기를 만든 뒤 켬
# 관리자 권한이 필요 없음. 이미 설치돼 있으면 프로그램 파일만 바꾸고 데이터(%LOCALAPPDATA%\CapStudio: 설정·프로젝트·기록·FFmpeg)는 그대로 둠
# 복사하는 것은 꾸러미 목록(files.json)에 있는 파일뿐임. 꾸러미를 다른 파일이 있는 폴더에 풀었어도 그 파일들은 건드리지 않음
# WebView2 런타임이 없으면 winget → 공식 설치 파일 순서로 설치하고, 둘 다 안 되면 받는 주소를 안내함
# Windows PowerShell 5.1에서 돎(설치.cmd가 부름)
# 설치 폴더 고르기·기억·옮기기는 install-dir.ps1. 데이터 폴더는 고정이고, 고른 설치 폴더는 데이터 폴더의 install-path.txt에 남음
# 무인·시험용: -Dest 설치 폴더(이전 설치는 남김, -Move를 같이 주면 정리), -Data 데이터 폴더, -LinkDir 바로가기 폴더 하나(-Dest와 같이 주고 -Data가 없으면 시험 설치라 기록을 안 남김), -NoStart 안 켬, -Yes 묻지 않음, -WebView2Plan WebView2가 없다고 치고 할 일만 출력(설치 안 함)
param([string]$Dest = '', [string]$Data = '', [string]$LinkDir = '', [switch]$Move, [switch]$NoStart, [switch]$Yes, [switch]$WebView2Plan)
$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
$exeSrc = Join-Path $src 'CapStudio.exe'
if (-not (Test-Path -LiteralPath $exeSrc) -or -not (Test-Path -LiteralPath (Join-Path $src 'install-dir.ps1')) -or -not (Test-Path -LiteralPath (Join-Path $src 'ui\editor.html'))) {
  Write-Output '압축을 먼저 푼 뒤, 푼 폴더에서 설치.cmd를 실행하세요.'
  exit 2
}
. (Join-Path $src 'install-dir.ps1')
$trial = [bool]($Dest -and $LinkDir -and -not $Data)
if (-not $Data) { $Data = Join-Path $env:LOCALAPPDATA 'CapStudio' }
$Data = [IO.Path]::GetFullPath($Data).TrimEnd('\', '/')
$tool = @{ Title = 'CapStudio'; Exe = 'CapStudio.exe'; DirName = 'CapStudio'; Mark = '.capstudio-install'; Data = $Data; LinkName = 'CapStudio.lnk'; LinkDir = $LinkDir; RunName = 'CapStudio'; Legacy = ''; Extra = @('files.json', 'version.json', 'LICENSES.md') }
function Ver($f) { ((Get-Item -LiteralPath $f).VersionInfo.ProductVersion -split '\+')[0] }
$ver = Ver $exeSrc

# ---- 설치할 파일 목록: 꾸러미 목록(files.json)만. 설치용 파일은 복사하지 않음 ----
$skip = @('설치.cmd', 'install.ps1', 'install-dir.ps1')
function PackageFiles($dir) {
  $list = @()
  $fj = Join-Path $dir 'files.json'
  if (Test-Path -LiteralPath $fj) {
    $list = @((Get-Content -LiteralPath $fj -Raw -Encoding UTF8 | ConvertFrom-Json) | ForEach-Object { $_.path })
    $list += @('files.json', 'version.json', 'LICENSES.md')
  } else {
    # 목록 없이 개발 폴더에서 돌릴 때: 알려진 이름만
    $list = @('CapStudio.exe', '사용법.txt', '제거.cmd', 'uninstall.ps1', 'LICENSES.md')
    if (Test-Path -LiteralPath (Join-Path $dir 'ui')) { $list += @(Get-ChildItem -LiteralPath (Join-Path $dir 'ui') -Recurse -File | ForEach-Object { 'ui/' + $_.FullName.Substring((Join-Path $dir 'ui').Length + 1).Replace('\', '/') }) }
  }
  # 목록에 폴더 밖을 가리키는 경로가 있으면 버림
  @($list | Where-Object { $_ -and ($_ -notmatch '(^|[\\/])\.\.([\\/]|$)') -and ($_ -notmatch '^[\\/]') -and ($_ -notmatch ':') -and ($skip -notcontains $_) } | Select-Object -Unique)
}
$files = PackageFiles $src

# ---- 설치 폴더 정하기. 우리가 설치한 적 없는 폴더(설치 표식 없음)에 같은 이름의 파일이 있거나 쓸 수 없는 폴더면 멈춤 ----
$plan = Get-InstallPlan $tool $Dest ([bool]$Move) ([bool]$Yes) $trial $ver $files $src
if ($plan.Message) { Write-Output $plan.Message }
if ($plan.Exit) { exit $plan.Exit }
$Dest = $plan.Dest
$exeDest = Join-Path $Dest 'CapStudio.exe'
$mark = Join-Path $Dest '.capstudio-install'
$ours = Test-Path -LiteralPath $mark

# ---- WebView2 런타임 ----
$wvKey = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
$wvUrl = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703'
function WebView2Version {
  foreach ($k in @("HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\$wvKey", "HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$wvKey", "HKCU:\Software\Microsoft\EdgeUpdate\Clients\$wvKey")) {
    try { $v = (Get-ItemProperty -Path $k -Name pv -ErrorAction Stop).pv; if ($v -and $v -ne '0.0.0.0') { return $v } } catch { }
  }
  return $null
}
function Install-WebView2 {
  $winget = Get-Command winget -ErrorAction SilentlyContinue
  if ($WebView2Plan) {
    if ($winget) { Write-Output 'WEBVIEW2 PLAN: winget install --id Microsoft.EdgeWebView2Runtime' } else { Write-Output 'WEBVIEW2 PLAN: winget 없음' }
    Write-Output "WEBVIEW2 PLAN: 공식 설치 파일 $wvUrl"
    Write-Output 'WEBVIEW2 PLAN: 안내'
    return
  }
  if ($winget) {
    Write-Output 'WebView2 런타임을 설치합니다(winget).'
    try { & winget install --id Microsoft.EdgeWebView2Runtime -e --silent --accept-source-agreements --accept-package-agreements | Out-Null } catch { }
    if (WebView2Version) { return }
  }
  Write-Output 'WebView2 런타임을 설치합니다(Microsoft 공식 설치 파일).'
  $boot = Join-Path $env:TEMP 'MicrosoftEdgeWebview2Setup.exe'
  try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $wvUrl -OutFile $boot -UseBasicParsing
    $sig = Get-AuthenticodeSignature $boot
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'Microsoft Corporation') { throw '서명 확인 실패' }
    Start-Process $boot -ArgumentList '/silent', '/install' -Wait
  } catch { Write-Output "WebView2 자동 설치 실패: $($_.Exception.Message)" }
  finally { Remove-Item $boot -Force -ErrorAction SilentlyContinue }
}
$wv = WebView2Version
if ($WebView2Plan) { Install-WebView2 }
elseif (-not $wv) {
  Install-WebView2
  $wv = WebView2Version
  if (-not $wv) {
    Write-Output 'WebView2 런타임이 없어 CapStudio 화면을 띄울 수 없습니다.'
    Write-Output "아래 주소에서 'Evergreen Bootstrapper'를 받아 설치한 뒤 설치.cmd를 다시 실행하세요."
    Write-Output 'https://developer.microsoft.com/microsoft-edge/webview2/'
    exit 5
  }
}

# ---- 변환·녹화 중이면 설치하지 않음 ----
function Busy { $m = $null; try { if ([Threading.Mutex]::TryOpenExisting('CapStudio.Busy', [ref]$m)) { $m.Dispose(); return $true } } catch { }; return $false }
if (Busy) { Write-Output 'CapStudio가 변환·녹화 작업 중이라 설치를 멈춥니다. 작업이 끝난 뒤 다시 실행하세요.'; Write-Output 'INSTALL BLOCKED BUSY'; exit 3 }

# ---- 켜져 있는 설치본은 스스로 끄게 한 뒤 진행(설치 폴더 exe에만 요청, 다른 프로세스를 찾아 끄지 않음) ----
# 옮기는 설치면 이전 폴더의 exe에도 요청함. 데이터 폴더를 따로 준 설치는 그 데이터 폴더로 켠 프로그램만 끔
$quit = if (Test-SameDir $Data (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CapStudio')) { '--quit' } else { "--data `"$Data`" --quit" }
foreach ($exe in (Get-ExePaths $tool $plan)) {
  if (-not (Test-Path -LiteralPath $exe)) { continue }
  $q = Start-Process $exe -ArgumentList $quit -Wait -PassThru -WindowStyle Hidden
  if ($q.ExitCode -eq 3) { Write-Output 'CapStudio가 변환·녹화 작업 중이라 설치를 멈춥니다. 작업이 끝난 뒤 다시 실행하세요.'; Write-Output 'INSTALL BLOCKED BUSY'; exit 3 }
  if ($q.ExitCode -eq 5) { Write-Output 'CapStudio가 업데이트를 적용하는 중이라 설치를 멈춥니다. 잠시 뒤 다시 실행하세요.'; exit 3 }
  if ($q.ExitCode -ne 0) { Write-Output 'CapStudio가 꺼지지 않아 설치를 멈춥니다. 트레이 아이콘 메뉴에서 종료한 뒤 다시 실행하세요.'; exit 3 }
}

$old = $null
foreach ($exe in (Get-ExePaths $tool $plan)) { if (-not $old -and (Test-Path -LiteralPath $exe)) { $old = Ver $exe } }
# 새 폴더에 복사하다 실패하면 복사한 것을 도로 지움(이미 설치돼 있던 폴더는 그대로 두고 다시 설치하게 함)
function Undo { if (-not $ours) { Remove-InstalledFiles $tool $Dest $files | Out-Null } }
if (Test-SameDir $src $Dest) {
  # 꾸러미를 푼 폴더를 그대로 설치 폴더로 고름: 복사 없이 표식만 남김
  Set-Content -LiteralPath $mark -Value $ver -Encoding UTF8
} else {
  New-Item -ItemType Directory -Force $Dest | Out-Null
  # 표식은 복사 전에 남김: 복사가 중간에 실패해도 다시 설치·제거할 수 있게
  Set-Content -LiteralPath $mark -Value $ver -Encoding UTF8
  # 지난 버전이 설치한 파일 중 새 목록에 없는 것만 지움(지난 설치의 files.json 기준)
  $was = if ($ours) { @(PackageFiles $Dest) } else { @() }
  foreach ($rel in $was) {
    if ($files -notcontains $rel) { Remove-Item -LiteralPath (Join-Path $Dest $rel) -Force -ErrorAction SilentlyContinue }
  }
  foreach ($rel in $files) {
    $from = Join-Path $src $rel
    if (-not (Test-Path -LiteralPath $from -PathType Leaf)) { if ($rel -eq 'LICENSES.md' -or $rel -eq 'version.json' -or $rel -eq 'files.json') { continue }; Write-Output "꾸러미에 파일이 없습니다: $rel"; Undo; exit 4 }
    $to = Join-Path $Dest $rel
    New-Item -ItemType Directory -Force (Split-Path $to -Parent) | Out-Null
    try { Copy-Item -LiteralPath $from -Destination $to -Force } catch { Write-Output "파일 복사 실패: $rel ($($_.Exception.Message))"; Undo; exit 4 }
  }
  Set-Content -LiteralPath $mark -Value $ver -Encoding UTF8
  # 중단된 업데이트 기록이 이 설치 폴더의 것이면 지움: 남겨 두면 처음 켤 때 방금 설치한 파일을 옛 버전으로 되돌림
  $swap = Join-Path $Data 'update\swap.json'
  if (Test-Path -LiteralPath $swap) {
    try {
      $at = (Get-Content -LiteralPath $swap -Raw -Encoding UTF8 | ConvertFrom-Json).appDir
      if ((Test-SameDir $at $Dest) -or ((Test-Moving $plan) -and (Test-SameDir $at $plan.Prev))) { Remove-Item -LiteralPath $swap -Force }
    } catch { Write-Output "중단된 업데이트 기록을 확인하지 못했습니다: $($_.Exception.Message)" }
  }
}
# 받은 zip에서 온 인터넷 표시를 지워 켤 때마다 경고가 뜨지 않게 함
foreach ($rel in $files) { Unblock-File -LiteralPath (Join-Path $Dest $rel) -ErrorAction SilentlyContinue }

$dirs = Get-LinkDirs $tool
$sh = New-Object -ComObject WScript.Shell
$made = @()
foreach ($d in $dirs) {
  New-Item -ItemType Directory -Force $d | Out-Null
  $lnk = Join-Path $d 'CapStudio.lnk'
  $s = $sh.CreateShortcut($lnk)
  $s.TargetPath = $exeDest; $s.WorkingDirectory = $Dest; $s.IconLocation = "$exeDest,0"; $s.Description = 'CapStudio 화면 캡처·녹화·GIF 편집'
  $s.Save()
  $made += $lnk
}

if ($old) { Write-Output "CapStudio $old → $ver 바꿈. 설정·프로젝트·기록은 그대로입니다." } else { Write-Output "CapStudio $ver 설치함" }
Write-Output "위치: $Dest"
if ($wv) { Write-Output "WebView2: $wv" }
foreach ($l in $made) { Write-Output "바로가기: $l" }
Complete-InstallDir $tool $plan $src
Write-Output "INSTALL OK $ver"
if (-not $NoStart) { Start-Process $exeDest -WorkingDirectory $Dest }
exit 0
