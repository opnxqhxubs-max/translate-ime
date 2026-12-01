<#
translate-ime：把雾凇拼音（rime-ice，https://github.com/iDvel/rime-ice）装进 Rime 用户目录。

  来源：third_party\rime-ice（git clone --depth 1；更新：git -C third_party\rime-ice pull）。
  只复制全拼方案 rime_ice 用得到的文件：方案、词库、Lua、OpenCC（Emoji / 简繁）、英文和部件拆字、符号表、
  default.yaml。不复制它的 weasel.yaml / squirrel.yaml：外观用我们自己的 weasel.custom.yaml（浅色简洁）。
  翻译模式开关和图标在 rime-config\rime_ice.custom.yaml 里，方案列表（rime_ice 放第一）在 default.custom.yaml 里。
  复制完自动重新部署；词库较大，第一次部署要一两分钟。

  用法：.\install-rime-ice.ps1 [-UserDir <Rime 用户目录>] [-NoDeploy]
#>
param(
  [string]$UserDir,
  [switch]$NoDeploy
)
$ErrorActionPreference = 'Stop'

$repo = Join-Path $PSScriptRoot '..\third_party\rime-ice' | Resolve-Path | Select-Object -ExpandProperty Path
$config = Join-Path $PSScriptRoot '..\rime-config' | Resolve-Path | Select-Object -ExpandProperty Path
if (-not $UserDir) {
  $UserDir = (Get-ItemProperty 'HKCU:\Software\TranslateIME' -ErrorAction SilentlyContinue).RimeUserDir
  if (-not $UserDir) { $UserDir = Join-Path $env:APPDATA 'TranslateIME' }
}
if (-not (Test-Path $UserDir)) { throw "Rime 用户目录不存在：$UserDir" }
Write-Host "雾凇拼音：$repo ($(git -C $repo log -1 --format='%h %cd' --date=short))"
Write-Host "用户目录：$UserDir"

# 1. 雾凇拼音的文件
$files = @(
  'default.yaml', 'rime_ice.schema.yaml', 'rime_ice.dict.yaml',
  'melt_eng.schema.yaml', 'melt_eng.dict.yaml',
  'radical_pinyin.schema.yaml', 'radical_pinyin.dict.yaml',
  'symbols_v.yaml', 'symbols_caps_v.yaml')
$dirs = @('cn_dicts', 'en_dicts', 'lua', 'opencc')
foreach ($f in $files) { Copy-Item (Join-Path $repo $f) (Join-Path $UserDir $f) -Force }
foreach ($d in $dirs) {
  $target = Join-Path $UserDir $d
  if (Test-Path $target) { Remove-Item $target -Recurse -Force }  # 删掉上游已经去掉的旧文件
  Copy-Item (Join-Path $repo $d) $target -Recurse -Force
}
# custom_phrase.txt 是给用户自己加短语的，已经有了就不覆盖
$phrase = Join-Path $UserDir 'custom_phrase.txt'
if (-not (Test-Path $phrase)) { Copy-Item (Join-Path $repo 'custom_phrase.txt') $phrase }
Write-Host "已复制 $($files.Count) 个文件、$($dirs.Count) 个目录"

# 2. 我们的定制（LF、无 BOM）和图标
foreach ($n in 'default.custom.yaml', 'rime_ice.custom.yaml', 'weasel.custom.yaml', 'luna_pinyin_simp.custom.yaml') {
  $t = [IO.File]::ReadAllText((Join-Path $config $n), [Text.UTF8Encoding]::new($false)) -replace "`r`n", "`n"
  [IO.File]::WriteAllText((Join-Path $UserDir $n), $t, [Text.UTF8Encoding]::new($false))
}
Copy-Item (Join-Path $config 'icons\*.ico') $UserDir -Force
Write-Host '已复制 translate-ime 的定制和图标'

# 3. 重新部署
if (-not $NoDeploy) {
  $root = (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\TranslateIME' -ErrorAction SilentlyContinue).WeaselRoot
  if (-not $root) { $root = (Get-ItemProperty 'HKLM:\SOFTWARE\TranslateIME' -ErrorAction SilentlyContinue).WeaselRoot }
  if (-not $root) { throw '没找到翻译输入法的安装目录（HKLM\SOFTWARE\TranslateIME 里没有 WeaselRoot）。' }
  Write-Host '正在重新部署（第一次要编译词库，稍等）…'
  $p = Start-Process (Join-Path $root 'WeaselDeployer.exe') -ArgumentList '/deploy' -PassThru
  if (-not $p.WaitForExit(600000)) { throw '部署 10 分钟还没结束' }
  Write-Host "部署完成（退出码 $($p.ExitCode)）"
}
