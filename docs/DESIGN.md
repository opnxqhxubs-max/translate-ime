# translate-ime 设计说明

代码注释里的「SPEC x.y」指本文的同号小节。

## 1. 总体架构

```
┌──────────── 普通程序（输入法模式）────────────────────┐
│ translateime.dll（TSF 前端，在每个程序进程里）         │
│     │ 命名管道：按键同步请求 / 回复；翻译未到时定时刷新 │
│     ▼                                                  │
│ TranslateIMEServer.exe（librime + 每个会话的翻译缓冲区）│
│     │ HTTP 127.0.0.1（后台工作线程，WinHTTP + token）  │
└─────┼──────────────────────────────────────────────────┘
      ▼
TranslatorAgent.exe（C# / .NET 10 常驻托盘程序）
  ├─ 本地 HTTP 翻译服务：调 OpenAI 兼容接口；缓存；配置；按程序记目标语言和风格
  ├─ 游戏模式小窗：全局热键呼出，独立窗口，SendInput 把译文打进游戏
  └─ 聊天翻译叠加层：框选区域 → Windows OCR → 翻成中文 → 置顶穿透窗显示
```

- **TranslatorAgent 是唯一的配置来源**：模型、key、语言列表、每个程序的默认目标语言和风格都在它那里，C++ 端只需要知道端口。
- agent 用 C# 写成独立 exe：有自己的 exe 名，可以在 Rime 的 `app_options` 里单独给它关掉翻译模式；`RegisterHotKey`、`SendInput` 用 P/Invoke 也很直接。
- 游戏进程里**不加载任何我们的东西**，游戏里的输入靠独立小窗（第 5 节）。

## 2. 对小狼毫的改动

