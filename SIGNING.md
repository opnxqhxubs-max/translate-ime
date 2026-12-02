# 代码签名说明与 SignPath Foundation 接入指南

## 1. 未签名能不能用？

**日常使用不签名也可以运行**，但在以下场景下有正规代码签名会好得多：

| 场景 | 未签名的后果 | 正规签名（如 SignPath Foundation） |
| --- | --- | --- |
| 发给他人下载安装 | Windows SmartScreen 弹蓝屏警告，杀软误报率偏高 | 大幅降低误报，并可逐步积累 SmartScreen 信誉 |
| 开启 Smart App Control 的电脑 | 未签名且无信誉的 EXE / DLL 会被直接拦截 | 可通过验证 |
| 有反作弊的游戏 | TSF DLL 进游戏可能被拦截 | **游戏模式本来就不让 DLL 进游戏**，与签名无关 |
| 仅允许微软签名模块的进程 | 无法加载 | 第三方证书同样无法加载 |

---

## 2. SignPath Foundation（免费开源代码签名）准备与申请步骤

SignPath Foundation 为符合条件的开源项目免费提供受信任代码签名证书（签发主体显示为 **SignPath Foundation**，不暴露开发者个人姓名）。

### 已完成的仓库准备工作
- 公开 GitHub 仓库（GPL-3.0，无闭源组件）：`opnxqhxubs-max/translate-ime` 与 `opnxqhxubs-max/translate-ime-weasel`。
- 在主页 [README.md](README.md#code-signing-policy) 及 Release 说明中添加了符合条款要求的 **Code signing policy**（含团队角色、隐私声明原句、卸载说明）。
- `agent/TranslatorAgent.csproj` 已设置规范一致的文件元数据（`Product=translate-ime`、`Version` / `FileVersion` / `AssemblyVersion` 与 Release tag 保持一致）。
- `.github/workflows/agent.yml` 已在 GitHub-hosted runner 上自动编译、执行全部单元测试、构建单文件 `TranslatorAgent.exe`，并单独上传 `TranslatorAgent-unsigned-<tag>` Artifact 供 SignPath 直接拉取签名。

### 关于 `translate-ime-weasel`（Weasel fork）的注意事项
SignPath Foundation 条款对 fork 上游项目的二进制签名有额外限制（要求上游项目本身发布已签名构建，而上游 `rime/weasel` 目前未签名）。因此：
1. **建议先以 100% 原创代码仓库 `opnxqhxubs-max/translate-ime`（`TranslatorAgent.exe`）作为申请主体**；
2. 在申请说明中如实注明输入法组件来自 `opnxqhxubs-max/translate-ime-weasel`（`rime/weasel` 的 GPL-3.0 fork），由 SignPath 审核决定是否一并纳入或先仅签 `TranslatorAgent.exe`。

### 开发者本人需要完成的申请步骤
1. 确认你的 GitHub 账号（`@opnxqhxubs-max`）已开启 **两步验证（2FA / MFA）**。
2. 在浏览器打开 <https://signpath.org/apply>（如果表单空白，请临时关闭当前页面的广告拦截或安全软件对 `js-eu1.hsforms.net` 的拦截）。
3. 填写项目信息（主页填 `https://github.com/opnxqhxubs-max/translate-ime`，许可证 `GPL-3.0`，CI 平台 `GitHub Actions`），完成 reCAPTCHA 验证并提交。
4. 等待 SignPath 团队邮件回复审核结果。

---

## 3. 审批通过后的 GitHub Actions 接入方式

SignPath 审核通过后，按以下 4 步即可在发布 tag 时自动签名：

1. 在 GitHub 仓库安装官方 **SignPath GitHub App**，并在 SignPath 控制台将 `opnxqhxubs-max/translate-ime` 配置为 Trusted Build System（Artifact Configuration 仅勾选签名 `TranslatorAgent.exe`，强制校验 `ProductName = translate-ime`）。
2. 在仓库 `Settings → Secrets and variables → Actions` 添加以下两个 Secret：
   - `SIGNPATH_ORGANIZATION_ID`
   - `SIGNPATH_API_TOKEN`
3. 在 `.github/workflows/agent.yml` 的 `release` 任务中（`download-artifact` 之前）加入官方签名步骤（建议同样锁定到最新 Commit SHA）：
   ```yaml
   - name: Submit signing request to SignPath
     uses: signpath/github-action-submit-signing-request@v3 # 接入时请固定为 Commit SHA
     with:
       api-token: ${{ secrets.SIGNPATH_API_TOKEN }}
       organization-id: ${{ secrets.SIGNPATH_ORGANIZATION_ID }}
       project-slug: 'translate-ime'
       signing-policy-slug: 'release-signing'
       github-artifact-id: ${{ needs.build.outputs.unsigned_artifact_id }}
       wait-for-completion: true
       output-artifact-directory: './signed-exe'
   ```
   然后用 `./signed-exe/TranslatorAgent.exe` 重新打包 zip 并重算 `SHA256SUMS.txt` 发布即可（每次签发会在 SignPath 后台触发一次人工审批通知）。
4. 正式启用签名后，将 [README.md](README.md#code-signing-policy) 中的提示语从「正在申请」改为正式生效状态。

---

## 4. 其他备选方案（备查）

- **Certum Open Source Code Signing**：付费（需每年续期 + 身份验证），证书会公开显示申请者真实姓名（`Open Source Developer, <姓名>`）。
- **本机自签名证书（仅自用）**：使用 `New-SelfSignedCertificate -Type CodeSigningCert` 配合 `signtool sign`，仅在手动导入了根证书的本机受信任。
