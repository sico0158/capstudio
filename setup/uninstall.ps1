# CapStudio 제거: 설치 폴더(설치할 때 고른 폴더, 기본 %LOCALAPPDATA%\Programs\CapStudio)에 설치한 파일·바로가기·Windows 시작 시 실행 등록·앱 전용 FFmpeg(%LOCALAPPDATA%\CapStudio\bin)를 지움
# 설치 폴더 찾는 순서: 이 스크립트가 놓인 폴더(설치 표식이 있을 때만) → 설치 때 남긴 기록(데이터 폴더 install-path.txt)·바로가기 → 기본 폴더
# 설치 표식(.capstudio-install)이 있는 폴더에서, 설치 목록(files.json)에 있는 파일만 지움
#   (꾸러미를 푼 폴더에서 실행해도 그 폴더는 건드리지 않음. 설치 폴더에 사용자가 넣은 다른 파일은 남김)
# 설정·프로젝트·기록은 물어본 뒤에만 지움. 저장한 캡처·GIF·영상은 지우지 않음(사진·동영상 폴더, 데이터 폴더 안 saved 모두)
# Windows PowerShell 5.1에서 돎(제거.cmd가 부름)
# 시험용: -Dest 설치 폴더, -Data 데이터 폴더, -LinkDir 바로가기 폴더 하나, -Yes 묻지 않음(데이터는 남김), -RemoveData 데이터도 지움, -KeepRun 시작 시 실행 등록을 건드리지 않음
param([string]$Dest = '', [string]$Data = '', [string]$LinkDir = '', [switch]$Yes, [switch]$RemoveData, [switch]$KeepRun)
$ErrorActionPreference = 'Stop'
if (-not $Data) { $Data = Join-Path $env:LOCALAPPDATA 'CapStudio' }
$record = Join-Path $Data 'install-path.txt'
if (-not $Dest -and (Test-Path -LiteralPath (Join-Path $PSScriptRoot '.capstudio-install'))) { $Dest = $PSScriptRoot }
if (-not $Dest -and (Test-Path -LiteralPath $record -PathType Leaf)) {
  try {
    $r = ([IO.File]::ReadAllText($record, [Text.Encoding]::UTF8)).Trim([char]0xFEFF, ' ', "`r", "`n", "`t")
    if ($r -and [IO.Path]::IsPathRooted($r) -and (Test-Path -LiteralPath (Join-Path $r '.capstudio-install') -PathType Leaf)) { $Dest = [IO.Path]::GetFullPath($r) }
  } catch { }
}
if (-not $Dest) {
  $wsh = New-Object -ComObject WScript.Shell
  foreach ($d in $(if ($LinkDir) { @($LinkDir) } else { @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs')) })) {
    $lnk = Join-Path $d 'CapStudio.lnk'
    if ($Dest -or -not (Test-Path -LiteralPath $lnk)) { continue }
    try { $r = Split-Path $wsh.CreateShortcut($lnk).TargetPath -Parent; if (Test-Path -LiteralPath (Join-Path $r '.capstudio-install')) { $Dest = $r } } catch { }
  }
}
if (-not $Dest) { $Dest = Join-Path $env:LOCALAPPDATA 'Programs\CapStudio' }
$Dest = [IO.Path]::GetFullPath($Dest); $Data = [IO.Path]::GetFullPath($Data).TrimEnd('\', '/')
$exe = Join-Path $Dest 'CapStudio.exe'
$mark = Join-Path $Dest '.capstudio-install'
# 표식만 있으면 대상임(설치가 중간에 실패해 exe가 없는 경우도 정리할 수 있게)
if (-not (Test-Path -LiteralPath $mark)) { Write-Output "설치된 CapStudio를 찾지 못했습니다: $Dest"; exit 2 }

function Busy { $m = $null; try { if ([Threading.Mutex]::TryOpenExisting('CapStudio.Busy', [ref]$m)) { $m.Dispose(); return $true } } catch { }; return $false }
if (Busy) { Write-Output 'CapStudio가 변환·녹화 작업 중이라 제거를 멈춥니다. 작업이 끝난 뒤 다시 실행하세요.'; exit 3 }

# 지울 파일: 설치 목록(files.json)에 있는 것과 설치가 만든 것만
$files = @()
$fj = Join-Path $Dest 'files.json'
if (Test-Path -LiteralPath $fj) { try { $files = @((Get-Content -LiteralPath $fj -Raw -Encoding UTF8 | ConvertFrom-Json) | ForEach-Object { $_.path }) } catch { $files = @() } }
if ($files.Count -eq 0) {
  $files = @('CapStudio.exe', '사용법.txt', '제거.cmd', 'uninstall.ps1')
  if (Test-Path -LiteralPath (Join-Path $Dest 'ui')) { $files += @(Get-ChildItem -LiteralPath (Join-Path $Dest 'ui') -Recurse -File | ForEach-Object { 'ui/' + $_.FullName.Substring((Join-Path $Dest 'ui').Length + 1).Replace('\', '/') }) }
}
$files += @('files.json', 'version.json', 'LICENSES.md', '.capstudio-install')
$files = @($files | Where-Object { $_ -and ($_ -notmatch '(^|[\\/])\.\.([\\/]|$)') -and ($_ -notmatch '^[\\/]') -and ($_ -notmatch ':') } | Select-Object -Unique)

if (-not $Yes) {
  $a = Read-Host "CapStudio를 제거합니다($Dest). 계속하려면 y"
  if ($a -ne 'y') { Write-Output '그만둠'; exit 1 }
  if (-not $RemoveData) { $b = Read-Host '설정·프로젝트·기록도 지우려면 y, 남기려면 Enter (저장한 캡처·영상은 남습니다)'; if ($b -eq 'y') { $RemoveData = $true } }
}

# 데이터 폴더를 따로 준 제거는 그 데이터 폴더로 켠 프로그램만 끔
$quit = if ($Data -ieq (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CapStudio')) { '--quit' } else { "--data `"$Data`" --quit" }
$q = if (Test-Path -LiteralPath $exe) { Start-Process $exe -ArgumentList $quit -Wait -PassThru -WindowStyle Hidden } else { $null }
if ($q -and $q.ExitCode -eq 5) { Write-Output 'CapStudio가 업데이트를 적용하는 중이라 제거를 멈춥니다. 잠시 뒤 다시 실행하세요.'; exit 3 }
if ($q -and $q.ExitCode -ne 0) { Write-Output 'CapStudio가 꺼지지 않아 제거를 멈춥니다. 트레이 아이콘 메뉴에서 종료한 뒤 다시 실행하세요.'; exit 3 }

# 바로가기: CapStudio.exe를 가리키는 것만 지움
$dirs = if ($LinkDir) { @($LinkDir) } else { @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs')) }
$sh = New-Object -ComObject WScript.Shell
foreach ($d in $dirs) {
  $lnk = Join-Path $d 'CapStudio.lnk'
  if (Test-Path -LiteralPath $lnk) { try { if ($sh.CreateShortcut($lnk).TargetPath -ieq $exe) { Remove-Item -LiteralPath $lnk -Force; Write-Output "바로가기 삭제: $lnk" } } catch { } }
}
# Windows 시작 시 실행 등록
if (-not $KeepRun) {
  $run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
  try { $v = (Get-ItemProperty -Path $run -Name CapStudio -ErrorAction Stop).CapStudio; if ($v -and $v.ToLower().Contains($exe.ToLower())) { Remove-ItemProperty -Path $run -Name CapStudio; Write-Output '시작 시 실행 등록 삭제' } } catch { }
}
# 앱 전용 FFmpeg·임시 파일·업데이트가 받은 파일과 백업은 항상 지움(업데이트 설정 state.json은 데이터로 남김)
foreach ($n in @('bin', 'work', 'update\new', 'update\download', 'update\helper', 'update\selftest', 'update\backup', 'update\swap.json', 'update\plan.json', 'update\result.json')) { $p = Join-Path $Data $n; if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Recurse -Force -ErrorAction SilentlyContinue; Write-Output "삭제: $p" } }
# 설치 폴더 기록이 지금 지우는 폴더의 것이면 지움
if (Test-Path -LiteralPath $record) { try { if ([IO.File]::ReadAllText($record, [Text.Encoding]::UTF8).Trim().TrimEnd('\') -ieq $Dest.TrimEnd('\')) { Remove-Item -LiteralPath $record -Force } } catch { } }
# 화면 저장소(webview)에는 편집기 프로젝트·히스토리·프리셋이 들어 있어 데이터를 남길 때는 캐시만 지움
$prof = Join-Path $Data 'webview\EBWebView'
foreach ($n in @('Default\Cache', 'Default\Code Cache', 'Default\GPUCache', 'GrShaderCache', 'ShaderCache', 'GraphiteDawnCache')) {
  $p = Join-Path $prof $n; if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Recurse -Force -ErrorAction SilentlyContinue }
}
# 나머지 데이터는 고른 경우에만. 저장한 캡처·영상(saved)은 그때도 남김
if ($RemoveData -and (Test-Path -LiteralPath $Data)) {
  foreach ($it in @(Get-ChildItem -LiteralPath $Data -Force)) { if ($it.Name -ine 'saved') { Remove-Item -LiteralPath $it.FullName -Recurse -Force -ErrorAction SilentlyContinue } }
  $saved = Join-Path $Data 'saved'
  if ((Test-Path -LiteralPath $saved) -and @(Get-ChildItem -LiteralPath $saved -Recurse -File -Force).Count -gt 0) { Write-Output "저장한 캡처·영상 남김: $saved" }
  else { Remove-Item -LiteralPath $Data -Recurse -Force -ErrorAction SilentlyContinue }
  Write-Output "데이터 삭제: $Data"
}
elseif (Test-Path -LiteralPath $Data) { Write-Output "데이터 남김: $Data" }

# 설치한 파일 삭제: 이 스크립트(와 제거.cmd)가 그 안에서 돌고 있을 수 있어 끝난 뒤 따로 지움. 경로는 환경 변수와 목록 파일로 넘김
$listFile = Join-Path $env:TEMP ('capstudio-uninstall-' + [Guid]::NewGuid().ToString('N').Substring(0, 8) + '.txt')
Set-Content -LiteralPath $listFile -Value $files -Encoding UTF8
$helper = Join-Path $env:TEMP ('capstudio-uninstall-' + [Guid]::NewGuid().ToString('N').Substring(0, 8) + '.ps1')
Set-Content -LiteralPath $helper -Encoding UTF8 -Value @'
$dest = $env:CAPSTUDIO_UN_DEST
Wait-Process -Id ([int]$env:CAPSTUDIO_UN_PID) -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500
foreach ($rel in (Get-Content -LiteralPath $env:CAPSTUDIO_UN_LIST -Encoding UTF8)) {
  if ($rel) { Remove-Item -LiteralPath (Join-Path $dest $rel) -Force -ErrorAction SilentlyContinue }
}
# 비어 있는 폴더만 안쪽부터 지움. 사용자가 넣은 파일이 있으면 그 폴더는 남음
Get-ChildItem -LiteralPath $dest -Recurse -Directory -Force -ErrorAction SilentlyContinue | Sort-Object { $_.FullName.Length } -Descending | ForEach-Object {
  if (@(Get-ChildItem -LiteralPath $_.FullName -Force).Count -eq 0) { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue }
}
if ((Test-Path -LiteralPath $dest) -and @(Get-ChildItem -LiteralPath $dest -Force).Count -eq 0) { Remove-Item -LiteralPath $dest -Force -ErrorAction SilentlyContinue }
Remove-Item -LiteralPath $env:CAPSTUDIO_UN_LIST -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue
'@
$env:CAPSTUDIO_UN_DEST = $Dest; $env:CAPSTUDIO_UN_PID = "$PID"; $env:CAPSTUDIO_UN_LIST = $listFile
Start-Process powershell -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-WindowStyle', 'Hidden', '-File', "`"$helper`"" -WindowStyle Hidden -WorkingDirectory $env:TEMP
Write-Output "설치한 파일 삭제: $Dest"
Write-Output 'UNINSTALL OK'
exit 0
