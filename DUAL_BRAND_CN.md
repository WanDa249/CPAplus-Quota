# CPAplus 与 Switchbox 本地整合候选

同一个主干维护 C# Windows 与 Swift macOS。产品与平台版本记录在 [versions.json](versions.json)。发布时按产品及平台分开交付，可独立递增版本。

| 品牌 | Windows | macOS |
|---|---|---|
| CPAplus | CPAplusQuota.exe · 0.1.19-beta | CPAplusQuota.app · 0.1.15-beta |
| Switchbox | SwitchboxQuota.exe · 0.1.63-beta | SwitchboxQuota.app · 0.1.27-beta |

## 构建与更新

- Windows 使用原生 .NET Framework 64 位编译器。执行 `./build.ps1 -Brand cpa` 或 `./build.ps1 -Brand switchbox -Hosted`。`-Hosted` 单独使用仍选择 Switchbox 官方预设。省略 `-Hosted` 的 Switchbox 构建要求填写成员服务地址。两个 EXE 及各自的 JSON 清单和 SHA256 文件在 `bin`。`-SigningThumbprint` 入口和独立的 Windows SignPath 工作流仍可使用。
- macOS 在配有 Xcode 的 Mac 上执行 `bash macos/scripts/build.sh cpa` 或 `bash macos/scripts/build.sh switchbox`。每品牌生成一个 Universal App、ZIP、构建清单及 SHA256，位于 `macos/dist/<brand>`。脚本执行 ad-hoc 签名及签名验证。Developer ID、公证及 Gatekeeper 验收属于正式分发门禁。
- Actions 的 **Quota assistants** 工作流运行整个矩阵，Windows 原生 x64，macOS 在 arm64 和 Intel runner 分别构建 Universal 产物并收集测试、启动及渲染证据。对于单个平台和品牌，可在对应本地环境执行前两项命令。
- 当前客户端沿用下载后替换应用的更新方式，仓库扫描未发现内置自动更新器。发布授权后，以 `cpa-windows-v*`、`cpa-macos-v*`、`switchbox-windows-v*`、`switchbox-macos-v*` 标记后续发布，在各产品原下载页分别登记经签名和复算摘要的对应产物。保留前一版本摘要和入口指向，供独立回退。

## 升级和恢复

- 从共用历史包升级前先退出旧助手，分别安装两个新应用。保留原文件。Windows 的 CPAplus 沿用 CPA 的窗口消息命名供旧快捷方式兼容，Switchbox 切到独立的窗口、消息、单实例锁和程序名。两个新应用各有独立启动项。需要接管旧启动项时，使用对应新版执行 `--migrate-startup`。程序核对旧登录模式和旧 EXE 产品元数据，保存原启动命令后再替换匹配的旧条目。遇到无法确认归属的旧条目，请在旧版中明确关闭，再在新版开启。
- Windows 从旧注册表读取产品专属的服务字段。显示、代理及贴边偏好按旧的活跃登录模式复制。原凭据已按用途区分，CPA API Key 继续按 `CPAplus/QuotaTray/<origin>` 读取，Switchbox 成员会话继续按 `Sub2/QuotaTray/<origin>` 读取。Codex 设备绑定和提供商凭据只由 Switchbox 使用。复用原会话记录能让刷新令牌轮换在回滚后仍可读取最新值。旧 CPA 账号备注仍留在原服务目录。
- macOS 按旧偏好记录的成员模式和 HTTPS 服务归属迁移当前状态。CPA 和 Switchbox 各使用独立偏好域及应用支持目录，沿用已按用途隔离的 Keychain 服务。身份不明确、服务地址不合法的数据留在原位。由于本地签名身份发生变化，macOS 可能提示批准访问原钥匙串。实际升级待原生验证。
- Windows Switchbox 把新团队 Codex 会话写进自己的应用数据目录。旧团队和个人聊天留在原地。通过「聊天记录」明确选择要导入的聊天，可从旧个人目录以及旧团队独立目录导入。跨版本分页历史从原会话目录读取父记录，重复导入会沿用已有记录。旧版若留下待恢复事务，可在关闭 Codex 后确认恢复旧日志中的备份。macOS Switchbox 继续使用已有按服务及成员划分的团队会话目录。
- 回滚时先退出对应品牌。若通过 `--migrate-startup` 接管过启动项，用同一新版执行 `--restore-startup` 恢复旧命令，随后恢复已校验的前一版本。若旧启动项已被别的应用更新，恢复命令会返回 2 并保留当前值。两端迁移保留旧设置。卸载或回滚前按需备份新版偏好与独立会话目录，避免误清除升级后新写入的本地状态。源码回滚锚点为 `rollback/pre-unification-main`、`rollback/macos-0.1.17`、`rollback/windows-0.1.53`。

## 本地验收命令

Windows 在交互桌面运行 `tests/windows/verify-brands.ps1` 以及 `tests/windows/verify-win53.ps1`。前者编译隔离 Fixture EXE 并验证双开、独立唤起与退出、合成凭据和设置迁移。后者运行现行 Windows 专项探针和内存成员 API 夹具。既有 CPA 额度路由探针继续配合 `cpa-fixture.py` 使用。macOS 在授权环境执行 `bash macos/scripts/test.sh`，随后分别运行两个包的 `--smoke-test`。
