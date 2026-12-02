<#
translate-ime：把 weasel fork 的「产品身份」从小狼毫改成 translate-ime，让两者能同时安装、互不干扰。

  改的是身份，不是功能：
    TSF 的 CLSID / 语言配置 GUID / 语言栏按钮 / 显示属性 GUID（新生成的固定值）
    注册表 Software\Rime\Weasel → Software\TranslateIME（含 WOW6432Node、Updates）
    管道名、IPC 窗口类、服务端和部署器的互斥量
    系统目录里的 DLL：weasel.dll → translateime.dll（安装目录里的文件名不变）
    日志目录 %TEMP%\rime.weasel → %TEMP%\rime.translateime，默认用户目录 %AppData%\Rime → %AppData%\TranslateIME
    显示名：小狼毫 → 翻译输入法（简）/ 翻譯輸入法（繁），Weasel → Translate IME
    安装包：产品名、默认安装目录、卸载项、开机启动项；卸载时不再删 HKLM\SOFTWARE\Rime（那是正版小狼毫的）
    关掉 WinSparkle 自动更新（上游的更新源会把它「更新」回正版小狼毫）

  可以重复运行：已经改过的地方会跳过；找不到要改的内容时报错（上游代码变了，要人工看一下）。
  合并上游新版本之后再运行一次即可。

  用法：.\rebrand-weasel.ps1 [-WeaselDir ..\weasel]
#>
param([string]$WeaselDir = (Join-Path $PSScriptRoot '..\weasel'))
$ErrorActionPreference = 'Stop'
$WeaselDir = (Resolve-Path $WeaselDir).Path
$script:failures = New-Object System.Collections.Generic.List[string]

# ---- 文件读写：保持原来的编码（UTF-16LE / UTF-8 带或不带 BOM）和换行 ----------------------------

function Read-Source([string]$path) {
  $bytes = [IO.File]::ReadAllBytes($path)
  if ($bytes.Length -ge 2 -and $bytes[0] -eq 0xFF -and $bytes[1] -eq 0xFE) {
    return @{ Text = [Text.Encoding]::Unicode.GetString($bytes, 2, $bytes.Length - 2); Kind = 'utf16' }
  }
  if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
    return @{ Text = [Text.Encoding]::UTF8.GetString($bytes, 3, $bytes.Length - 3); Kind = 'utf8bom' }
  }
  return @{ Text = [Text.Encoding]::UTF8.GetString($bytes); Kind = 'utf8' }
}

function Write-Source([string]$path, [hashtable]$src, [string]$text) {
  switch ($src.Kind) {
    'utf16' { $data = [byte[]](0xFF, 0xFE) + [Text.Encoding]::Unicode.GetBytes($text) }
    'utf8bom' { $data = [byte[]](0xEF, 0xBB, 0xBF) + [Text.Encoding]::UTF8.GetBytes($text) }
    default { $data = [Text.Encoding]::UTF8.GetBytes($text) }
  }
  [IO.File]::WriteAllBytes($path, $data)
}

# 一条规则：Old 是要找的文字（-Regex 时是正则），New 是替换成的文字；
# Done 是「已经改过」的标志（默认就是 New），用来让脚本可以重复运行。
function Rule([string]$Old, [string]$New, [switch]$Regex, [string]$Done) {
  @{ Old = $Old; New = $New; Regex = [bool]$Regex; Done = $(if ($Done) { $Done } else { $New }) }
}

