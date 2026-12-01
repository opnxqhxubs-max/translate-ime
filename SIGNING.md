# 代码签名调研（2026-11-28）

## 1. 先回答：这个 DLL 需不需要签名？

**自己用的话，不签名也能用。**

- 微软当前的 [IME 要求文档](https://learn.microsoft.com/en-us/windows/apps/develop/input/input-method-editor-requirements)（2026-10-02 更新）**没有**写签名要求。它只说基于 IMM32 的输入法会被系统拦截；TSF 输入法加载后，要受宿主程序 AppContainer 的限制。
- Windows 8 时代的[旧文档](https://learn.microsoft.com/en-us/windows/win32/w8cookbook/third-party-input-method-editors)曾要求第三方输入法「必须数字签名」，否则在商店应用里会被拦截。新文档已经不再这样写，但未签名的 DLL 在 UWP/商店应用（比如开始菜单搜索、设置）里能不能加载，还要在 M3 时实测。
- weasel 上游的 CI（`.github/workflows/ci.yml`）里没有签名步骤。
- 本机的 Smart App Control 是**关闭**的（`VerifiedAndReputablePolicyState = 0`），不会拦截未签名的 DLL。

**签名真正有用的场合：**

| 场景 | 未签名的后果 | 签名能不能解决 |
|---|---|---|
| 开着 Smart App Control 的电脑 | 未签名、没有信誉的 DLL 和 EXE 会被拦截 | 能。需要由受信任 CA 签发的证书 |
| 有反作弊的游戏 | TSF DLL 进入游戏进程后可能被拦截，甚至触发封号风险 | 不一定。很多反作弊只放行自己白名单里的模块；**游戏模式本来就不让 DLL 进游戏** |
| 只允许微软签名模块的进程 | 加载不了 | 不能。第三方证书一样加载不了 |
| 发给别人下载安装 | SmartScreen 警告，杀毒软件误报的概率更高 | 能减少误报。SmartScreen 信誉要靠下载量慢慢积累，签名不能立刻消除警告 |

## 2. 开源项目的签名渠道

### A. SignPath Foundation（免费）
- 条款：<https://signpath.org/terms.html>（有项目反映这页标着 draft，申请前要再确认一次）
- **证书签发给 SignPath Foundation**，签名里显示的发布者是「SignPath Foundation」，不是你本人。
- 要求：
  - 采用 OSI 认可的许可证（GPL-3.0 可以），不能包含任何闭源组件；
  - 负责签名的团队，必须就是开发维护这个项目、拥有代码仓库的团队；
  - 所有成员在 SignPath 和代码仓库上都要开启两步验证（MFA）；
  - 项目主页要公开一份代码签名政策（code signing policy）；
  - 二进制必须在 CI 上从源码可验证地构建（GitHub Actions 加 SignPath 集成），每次签名请求都要人工审批；
  - **fork 项目要审查上游的代码变更**，签署上游代码有额外限制。
- 需要提交申请并通过审核，不保证能批下来。实际上要求项目是公开的、有发布版本和文档、在持续开发。
- **和我们的冲突**：规格里写的是「仅自用」；而且这是 weasel 的 fork，大部分代码来自上游。要申请就得改成公开项目：GitHub 公开仓库、出发布版、写签名政策、在 CI 上构建（上游的 `ci.yml` 可以直接沿用）。

### B. Certum Open Source Code Signing（付费，个人可以申请）
- 商品页：<https://shop.certum.eu/open-source-code-signing-on-simplysign.html>
- 证书里写的是**你本人的姓名**，前面带「Open Source Developer」字样。这个名字会公开显示在每个签名里，有隐私上的代价。
- 身份验证方式：视频验证、公证、eID 等。
- 价格：商城里有一项标价 €69（含税），另有一项「set」€359；哪个对应云端 SimplySign 版本，页面上没写清楚，买之前要确认。
- 从 2026-02-27 起，单张代码签名证书最长有效期是 459 天，必须每年续期。
- 私钥保存在 SimplySign 云端或者硬件令牌里，不能导出 PFX，所以在 CI 里签名会比较麻烦。

### C. Azure Artifact Signing（原 Trusted Signing，按月收费）
- 定价页：<https://azure.microsoft.com/pricing/details/artifact-signing/>
- 这次没查到个人开发者支持哪些国家。以前个人验证只开放给美国和加拿大，中国个人大概率用不了。**未核实**。

### D. 自签名证书（免费，只在自己的电脑上受信任）
- 用 `New-SelfSignedCertificate -Type CodeSigningCert` 生成证书，导入到本机的「受信任的根证书颁发机构」和「受信任的发布者」，再在构建脚本里调用 `signtool sign`（本机已有：`C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64\signtool.exe`）。
- 只有导入了这张证书的电脑才认这个签名，别人的电脑不认。Smart App Control 认不认本机自签的根证书，不确定，要实测。
- 注意：把自签名的根证书导入受信任根，相当于给自己的电脑开了一个信任口子。私钥要设成不可导出，并妥善保管。

## 3. 建议

1. **现在（自用阶段）**：不签名，或者用 D 方案自签名。本机的 Smart App Control 是关着的，不签名也不影响使用。
2. **如果以后想公开发布给别人用**：首选 **A：SignPath Foundation**，免费，而且不暴露个人姓名。前提是先把项目公开：GitHub 公开仓库、GPL-3.0、在 CI 上构建（沿用上游的 `ci.yml`）、写签名政策、出几个发布版，然后再提交申请。
3. **SignPath 不批的话**，退而求其次用 **B：Certum 开源证书**。要付费，每年续期，而且签名里会公开你的姓名。
4. 不管选哪种，游戏模式都会保证 DLL 不进入游戏进程，所以签名和反作弊之间没有直接关系。
