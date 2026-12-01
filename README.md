# translate-ime（翻译输入法）：打中文，上屏译文

基于 [小狼毫（Weasel）](https://github.com/rime/weasel) / [Rime](https://rime.im/) 改的 Windows 输入法：用拼音打中文，按回车上屏的是**译文**（英文、日文、韩文……），候选里同时给出「正式 / 口语 / 原文」和回译，中文原文也一键可发。

另外带一个**游戏模式**：游戏里不加载任何输入法模块，靠独立小窗输入；还能把游戏聊天框里别人说的话 OCR 下来翻译成中文，叠加显示在旁边。

翻译由本机常驻的 **TranslatorAgent** 调用大模型完成：任何 OpenAI 兼容接口都可以，默认配置是本地 Ollama，也写好了 DeepSeek 的用法。

> **随缘维护**：这是个人项目，作者自己用得上就会修，有空才更新；issue 和 PR 都欢迎，但不保证回复和合并的时间。需要稳定支持的话，可以 fork 后自己维护。
>
> 平台：Windows 10 / 11 x64。和正版小狼毫用的是不同的注册 ID、注册表位置和管道名，两者可以同时安装。

设计说明见 [docs/DESIGN.md](docs/DESIGN.md)；代码签名的考虑见 [SIGNING.md](SIGNING.md)。

---

## 组成

| 部分 | 位置 | 作用 |
|---|---|---|
| 输入法 | `weasel\`：小狼毫的 fork，单独的仓库 [translate-ime-weasel](https://github.com/opnxqhxubs-max/translate-ime-weasel)（`translate-ime` 分支） | 服务端（`RimeWithWeasel`）的翻译缓冲区和「正式 / 口语 / 原文」菜单，TSF 前端（`WeaselTSF`）的自动刷新和密码框检测，以及改名 |
| TranslatorAgent | `agent\`（C# / .NET 10，托盘程序） | 本地翻译服务 `127.0.0.1:18765`、游戏输入小窗、聊天翻译叠加层 |
| Rime 配置 | `rime-config\` | 翻译模式开关、快捷键、方案列表、外观、图标 |
| 工具 | `tools\` | 构建、安装雾凇拼音、替换服务端 / DLL、改名脚本、自测 |

## 安装

### 1. TranslatorAgent

1. API key 只放在**用户环境变量**里，不写进任何文件。以 DeepSeek 为例：
   ```powershell
   [Environment]::SetEnvironmentVariable('DEEPSEEK_API_KEY', '你的 key', 'User')
   ```
   用本地 Ollama 就不需要 key。
2. 编译并运行（需要 .NET 10 SDK）：
   ```powershell
   dotnet build agent\TranslatorAgent.csproj -c Release
   ```
   程序在 `agent\bin\Release\net10.0-windows10.0.19041.0\TranslatorAgent.exe`。第一次运行会在 `%APPDATA%\TranslatorAgent\` 生成 `config.json` 和提示词文件。
3. 在 `config.json` 的 `llm` 里填模型（文件里的注释有 DeepSeek 的写法），然后在托盘菜单点「重新加载配置」。
4. 托盘菜单勾上「开机自动启动」（会建一个当前用户的「登录时运行」计划任务 `TranslatorAgent`，不用管理员权限）。输入法要靠它翻译，游戏热键也是它注册的。它没在运行时，输入法会提示「连不上翻译服务」，Ctrl+Alt+G / R / C 也没反应。

### 2. 输入法

1. 取输入法的源码（小狼毫 fork 的 `translate-ime` 分支）：
   ```powershell
   git clone -b translate-ime https://github.com/opnxqhxubs-max/translate-ime-weasel.git weasel
   ```
2. 构建。依赖和小狼毫一样（见 `weasel\INSTALL.md`）：MSVC v143 + ATL + MFC、Boost 1.84（`weasel\install_boost.bat`）、librime（`weasel\get-rime.ps1`）、NSIS。
   - Visual Studio 2022：直接用小狼毫自己的 `build.bat`，fork 的 GitHub Actions 就是这么构建的。
   - Visual Studio 2026（要加装 v143 14.44 工具集）：用 `tools\build-weasel.bat`。它绕开了 Boost 的 b2 不认识 VS 2026 的问题，打包用 `weasel\deps\nsis-3.11` 里的便携版 NSIS 3.11（3.08 缺 `AtLeastWin11`）：
     ```powershell
     tools\build-weasel.bat boost weasel installer
     ```
     第一次要带 `boost`，之后只要 `weasel`。

   安装包生成在 `weasel\output\archives\translate-ime-*-installer.exe`。
3. 运行安装包，选简体。用户目录默认是 `%APPDATA%\TranslateIME`，安装时可以改。
4. 装雾凇拼音（[rime-ice](https://github.com/iDvel/rime-ice)，词库比自带的朙月拼音好得多）。脚本会把 `rime-config\` 里的定制和图标一起复制到用户目录，再重新部署：
   ```powershell
   git clone --depth 1 https://github.com/iDvel/rime-ice.git third_party\rime-ice
   tools\install-rime-ice.ps1
   ```
   更新词库：`git -C third_party\rime-ice pull`，然后再运行一次 `install-rime-ice.ps1`。朙月拼音·简化字留着备用，按 F4 或 Ctrl+` 切换。
5. （装在 Program Files 以外时建议做）`tools\secure-install-dir.ps1`：把安装目录改成只有管理员能写（会弹 UAC，`-Restore` 还原）。装在 D:\ 这类目录时，默认继承的权限允许任何普通程序修改里面的文件；`WeaselSetup` / `WeaselDeployer` 往往以管理员身份运行，收紧目录权限可以防止文件被篡改。

改了代码以后不用重装：
- 只改了服务端：`tools\build-weasel.bat weasel`，然后 `tools\replace-server.ps1`。
- 改了 DLL（`WeaselTSF`）：编译后运行 `tools\replace-dll.ps1`（会弹 UAC），替换系统目录里的 `translateime.dll`。已经打开的程序要重启才会用上新 DLL。
- 换回替换前的版本：`replace-server.ps1 -Restore`、`replace-dll.ps1 -Restore`。
- 合并了上游小狼毫的新版本以后，运行 `tools\rebrand-weasel.ps1`，把产品身份重新改过来。

## 使用

### 普通程序里（输入法模式）

| 按键 | 作用 |
|---|---|
| **Ctrl+Shift+6** | 打开 / 关闭翻译模式（每个程序单独记，重新打开程序时是关的） |
| 打拼音，空格选字 | 选好的中文先攒在候选窗里，同时在后台翻译 |
| **Enter** | 上屏高亮的那一项（默认是这个程序上次选的风格）。没翻好就按的话，翻好后自动上屏 |
| **Tab / Shift+Tab** | 在 正式 / 口语 / 原文 之间切换。手动选过的风格会记成这个程序的默认 |
| **Shift+Enter** | 上屏中文原文 |
| **Esc** | 放弃这句 |
| **Backspace** | 删掉最后一个字 |
| **Ctrl+L** | 换目标语言（英 → 日 → 韩 → …，每个程序单独记） |
| 鼠标点候选 | 直接上屏那一项 |

候选窗里每条译文后面的小字是**回译**：把译文直译回中文，不看原文，用来发现误译。

### 游戏里（游戏模式）

| 热键（全局） | 作用 |
|---|---|
| **Ctrl+Alt+G** | 先在游戏里打开聊天框，再按它：弹出输入小窗，打中文，Enter 把译文打进游戏 |
| **Ctrl+Alt+R** | 框选游戏的聊天区域（按游戏 exe 保存） |
| **Ctrl+Alt+C** | 打开 / 关闭聊天翻译叠加层 |

小窗里：Tab 切换 正式 / 口语 / 原文，Shift+Enter 发原文，Ctrl+Alt+L 换语言，Esc 取消。

## 游戏设置

- **默认输入法设成英文（美国）键盘**，并勾选「允许我为每个应用窗口使用不同的输入法」（设置 → 时间和语言 → 输入 → 高级键盘设置）。游戏**启动时**用的必须是英文输入法，这样输入法 DLL 根本不会进游戏进程。
- 游戏用**无边框窗口**或窗口模式。独占全屏时小窗和叠加层显示不出来。
- 游戏以管理员身份运行时，普通权限的 agent 发不了按键（UIPI）。agent 检测到会提示，这时用管理员身份运行 agent。
- **反作弊风险**：游戏模式不注入、不挂钩子、不 `OpenProcess`、不读写游戏内存；按键用 `SendInput`，聊天截屏用 `BitBlt`（和 OBS、Discord 同类）。但少数严格的反作弊对「盖在游戏上的透明置顶窗口」和模拟按键比较敏感，这一点没法保证。请先在没有反作弊的模式里试，风险自负。

## 配置

- `%APPDATA%\TranslatorAgent\config.json`：模型、语言列表、默认风格、按程序的设置、游戏和聊天翻译的选项。只由人来改，程序从不覆盖。改完在托盘菜单点「重新加载配置」。
- `%APPDATA%\TranslatorAgent\prompt.md`、`back_prompt.md`、`incoming_prompt.md`：翻译、回译、聊天来信的提示词。
- `%APPDATA%\TranslatorAgent\state.json`：程序自己写，记录每个程序的目标语言、上次选的风格、聊天区域。
- `%APPDATA%\TranslatorAgent\auth.token`：TranslatorAgent 每次启动时生成的本机随机认证令牌（ACL 仅允许当前用户访问），供 `TranslateIMEServer.exe` 调用本地 HTTP 接口时校验。
- 输入法这边的可选项，写在用户目录的 `weasel.custom.yaml` 里：
  ```yaml
  patch:
    translate/port: 18765          # agent 的端口
    translate/timeout_ms: 10000    # 等 agent 多久
    translate/debounce_ms: 250     # 停止打字多久后才发翻译请求
    translate/lang_cycle_key: Control+l
    # translate/token_file: ...    # 便携模式下可指定 auth.token 路径（默认 %APPDATA%\TranslatorAgent\auth.token）
  ```
  不要用带 Alt 的组合键：Alt 按住时 TSF 不把按键交给输入法。

## 外观

候选窗是「浅色简洁」风格：白底、细灰边、圆角、轻阴影，选中项蓝底白字，标签和回译是浅灰小字。全部写在 `rime-config\weasel.custom.yaml`（`style/*` 和 `preset_color_schemes/translate_light`）里，改完复制到用户目录、重新部署就行，不用编译。

任务栏输入法图标和按 Shift 切中英文时的提示，用的是 `rime-config\icons\ti-zh.ico`（蓝底「中」）和 `ti-en.ico`（灰底「英」），由 `tools\make-icons.ps1` 生成。Win+空格弹出的输入法列表和任务栏上的系统输入指示器是 Windows 自己画的，改不了。

## 隐私

- 打的中文会发给 `config.json` 里配置的模型服务。不想外发就用本地 Ollama。
- 密码框里不翻译。很多密码框本来就会禁用输入法；没禁用的，输入法会读 InputScope 判断是不是密码框。
- 日志默认只记长度和耗时。托盘菜单「日志里记录原文和译文」只在本次运行有效，长期打开要改 `config.json` 的 `log_text`。
- 聊天翻译开着时，框选区域里的文字会经过 OCR 发给模型；不用的时候把它关掉（Ctrl+Alt+C）。

## 已知限制

- 句子开头在英文模式下直接打的英文会直接进输入框；先打了中文，后面的英文和数字才会一起进入翻译。
- 拼音还没选字时按 Enter，Rime 会把拼音字母原样交出来，这些字母也会进翻译。
- 缓冲区里不能移动光标（方向键无效），只能 Backspace 从末尾删。
- 目标语言和风格按程序（exe）记，不区分同一个程序里的不同聊天窗口。
- 安装包和 DLL 暂时没有代码签名，可能被杀毒软件或 SmartScreen 拦截。

## 排错

- 输入法没反应：看任务栏输入法是不是「翻译输入法」，Win+空格切换。
- 一直「翻译中…」或「连不上翻译服务」：看托盘里 TranslatorAgent 有没有在运行，再看 `%APPDATA%\TranslatorAgent\agent.log`。
- 「API key 无效」「余额不足」：按提示检查环境变量和模型平台。
- Rime 自己的日志：`%TEMP%\rime.translateime\`。
- `tools\ime-selftest` 能像输入法前端一样通过管道给服务端发按键、打印回复，不用键盘就能测服务端（`build.bat` 编译）：
  ```powershell
  tools\ime-selftest\ime-selftest.exe key:Control+Shift+asciicircum type:nihao key:space poll:6000 key:Return
  ```
  用 Ctrl+L 测试后，记得删掉 `state.json` 里 `ime-selftest.exe` 的记录。

## 许可

GPL-3.0，见 [LICENSE](LICENSE)。

- 输入法部分是 [rime/weasel](https://github.com/rime/weasel)（GPL-3.0）的 fork；Rime 引擎 [librime](https://github.com/rime/librime) 是 BSD-3-Clause。
- 雾凇拼音（[iDvel/rime-ice](https://github.com/iDvel/rime-ice)，GPL-3.0）不随本项目分发，安装时由你自己 `git clone`。