function Edit-File([string]$relative, [object[]]$rules) {
  $path = Join-Path $WeaselDir $relative
  $src = Read-Source $path
  $text = $src.Text
  $nl = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
  $count = 0
  foreach ($r in $rules) {
    $new = $r.New.Replace("`n", $nl)
    if ($r.Regex) {
      $hits = [regex]::Matches($text, $r.Old).Count
      if ($hits -gt 0) { $text = [regex]::Replace($text, $r.Old, { param($m) $new }) }
    } else {
      $hits = ([regex]::Matches($text, [regex]::Escape($r.Old))).Count
      if ($hits -gt 0) { $text = $text.Replace($r.Old, $new) }
    }
    if ($hits -gt 0) { $count += $hits }
    elseif (-not $text.Contains($r.Done.Replace("`n", $nl))) { $script:failures.Add("${relative}: 找不到「$($r.Old)」") }
  }
  if ($text -ne $src.Text) { Write-Source $path $src $text }
  "{0,-44} {1,3} 处" -f $relative, $count
}

# .rc：按 LANGUAGE 段区分简体 / 繁体；英文显示名只改引号里独立的 "Weasel"（WeaselSetup 之类的标识符不动）
function Edit-Rc([string]$relative) {
  $path = Join-Path $WeaselDir $relative
  $src = Read-Source $path
  $nl = if ($src.Text.Contains("`r`n")) { "`r`n" } else { "`n" }
  $lang = 'hans'
  $count = 0
  $lines = $src.Text -split "`r?`n"
  for ($i = 0; $i -lt $lines.Count; $i++) {
    $line = $lines[$i]
    if ($line -match '^\s*LANGUAGE\s') {
      $lang = if ($line -match 'SUBLANG_CHINESE_TRADITIONAL') { 'hant' } elseif ($line -match 'LANG_ENGLISH') { 'en' } else { 'hans' }
      continue
    }
    $name = if ($lang -eq 'hant') { '翻譯輸入法' } else { '翻译输入法' }
    $out = [regex]::Replace($line, '"(?:[^"\\]|\\.)*"', {
        param($m)
        $s = $m.Value.Replace('小狼毫', $name)
        [regex]::Replace($s, '\bWeasel\b(?![A-Za-z.])', 'Translate IME')
      })
    if ($out -ne $line) { $count++; $lines[$i] = $out }
  }
  $text = $lines -join $nl
  if ($text -ne $src.Text) { Write-Source $path $src $text }
  "{0,-44} {1,3} 行" -f $relative, $count
}

function Guid-Rule([string]$oldGuid, [string]$newGuid) {
  # 注释里的 {XXXXXXXX-...} 和 C 结构体初始化 {0x..., 0x..., 0x..., {0x.., ...}}
  $o = [guid]$oldGuid; $n = [guid]$newGuid
  function Parts([guid]$g) {
    $b = $g.ToByteArray()
    $d1 = [BitConverter]::ToUInt32($b, 0); $d2 = [BitConverter]::ToUInt16($b, 4); $d3 = [BitConverter]::ToUInt16($b, 6)
    @{ D1 = $d1; D2 = $d2; D3 = $d3; D4 = $b[8..15] }
  }
  $op = Parts $o; $np = Parts $n
  $oldPattern = ('0x0*{0:x},\s*0x0*{1:x},\s*0x0*{2:x},\s*\{{' -f $op.D1, $op.D2, $op.D3) +
    (($op.D4 | ForEach-Object { '0x0?{0:x}' -f $_ }) -join ',\s*') + '\}'
  $newText = ('0x{0:x8},{4}    0x{1:x4},{4}    0x{2:x4},{4}    {{{3}}}' -f $np.D1, $np.D2, $np.D3,
    (($np.D4 | ForEach-Object { '0x{0:x2}' -f $_ }) -join ', '), "`n")
  @(
    (Rule ('{' + $oldGuid.ToUpper() + '}') ('{' + $newGuid.ToUpper() + '}')),
    (Rule "(?i)$oldPattern" $newText -Regex -Done ('0x{0:x8},' -f $np.D1))
  )
}

