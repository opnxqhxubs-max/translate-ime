<#
translate-ime：把新编译的 TSF DLL 换进系统。

  注册表里登记的是 C:\Windows\System32\translateime.dll（64 位）和 C:\Windows\SysWOW64\translateime.dll（32 位），
  是安装包从安装目录的 weaselx64.dll / weasel.dll 复制过去的。路径不变，所以不用重新注册。
  正在被程序使用的 DLL 不能覆盖，但能改名：先改成 *.old-时间，再复制新的进去。
  已经打开的程序继续用旧的，重启后才加载新的。

  用法：
    .\replace-dll.ps1            换成 weasel\output 里新编译的
    .\replace-dll.ps1 -Restore   换回第一次替换前备份的原版（安装目录里的 *.orig）
  需要管理员权限，不是管理员时会自己弹 UAC。
#>
param([switch]$Restore, [switch]$Elevated, [string]$LogName)

$ErrorActionPreference = 'Stop'
$adminDir = Join-Path $env:ProgramData 'TranslateIME'
$logDir = Join-Path $adminDir 'logs'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
  [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
  $name = 'replace-dll-' + [guid]::NewGuid().ToString('N') + '.log'
  $logPath = Join-Path $logDir $name
  $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Elevated', '-LogName', $name)
  if ($Restore) { $argList += '-Restore' }
  try {
    $p = Start-Process -FilePath 'powershell.exe' -ArgumentList $argList -Verb RunAs -PassThru -WindowStyle Hidden
  } catch {
    Write-Warning '没有拿到管理员权限（UAC 被取消），什么都没改。'
    exit 1
  }
  $p.WaitForExit()
  if (Test-Path -LiteralPath $logPath) { Get-Content -LiteralPath $logPath -Encoding UTF8 }
  exit $p.ExitCode
}

New-Item -ItemType Directory -Force -Path $logDir | Out-Null
& icacls.exe $logDir /setowner '*S-1-5-32-544' /C | Out-Null
& icacls.exe $logDir /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' | Out-Null
if (-not $LogName -or $LogName -notmatch '^[A-Za-z0-9._-]+$') {
  $LogName = 'replace-dll-' + [guid]::NewGuid().ToString('N') + '.log'
}
$log = Join-Path $logDir $LogName

function Say($text) {
  Add-Content -LiteralPath $log -Value $text -Encoding UTF8
  Write-Host $text
}

try {
  $root = (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\TranslateIME' -ErrorAction SilentlyContinue).WeaselRoot
  if (-not $root) { $root = (Get-ItemProperty 'HKLM:\SOFTWARE\TranslateIME' -ErrorAction Stop).WeaselRoot }
  $output = Join-Path $PSScriptRoot '..\weasel\output' | Resolve-Path | Select-Object -ExpandProperty Path
  $sys32 = if ([Environment]::Is64BitProcess) { "$env:windir\System32" } else { "$env:windir\Sysnative" }
  $wow64 = "$env:windir\SysWOW64"

  # 来源（新编译的，或者备份的原版）-> 目标
  $x64 = if ($Restore) { Join-Path $root 'weaselx64.dll.orig' } else { Join-Path $output 'weaselx64.dll' }
  $x86 = if ($Restore) { Join-Path $root 'weasel.dll.orig' } else { Join-Path $output 'weasel.dll' }
  $jobs = @(
    @($x64, (Join-Path $sys32 'translateime.dll')),
    @($x86, (Join-Path $wow64 'translateime.dll')),
    @($x64, (Join-Path $root 'weaselx64.dll')),
    @($x86, (Join-Path $root 'weasel.dll')))

  if (-not $Restore) {
    # 第一次替换前备份原版（安装目录里的就是安装包装进去的那份）
    foreach ($name in 'weaselx64.dll', 'weasel.dll') {
      $orig = Join-Path $root "$name.orig"
      if (-not (Test-Path -LiteralPath $orig)) {
        Copy-Item -LiteralPath (Join-Path $root $name) -Destination $orig
        Say "已备份原版：$orig"
      }
    }
  }

  $stamp = Get-Date -Format 'yyyyMMddHHmmss'
  foreach ($job in $jobs) {
    $src, $dst = $job
    if (-not (Test-Path -LiteralPath $src)) { throw "找不到 $src" }
    if ((Test-Path -LiteralPath $dst) -and (Get-FileHash -LiteralPath $src).Hash -eq (Get-FileHash -LiteralPath $dst).Hash) {
      Say "不用换（已经一样）：$dst"
      continue
    }
    if (Test-Path -LiteralPath $dst) {
      # 正在用的 DLL 不能覆盖，但能改名
      Rename-Item -LiteralPath $dst -NewName ("{0}.old-{1}" -f (Split-Path $dst -Leaf), $stamp)
    }
    Copy-Item -LiteralPath $src -Destination $dst
    Say "已替换：$dst"
    # 顺手删掉以前留下的旧文件（还被程序占用的删不掉，下次再删）
    Get-ChildItem (Split-Path $dst) -Filter ((Split-Path $dst -Leaf) + '.old-*') -ErrorAction SilentlyContinue |
      Where-Object Name -ne ("{0}.old-{1}" -f (Split-Path $dst -Leaf), $stamp) |
      ForEach-Object { try { Remove-Item -LiteralPath $_.FullName -ErrorAction Stop } catch {} }
  }
  Say '完成。已经打开的程序要重启才会用上新的 DLL。'
  exit 0
} catch {
  Say "失败：$($_.Exception.Message)"
  exit 1
}
