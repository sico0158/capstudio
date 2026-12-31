# 설치 폴더 선택·기억·이동 공용 부품. 도구의 install.ps1이 점 하나로 불러 쓴다(. install-dir.ps1)
# 설치 폴더는 바꿀 수 있고(기본 %LOCALAPPDATA%\Programs\<이름>), 데이터 폴더(%LOCALAPPDATA%\<이름>)는 고정이다
# 고른 폴더는 데이터 폴더의 install-path.txt 한 줄(UTF-8)로 기억한다
# Windows PowerShell 5.1에서 돎. 문서화된 .NET Framework·Shell API만 쓴다
#
# 도구 정보($S): @{ Title; Exe; DirName; Mark; Data; LinkName; LinkDir; RunName; Legacy; Extra }
#   Mark     설치 표식 파일 이름(이 파일이 있는 폴더만 우리가 설치한 폴더로 봄)
#   LinkDir  바로가기 폴더 하나(시험용). 비면 바탕화면·시작 메뉴
#   RunName  Windows 시작 시 실행 등록 이름(없으면 빈 글). RunKey는 시험에서 레지스트리 자리를 바꿀 때만
#   Legacy   표식 없이 설치하던 옛 버전의 꾸러미 이름(기본 폴더에 있고 version.json 이름이 이것이면 우리가 설치한 폴더로 봄)
#   Extra    files.json에 안 적히지만 같이 설치하는 파일

