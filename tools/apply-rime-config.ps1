<#
translate-ime：一键把翻译模式开关（Ctrl+Shift+6）、浅色候选窗外观和图标应用到 Rime 用户目录，并自动重新部署。

  适用场景：
    刚装完 translate-ime-*-installer.exe，尚未安装雾凇拼音的新手用户。
    - 如果用户目录里已经有雾凇拼音（rime_ice.schema.yaml），保留雾凇拼音为默认方案；
    - 如果还没有装雾凇拼音，自动启用自带的「朙月拼音·简化字（luna_pinyin_simp）」作为默认方案，开箱即用。

  用法：.\apply-rime-config.ps1 [-UserDir <Rime 用户目录>] [-NoDeploy]
#>
param(
  [string]$UserDir,
  [switch]$NoDeploy
)
$ErrorActionPreference = 'Stop'

$config = Join-Path $PSScriptRoot '..\rime-config'
if (-not (Test-Path $config)) {
  throw "找不到 rime-config 目录：$config"
}
$config = (Resolve-Path $config).Path

if (-not $UserDir) {
  $UserDir = (Get-ItemProperty 'HKCU:\Software\TranslateIME' -ErrorAction SilentlyContinue).RimeUserDir
  if (-not $UserDir) { $UserDir = Join-Path $env:APPDATA 'TranslateIME' }
}
if (-not (Test-Path $UserDir)) {
  New-Item -ItemType Directory -Path $UserDir -Force | Out-Null
}
Write-Host "Rime 用户目录：$UserDir"

$legacyRimeDir = Join-Path $env:APPDATA 'Rime'
if ($UserDir.TrimEnd('\') -ieq $legacyRimeDir.TrimEnd('\')) {
  Write-Warning "当前用户目录指向 $legacyRimeDir（正版小狼毫默认目录）。如果本机同时装了正版小狼毫，建议打开开始菜单「【翻译输入法】安装选项」改成 %APPDATA%\TranslateIME。"
}

$utf8NoBom = [Text.UTF8Encoding]::new($false)
$hasRimeIce = Test-Path (Join-Path $UserDir 'rime_ice.schema.yaml')

foreach ($name in 'luna_pinyin_simp.custom.yaml', 'rime_ice.custom.yaml', 'weasel.custom.yaml') {
  $text = [IO.File]::ReadAllText((Join-Path $config $name), $utf8NoBom) -replace "`r`n", "`n"
  [IO.File]::WriteAllText((Join-Path $UserDir $name), $text, $utf8NoBom)
}

$defaultText = [IO.File]::ReadAllText((Join-Path $config 'default.custom.yaml'), $utf8NoBom) -replace "`r`n", "`n"
if (-not $hasRimeIce) {
  # 未安装雾凇拼音时，只启用自带的朙月拼音·简化字，避免首次部署提示缺少方案
  $defaultText = $defaultText -replace "(?m)^    - schema: rime_ice\n", ''
  Write-Host '未检测到雾凇拼音，已默认启用内置「朙月拼音·简化字」+ Ctrl+Shift+6 翻译开关。'
} else {
  Write-Host '检测到雾凇拼音，已保留雾凇拼音为默认方案 + Ctrl+Shift+6 翻译开关。'
}
[IO.File]::WriteAllText((Join-Path $UserDir 'default.custom.yaml'), $defaultText, $utf8NoBom)

Copy-Item (Join-Path $config 'icons\*.ico') $UserDir -Force
Write-Host '已写入 translate-ime 配置与图标。'

if (-not $NoDeploy) {
  $root = (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\TranslateIME' -ErrorAction SilentlyContinue).WeaselRoot
  if (-not $root) { $root = (Get-ItemProperty 'HKLM:\SOFTWARE\TranslateIME' -ErrorAction SilentlyContinue).WeaselRoot }
  if (-not $root) {
    Write-Warning '未找到翻译输入法安装目录，请先运行 translate-ime-*-installer.exe 安装输入法，再重新运行本脚本（或在输入法托盘菜单点「重新部署」）。'
    exit 0
  }
  $deployer = Join-Path $root 'WeaselDeployer.exe'
  if (-not (Test-Path $deployer)) {
    throw "找不到部署程序：$deployer"
  }
  Write-Host '正在重新部署翻译输入法，请稍候…'
  $p = Start-Process $deployer -ArgumentList '/deploy' -PassThru
  if (-not $p.WaitForExit(180000)) { throw '部署超时（3 分钟未结束）' }
  Write-Host "完成！（退出码 $($p.ExitCode)）现在可以切到「翻译输入法」并按 Ctrl+Shift+6 开启翻译模式。" -ForegroundColor Green
}