$clsid   = Guid-Rule 'A3F4CDED-B1E9-41EE-9CA6-7B4D0DE6CB0A' 'A2116382-EDD1-4E58-9200-44686B8E9A90'
$profile = Guid-Rule '3D02CAB6-2B8E-4781-BA20-1C9267529467' '4E0A68E6-D567-4898-9075-C45BC1378ADE'
$langbar = Guid-Rule '341F9E3A-B8AD-499D-936C-48701E329FB2' 'CEE7D559-5949-40EE-A008-3F79708FE46E'
$dispatr = Guid-Rule '2AC87E79-3260-4B32-9DEA-F8390976C20B' 'D23B5820-ACD1-4B82-9E7B-29A4114FCE38'

$regKey = Rule 'L"Software\\Rime\\Weasel"' 'L"Software\\TranslateIME"'

Write-Host "weasel 源码：$WeaselDir"

Edit-File 'include\WeaselConstants.h' @(
  (Rule '#define WEASEL_CODE_NAME "Weasel"' '#define WEASEL_CODE_NAME "TranslateIME"'),
  (Rule '#define WEASEL_REG_KEY L"Software\\Rime\\Weasel"' '#define WEASEL_REG_KEY L"Software\\TranslateIME"'),
  (Rule '#define RIME_REG_KEY L"Software\\Rime"' '#define RIME_REG_KEY L"Software\\TranslateIME"'))
Edit-File 'include\WeaselIPC.h' @(
  (Rule 'L"WeaselIPCWindow_1.0"' 'L"TranslateIMEIPCWindow_1.0"'),
  (Rule 'L"WeaselNamedPipe"' 'L"TranslateIMENamedPipe"'))
Edit-File 'include\WeaselUtility.h' @(
  (Rule '%TEMP%\\rime.weasel' '%TEMP%\\rime.translateime'),
  (Rule 'return L"小狼毫";' 'return L"翻译输入法";'),
  (Rule 'return L"Weasel";' 'return L"Translate IME";'),
  $regKey)
Edit-File 'RimeWithWeasel\WeaselUtility.cpp' @(
  $regKey,
  (Rule '%AppData%\\Rime"' '%AppData%\\TranslateIME"'))
Edit-File 'RimeWithWeasel\RimeWithWeasel.cpp' @(
  (Rule 'rime.weasel' 'rime.translateime'),
  (Rule 'L"WeaselDeployerMutex"' 'L"TranslateIMEDeployerMutex"'))
Edit-File 'WeaselDeployer\Configurator.cpp' @(
  (Rule '"rime.weasel"' '"rime.translateime"'),
  (Rule 'WeaselDeployerMutex' 'TranslateIMEDeployerMutex'))
Edit-File 'WeaselDeployer\WeaselDeployer.cpp' @(
  (Rule 'WeaselDeployerExclusiveMutex' 'TranslateIMEDeployerExclusiveMutex'),
  (Rule 'L"Weasel Deployer"' 'L"Translate IME Deployer"'))
Edit-File 'WeaselDeployer\SwitcherSettingsDialog.cpp' @(
  (Rule '_T("Software\\WOW6432Node\\Rime\\Weasel")' '_T("Software\\WOW6432Node\\TranslateIME")'),
  (Rule '_T("Software\\Rime\\Weasel")' '_T("Software\\TranslateIME")'))
Edit-File 'WeaselDeployer\UIStyleSettingsDialog.cpp' @(
  (Rule 'L"小狼毫pei se' 'L"翻译输入法pei se'))
Edit-File 'WeaselTSF\dllmain.cpp' @(
  (Rule '%TEMP%\\rime.weasel' '%TEMP%\\rime.translateime'))
Edit-File 'WeaselTSF\WeaselTSF.cpp' @(
  (Rule 'L"Software\\Rime\\weasel"' 'L"Software\\TranslateIME"'),
  (Rule 'WeaselDeployerExclusiveMutex' 'TranslateIMEDeployerExclusiveMutex'),
  (Rule 'L"WeaselServer.exe"' 'L"TranslateIMEServer.exe"'))