function Get-DefaultInstallDir($S) { [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA ('Programs\' + $S.DirName))) }
function Get-InstallRecordFile($S) { Join-Path $S.Data 'install-path.txt' }
function Test-SameDir([string]$a, [string]$b) {
  if (-not $a -or -not $b) { return $false }
  try { return [IO.Path]::GetFullPath($a).TrimEnd('\', '/') -ieq [IO.Path]::GetFullPath($b).TrimEnd('\', '/') } catch { return $false }
}
# 글자는 달라도 같은 폴더(정션·subst 드라이브)면 지금 설치된 폴더 경로로 바꿔 돌려줌. 다른 폴더로 보고 옮기면 방금 설치한 파일을 지우게 됨
function Get-RealDir([string]$dir, [string]$current) {
  if (-not $dir -or -not $current -or (Test-SameDir $dir $current) -or -not (Test-Path -LiteralPath $dir -PathType Container) -or -not (Test-Path -LiteralPath $current -PathType Container)) { return $dir }
  $name = '.same-test-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
  $f = [IO.Path]::Combine($dir, $name)
  try { [IO.File]::WriteAllText($f, 'x'); if (Test-Path -LiteralPath ([IO.Path]::Combine($current, $name)) -PathType Leaf) { return $current } } catch { } finally { try { [IO.File]::Delete($f) } catch { } }
  return $dir
}
function Test-InsideDir([string]$child, [string]$parent) {
  if (-not $child -or -not $parent) { return $false }
  try { return ([IO.Path]::GetFullPath($child).TrimEnd('\', '/') + '\').StartsWith([IO.Path]::GetFullPath($parent).TrimEnd('\', '/') + '\', [StringComparison]::OrdinalIgnoreCase) } catch { return $false }
}
function Get-LinkDirs($S) {
  if ($S.LinkDir) { return @($S.LinkDir) }
  return @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs'))
}

# 우리가 설치한 폴더인지
function Test-Installed($S, [string]$dir) {
  if (-not $dir) { return $false }
  # Join-Path는 없는 드라이브(뺀 외장 드라이브 등)에서 예외를 내므로 여기서는 안 씀
  if (Test-Path -LiteralPath ([IO.Path]::Combine($dir, $S.Mark)) -PathType Leaf) { return $true }
  if ($S.Legacy -and (Test-SameDir $dir (Get-DefaultInstallDir $S)) -and (Test-Path -LiteralPath ([IO.Path]::Combine($dir, $S.Exe)) -PathType Leaf)) {
    try { return (Get-Content -LiteralPath (Join-Path $dir 'version.json') -Raw -Encoding UTF8 | ConvertFrom-Json).name -eq $S.Legacy } catch { return $false }
  }
  return $false
}

function Read-InstallRecord($S) {
  $f = Get-InstallRecordFile $S
  if (-not (Test-Path -LiteralPath $f -PathType Leaf)) { return '' }
  try {
    $p = ([IO.File]::ReadAllText($f, [Text.Encoding]::UTF8)).Trim([char]0xFEFF, ' ', "`r", "`n", "`t")
    if ($p -and [IO.Path]::IsPathRooted($p)) { return [IO.Path]::GetFullPath($p) }
  } catch { }
  return ''
}
function Save-InstallRecord($S, [string]$dir) {
  New-Item -ItemType Directory -Force $S.Data | Out-Null
  [IO.File]::WriteAllText((Get-InstallRecordFile $S), $dir + "`r`n", (New-Object Text.UTF8Encoding($false)))
}

# 지금 설치된 폴더: 기록 → 바로가기 → 기본 폴더 순서. 없으면 빈 글
function Find-InstalledDir($S) {
  $rec = Read-InstallRecord $S
  if (Test-Installed $S $rec) { return $rec }
  $sh = New-Object -ComObject WScript.Shell
  foreach ($d in (Get-LinkDirs $S)) {
    $lnk = Join-Path $d $S.LinkName
    if (-not (Test-Path -LiteralPath $lnk)) { continue }
    try {
      $t = $sh.CreateShortcut($lnk).TargetPath
      if ($t -and (Split-Path $t -Leaf) -ieq $S.Exe) { $dir = Split-Path $t -Parent; if (Test-Installed $S $dir) { return [IO.Path]::GetFullPath($dir) } }
    } catch { }
  }
  $def = Get-DefaultInstallDir $S
  if (Test-Installed $S $def) { return $def }
  return ''
}

# 그 폴더에 설치된 파일 목록(files.json 기준). 폴더 밖을 가리키는 줄은 버림
function Get-ListedFiles($S, [string]$dir) {
  $list = @()
  $fj = Join-Path $dir 'files.json'
  if (Test-Path -LiteralPath $fj) { try { $list = @((Get-Content -LiteralPath $fj -Raw -Encoding UTF8 | ConvertFrom-Json) | ForEach-Object { $_.path }) } catch { $list = @() } }
  $list += @($S.Exe) + @($S.Extra)
  @($list | Where-Object { $_ -and ($_ -notmatch '(^|[\\/])\.\.([\\/]|$)') -and ($_ -notmatch '^[\\/]') -and ($_ -notmatch ':') } | Select-Object -Unique)
}

# 고른 폴더 → 실제 설치 폴더. 이름이 도구 폴더가 아니면 그 아래에 도구 폴더를 만든다(다른 파일과 섞이지 않게)
function Resolve-ChosenDir($S, [string]$picked) {
  $expanded = [Environment]::ExpandEnvironmentVariables($picked.Trim().Trim('"'))
  if (-not [IO.Path]::IsPathRooted($expanded)) { throw "상대 경로: $picked" }
  $p = [IO.Path]::GetFullPath($expanded)
  if ($p.Length -gt 3) { $p = $p.TrimEnd('\', '/') }
  if ((Split-Path $p -Leaf) -ieq $S.DirName -or (Test-Path -LiteralPath (Join-Path $p $S.Mark) -PathType Leaf)) { return $p }
  return (Join-Path $p $S.DirName)
}

# 설치할 수 없는 폴더면 이유 한 줄, 되면 빈 글. $files = 설치할 파일(상대 경로), $src = 꾸러미 폴더
function Get-DirProblem($S, [string]$dir, $files, [string]$src) {
  $inPlace = Test-SameDir $dir $src
  if ($dir.StartsWith('\\')) { return '네트워크 폴더에는 설치할 수 없음' }
  $root = [IO.Path]::GetPathRoot($dir)
  if (Test-SameDir $dir $root) { return '드라이브 맨 위에는 설치할 수 없음' }
  try { $drive = New-Object IO.DriveInfo($root) } catch { return "드라이브를 찾을 수 없음: $root" }
  if (-not $drive.IsReady) { return "드라이브를 찾을 수 없음: $root" }
  if ($drive.DriveType -eq [IO.DriveType]::Network) { return '네트워크 드라이브에는 설치할 수 없음' }
  if ($drive.DriveType -eq [IO.DriveType]::CDRom) { return '쓸 수 없는 드라이브' }
  if ((Test-InsideDir $dir $S.Data) -or (Test-InsideDir $S.Data $dir)) { return "데이터 폴더와 겹침: $($S.Data)" }
  if (Test-InsideDir $dir $env:SystemRoot) { return 'Windows 폴더에는 설치할 수 없음' }
  if (-not $inPlace -and (Test-InsideDir $dir $src)) { return '압축을 푼 폴더 안에는 설치할 수 없음' }
  $long = ($files | ForEach-Object { $_.Length } | Measure-Object -Maximum).Maximum
  if ($dir.Length + 1 + $long -gt 247) { return '폴더 경로가 너무 김' }
  if (Test-Path -LiteralPath $dir -PathType Leaf) { return '같은 이름의 파일이 있음' }
  if (-not $inPlace -and (Test-Path -LiteralPath $dir) -and -not (Test-Installed $S $dir)) {
    $hit = @($files | Where-Object { Test-Path -LiteralPath (Join-Path $dir $_) })
    if ($hit.Count -gt 0) { return "설치 폴더에 같은 이름의 다른 파일이 있음: $($hit[0])" }
  }
  if (-not $inPlace) {
    $need = 0; foreach ($f in $files) { $p = Join-Path $src $f; if (Test-Path -LiteralPath $p -PathType Leaf) { $need += (Get-Item -LiteralPath $p).Length } }
    if ($drive.AvailableFreeSpace -lt $need + 20MB) { return "공간 부족: $([math]::Ceiling($need / 1MB))MB 필요" }
  }
  # 실제로 써 본다. 없던 폴더는 만들었다가 도로 지움
  $made = @(); $p = $dir
  while ($p -and -not (Test-Path -LiteralPath $p)) { $made += $p; $p = Split-Path $p -Parent }
  $probe = Join-Path $dir ('.write-test-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
  try { [IO.Directory]::CreateDirectory($dir) | Out-Null; [IO.File]::WriteAllText($probe, 'x'); [IO.File]::Delete($probe) }
  catch { return '쓰기 권한이 없음' }
  finally { foreach ($m in $made) { try { [IO.Directory]::Delete($m) } catch { } } }
  return ''
}

# Windows 폴더 선택 창. 고른 폴더, 취소면 빈 글. 새 방식(IFileOpenDialog)이 안 되면 옛 폴더 창
function Show-FolderDialog([string]$title, [string]$start) {
  Add-Type -AssemblyName System.Windows.Forms
  while ($start -and -not (Test-Path -LiteralPath $start -PathType Container)) { $start = Split-Path $start -Parent }
  # 콘솔 창 뒤에 숨지 않게 맨 위 빈 창을 주인으로 둠
  $own = New-Object Windows.Forms.Form
  $own.TopMost = $true; $own.ShowInTaskbar = $false; $own.FormBorderStyle = 'None'; $own.Opacity = 0; $own.StartPosition = 'CenterScreen'; $own.Size = New-Object Drawing.Size(1, 1)
  try {
    $own.Show(); $own.Activate()
    try {
      if (-not ('ToolSetup.FolderPick' -as [type])) { Add-Type -TypeDefinition $FolderPickCode }
      return [ToolSetup.FolderPick]::Show($own.Handle, $title, $start)
    } catch {
      $d = New-Object Windows.Forms.FolderBrowserDialog
      $d.Description = $title; $d.ShowNewFolderButton = $true; if ($start) { $d.SelectedPath = $start }
      try { if ($d.ShowDialog($own) -eq 'OK') { return $d.SelectedPath } } finally { $d.Dispose() }
      return ''
    }
  } finally { $own.Close(); $own.Dispose() }
}
$FolderPickCode = @'
using System; using System.Runtime.InteropServices;
namespace ToolSetup {
  [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IShellItem {
    void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv); void GetParent(out IShellItem ppsi);
    void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name); void GetAttributes(uint mask, out uint attribs); void Compare(IShellItem psi, uint hint, out int order);
  }
  [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IFileDialog {
    [PreserveSig] int Show(IntPtr parent);
    void SetFileTypes(uint count, IntPtr specs); void SetFileTypeIndex(uint i); void GetFileTypeIndex(out uint i);
    void Advise(IntPtr events, out uint cookie); void Unadvise(uint cookie); void SetOptions(uint o); void GetOptions(out uint o);
    void SetDefaultFolder(IShellItem item); void SetFolder(IShellItem item); void GetFolder(out IShellItem item); void GetCurrentSelection(out IShellItem item);
    void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string s); void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string s); void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string s);
    void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string s); void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string s); void GetResult(out IShellItem item);
  }
  [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] class FileOpenDialog { }
  public static class FolderPick {
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IShellItem item);
    public static string Show(IntPtr owner, string title, string start) {
      var d = (IFileDialog)new FileOpenDialog();
      try {
        uint o; d.GetOptions(out o); d.SetOptions(o | 0x20 | 0x40 | 0x800); // 폴더 고르기 · 실제 폴더만 · 있는 경로만
        d.SetTitle(title);
        if (!string.IsNullOrEmpty(start)) { var id = typeof(IShellItem).GUID; IShellItem s; try { SHCreateItemFromParsingName(start, IntPtr.Zero, ref id, out s); d.SetFolder(s); } catch (Exception) { } }
        int hr = d.Show(owner); if (hr == unchecked((int)0x800704C7)) return ""; if (hr != 0) Marshal.ThrowExceptionForHR(hr);
        IShellItem r; d.GetResult(out r); string p; r.GetDisplayName(0x80058000, out p); return p;
      } finally { Marshal.FinalReleaseComObject(d); }
    }
  }
}
'@

# 물어볼 수 있는 콘솔인지(더블클릭한 창). 입력이 파이프·없음이면 묻지 않음
function Test-CanAsk { try { return [Environment]::UserInteractive -and -not [Console]::IsInputRedirected } catch { return $false } }

# 설치 폴더를 보이고 고르게 함. 정한 폴더, 취소면 빈 글
function Select-InstallDir($S, [string]$version, [string]$current, $files, [string]$src) {
  $dir = if ($current) { $current } else { Get-DefaultInstallDir $S }
  while ($true) {
    $bad = Get-DirProblem $S $dir $files $src
    Write-Host ''
    Write-Host "$($S.Title) $version 설치"
    Write-Host "  설치 폴더: $dir"
    if ($current -and -not (Test-SameDir $dir $current)) { Write-Host "  이전 설치: $current (설치 뒤 프로그램 파일 삭제)" }
    if ($bad) { Write-Host "  설치 불가: $bad" -ForegroundColor Yellow }
    $raw = Read-Host $(if ($bad) { '[C] 폴더 변경  [Q] 취소' } else { '[Enter] 설치  [C] 폴더 변경  [Q] 취소' })
    if ($null -eq $raw) { return '' }
    $a = $raw.Trim()
    if ($a -eq '') { if (-not $bad) { return $dir }; continue }
    if ($a -ieq 'q') { return '' }
    $new = ''
    if ($a -ieq 'c') {
      $from = if ((Split-Path $dir -Leaf) -ieq $S.DirName) { Split-Path $dir -Parent } else { $dir }
      try { $new = Show-FolderDialog "$($S.Title) 설치 폴더" $from } catch { $new = Read-Host '폴더 경로' }
    } elseif ($a -match '^"?([A-Za-z]:[\\/]|%\w+%|\\\\)') { $new = $a } # 경로를 바로 붙여 넣어도 됨
    if ($new) { try { $dir = Get-RealDir (Resolve-ChosenDir $S $new) $current } catch { Write-Host "  쓸 수 없는 경로: $new" -ForegroundColor Yellow } }
  }
}

# 설치한 파일(목록)과 표식, 비게 된 폴더만 지움. 사용자가 넣은 파일은 남김. 못 지운 파일 수를 돌려줌
function Remove-InstalledFiles($S, [string]$dir, $files) {
  $left = 0; $dirs = @{}
  foreach ($rel in $files) {
    if ($rel -ieq $S.Mark) { continue }
    $f = Join-Path $dir $rel
    for ($p = Split-Path $f -Parent; $p -and (Test-InsideDir $p $dir) -and -not (Test-SameDir $p $dir); $p = Split-Path $p -Parent) { $dirs[$p] = $true }
    if (Test-Path -LiteralPath $f -PathType Leaf) { try { Remove-Item -LiteralPath $f -Force -ErrorAction Stop } catch { $left++ } }
  }
  if ($left -eq 0) { Remove-Item -LiteralPath (Join-Path $dir $S.Mark) -Force -ErrorAction SilentlyContinue }
  foreach ($p in @(@($dirs.Keys | Sort-Object Length -Descending) + $dir)) {
    try { if ((Test-Path -LiteralPath $p) -and @(Get-ChildItem -LiteralPath $p -Force).Count -eq 0) { [IO.Directory]::Delete($p) } } catch { }
  }
  return $left
}

# Windows 시작 시 실행 등록이 이전 폴더의 exe를 가리키면 새 폴더로 고침(켜고 끈 상태와 인자는 그대로)
function Move-RunEntry($S, [string]$from, [string]$to) {
  if (-not $S.RunName) { return }
  $key = if ($S.RunKey) { $S.RunKey } else { 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' }
  try {
    $v = (Get-ItemProperty -Path $key -Name $S.RunName -ErrorAction Stop).($S.RunName)
    $old = [IO.Path]::Combine($from, $S.Exe)
    $i = "$v".IndexOf($old, [StringComparison]::OrdinalIgnoreCase)
    if ($i -ge 0) { Set-ItemProperty -Path $key -Name $S.RunName -Value ($v.Substring(0, $i) + (Join-Path $to $S.Exe) + $v.Substring($i + $old.Length)); Write-Output '시작 시 실행 등록: 새 폴더로 바꿈' }
  } catch { }
}

# ---- install.ps1이 부르는 두 단계 ----
# 1) 설치 폴더 정하기. 돌려주는 값: Dest, Prev(지금 설치된 폴더), Lost(기록에 있지만 없어진 폴더), Move(이전 폴더 정리), Trial(시험 설치), Exit(0이 아니면 그 코드로 끝냄), Message
#    -Dest를 주면 묻지 않고 그 폴더. 이전 설치는 -Move를 같이 줄 때만 지움
#    -Dest와 -LinkDir를 같이 주고 -Data가 없으면 시험 설치: 진짜 설치의 기록·이전 폴더·시작 등록을 건드리지 않음
#    아무것도 안 주면 지금 설치된 폴더(없으면 기본 폴더)를 보이고 고르게 함. -Yes이거나 물어볼 콘솔이 없으면 그대로 씀
function Get-InstallPlan($S, [string]$dest, [bool]$move, [bool]$yes, [bool]$trial, [string]$version, $files, [string]$src) {
  $plan = @{ Dest = ''; Prev = ''; Lost = ''; Move = $move; Trial = $trial; Exit = 0; Message = '' }
  if (-not $trial) {
    $plan.Prev = Find-InstalledDir $S
    $rec = Read-InstallRecord $S
    if ($rec -and -not (Test-SameDir $rec $plan.Prev)) { $plan.Lost = $rec; $plan.Message = "이전 설치 폴더를 찾지 못했습니다: $rec" }
  }
  if (-not $dest -and -not $yes -and (Test-CanAsk)) {
    if ($plan.Message) { Write-Host $plan.Message; $plan.Message = '' }
    $plan.Dest = Select-InstallDir $S $version $plan.Prev $files $src
    if (-not $plan.Dest) { $plan.Exit = 6; $plan.Message = '설치를 취소했습니다.' }
    $plan.Move = $true
    return $plan
  }
  if ($dest) {
    $p = [IO.Path]::GetFullPath($dest)
    if ($p.Length -gt 3) { $p = $p.TrimEnd('\', '/') }
    $plan.Dest = Get-RealDir $p $plan.Prev
  } elseif ($plan.Prev) { $plan.Dest = $plan.Prev } else { $plan.Dest = Get-DefaultInstallDir $S }
  $bad = Get-DirProblem $S $plan.Dest $files $src
  if ($bad) { $plan.Exit = 4; $plan.Message = "설치를 멈춥니다: $($plan.Dest) ($bad)" }
  return $plan
}
# 새 폴더로 옮기는 설치인지
function Test-Moving($plan) { return [bool]($plan.Move -and $plan.Prev -and -not (Test-SameDir $plan.Prev $plan.Dest)) }
# 끄거나 버전을 볼 exe: 새 폴더, 옮기는 설치면 이전 폴더도
function Get-ExePaths($S, $plan) {
  Join-Path $plan.Dest $S.Exe
  if (Test-Moving $plan) { Join-Path $plan.Prev $S.Exe }
}

# 2) 새 폴더에 다 설치하고 바로가기까지 만든 뒤: 기록을 남기고, 옮긴 설치면 시작 등록을 고치고 이전 폴더의 프로그램 파일을 지움
function Complete-InstallDir($S, $plan, [string]$src) {
  if ($plan.Trial) { return }
  Save-InstallRecord $S $plan.Dest
  if ($plan.Lost) { Move-RunEntry $S $plan.Lost $plan.Dest }
  if (-not $plan.Prev -or (Test-SameDir $plan.Prev $plan.Dest)) { return }
  if (-not $plan.Move) { Write-Output "이전 설치 남김: $($plan.Prev)"; return }
  Move-RunEntry $S $plan.Prev $plan.Dest
  # 이전 폴더가 지금 돌고 있는 꾸러미 폴더(또는 그 위 폴더)면 파일은 두고 표식만 지움
  if (Test-InsideDir $src $plan.Prev) { Remove-Item -LiteralPath (Join-Path $plan.Prev $S.Mark) -Force -ErrorAction SilentlyContinue; Write-Output "이전 폴더 남김: $($plan.Prev)"; return }
  # 새 폴더가 이전 폴더 안이면(또는 그 반대면) 겹치는 파일이 없게 목록의 파일만 지우는 것으로 충분함
  $left = Remove-InstalledFiles $S $plan.Prev (Get-ListedFiles $S $plan.Prev)
  if ($left -gt 0) { Write-Output "이전 폴더에 못 지운 파일 $($left)개: $($plan.Prev)" }
  elseif (Test-Path -LiteralPath $plan.Prev) { Write-Output "이전 폴더의 프로그램 파일 삭제, 다른 파일은 남김: $($plan.Prev)" }
  else { Write-Output "이전 폴더 삭제: $($plan.Prev)" }
}
