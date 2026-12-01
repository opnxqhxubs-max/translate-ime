<#
  TranslatorAgent 命令行测试（M2 验收用）。先运行 TranslatorAgent.exe，再执行：
    powershell -ExecutionPolicy Bypass -File tools\test-agent.ps1
  可选参数：-Port 18765 -Text "要翻译的中文" -Lang ja -TokenFile <auth.token 路径>
#>
param(
    [int]$Port = 18765,
    [string]$Text = "",
    [string]$Lang = "",
    [string]$Token = "",
    [string]$TokenFile = (Join-Path $env:APPDATA 'TranslatorAgent\auth.token')
)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch {}
$base = "http://127.0.0.1:$Port"
$app = "agent-selftest.exe"   # 专用的测试程序名，切换语言只影响它

if (-not $Token) {
    if (-not (Test-Path -LiteralPath $TokenFile)) {
        throw "找不到认证令牌文件：$TokenFile（先启动 TranslatorAgent，或用 -Token / -TokenFile 指定）"
    }
    $Token = (Get-Content -LiteralPath $TokenFile -Raw -Encoding UTF8).Trim()
}
$headers = @{ 'X-Translator-Token' = $Token }

function Invoke-Agent([string]$Path, $Body) {
    $json = $Body | ConvertTo-Json -Compress -Depth 5
    $bytes = [Text.Encoding]::UTF8.GetBytes($json)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
        $r = Invoke-RestMethod -Method Post -Uri "$base$Path" -Headers $headers -Body $bytes `
             -ContentType 'application/json; charset=utf-8' -TimeoutSec 120
        $code = 200
    } catch [System.Net.WebException] {
        $resp = $_.Exception.Response
        if ($null -eq $resp) { throw }
        $code = [int]$resp.StatusCode
        $reader = New-Object IO.StreamReader($resp.GetResponseStream(), [Text.Encoding]::UTF8)
        $r = $reader.ReadToEnd() | ConvertFrom-Json
    }
    $sw.Stop()
    [pscustomobject]@{ Code = $code; Result = $r; Ms = $sw.ElapsedMilliseconds }
}

function Show-Translation($label, $x) {
    $r = $x.Result
    Write-Host ""
    Write-Host "== $label  (HTTP $($x.Code), 往返 $($x.Ms) ms, 服务端 $($r.elapsed_ms) ms, cached=$($r.cached), lang=$($r.target_lang), style=$($r.style))" -ForegroundColor Cyan
    if ($r.error) { Write-Host "   error: $($r.error)" -ForegroundColor Red; return }
    if ($r.warning) { Write-Host "   warning: $($r.warning)" -ForegroundColor Yellow }
    Write-Host "   formal : $($r.formal)"
    if ($r.back_formal) { Write-Host "            ↳ $($r.back_formal)" -ForegroundColor DarkGray }
    Write-Host "   casual : $($r.casual)"
    if ($r.back_casual) { Write-Host "            ↳ $($r.back_casual)" -ForegroundColor DarkGray }
}

# 0. 未携带令牌应返回 401
$unauthCode = 0
try {
    Invoke-RestMethod "$base/health" -TimeoutSec 5 | Out-Null
    $unauthCode = 200
} catch [System.Net.WebException] {
    if ($null -ne $_.Exception.Response) { $unauthCode = [int]$_.Exception.Response.StatusCode }
}
if ($unauthCode -ne 401) { throw "安全检查失败：无令牌访问 /health 应返回 401，实际返回 $unauthCode" }
Write-Host "auth: 无令牌访问已正确拦截 (HTTP 401)" -ForegroundColor Green

# 1. health
$h = Invoke-RestMethod "$base/health" -Headers $headers -TimeoutSec 5
Write-Host "health: ok=$($h.ok) version=$($h.version) model=$($h.model) base_url=$($h.base_url)" -ForegroundColor Green

# 只翻译一句
if ($Text) {
    $body = @{ text = $Text; app = $app }
    if ($Lang) { $body.target_lang = $Lang }
    Show-Translation "自定义" (Invoke-Agent "/translate" $body)
    return
}

# 2. 同一句翻两次：第二次应该命中缓存
$s1 = "这把我们稳了，别浪，等他们先开团"
$first = Invoke-Agent "/translate" @{ text = $s1; app = $app; target_lang = "en" }
Show-Translation "第一次（en）" $first
$second = Invoke-Agent "/translate" @{ text = $s1; app = $app; target_lang = "en" }
Show-Translation "第二次（应命中缓存）" $second

# 3. 网络用语 / 语气
Show-Translation "语气测试（en）" (Invoke-Agent "/translate" @{ text = "你这操作也太秀了吧，笑死我了"; app = $app; target_lang = "en" })

# 4. 带 history
Show-Translation "带 history（en）" (Invoke-Agent "/translate" @{
    text = "那明天晚上八点继续？"; app = $app; target_lang = "en"
    history = @("gg, that was close lol", "my bad, I got caught out of position")
})

# 5. 切换语言：只影响 agent-selftest.exe，然后不带 target_lang 翻译，看是否用了新语言
$c = Invoke-Agent "/lang/cycle" @{ app = $app }
Write-Host ""
Write-Host "== /lang/cycle -> $($c.Result.target_lang) ($($c.Result.name))" -ForegroundColor Cyan
Show-Translation "按程序记住的语言" (Invoke-Agent "/translate" @{ text = "有人一起打排位吗"; app = $app })

# 6. 指定其它语言
Show-Translation "指定 ko" (Invoke-Agent "/translate" @{ text = "谢谢，你人真好"; app = $app; target_lang = "ko" })

# 7. 错误输入应该返回 400
$bad = Invoke-Agent "/translate" @{ text = "   "; app = $app }
Write-Host ""
Write-Host "== 空文本 -> HTTP $($bad.Code) error=$($bad.Result.error)" -ForegroundColor Cyan

Write-Host ""
$speed = if ($second.Result.cached -and $second.Ms -lt $first.Ms) { "通过" } else { "未通过" }
Write-Host ("缓存验收：第一次 {0} ms，第二次 {1} ms（cached={2}）→ {3}" -f $first.Ms, $second.Ms, $second.Result.cached, $speed) -ForegroundColor Yellow