Edit-File 'WeaselTSF\LanguageBar.cpp' @(
  (Rule 'L"Software\\WOW6432Node\\Rime\\Weasel"' 'L"Software\\WOW6432Node\\TranslateIME"'),
  $regKey,
  (Rule '%AppData%\\Rime"' '%AppData%\\TranslateIME"'),
  (Rule 'L"WeaselTSF Button"' 'L"TranslateIME Button"'))
Edit-File 'WeaselTSF\Register.cpp' @(
  (Rule '"\\..\\weasel.dll"' '"\\..\\translateime.dll"'))
Edit-File 'WeaselTSF\DisplayAttributeInfo.cpp' @(
  (Rule 'L"Weasel Display Attribute Input"' 'L"TranslateIME Display Attribute Input"'))
Edit-File 'WeaselTSF\Globals.cpp' ($clsid + $profile + $langbar + $dispatr)
Edit-File 'WeaselSetup\imesetup.cpp' ($clsid + $profile + @(
  $regKey,
  (Rule 'L"\\weasel" + ext' 'L"\\translateime" + ext'),
  (Rule 'L"\\weasel.dll"' 'L"\\translateime.dll"'),
  (Rule 'LocalDumps\\WeaselServer.exe' 'LocalDumps\\TranslateIMEServer.exe'),
  (Rule 'L"WeaselServer.exe"' 'L"TranslateIMEServer.exe"')))
Edit-File 'WeaselSetup\WeaselSetup.cpp' @(
  $regKey,
  (Rule 'L"Software\\Rime\\weasel' 'L"Software\\TranslateIME'),
  (Rule '// default user dir %APPDATA%\Rime' '// default user dir %APPDATA%\TranslateIME'),
  (Rule 'ExpandEnvironmentStringsW(L"%APPDATA%\\Rime", _path, _countof(_path));' "ExpandEnvironmentStringsW(L`"%APPDATA%\\TranslateIME`", _path,`n                              _countof(_path));"),
  (Rule 'L"\\WeaselServer.exe"' 'L"\\TranslateIMEServer.exe"'))
Edit-File 'WeaselSetup\WeaselLanguageProfile.ps1' @(
  (Rule "'weasel.ime'" "'translateime.ime'"))
Edit-File 'arm64x_wrapper\WeaselTSF_arm64.def' @(
  (Rule 'weaselARM64.dll' 'translateimeARM64.dll'))
Edit-File 'arm64x_wrapper\WeaselTSF_x64.def' @(
  (Rule 'weaselx64.dll' 'translateimex64.dll'))
Edit-File 'WeaselIPCServer\WeaselServerImpl.cpp' @(
  (Rule 'L"(WEASEL)Furandōru-Sukāretto-"' 'L"(TranslateIME)Server-"'))
Edit-File 'WeaselServer\WeaselService.h' @(
  (Rule 'L"WeaselInputService"' 'L"TranslateIMEInputService"'))
Edit-File 'WeaselServer\WeaselServer.vcxproj' @(
  (Rule '<RootNamespace>WeaselServer</RootNamespace>(?!\r?\n\s*<TargetName>)' "<RootNamespace>WeaselServer</RootNamespace>`n    <TargetName>TranslateIMEServer</TargetName>" -Regex -Done '<TargetName>TranslateIMEServer</TargetName>'),
  (Rule '$(ProjectName).exe' 'TranslateIMEServer.exe'))
Edit-File 'WeaselServer\WeaselServer.cpp' @(
  (Rule '\r?\n#include <winsparkle\.h>' '' -Regex -Done 'TranslateIMEServer.exe'),
  (Rule 'WeaselServer.exe' 'TranslateIMEServer.exe'))
