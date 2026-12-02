# translate-ime（翻译输入法）：打中文，上屏译文

基于 [小狼毫（Weasel）](https://github.com/rime/weasel) / [Rime](https://rime.im/) 改造的 Windows 翻译输入法：用拼音打中文，按回车上屏的就是**译文**（英文、日文、韩文……），候选窗里同时提供「正式 / 口语 / 原文」和中文回译，中文原文也能一键直发。

内置**游戏模式**：游戏进程内不加载任何输入法 DLL，通过独立小窗打字发送译文，并支持把游戏聊天框里别人说的话 OCR 识别后翻译成中文叠加显示在旁边。

> **系统要求**：Windows 10 / 11（64 位）。本输入法与正版小狼毫使用完全独立的注册 ID、注册表、管道名、服务端进程与用户目录，**可以和正版小狼毫同时安装、互不干扰**。
>
> **免责与维护说明**：个人开源项目（GPL-3.0），随缘维护，欢迎 Issue / PR。设计说明见 [docs/DESIGN.md](docs/DESIGN.md)；代码签名说明见 [SIGNING.md](SIGNING.md) 与文末 [Code signing policy](#code-signing-policy)。

---

## 3 分钟极速上手（安装包版，免编译）

普通用户**不需要安装 Visual Studio、Git 或 .NET 运行时**，按下面 3 步即可用起来：

### 第 1 步：下载并安装两个包

| 组件 | 下载地址 | 说明 |
| --- | --- | --- |
| **① 翻译输入法安装包** | [下载 `translate-ime-*-installer.exe`](https://github.com/opnxqhxubs-max/translate-ime-weasel/releases/latest) | 输入法本体，双击一路下一步安装 |
| **② TranslatorAgent 独立包** | [下载 `TranslatorAgent-*-win-x64.zip`](https://github.com/opnxqhxubs-max/translate-ime/releases/latest) | 本地翻译服务与游戏小窗（已内置 .NET 运行时） |

1. **安装输入法**：双击 `translate-ime-*-installer.exe`，安装选项保持默认（简体中文、用户文件夹默认 `%APPDATA%\TranslateIME`）即可。
2. **解压 TranslatorAgent**：把 `TranslatorAgent-*-win-x64.zip` 解压到一个固定目录（例如 `D:\Tools\TranslatorAgent`，不要放临时文件夹）。
3. **应用输入法配置**：双击解压目录里的 **`apply-ime-config.bat`**，等待提示「完成！」（自动写入 `Ctrl+Shift+6` 翻译模式开关、浅色候选窗主题和图标，并重新部署输入法）。
4. **启动托盘程序**：双击 **`TranslatorAgent.exe`**，在系统托盘右键图标勾上 **「开机自动启动」**。

> **首次运行提示（Windows SmartScreen）**：项目正在申请开源代码签名，当前版本尚未签名。首次运行如出现「Windows 已保护你的电脑」弹窗，可先对照 Release 附件中的 `SHA256SUMS.txt` 校验文件哈希，确认无误后点击 **「更多信息」→「仍要运行」**。

---

### 第 2 步：选一个翻译模型（2 选 1）

翻译由本机的 `TranslatorAgent.exe` 调用大模型完成，支持任意 OpenAI 兼容接口：

#### 方案 A：使用 DeepSeek（推荐，云端、无需显卡、速度快）

1. 在 PowerShell 中运行下面这行命令保存 API Key（仅存在当前用户的 Windows 环境变量里，**不会写入配置文件**）：
   ```powershell
   [Environment]::SetEnvironmentVariable('DEEPSEEK_API_KEY', '把这里换成你的DeepSeek_API_Key', 'User')
   ```
2. **退出并重新启动** `TranslatorAgent.exe`（使它读取新的环境变量）。
3. 右键系统托盘图标 → **「打开配置目录」**，用记事本打开 `config.json`，将 `llm` 这一段改为：
   ```json
   "llm": {
     "base_url": "https://api.deepseek.com/v1",
     "model": "deepseek-chat",
     "api_key_env": "DEEPSEEK_API_KEY",
     "response_format": "json_object",
     "extra_body": { "thinking": { "type": "disabled" } }
   }
   ```
4. 保存文件，再右键托盘图标 → **「重新加载配置」**。

#### 方案 B：使用本地 Ollama（完全离线免费，无需 API Key）

1. 安装 [Ollama](https://ollama.com/) 后，在终端拉取默认配置里的模型（或拉取你喜欢的其它模型，再改 `config.json` 的 `llm.model`）：
   ```powershell
   ollama pull qwen3:4b-instruct-2507-q4_K_M
   ```
2. `config.json` 默认地址就是本机 `http://127.0.0.1:11434/v1` + `qwen3:4b-instruct-2507-q4_K_M`，拉完即可直接使用。

---

### 第 3 步：开始打字翻译！

1. 按 **`Win + 空格`** 切换到 **「翻译输入法」**。
2. 按 **`Ctrl + Shift + 6`** 开启翻译模式（状态栏提示「翻译」）。
3. 正常打中文拼音、按空格选字，候选窗会实时翻译出 **「正式 / 口语 / 原文」** 与中文回译。
4. 按 **`Enter`** 把译文直接上屏！

---

## 常用快捷键速查

### 普通程序（输入法模式）

| 按键 | 作用 |
| --- | --- |
| **Ctrl + Shift + 6** | 开启 / 关闭翻译模式（按程序记住，重新打开程序默认关闭） |
| 打拼音，**空格**选字 | 选好的中文暂存在候选窗中，后台自动翻译 |
| **Enter** | 上屏高亮项（译文还没返回时先按，返回后自动上屏） |
| **Tab / Shift + Tab** | 在「正式 / 口语 / 原文」之间切换（自动记为该程序默认风格） |
| **Shift + Enter** | 直接上屏中文原文 |
| **Ctrl + L** | 切换目标语言（英 → 日 → 韩 → …，按程序记住） |
| **Backspace / Esc** | 删掉最后一个字 / 放弃整句 |
| 鼠标点击候选 | 直接上屏点击的那一项 |

> 候选窗里每条译文后的灰色小字是**回译**（把译文直译回中文，且不看原文），一眼就能发现有没有翻偏。

### 游戏里（游戏模式）

| 全局热键 | 作用 |
| --- | --- |
| **Ctrl + Alt + G** | 先在游戏里打开聊天框，再按此键弹出独立小窗打中文，`Enter` 发送译文进游戏 |
| **Ctrl + Alt + R** | 框选游戏聊天区域（按游戏进程自动保存） |
| **Ctrl + Alt + C** | 开启 / 关闭聊天翻译叠加层（OCR 识别别人说的话并翻成中文） |

小窗内快捷键：`Tab` 切风格、`Shift+Enter` 发原文、`Ctrl+Alt+L` 换语言、`Esc` 取消。

#### 游戏模式推荐设置
- 将 Windows **默认输入法设为英文（美国）键盘**，并在「设置 → 时间和语言 → 输入 → 高级键盘设置」勾选 **「允许我为每个应用窗口使用不同的输入法」**，确保游戏启动时处于英文输入法（输入法 DLL 不会进入游戏进程）。
- 游戏使用**无边框窗口**或**窗口模式**（独占全屏无法显示置顶小窗与叠加层）。
- 若游戏以管理员身份运行，普通权限的 `TranslatorAgent` 无法向其发送按键（UIPI 限制），按托盘提示以管理员身份运行 `TranslatorAgent` 即可。
- **反作弊说明**：游戏模式不做 DLL 注入、不挂全局钩子、不 `OpenProcess`、不读写游戏内存；仅使用标准 `SendInput` 与 `BitBlt` 截屏。极少数严格反作弊对透明置顶窗或模拟按键敏感，建议先在非排位/无反作弊模式测试。

---

## 可选进阶：安装雾凇拼音（词库更好）

自带的「朙月拼音·简化字」可直接用，如果你想要更现代的中文词库，可以安装 [雾凇拼音（rime-ice）](https://github.com/iDvel/rime-ice)（需已安装 Git）：

```powershell
# 在本仓库目录或解压目录中运行
git clone --depth 1 https://github.com/iDvel/rime-ice.git third_party\rime-ice
powershell -NoProfile -ExecutionPolicy Bypass -File tools\install-rime-ice.ps1
```

更新词库：`git -C third_party\rime-ice pull` 后再运行一次 `install-rime-ice.ps1`。按 `F4` 或 `` Ctrl+` `` 可随时在雾凇拼音和朙月拼音之间切换。

---

## 配置文件说明

- `%APPDATA%\TranslatorAgent\config.json`：模型、语言列表、默认风格、按程序配置、游戏与聊天翻译选项（程序永不覆盖，改完在托盘点「重新加载配置」）。
- `%APPDATA%\TranslatorAgent\prompt.md`、`back_prompt.md`、`incoming_prompt.md`：翻译、回译、聊天来信提示词。
- `%APPDATA%\TranslatorAgent\state.json`：自动记录每个程序的目标语言、风格和游戏聊天区域。
- `%APPDATA%\TranslatorAgent\auth.token`：每次启动随机生成的本地 HTTP 认证令牌（ACL 仅限当前用户访问），供 `TranslateIMEServer.exe` 鉴权。
- 便携模式：在 `TranslatorAgent.exe` 同目录新建一个名为 `portable` 的空文件，所有配置与状态将保存在程序目录下的 `data\` 中。
- 输入法侧可选项（用户目录 `weasel.custom.yaml`）：
  ```yaml
  patch:
    translate/port: 18765          # TranslatorAgent 端口
    translate/timeout_ms: 10000    # 等待翻译超时（毫秒）
    translate/debounce_ms: 250     # 停顿多久触发翻译（毫秒）
    translate/lang_cycle_key: Control+l
    # translate/token_file: ...    # 便携模式可指定 auth.token 路径
  ```

---

## 卸载方法

1. **卸载 TranslatorAgent**：
   - 在托盘右键取消勾选「开机自动启动」（如曾开启，会移除计划任务 `TranslatorAgent`），点「退出」。
   - 删除解压出来的 `TranslatorAgent` 目录。
   - （可选）删除配置与日志目录 `%APPDATA%\TranslatorAgent`。
2. **卸载翻译输入法**：
   - 在 Windows「设置 → 应用 → 已安装的应用」找到 **「翻译输入法」** 并卸载（或开始菜单点击「卸载翻译输入法」），按提示重启完成清理。
   - （可选）删除输入法用户目录 `%APPDATA%\TranslateIME` 与日志目录 `%TEMP%\rime.translateime`。

---

## 隐私与安全

- API Key 仅从用户环境变量读取，不落盘到任何配置文件。
- 本地 HTTP 服务仅监听 `127.0.0.1`，校验 `Host` / `Origin` 头并要求当前用户独占权限的 `auth.token` 认证；命名管道收紧为当前用户 SID 与 AppContainer 权限并绑定客户端 PID。
- 密码框中自动暂停翻译，且在切换进密码框或中止组字时立即清空翻译缓冲。
- 日志默认只记录长度和耗时，不打印原文或译文（仅当用户手动开启「日志里记录原文和译文」或配置 `log_text: true` 时记录）。
- 聊天翻译开启时，框选区域 OCR 识别到的文字会发送至你配置的模型接口；不用时按 `Ctrl+Alt+C` 关闭。

---

## 排错

- **输入法没反应 / 没出现翻译候选**：确认当前输入法为「翻译输入法」、已运行过 `apply-ime-config.bat` 并按 `Ctrl+Shift+6` 开启翻译模式。
- **提示「连不上翻译服务」**：检查托盘里 `TranslatorAgent.exe` 是否运行，查看 `%APPDATA%\TranslatorAgent\agent.log`。
- **提示「API key 无效 / 余额不足」**：核对环境变量名与 `config.json` 的 `api_key_env` 一致，并在设置环境变量后重启过 `TranslatorAgent.exe`。
- **输入法日志位置**：`%TEMP%\rime.translateime\`。

---

## 从源码构建（开发者）

<details>
<summary>展开查看源码结构、编译步骤与开发工具</summary>

### 仓库组成

| 部分 | 位置 | 作用 |
| --- | --- | --- |
| 输入法 | `weasel\`（独立仓库 [translate-ime-weasel](https://github.com/opnxqhxubs-max/translate-ime-weasel)，`translate-ime` 分支） | 服务端（`RimeWithWeasel`）翻译缓冲与候选菜单、TSF 前端自动刷新与密码框检测、改名隔离 |
| TranslatorAgent | `agent\`（C# / .NET 10） | 本地翻译服务 `127.0.0.1:18765`、游戏小窗、聊天 OCR 叠加层 |
| 单元测试 | `agent.tests\`（xUnit） | HTTP 鉴权、配置校验、JSON 解析与稳定性测试 |
| Rime 配置 | `rime-config\` | 翻译开关、快捷键、浅色主题、图标 |
| 工具脚本 | `tools\` | 构建、一键应用配置、安装雾凇拼音、热替换服务端/DLL、改名脚本、自测 |

### 构建 TranslatorAgent（需要 .NET 10 SDK）

```powershell
dotnet test agent.tests\TranslatorAgent.Tests.csproj -c Release
dotnet build agent\TranslatorAgent.csproj -c Release
```

### 构建翻译输入法安装包

```powershell
git clone -b translate-ime https://github.com/opnxqhxubs-max/translate-ime-weasel.git weasel
```

依赖与小狼毫一致（MSVC v143 + ATL + MFC、Boost 1.84、librime、NSIS 3.11）：
- **Visual Studio 2022**：使用 `weasel\build.bat`（与 GitHub Actions 一致）。
- **Visual Studio 2026（含 v143 工具集）**：
  ```powershell
  tools\build-weasel.bat boost weasel installer
  ```
- 如果安装目录在 `Program Files` 以外，建议运行 `tools\secure-install-dir.ps1` 收紧目录权限（`-Restore` 可还原）。
- 修改代码热更新：服务端用 `tools\replace-server.ps1`，TSF DLL 用 `tools\replace-dll.ps1`。
- 合并上游小狼毫新版本后，运行 `tools\rebrand-weasel.ps1` 重新应用身份隔离（脚本幂等，可重复运行）。
- 管道自测工具：`tools\ime-selftest\ime-selftest.exe key:Control+Shift+asciicircum type:nihao key:space poll:6000 key:Return`（测试完记得清理 `state.json` 中的 `ime-selftest.exe` 条目）。

</details>

---

## Code signing policy

> **Current status**: This project is applying for free open-source code signing through the **SignPath Foundation** program. Unsigned releases published prior to approval include `SHA256SUMS.txt` generated directly on GitHub Actions. Once approved and enabled, official releases of `TranslatorAgent` will display:
>
> *Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).*

- **Build provenance**: All official release binaries are built exclusively from this public source repository on GitHub-hosted runners via GitHub Actions (`.github/workflows/agent.yml` for `TranslatorAgent` and `.github/workflows/ci.yml` in `translate-ime-weasel` for the IME installer). No locally built binaries are uploaded for release signing.
- **Team roles and members**:
  - **Committers and reviewers**: [@opnxqhxubs-max](https://github.com/opnxqhxubs-max)
  - **Approvers**: [@opnxqhxubs-max](https://github.com/opnxqhxubs-max)
- **Privacy policy**:
  - This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.
  - When the user configures a remote OpenAI-compatible API endpoint (such as DeepSeek) in `%APPDATA%\TranslatorAgent\config.json`, typed text awaiting translation (and OCR text from the user-selected chat region when chat overlay is explicitly enabled) is sent solely to that user-configured endpoint. When configured with a local model server (such as Ollama on `127.0.0.1`, the default), no network data leaves the machine. No telemetry, analytics, or automatic update checks are performed.
- **Third-party / upstream components**:
  - The IME component in [translate-ime-weasel](https://github.com/opnxqhxubs-max/translate-ime-weasel) is a GPL-3.0 fork of [rime/weasel](https://github.com/rime/weasel) bundling [librime](https://github.com/rime/librime) (BSD-3-Clause), 7-Zip (LGPL), and curl (MIT/X).

---

## 许可

GPL-3.0，见 [LICENSE](LICENSE)。

- 输入法部分基于 [rime/weasel](https://github.com/rime/weasel)（GPL-3.0）；Rime 引擎 [librime](https://github.com/rime/librime) 为 BSD-3-Clause。
- 雾凇拼音（[iDvel/rime-ice](https://github.com/iDvel/rime-ice)，GPL-3.0）不随本项目分发，按需由用户自行安装。
