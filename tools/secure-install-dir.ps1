<#
translate-ime：把输入法的安装目录改成只有管理员能写。

  为什么：装在 D:\ 这类非 Program Files 目录时，默认继承的权限允许 Authenticated Users 修改，
  任何普通程序都能改里面的文件；WeaselSetup / WeaselDeployer 常以管理员身份运行，
  因此目录里的文件被篡改就可能变成管理员权限执行。

  改成和 Program Files 一样：
    Administrators、SYSTEM：完全控制；Users：读取和执行；
    ALL APPLICATION PACKAGES、ALL RESTRICTED APPLICATION PACKAGES：读取和执行（UWP 程序要用）。
  所有者统一改成 Administrators（文件所有者能改权限，留给普通用户等于没收紧）。
  Rime 用户目录（build、*.custom.yaml、词库）不动，仍然是普通权限可写。

  用法：
    .\secure-install-dir.ps1            收紧（第一次会把原来的权限存到 %ProgramData%\TranslateIME\）
    .\secure-install-dir.ps1 -Restore   还原成原来的权限
  需要管理员权限，不是管理员时会自己弹 UAC。之后替换服务端 / DLL 会多弹一次 UAC，这是预期的。
#>
param([switch]$Restore, [switch]$Elevated, [string]$LogName)

$ErrorActionPreference = 'Stop'
$adminDir = Join-Path $env:ProgramData 'TranslateIME'
$logDir = Join-Path $adminDir 'logs'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
  [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
  $name = 'secure-dir-' + [guid]::NewGuid().ToString('N') + '.log'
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

function Invoke-Icacls([string[]]$arguments) {
  $out = & icacls.exe @arguments 2>&1
  if ($LASTEXITCODE -ne 0) { throw "icacls $($arguments -join ' ') 失败：$($out -join ' ')" }
}

function Ensure-AdminOnlyDir([string]$path, [switch]$UsersRead) {
  New-Item -ItemType Directory -Force -Path $path | Out-Null
  Invoke-Icacls @($path, '/setowner', '*S-1-5-32-544', '/C')
  $grants = @('*S-1-5-32-544:(OI)(CI)F', '*S-1-5-18:(OI)(CI)F')
  if ($UsersRead) { $grants += '*S-1-5-32-545:(OI)(CI)RX' }
  Invoke-Icacls (@($path, '/inheritance:r', '/grant:r') + $grants)
}

Ensure-AdminOnlyDir $adminDir
Ensure-AdminOnlyDir $logDir -UsersRead
if (-not $LogName -or $LogName -notmatch '^[A-Za-z0-9._-]+$') {
  $LogName = 'secure-dir-' + [guid]::NewGuid().ToString('N') + '.log'
}
$log = Join-Path $logDir $LogName

function Say($text) {
  Add-Content -LiteralPath $log -Value $text -Encoding UTF8
  Write-Host $text
}

try {
  $root = (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\TranslateIME' -ErrorAction SilentlyContinue).WeaselRoot
  if (-not $root) { $root = (Get-ItemProperty 'HKLM:\SOFTWARE\TranslateIME' -ErrorAction SilentlyContinue).WeaselRoot }
  if (-not $root -or -not (Test-Path -LiteralPath $root)) { throw '没找到翻译输入法的安装目录（注册表 WeaselRoot）。' }
  $parent = Split-Path $root -Parent
  $backup = Join-Path $adminDir 'install-dir.acl'

  if ($Restore) {
    if (-not (Test-Path -LiteralPath $backup)) { throw "没有权限备份：$backup" }
    Invoke-Icacls @($parent, '/restore', $backup, '/C')
    Say "已还原 $root 的原始权限。"
    exit 0
  }

  if (-not (Test-Path -LiteralPath $backup)) {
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