Edit-File 'WeaselServer\WeaselServerApp.cpp' @(
  (Rule '(?s)  // win_sparkle_set_appcast_url\(.*?win_sparkle_init\(\);' (
      "  // translate-ime: no WinSparkle auto-update; the upstream feed would offer`n" +
      "  // Weasel itself as an `"update`".") -Regex -Done 'translate-ime: no WinSparkle'),
  (Rule '\r?\n  win_sparkle_cleanup\(\);' '' -Regex -Done 'translate-ime: no WinSparkle'))
Edit-File 'WeaselServer\WeaselServerApp.h' @(
  (Rule '\r?\n#include <winsparkle\.h>' '' -Regex -Done 'translate-ime: no auto-update'),
  (Rule '(?s)static bool check_update\(\) \{.*?win_sparkle_check_update_with_ui\(\);\s*return true;\s*\}' (
      "static bool check_update() {`n" +
      "    // translate-ime: no auto-update; new versions are on the project page.`n" +
      "    MessageBoxW(NULL, L`"translate-ime 不自动更新，请到项目主页下载新版本。`",`n" +
      "                get_weasel_ime_name().c_str(), MB_ICONINFORMATION | MB_OK);`n" +
      "    return true;`n" +
      "  }") -Regex -Done 'translate-ime: no auto-update'))
