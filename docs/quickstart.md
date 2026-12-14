# 第一次从 Codex 派给 Antigravity

[返回首页](../README.md) · [其他宿主](hosts.md) · [排查卡点](troubleshooting.md)

本页演示 Codex 与 Antigravity 的双向派工。只派给 Pi 时，请先看[接入 Pi](hosts.md#pi)，按本页第 1 至 3 步准备运行时和发起方的 MCP 即可。

先发一条无需写文件的小任务。验收时只看两件事，**目标聊天是否亲自领取，原聊天是否收到它的交付**。如果只想体验两个窗口互发文字，可以跳到[双窗口演示](mailbox.md)。

## 1. 准备 Windows 环境

使用同一 Windows x64 账户，打开已登录的 Codex 和 Antigravity 桌面应用。在 PowerShell 运行下面的命令。

```powershell
dotnet --list-runtimes
```

确认列表里有 `Microsoft.WindowsDesktop.App 10.*` 和 `Microsoft.AspNetCore.App 10.*`。缺少哪一项，就从 [.NET 10 下载页](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) 安装相应的 x64 运行时。只运行程序无需安装 SDK。

下载 [Bifrost v0.3.0 Windows x64 程序包](https://github.com/nisconder/Bifrost/releases/download/v0.3.0/Bifrost-v0.3.0-win-x64.zip)。用 `Get-FileHash -Algorithm SHA256` 将下载文件与同一版的[校验清单](https://github.com/nisconder/Bifrost/releases/download/v0.3.0/SHA256SUMS.txt)核对。示例包和 GitHub 自动生成的源码包另有用途。

把整个 `HarnessBridge-Windows` 文件夹解压到准备长期使用的位置。**后面的 PowerShell 命令都在这个文件夹里执行**，里面应能同时看到 `Mcp`、`Desktop`、`Panel`、`Pi` 和两个安装脚本。从源码构建时，默认目录是 `artifacts\HarnessBridge-Windows`。

**从旧版升级**　将新包解压到独立目录，保留原任务库和自定义设置。以下步骤会重新生成 MCP 配置示例。核对宿主实际使用的 `command` 指向新目录，保留原来的 `--data` 等自定义参数。在宿主重新加载服务后按第 4 步核对构建编号。已安装 Pi 的用户还需按[原安装选项](hosts.md#pi)重新运行 `Install-Pi.ps1`，再用 `/reload` 和 `/bifrost` 接入当前工程。

## 2. 安装派工组件

```powershell
.\Install-Dispatch.ps1
```

脚本为当前用户安装 Codex 的 `harness-dispatch` 技能、Antigravity 的 Harness Bridge 插件和后台派工服务，并用本机绝对路径重写发布目录里的四份配置示例。已明确停用的服务会保留停用设置。安装后，仍需把 MCP 服务接入两个宿主。

只需要生成示例时，可以单独运行 `.\Write-HostExamples.ps1`。它只写程序包的 `configs` 目录。

## 3. 合并两份 MCP 配置

两边的服务名都用 `harness_bridge`，可执行文件都指向同一份 `Mcp\HarnessBridge.Mcp.exe`。按下表合并，保留宿主原有的其他服务。

| 宿主 | 读取程序包里的文件 | 合并位置 | 启动参数 |
| --- | --- | --- | --- |
| Codex | `configs\codex.toml` | [MCP 设置](https://developers.openai.com/codex/mcp/) 或用户配置 `%USERPROFILE%\.codex\config.toml` | `--side codex` |
| Antigravity | `configs\antigravity.json` | [Customizations → Installed → MCP Servers](https://antigravity.google/docs/mcp/) 中找到配置文件，将 `harness_bridge` 条目合并到 `mcpServers` | `--side antigravity` |

Codex 示例还为 `work_start`、`work_next`、`work_block`、`work_answer`、`work_finish` 单独设置了 `approval_mode = "approve"`。想沿用原有审批方式时，只合并服务器的 `command` 和 `args`。已有同名条目就更新它，避免重复声明。

保存后在两个宿主重新加载 MCP 服务。确认 Antigravity 的 [Sidecars](https://antigravity.google/docs/sidecars/) 中 `harness-bridge-dispatch` 可用。如果旧聊天仍显示之前的工具，刷新服务后重新进入工程聊天。

## 4. 确认连接的是同一个工程

在两端都打开同一个本地文件夹。Antigravity 请选择已挂载该文件夹的 Project 聊天。聊天标题相同、分支相同或只有项目名相同，都不足以确认工程目录。

首次配置时，在两个聊天分别发一次下面的检查指令。此后日常派工只需在发起方操作。

> 只检查连接。调用 harness_bridge 的 bridge_capabilities，告诉我 id、dataRoot、coreModuleId 和 planCoordinator。再列出本聊天实际打开的工程目录。不要派工。

| 检查项 | 预期结果 |
| --- | --- |
| `id` | 一端为 `codex`，另一端为 `antigravity` |
| `dataRoot` | 两端指向同一任务库。默认是 `%LOCALAPPDATA%\HarnessBridge` |
| `coreModuleId` | 使用同一构建时两端相同。不同通常说明一端仍加载旧程序 |
| `planCoordinator` | 两端均为 `true` |
| 工程目录 | 两端都能访问这次协作的目录。任务库和工程目录是两个独立位置 |

宿主要求授权时，先核对工程、服务名和工具名。桥的工具权限、工程文件权限和命令执行权限分别由宿主管理。

## 5. 跑通一次收发

在 **Codex 的工程聊天** 发送下面这段话。可把 `BF-47Q` 换成自己随手选的新标记。

> 用 Bifrost 把单项任务 T1 委派给当前工程的 Antigravity 桌面聊天。让它计算 37 × 19，交付时带上标记 BF-47Q。不要改文件，也不要代做。先展示目标工程、会复用还是新建聊天、任务负责人和验收条件，等我确认。

核对计划后，在**这条 Codex 聊天**只回两个字。

> 执行

如果出现宿主的首次授权提示，按需处理。等待同一聊天回报领取、交付和结果。可以随时问下面这句。

> 查本次 Bifrost 运行。给我 T1 的目标聊天、领取记录、实际提交者、完成事件号和原样结果。

一次合格的回传应能核对 **Antigravity 领取了 T1、该负责人正式提交、结果包含 BF-47Q 和 703**。本地算出了 703、看见聊天窗口或收到投递回执，都不能单独证明对端已经做完。

## 从 Antigravity 反向派工

在已挂载同一目录的 Antigravity 工程聊天中，将上面的收件方改成 Codex，换一个标记，再确认分工。需要写文件时，计划里应列出具体目录、允许改动的文件和验收方法。Codex 的实际写权限以宿主回执为准。

普通工程协作无需先调用 `connect`。Bifrost 会按工程、派工方向和角色查找绑定。明确要求某条旧聊天时，先核对其工作区。存在多个候选且没有指定聊天时，计划可能建议新建专用聊天。

[查看进度与产物](protocol.md#progress) · [协作面板](panel.md) · [接入 Pi 或 Grok 桌面](hosts.md) · [已投递却没接单](troubleshooting.md)
