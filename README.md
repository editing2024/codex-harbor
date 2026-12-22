# Codex Harbor

一款独立开发的 Windows 本地工具，让 Magpie 等第三方模型在 ChatGPT 账号 5 小时额度用尽后仍可发送，同时保留 ChatGPT 登录与 `dot` 云端功能。

> 只移除客户端的 `usage-limit` 发送门槛，不延长、不绕过 OpenAI 服务器端额度。官方模型到点仍会返回 429。

## 项目特点

- 独立副本运行，不修改 `WindowsApps` 原版。
- 动态扫描并唯一匹配 `usage-limit` 判断，等长替换 JS。
- 重算 JS、asar header 和 `ChatGPT.exe` 内嵌资源三层完整性。
- Codex 更新后自动重建，失败时明确中止。

- **单个 EXE**：使用 Windows 自带 .NET Framework 编译，无需 Python、Node 或 Magpie 插件。
- **命令收敛**：保留 `install`、`status`、`launch`、`uninstall`，增加 `verify`，移除常驻 `watch`。
- **原子构建**：先复制到临时目录、打补丁、完整自检，成功后才替换旧副本。
- **不耦合 Magpie**：不读取或修改 Magpie 配置，可配合任意本地第三方网关。

## 安装

1. 从 [Releases](../../releases) 下载 `codex-harbor-1.0.0.zip`。
2. 解压到长期目录。
3. 双击 `安装.cmd`。
4. 以后从桌面快捷方式 **Codex Harbor（第三方模型）** 启动。

原始 `WindowsApps` 中的 Codex 不会被修改；补丁版与原版共用 `%USERPROFILE%\.codex`。

要求：Windows 10/11 x64、已安装 Codex Desktop（MSIX）。

## 命令

```powershell
CodexHarbor.exe install   [--dest PATH] [--force] [--no-shortcut]
CodexHarbor.exe status    [--dest PATH]
CodexHarbor.exe verify    [--dest PATH]
CodexHarbor.exe launch    [--dest PATH]
CodexHarbor.exe uninstall [--dest PATH]
```

默认目录优先使用 `D:\CodexHarbor`；D 盘不可用或空间不足时使用 `%LOCALAPPDATA%\CodexHarbor`。也可通过 `--dest` 或环境变量 `CODEX_HARBOR_DEST` 指定。

## 工作原理

1. 用 `Get-AppxPackage` 定位当前 Codex Desktop，通过 `robocopy` 复制到隔离临时目录。
2. 扫描 `webview.asar` 中同时包含 `usage-limit` 与 `rate_limit?.allowed!==!1` 的 JS 分块，唯一匹配后把额度判断等长替换为 `return !1`。
3. 重算被改 JS 的 SHA-256 和 4 MiB 分块哈希，更新 asar header，再更新 `ChatGPT.exe` 内嵌的 `ElectronAsar` 哈希。
4. 回读验证 header、JS、EXE 三层哈希；通过后原子替换旧补丁并写入 `patch-manifest.json`。

## 安全边界

- 原版 Codex 安装目录始终只读。
- 构建失败不会破坏上一份可用补丁。
- 删除操作必须先识别本工具生成的 manifest，并拒绝磁盘根目录和用户主目录。
- 本工具只修改本机 UI 门槛；不会修改请求、代理、模型目录或账号配置。
- 若未来 Codex 改变代码结构，工具会明确报错并停止，不会猜测式修改。

## 已验证

- Codex Desktop `26.1215.8310.0`（Windows MSIX）。
- 隔离目录完整安装、`verify`、`status`、启动入口与卸载流程通过。
- 生成的 `webview.asar` 与 `ChatGPT.exe` 和隔离测试产物字节级一致。

## 开发

```powershell
# 编译
.\build.ps1

# 冒烟测试
.\tests\Smoke.ps1

# 打 Release ZIP
.\package.ps1
```

源码位于 `src/CodexHarbor.cs`。GitHub Actions 会在 push / PR 时编译并运行冒烟测试；推送 `v*` 标签会自动创建 Release。

## 常见问题

**为什么 Windows SmartScreen 可能提示未知发布者？**  
项目没有代码签名证书。可先查看源码与 Release 构建日志，再自行决定是否运行。

**官方模型还能用吗？**  
能发起请求，但服务器端 5 小时额度仍生效，达到上限时照常返回 429。

**Codex 更新后要手动重装吗？**  
不需要。快捷方式启动时检测到版本或哈希变化会自动重建；如果旧补丁正在运行，会先提示关闭。