Edit-File 'WeaselServer\xmake.lua' @(
  (Rule 'set_kind\("binary"\)(?!\r?\n\s*set_basename\()' "set_kind(`"binary`")`n  set_basename(`"TranslateIMEServer`")" -Regex -Done 'set_basename("TranslateIMEServer")'),
  (Rule '"WeaselServer.exe"' '"TranslateIMEServer.exe"'),
  (Rule '"WeaselServer.pdb"' '"TranslateIMEServer.pdb"'))
Edit-File 'build.bat' @(
  (Rule 'VERSION_MINOR=17' 'VERSION_MINOR=4'),
  (Rule 'VERSION_PATCH=4' 'VERSION_PATCH=1'),
  (Rule 'rem quit WeaselServer.exe before building' 'rem quit TranslateIMEServer.exe before building'),
  (Rule 'output\weaselserver.exe' 'output\TranslateIMEServer.exe'))
Edit-File 'xbuild.bat' @(
  (Rule 'VERSION_MINOR=17' 'VERSION_MINOR=4'),
  (Rule 'VERSION_PATCH=4' 'VERSION_PATCH=1'),
  (Rule 'rem quit WeaselServer.exe before building' 'rem quit TranslateIMEServer.exe before building'),
  (Rule 'output\weaselserver.exe' 'output\TranslateIMEServer.exe'))
Edit-File 'get-rime.ps1' @(
  (Rule 'HKLM:\SOFTWARE\WOW6432Node\Rime\Weasel' 'HKLM:\SOFTWARE\WOW6432Node\TranslateIME'),
  (Rule 'HKLM:\SOFTWARE\Rime\Weasel' 'HKLM:\SOFTWARE\TranslateIME'),
  (Rule '"WeaselServer.exe"' '"TranslateIMEServer.exe"'),
  (Rule '"WeaselServer"' '"TranslateIMEServer"'))
Edit-File 'output\start_service.bat' @(
  (Rule 'WeaselServer.exe' 'TranslateIMEServer.exe'))
Edit-File 'output\stop_service.bat' @(
  (Rule 'weaselserver.exe' 'TranslateIMEServer.exe'))
Edit-File 'output\install.bat' @(
  (Rule '/v WeaselServer ' '/v TranslateIMEServer '),
  (Rule 'WeaselServer.exe' 'TranslateIMEServer.exe'))
Edit-File 'output\uninstall.bat' @(
  (Rule '/v WeaselServer ' '/v TranslateIMEServer '))
Edit-File 'output\rime-install-config.bat' @(
  (Rule 'rem set rime_dir=%APPDATA%\Rime' 'set rime_dir=%APPDATA%\TranslateIME'),
  (Rule 'HKEY_CURRENT_USER\SOFTWARE\Rime\Weasel' 'HKEY_CURRENT_USER\SOFTWARE\TranslateIME'))

# 上游的测试脚本里写死了 TIP（语言:CLSID+配置 GUID）和注册表路径
Edit-File 'test\TestWeaselUpgrade.ps1' @(
  $clsid[0], $profile[0],
  (Rule 'HKLM:\SOFTWARE\WOW6432Node\Rime\Weasel' 'HKLM:\SOFTWARE\WOW6432Node\TranslateIME'),
  (Rule '\weasel.ime' '\translateime.ime'),
  (Rule "'weasel.ime'" "'translateime.ime'"))
Edit-File 'test\TestWeaselLanguageProfile.ps1' @(
  $clsid[0], $profile[0],
  (Rule "'weasel.ime'" "'translateime.ime'"))

foreach ($rc in 'WeaselDeployer\WeaselDeployer.rc', 'WeaselServer\WeaselServer.rc', 'WeaselSetup\WeaselSetup.rc', 'WeaselTSF\WeaselTSF.rc') { Edit-Rc $rc }

# 安装包：先按语言改 LangString，再改通用的部分
$nsi = Join-Path $WeaselDir 'output\install.nsi'
$src = Read-Source $nsi
$nl = if ($src.Text.Contains("`r`n")) { "`r`n" } else { "`n" }
$lines = $src.Text -split "`r?`n"
for ($i = 0; $i -lt $lines.Count; $i++) {
  if ($lines[$i] -match '\$\{LANG_TRADCHINESE\}') { $lines[$i] = $lines[$i].Replace('小狼毫輸入法', '翻譯輸入法').Replace('小狼毫', '翻譯輸入法') }
  elseif ($lines[$i] -match '\$\{LANG_SIMPCHINESE\}') { $lines[$i] = $lines[$i].Replace('小狼毫输入法', '翻译输入法').Replace('小狼毫', '翻译输入法') }
  elseif ($lines[$i] -match '\$\{LANG_ENGLISH\}') { $lines[$i] = [regex]::Replace($lines[$i], '\bWeasel\b(?![A-Za-z])', 'Translate IME') }
}
$joined = $lines -join $nl
if ($joined -ne $src.Text) { Write-Source $nsi $src $joined }
Edit-File 'output\install.nsi' @(
  (Rule '; weasel installation script' '; translate-ime installation script (a fork of Weasel)'),
  (Rule 'Uninstall\Weasel' 'Uninstall\TranslateIME'),
  (Rule 'Name "小狼毫 ${WEASEL_VERSION}"' 'Name "翻译输入法 ${WEASEL_VERSION}"'),
  (Rule 'archives\weasel-${PRODUCT_VERSION}-installer.exe' 'archives\translate-ime-${PRODUCT_VERSION}-installer.exe'),
  (Rule '"ProductName" "小狼毫"' '"ProductName" "翻译输入法"'),
  (Rule '"CompanyName" "式恕堂"' '"CompanyName" "translate-ime"'),
  (Rule '"FileDescription" "小狼毫輸入法"' '"FileDescription" "翻译输入法"'),
  (Rule '"LegalCopyright" "Copyleft RIME Developers"' '"LegalCopyright" "Copyleft RIME Developers, translate-ime contributors"'),
  (Rule '"Software\Rime\Weasel"' '"Software\TranslateIME"'),
  (Rule 'SOFTWARE\Rime\Weasel' 'SOFTWARE\TranslateIME'),
  (Rule '(?m)DeleteRegKey HKLM SOFTWARE\\Rime(?=[ \t]*\r?$)' 'DeleteRegKey HKLM SOFTWARE\TranslateIME' -Regex),
  (Rule '$PROGRAMFILES64\Rime"' '$PROGRAMFILES64\TranslateIME"'),
  (Rule '$PROGRAMFILES\Rime"' '$PROGRAMFILES\TranslateIME"'),
  (Rule 'CurrentVersion\Run" "WeaselServer"' 'CurrentVersion\Run" "TranslateIMEServer"'),
  (Rule '$TEMP\weasel-backup' '$TEMP\translateime-backup'),
  (Rule '!define WEASEL_ROOT $INSTDIR\weasel-${WEASEL_VERSION}' '!define WEASEL_ROOT $INSTDIR\translate-ime-${WEASEL_VERSION}'),
  (Rule '"Publisher" "式恕堂"' '"Publisher" "translate-ime"'),
  (Rule '"URLInfoAbout" "https://rime.im/"' '"URLInfoAbout" "https://github.com/opnxqhxubs-max/translate-ime"'),
  (Rule '"HelpLink" "https://rime.im/docs/"' '"HelpLink" "https://github.com/opnxqhxubs-max/translate-ime"'),
  (Rule 'Section "Weasel"' 'Section "TranslateIME"'),
  (Rule '\r?\n\s*File "(?:Win32\\)?WinSparkle\.dll"' '' -Regex -Done 'File "TranslateIMEServer.exe"'),
  (Rule '(?s)\r?\n  ; option CheckForUpdates.*?end:' "`n  ; translate-ime: WinSparkle auto-update is disabled; no update prompt." -Regex -Done 'WinSparkle auto-update is disabled'),
  (Rule '\r?\n  CreateShortCut "\$SMPROGRAMS\\\$\(DISPLAYNAME\)\\\$\(LNKFORUPDATER\)\.lnk"[^\r\n]*' '' -Regex -Done 'WinSparkle auto-update is disabled'),
  (Rule 'File "WeaselServer.exe"' 'File "TranslateIMEServer.exe"'),
  (Rule 'File "Win32\WeaselServer.exe"' 'File "Win32\TranslateIMEServer.exe"'),
  (Rule '"DisplayIcon" ''"$INSTDIR\WeaselServer.exe"''' '"DisplayIcon" ''"$INSTDIR\TranslateIMEServer.exe"'''),
  (Rule 'CurrentVersion\Run" "TranslateIMEServer" "$INSTDIR\WeaselServer.exe"' 'CurrentVersion\Run" "TranslateIMEServer" "$INSTDIR\TranslateIMEServer.exe"'),
  (Rule 'Exec "$INSTDIR\WeaselServer.exe"' 'Exec "$INSTDIR\TranslateIMEServer.exe"'),
  (Rule '"$SMPROGRAMS\$(DISPLAYNAME)\$(LNKFORSERVER).lnk" "$INSTDIR\WeaselServer.exe" "" "$INSTDIR\WeaselServer.exe"' '"$SMPROGRAMS\$(DISPLAYNAME)\$(LNKFORSERVER).lnk" "$INSTDIR\TranslateIMEServer.exe" "" "$INSTDIR\TranslateIMEServer.exe"'),
  (Rule '"$SMPROGRAMS\$(DISPLAYNAME)\$(LNKFORUSERFOLDER).lnk" "$INSTDIR\WeaselServer.exe"' '"$SMPROGRAMS\$(DISPLAYNAME)\$(LNKFORUSERFOLDER).lnk" "$INSTDIR\TranslateIMEServer.exe"'),
  (Rule '"$SMPROGRAMS\$(DISPLAYNAME)\$(LNKFORAPPFOLDER).lnk" "$INSTDIR\WeaselServer.exe"' '"$SMPROGRAMS\$(DISPLAYNAME)\$(LNKFORAPPFOLDER).lnk" "$INSTDIR\TranslateIMEServer.exe"'),
  (Rule '(?m)^  ExecWait ''"(\$INSTDIR)\\WeaselServer\.exe" /quit''' '  ExecWait ''"$INSTDIR\TranslateIMEServer.exe" /quit''' -Regex -Done 'ExecWait ''"$INSTDIR\TranslateIMEServer.exe" /quit'''))

if ($script:failures.Count) {
  Write-Host ''
  Write-Host "有 $($script:failures.Count) 处没找到（上游代码可能变了，人工看一下）：" -ForegroundColor Yellow
  $script:failures | ForEach-Object { "  $_" }
  exit 1
}
Write-Host '完成。' -ForegroundColor Green
