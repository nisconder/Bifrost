# 接入 Pi、Grok 桌面和其他工作聊天

[返回首页](../README.md) · [首次接入 Codex 和 Antigravity](quickstart.md) · [协作面板](panel.md)

Pi 扩展和 Grok 桌面续办从 [v0.3.0](https://github.com/nisconder/Bifrost/releases/tag/v0.3.0) 起随 Windows 程序包分发。只接入普通 MCP 聊天可直接查看[其他 stdio MCP 工作者](#stdio)。

选择你要接入的宿主即可。所有参与者应使用同一份 Bifrost 构建，指向同一个 `dataRoot`。每次计划还要指定这次协作的工程目录 `workspace`。

| 你要做的事 | 需要的组件 | 窗口关闭时 |
| --- | --- | --- |
| 在 Codex 或 Antigravity 里派给 [Pi](#pi) | 发起方的 MCP、Pi 扩展、自动启动时还需要 Windows Terminal | 已开启自动启动时可打开工程专用会话 |
| 派给 [Grok Build 桌面](#grok) | 工程 MCP、已在监听的桌面聊天或可续办的回合 | 任务保留。预填新聊天仍需宿主确认 |
| 让[其他 MCP 聊天](#stdio)参加 | 在工作聊天配置对应的 stdio 适配器 | 任务保留，等待该宿主接入 |

<a id="pi"></a>
## Pi Coding Agent

**Pi 跟随发起聊天打开的工程根目录。** 例如，发起方在 `D:\站点\搜索` 工作，Pi 也在 `D:\站点\搜索` 启动。即使任务只修改 `src\index.ts`，工作目录仍是工程根目录。把子目录写入任务的文件边界即可。

### 安装一次

1. 按[首次接入](quickstart.md)配置发起端的 `harness_bridge`，确认 `bridge_capabilities` 能返回任务库位置。只派给 Pi 时可省去另一个桌面宿主的配置。
2. 使用已能正常工作的 [Pi](https://docs.pi.dev/latest/cli) 和包含 `Install-Pi.ps1` 的 Bifrost 包。自动启动需要官方 Windows 安装目录里的 `~/.pi/agent/bin/pi-launcher.js`、Node.js 和 [Windows Terminal](https://learn.microsoft.com/en-us/windows/terminal/command-line-arguments)。
3. 在解压后的 `HarnessBridge-Windows` 目录运行下列命令。

```powershell
.\Install-Pi.ps1 -AutoLaunch
```

安装脚本写入 `~/.pi/agent/extensions/bifrost`。Pi 扩展会为当前会话启动自己的适配器，无需再注册全局 MCP。已打开的 Pi 在原工程里运行 `/reload`，再用 `/bifrost` 接入并查看当前路径和会话号。

| 选项 | 适用情况 |
| --- | --- |
| `-AutoLaunch` | 确认计划后按需打开专用 Pi。省略后只用已连接的会话 |
| `-Workspace 'D:\站点\搜索'` | 让**从此目录启动的普通 Pi 窗口**自动接入。这个列表可以为空，派工时仍跟随发起方 |
| `-DataRoot 'D:\BifrostData'` | 发起端使用了自定义任务库时，两端填同一路径 |

重新运行脚本会按本次参数写入自动启动选项和目录列表。升级时保留自己需要的选项。脚本会拒绝覆盖手工修改过的扩展。要停用扩展，可移走该扩展目录并在 Pi 里运行 `/reload`，历史任务留在任务库。

### 首次选模型

在发起聊天的工程根目录打开 Pi。首次安装扩展后，如果 Pi 窗口已经打开，先运行 `/reload`。运行 `/bifrost` 接入，核对显示的目录。面板在「模型与推理 → Pi Agent」读取该工程最近一次连接上报的模型清单。若列表为空，点「重新读取」。

点[模型选择器](panel.md#pi-settings)，搜索提供商或型号。选中完整模型编号后再选择推理深度，点「保存工程默认值」。首次连接可以只读取清单，无需先给默认模型发一条任务。若打算让桥打开专用会话，请先确认计划指向专用会话。个人会话需要事先调到与计划一致的型号和档位。

### 在发起聊天里试一次

> 用 Bifrost 把 T1 交给 Pi。读取本工程已保存的模型与推理深度，在当前工程根目录用相对路径读取 README.md 的首个标题，原样回传，不改文件。先展示双方目录、目标会话、模型和档位，等我确认。未保存时先让我选。

如果工程里没有 README，可以改成一个已有的小文件。两个绝对路径一致、模型和档位符合工程偏好后回复 **执行**。在同一聊天查看回执。

> 查 T1。列出发起目录、Pi 回报的目录、本次任务的模型和推理深度、领取记录、原提交人和返回的标题。缺少回执的项目标为未核验。

| 阶段 | 核对什么 |
| --- | --- |
| 预览 | `plan_targets(host="pi")` 的 `pi.workspace` 应与当前工程根目录一致。`plan_draft` 沿用相同的目标和目录 |
| 启动 | 已绑定的 Pi 必须匹配目录和会话。未指定旧聊天时，优先使用在线专用会话，或该目录唯一在线的会话。需要新开时，启动器同时设置进程和终端标签页的工作目录 |
| 接收 | 扩展核对 [Pi 的 `ctx.cwd`](https://docs.pi.dev/latest/extensions) 并回报。打开「任务进度」看 **Pi 工作目录与计划一致**，或查 `plan_status.chat.work[].piWorkspace` |
| 领取与交付 | `work_next` 领取后才算接单。核对 `work_finish` 的提交者、事件号和结果。窗口出现或目录一致只证明启动或接收进度 |

发起宿主支持 [MCP 工程根目录列表](https://modelcontextprotocol.io/specification/2025-11-25/client/roots) 时，单个有效目录可以自动采用。多个目录时，发起聊天要明确选择其中一个。没有挂载目录、路径不匹配或确认前换了工程，派工会暂停。**宿主没有提供目录列表时，Bifrost 以发起聊天明确传入的当前绝对目录为准**，请在预览中核对。旧版回执没有工作目录，面板会显示「暂无目录回执」。

### 复用会话、设置模型和反向派工

- 会话正忙时，任务等它空闲。追加与返工沿用原会话。普通 Pi 关闭后，从原工程恢复同一条会话，运行 `/bifrost`，再让发起聊天续办原任务。
- 工程偏好用于随后**仅派给 Pi 的新计划**。派工前重读设置，交付后查看本次任务的回执。[字段和覆盖规则](protocol.md#pi-preferences) · [真机验收记录](pi-verification.md)
- 专用会话按获批计划临时切换模型，结束后恢复。个人会话需要预先匹配。自动启动传给 Pi 的 `--no-approve` 会忽略需工程信任才能加载的配置，用户扩展和宿主权限仍然生效。
- 在已接入的 Pi 里也能发起协作。说「用 Bifrost 把当前工程的接口回归测试交给 Codex，先展示分工」，确认后回复「执行」。每份反向计划选择一个目标桌面。返回结果由 Pi 的[内置 MCP](https://docs.pi.dev/latest/mcp)接收。

<a id="grok"></a>
## Grok Build 桌面

在目标工程的 [`.cursor/mcp.json`](https://docs.grok.com/build/agents-window/mcp) 中合并下列条目。把示例路径换成本机解压路径，保留已有的其他服务。

```json
{
  "mcpServers": {
    "harness_bridge": {
      "command": "C:/Tools/HarnessBridge-Windows/Mcp/HarnessBridge.Mcp.exe",
      "args": ["--side", "grok-build"]
    }
  }
}
```

1. 在 Grok 桌面确认聊天显示的是这个工程。`No Repo` 聊天无法代表它。检查 `bridge_capabilities` 返回的宿主和任务库。
2. 让工作聊天使用 `work_listen` 等待当前工程的任务。发起方用 `host="grok-build"` 派工。已出现「待领取」时可在面板为原票选择「下一条工程聊天接此任务」，再由该工程的聊天接入。
3. 需要原聊天续办时，在「模型与推理 → Grok 桌面 → 原聊天续办」点「在此工程启用续办」。这会在工程的 `.cursor/hooks.json` 注册 [stop 钩子](https://docs.grok.com/build/agents-window/hooks)。它在回合即将结束时等待后续任务，不能重新启动已经结束的聊天。

看到 `desktop_turn_required` 或 [Create Chat 确认框](https://docs.grok.com/build/agents-window/reference/deeplinks) 时，原票仍在等桌面回合。预填文本、窗口激活和 MCP 服务可见均不算领取。不要重复打开窗口。Grok 的模型、授权和发送确认由桌面宿主管理。

<a id="stdio"></a>
## 其他 stdio MCP 工作者

运行 `.\Write-HostExamples.ps1` 生成本机配置。按需将 `configs\claude-code.json` 合并到 [Claude Code](https://code.claude.com/docs/en/mcp) 的工程 `.mcp.json`，或将 `configs\gemini-cli.json` 合并到 [Gemini CLI](https://geminicli.com/docs/tools/mcp-server/) 的 `settings.json`。也可以用 `--side` 指定自定义的小写宿主标识。

在已打开的工作聊天中说下面这句话。

> 用 harness_bridge 的 work_listen 等待当前工程已确认的任务。超时后续等。拿到 participant.member 后用 work_next 领取，按验收条件用 work_finish 交付。

发起方使用相同的宿主名，例如 `{"agent":"maker","host":"claude-code"}`。同一宿主有多个角色时，监听端应指定相应的 `agent`。未接入时显示 `awaiting_join`。隔离测试覆盖适配器和项目协议，各产品的登录、权限和原生唤起能力须分别验证。

[工具与任务生命周期](protocol.md) · [连接或权限异常](troubleshooting.md)
