<#
  只替换已安装的翻译输入法服务端（TranslateIMEServer.exe），然后重启它。改服务端（WeaselServer /
  RimeWithWeasel / WeaselIPCServer，都静态链接进 TranslateIMEServer.exe）以后用这个，不用重新安装。

    powershell -ExecutionPolicy Bypass -File tools\replace-server.ps1            # 换成 weasel\output 里新编译的
    powershell -ExecutionPolicy Bypass -File tools\replace-server.ps1 -Restore   # 换回第一次替换前备份的原文件

  - 退出和重启服务端用当前用户权限（服务端必须以用户身份运行）。复制时安装目录可写就直接复制；
    装在 Program Files 下时只有这一步弹 UAC。脚本不放宽安装目录的权限：那里的 DLL 会被加载进所有程序，包括管理员程序。
  - 第一次替换前把原文件备份成 TranslateIMEServer.exe.orig。
  - 新文件和已安装的版本号不一致时会警告：DLL 和服务端要来自同一份源码。
#>
param(
    [switch]$Restore,
    [string]$Source = (Join-Path $PSScriptRoot '..\weasel\output')
)
$ErrorActionPreference = 'Stop'

function Get-WeaselRoot {
    foreach ($key in 'HKLM:\SOFTWARE\WOW6432Node\TranslateIME', 'HKLM:\SOFTWARE\TranslateIME') {
        $v = (Get-ItemProperty -Path $key -ErrorAction SilentlyContinue).WeaselRoot
        if ($v -and (Test-Path $v)) { return $v }
    }
    throw '没找到已安装的翻译输入法（HKLM\SOFTWARE\TranslateIME 里没有 WeaselRoot）。先用 translate-ime 的安装包安装一次。'
}

function Escape-PsSingleQuote([string]$s) {
    return $s.Replace("'", "''")
}

function Get-RunningServer([string]$exePath) {
    return @(Get-Process -Name 'TranslateIMEServer' -ErrorAction SilentlyContinue | Where-Object {
        try { [string]::Equals($_.Path, $exePath, [StringComparison]::OrdinalIgnoreCase) } catch { $false }
    })
}

$root = Get-WeaselRoot
$target = Join-Path $root 'TranslateIMEServer.exe'
$backup = "$target.orig"

if (-not (Test-Path -LiteralPath $target) -and (Test-Path -LiteralPath (Join-Path $root 'WeaselServer.exe'))) {
    throw '检测到旧版安装（服务端还是 WeaselServer.exe），请先运行新版安装包升级到 TranslateIMEServer.exe。'
}

if ($Restore) {
    if (-not (Test-Path -LiteralPath $backup)) { throw "没有备份文件：$backup" }
    $new = $backup
} else {
    $new = (Resolve-Path (Join-Path $Source 'TranslateIMEServer.exe')).Path
    Write-Host "新编译：$new  ($((Get-Item -LiteralPath $new).LastWriteTime))"
    # The exes carry no version resource, so check that the installed TSF DLL is the one from this build tree:
    # server and DLL must come from the same source or the IPC may not match.
    $dllInstalled = Join-Path $root 'weaselx64.dll'
    $dllBuilt = Join-Path $Source 'weaselx64.dll'
    if ((Test-Path -LiteralPath $dllBuilt) -and (Test-Path -LiteralPath $dllInstalled) -and
        (Get-FileHash -LiteralPath $dllInstalled).Hash -ne (Get-FileHash -LiteralPath $dllBuilt).Hash) {
        Write-Warning '安装目录里的 weaselx64.dll 和这次编译的不是同一份：如果改过 IPC，请运行 tools\replace-dll.ps1 或重新安装。'
    }
}

# TranslateIMEServer compares its command line with "/quit" exactly; PowerShell 5.1's Start-Process appends a space
# ("/quit "), which turns the call into "restart the server". Process.Start passes the argument verbatim.
# UseShellExecute: the long-running server must not inherit this console's handles.
function Invoke-Server([string]$arguments, [switch]$Wait) {
    $psi = New-Object Diagnostics.ProcessStartInfo $target, $arguments
    $psi.WorkingDirectory = $root
    $psi.UseShellExecute = $true
    $proc = [Diagnostics.Process]::Start($psi)
    if ($Wait -and -not $proc.WaitForExit(10000)) { throw "TranslateIMEServer $arguments 10 秒没有结束" }
}

# 1. 让服务端退出（以当前用户身份，只匹配本安装目录的 TranslateIMEServer.exe，不影响正版小狼毫）
$server = Get-RunningServer $target
if ($server.Count -gt 0) {
    Invoke-Server '/quit' -Wait
    $deadline = (Get-Date).AddSeconds(5)
    while ((Get-RunningServer $target).Count -gt 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    if ((Get-RunningServer $target).Count -gt 0) { throw 'TranslateIMEServer 没有退出，先手动结束它再试。' }
    Write-Host '服务端已退出'
}

# 2. 复制：安装目录可写就直接复制，否则（Program Files，或者用 secure-install-dir.ps1 收紧过权限）弹一次 UAC
try {
    try {
        if (-not (Test-Path -LiteralPath $backup)) { Copy-Item -LiteralPath $target -Destination $backup }
        Copy-Item -LiteralPath $new -Destination $target -Force
    } catch [System.UnauthorizedAccessException] {
        $qBackup = Escape-PsSingleQuote $backup
        $qTarget = Escape-PsSingleQuote $target
        $qNew = Escape-PsSingleQuote $new
        $copy = @"
`$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath '$qBackup')) { Copy-Item -LiteralPath '$qTarget' -Destination '$qBackup' }
Copy-Item -LiteralPath '$qNew' -Destination '$qTarget' -Force
"@
        $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($copy))
        try {
            $p = Start-Process powershell -Verb RunAs -Wait -PassThru -WindowStyle Hidden `
                    -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-EncodedCommand', $encoded
        } catch {
            throw '没有拿到管理员权限（UAC 被取消），服务端没有替换。'
        }
        if ($p.ExitCode -ne 0) { throw "复制失败（退出码 $($p.ExitCode)）" }
    }
    Write-Host "已替换：$target$(if ($Restore) { '（还原为备份）' })"
} finally {
    # 3. 不管替换成没成功，都把服务端重新启动（当前用户身份，非管理员），免得输入法停着
    Invoke-Server ''
}
Start-Sleep -Milliseconds 800
if ((Get-RunningServer $target).Count -gt 0) { Write-Host '服务端已重新启动' -ForegroundColor Green }
else { Write-Warning '服务端没有起来，可以从开始菜单「翻译输入法算法服务」手动启动。' }