输入法是 [rime/weasel](https://github.com/rime/weasel) 的 fork，在 `translate-ime` 分支上：

1. **翻译模式**（服务端 `RimeWithWeasel`，第 3 节）。
2. **自动刷新和密码框**（IPC + TSF 前端，第 3.8 节）。
3. **改名**（`tools/rebrand-weasel.ps1` 生成）：新的 TSF CLSID 和各个 GUID、注册表 `Software\TranslateIME`、服务端二进制 `TranslateIMEServer.exe`、管道和窗口类名、互斥量、系统目录里的 `translateime.dll`、日志目录、显示名「翻译输入法」、安装包；移除 WinSparkle 自动更新（上游的更新源会把它「更新」回正版小狼毫）。改名后可以和正版小狼毫同时安装、互不干扰。合并上游新版本后重新运行一次这个脚本即可。

## 3. 输入法模式

### 3.1 开关
- Rime 方案的 `switches` 里加了 `translate_mode`（`rime-config/*.custom.yaml`，不改原始方案文件）。服务端用 `get_option(session_id, "translate_mode")` 读取。
- 快捷键 `Control+Shift+6`（同时绑 `Control+Shift+asciicircum`，和 Rime 自带的 1～5 一样），用 `key_binder` 绑定。
- **不要用带 Alt 的组合键**：实测 Alt 按住期间，TSF 根本不把按键交给输入法（Alt 按下、T、按住 Alt 时松开 Ctrl 都收不到）。
- `app_options` 里给 `translatoragent.exe` 关掉翻译模式，避免在游戏模式小窗里翻译两次。
- 关掉开关时如果缓冲区里还有字，就把中文原文上屏。

### 3.2 每个会话的状态（服务端）
`zh_buffer`（攒下的中文）、`seq`（缓冲区每变一次加 1）、等待中的 Enter、选中项（正式 / 口语 / 原文）、按程序的默认风格、被吃掉的按下键（同时吃掉对应的松开）、最近 3 条已上屏的译文（作为上下文发给模型）、是否在密码框。

### 3.3 上屏拦截（统一在 `_Respond` 里）
Rime 交出上屏文字时，如果翻译模式开着，**而且**上一次的状态是在组字或缓冲区不空，就把文字追加进缓冲区、不上屏。按键、鼠标选候选、`CommitComposition` 这几条路径都会被覆盖到。否则（缓冲区空、Rime 也没在组字，比如直接打标点）保持原版行为。

### 3.4 按键规则
三种状态：
- **A**：Rime 在组字。所有键照常交给 Rime，它上屏的文字按 3.3 进缓冲区。
- **B**：Rime 空闲，缓冲区不空。按下面的顺序处理，命中就停：
  1. 我们自己的键：Enter 上屏选中项（还没翻好就记下，翻好再上屏）、Shift+Enter 上屏原文、Esc 清空、Backspace 删最后一个字、Tab / Shift+Tab 切换选中项、`Control+l` 换目标语言、鼠标点选后的 `Select` 键。
  2. 纯修饰键交给 Rime，不吃（否则 Rime 收不到 Shift 松开，没法切中英文）；带 Ctrl / Alt / Win 的组合键交给 Rime，Rime 不处理的就吃掉。
  3. 其它键先交给 Rime（开始组字，或者标点进缓冲区）；Rime 不处理、而且是可打印字符（英文模式的字母、数字、空格、小键盘）的，追加进缓冲区并吃掉，不能漏进程序；剩下的（方向键、F 键等）吃掉。
- **C**：缓冲区空、Rime 空闲。完全保持原版行为。

### 3.5 鼠标
显示我们自己的菜单时：点击（`SelectCandidateOnCurrentPage` 加随后 DLL 发来的 `VK_SELECT` 键）等同于选中后按 Enter；悬停改选中项；翻页忽略。显示 Rime 的候选时照常交给 Rime。

### 3.6 界面（「伪组字」，不改 DLL 的绘制）
缓冲区不空时，回复里强制 `status.composing=1`：
- Rime 在组字：preedit 是「缓冲区 + Rime 的拼音」，候选用 Rime 的，提示栏显示当前译文。
- Rime 空闲：preedit 是缓冲区，候选是 [正式, 口语, 原文]（comment 是回译），提示栏显示目标语言和状态。

### 3.7 后台翻译
一个工作线程，每个会话一个「最新请求」槽位，新文字直接覆盖旧的；防抖 250ms；POST 给 agent；只有 `seq` 仍然是最新的结果才保存。管道线程只调 `Submit` / `GetResult`，**绝不在管道线程里做网络请求或长时间等待**：前端是同步等回复的，卡住就是卡住用户正在打字的程序。HTTP 用 WinHTTP，只连 127.0.0.1，并且用 `WINHTTP_ACCESS_TYPE_NO_PROXY`，否则会走系统代理。

### 3.8 自动刷新（TSF 前端）
服务端没法主动推送：TSF 前端只在 edit session 里读回复、上屏、更新候选窗。所以：
- 翻译还没到时，回复里带 `config.translate_pending=1`（旧前端会忽略不认识的 config 键）。
- 前端看到后起一个 120ms 的线程定时器，每次请求一个异步 edit session，在里面发新的 IPC 命令 `WEASEL_IPC_REFRESH`，像处理按键一样应用回复：翻好了就更新候选，或者把之前按的 Enter 上屏。
- **管道客户端只有一个接收缓冲区**，任何请求都会覆盖它。按键的 edit session 如果是异步执行的，在它读回复之前插进一次刷新，按键的上屏文字就丢了；所以按键回复没读之前，刷新会跳过这一轮。
- 密码框：文档焦点变化时读 `GUID_PROP_INPUTSCOPE`，是密码类（`IS_PASSWORD`、PIN 等）就在下一次按键之前发 `WEASEL_IPC_SET_PASSWORD_FIELD`，服务端在这里暂停翻译（不拦截、不显示、不发请求）。

## 4. TranslatorAgent

- 单实例托盘程序。本地 HTTP 服务用 ASP.NET Core minimal API（Kestrel），**只监听 127.0.0.1**，强制校验 `Host` 头（防 DNS Rebinding）、拒绝浏览器跨源头（`Origin` / `Sec-Fetch-Site`），并要求携带每次启动随机生成的 `X-Translator-Token`（写入仅当前用户可读的 `%APPDATA%\TranslatorAgent\auth.token`）。
- 模型接口是 OpenAI 兼容格式：`base_url`、`model` 可配置；key 从环境变量读（`api_key_env` 指定变量名），不写进文件；`extra_body` 原样合并进请求体（比如 DeepSeek 的 `{"thinking":{"type":"disabled"}}`、Ollama 的 `keep_alive`）。
- 接口：
  - `POST /translate` `{text, target_lang?, app?, history?[]}` → `{formal, casual, back_formal, back_casual, target_lang, target_name, style, cached, elapsed_ms, error?, warning?}`。出错也返回 200，带 `error`。
  - `POST /lang/cycle` `{app}` → `{target_lang, name}`，记进 `state.json`。
  - `POST /style` `{app, style}`：用户主动选的风格，记成这个程序的默认。
  - `GET /health`。
- **回译单独调用一次**，而且看不到中文原文：这样回译反映的是译文**实际**说了什么，能暴露误译。放在同一次调用里时，小模型常常直接照抄原文。
- 要求模型输出严格的 JSON（`response_format` 可选 `json_schema` / `json_object` / `none`），解析失败重试一次。LRU 缓存的 key 包括原文、目标语言、模型和提示词内容的哈希。
- 模型服务返回 HTTP 错误时，完整内容写日志，界面只显示一句话（「API key 无效」「余额不足」「请求太频繁」……）。
- 开机自启用当前用户的「登录时运行」计划任务（不用管理员权限）。实测 HKCU 的 Run 注册表项会在开机时被 Explorer 跳过，而且没有任何日志。

## 5. 游戏模式

- 游戏进程里不出现我们的任何模块：游戏**启动时**当前输入法要是英文键盘（「允许每个应用窗口使用不同的输入法」）。
- 全局热键只用 `RegisterHotKey`。**不用** `SetWindowsHookEx`、DLL 注入，不对游戏 `OpenProcess`，不读写游戏内存。
- 流程：在游戏里打开聊天框 → 热键 → 在游戏窗口所在显示器底部弹出置顶小窗 → 用普通输入法打中文（小窗里翻译模式是关的）→ 下方实时显示译文和回译 → Enter：隐藏小窗、切回游戏、等前台确认、发送。
- 发送方式：`unicode`（`SendInput` + `KEYEVENTF_UNICODE`，每个字间隔默认 30ms，太快时有的输入框会乱码）或 `paste`（备份剪贴板 → Ctrl+V → 恢复）。
- 游戏以管理员身份运行时，UIPI 会让普通权限的 `SendInput` 静默失败；agent 用向游戏窗口 `PostMessage` 一条注册消息的办法探测，失败时提示用管理员身份运行。

### 5.1 聊天翻译叠加层
- 框选：在游戏里按热键，截一张静态截图铺满全屏，拖一个矩形。区域按 exe 保存，坐标相对游戏窗口客户区，窗口挪动后仍然有效。
- 采集循环（后台线程，默认 800ms）：只在前台是有区域的游戏时工作；`BitBlt` 截区域、放大，交给 Windows 自带的 OCR。
- **不用 OCR 自己分的行**：对齐整齐的聊天会被当成表格按列返回，改为按单词坐标重新拼行。
- 找新行：一行要连续两帧都出现才算（第一帧经常截到残缺的字）；和最近几帧按出现次数对比，所以别人重复发同一句也会再显示，旧行往上滚不会重复翻译；短行必须完全一致，数字不同一定算不同的行；长行允许 OCR 噪声。
- 叠加层：`WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST`，`UpdateLayeredWindow` 画半透明底；紧贴聊天区域但绝不和它重叠（否则 OCR 会读到自己的译文）。

## 6. 安全和隐私
- API key 只在用户环境变量里。
- 本地 HTTP 服务仅监听 127.0.0.1，校验 `Host`/`Origin` 头并要求当前用户专属 `auth.token` 认证；`target_lang` 仅接受 `config.json` 中已配置的语言白名单；命名管道收紧至当前用户 SID 与 AppContainer 读写权限，并按客户端 PID 绑定会话归属。
- 打的中文和 OCR 到的聊天会发给配置的模型服务；可以换成本地模型。
- 密码框里暂停翻译（3.8），切入密码框或中止组字时清空翻译缓冲区。
- 安装目录不在 Program Files 时，用 `tools/secure-install-dir.ps1` 收紧成只有管理员可写（ACL 备份保存在仅管理员可写的 `%ProgramData%\TranslateIME`）；TSF 前端在管理员权限宿主进程中不会自动提权拉起服务端。
- 日志默认只记长度和耗时（解析失败时也不会打印原文或译文片段）；游戏粘贴模式写入剪贴板时附加 Windows 剪贴板历史排除标记。

## 7. 开发工具
- `tools/ime-selftest`：像 TSF 前端一样通过管道给服务端发按键（按下 + 松开、组合键、鼠标选择、刷新、密码框），打印回复里的上屏、preedit、候选和提示。服务端的翻译逻辑都可以不用键盘测。
- `tools/rebrand-weasel.ps1`：改名脚本，可以重复运行。
- `tools/build-weasel.bat`：VS 2026 + v143 下的构建（Boost 的 b2 不认识 VS 2026，要手写 msvc-14.3 的配置）。
- 代码风格沿用小狼毫的 clang-format（上游 CI 用 18）。只格式化自己改过的行，避免不同版本的 clang-format 改动上游代码。
