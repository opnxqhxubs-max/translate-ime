<#
translate-ime：把输入法的安装目录改成只有管理员能写。

  为什么：这个目录继承了 D:\ 根目录的权限（Authenticated Users 可修改），任何普通程序都能改里面的文件。
  服务端没在运行时，输入法 DLL 会在「正在打字的程序」里执行这个目录下的 start_service.bat，
  那个程序可能是以管理员身份运行的；WeaselSetup / WeaselDeployer 也常以管理员身份运行。
  所以这里的文件被改了，就可能变成管理员权限执行。

  改成和 Program Files 一样：
    Administrators、SYSTEM：完全控制；Users：读取和执行；
    ALL APPLICATION PACKAGES、ALL RESTRICTED APPLICATION PACKAGES：读取和执行（UWP 程序要用）。
  所有者统一改成 Administrators（文件所有者能改权限，留给普通用户等于没收紧）。
  Rime 用户目录（build、*.custom.yaml、词库）不动，仍然是普通权限可写。

  用法：
    .\secure-install-dir.ps1            收紧（第一次会把原来的权限存到 %LOCALAPPDATA%\translate-ime\）
    .\secure-install-dir.ps1 -Restore   还原成原来的权限
  需要管理员权限，不是管理员时会自己弹 UAC。之后替换服务端 / DLL 会多弹一次 UAC，这是预期的。
#>
param([switch]$Restore, [switch]$Elevated)

$ErrorActionPreference = 'Stop'
$log = Join-Path $env:TEMP 'translate-ime-secure-dir.log'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
  [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
  Remove-Item $log -ErrorAction SilentlyContinue
  # 备份放在当前用户的 LOCALAPPDATA（提权后的进程看到的是同一个用户）
  $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Elevated')
  if ($Restore) { $argList += '-Restore' }
  try {
    $p = Start-Process -FilePath 'powershell.exe' -ArgumentList $argList -Verb RunAs -PassThru -WindowStyle Hidden
  } catch {
    Write-Warning '没有拿到管理员权限（UAC 被取消），什么都没改。'
    exit 1
  }
  $p.WaitForExit()
  if (Test-Path $log) { Get-Content $log -Encoding UTF8 }
  exit $p.ExitCode
}

function Say($text) {
  Add-Content -Path $log -Value $text -Encoding UTF8
  Write-Host $text
}

function Invoke-Icacls([string[]]$arguments) {
  $out = & icacls.exe @arguments 2>&1
  if ($LASTEXITCODE -ne 0) { throw "icacls $($arguments -join ' ') 失败：$($out -join ' ')" }
}

try {
  $root = (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\TranslateIME' -ErrorAction SilentlyContinue).WeaselRoot
  if (-not $root) { $root = (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Rime\Weasel' -ErrorAction SilentlyContinue).WeaselRoot }  # 改名前的安装
  if (-not $root -or -not (Test-Path $root)) { throw '没找到输入法的安装目录（注册表 WeaselRoot）。' }
  $parent = Split-Path $root -Parent
  $backupDir = Join-Path $env:LOCALAPPDATA 'translate-ime'
  $backup = Join-Path $backupDir 'weasel-install-dir.acl'
  New-Item -ItemType Directory -Force $backupDir | Out-Null

  if ($Restore) {
    if (-not (Test-Path $backup)) { throw "没有权限备份：$backup" }
    Invoke-Icacls @($parent, '/restore', $backup, '/C')
    Say "已还原 $root 的原始权限。"
    exit 0
  }

  if (-not (Test-Path $backup)) {
    Invoke-Icacls @($root, '/save', $backup, '/T', '/C')
    Say "已备份原来的权限：$backup"
  }
  Invoke-Icacls @($root, '/setowner', '*S-1-5-32-544', '/T', '/C')
  Invoke-Icacls @($root, '/inheritance:r', '/grant:r',
    '*S-1-5-32-544:(OI)(CI)F',   # Administrators
    '*S-1-5-18:(OI)(CI)F',       # SYSTEM
    '*S-1-5-32-545:(OI)(CI)RX',  # Users
    '*S-1-15-2-1:(OI)(CI)RX',    # ALL APPLICATION PACKAGES
    '*S-1-15-2-2:(OI)(CI)RX')    # ALL RESTRICTED APPLICATION PACKAGES
  # 子文件和子目录只保留从上面继承来的权限
  Invoke-Icacls @((Join-Path $root '*'), '/reset', '/T', '/C')
  Say "已收紧：$root（只有管理员能写，所有者是 Administrators）。"
  exit 0
} catch {
  Say "失败：$($_.Exception.Message)"
  exit 1
}
