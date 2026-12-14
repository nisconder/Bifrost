# 从计划到交付

[返回首页](../README.md) · [实操入门](quickstart.md) · [协作面板](panel.md) · [故障排查](troubleshooting.md)

Bifrost 把分工、领取和交付写入同一台电脑的工程任务板。两个宿主通过各自的 MCP 适配器使用任务板。**一次执行对应一版已确认的计划，一次交付对应一个可追溯的事件。**

## 通信路径

![Codex 和 Antigravity 分别经 stdio 连接本机适配器，适配器共用任务板，后台派工服务唤醒目标聊天](architecture.png)

图中是已发布的 Codex 与 Antigravity 桌面路径。下文涉及的 Pi 扩展、协作面板与 Grok 桌面续办属于本地预览构建，详见[宿主接入说明](hosts.md)。

| 环节 | 由谁负责 | 有什么证据 |
| --- | --- | --- |
| 工具调用 | 宿主经标准输入输出连接 [C# MCP 适配器](https://csharp.sdk.modelcontextprotocol.io/concepts/getting-started.html) | `bridge_capabilities` 返回宿主、任务库和构建编号 |
| 保存和通知 | 本机 SQLite 提交任务变更后，[A2A](https://github.com/a2aproject/a2a-dotnet) 通知正在等待的成员 | 事件序号和成员的读取游标。进程中断后可重新读取已提交记录 |
| 唤起聊天 | 后台派工服务按宿主路由到 [Codex App Server](https://developers.openai.com/codex/app-server/) 或桌面队列、Antigravity 桌面服务、Pi 扩展等 | `deliveries` 中的宿主、聊天、尝试次数与投递状态 |
| 领取和答复 | 负责人用自己的成员身份处理工作 | `work_next` 领取、`work_block` 提问、`work_answer` 答复 |
| 文件和结果 | 原负责人向任务板提交交付记录，发起方核对文件和测试 | `work_finish` 的提交者、事件号、产物路径和 SHA-256 |

工程通知使用动态环回端口和本机认证。Windows 事件同时提醒后台派工和进度监视进程。接收者从任务库读取正文。丢失通知时，等待者会重新核对任务库。这里不需要先连接[一对一收件箱](mailbox.md)。

## 从发起聊天看一份计划

1. 用 `plan_targets` 确认绝对工程目录、角色和目标宿主。复用工程绑定前核对聊天对应的路径。明确指定的聊天正忙时，查看 `waitingForDraft`。新计划也可能建议独立的工作聊天。
2. 用 `plan_preview` 只读检查工作项。共同开发使用 `joint`，单方实施、另一方验收使用 `delegated`。列出各方职责、文件边界、依赖和验收办法。
3. 将同一组 `tasks`、`collaboration`、`targets` 和 `workspace` 交给 `plan_draft`，展示 `draftId` 和 `revision` 对应的内容。修订使用原 `draftId` 与 `baseRevision`。用户确认前不启动目标。
4. 在原聊天调用返回的 `afterConfirmation.tool` 和 `arguments`。`plan_execute` 针对已确认版本派工。重复确认同一版本沿用同一次运行。
5. 保留返回的 `member`，用 `work_next` 处理自己的任务、提问和交付通知。用 `plan_status` 读取阶段、最近动作和产物。成员句柄和启动票只供对应聊天使用。

<a id="progress"></a>
### 在原聊天定位进度和交付

> 查当前工程最近一次运行，给我 HTML 进度页、T9 的目标聊天、负责人、最后动作和时间。已交付时列出文件和测试结果。

用 `plan_runs` 按工程查找运行，`plan_status` 核对原任务。派工回执中的 `progress.display.page` 指向本地 HTML 进度页。页面会自动刷新。在「动作与交付详情」查看历史版本、文件以及可用的原聊天链接。长时间没有新事件时，以最后一次观测的时间为准。

例如，T1 完成后新增 T9 和依赖 T9 的 T10。进度应立即从 1 / 1 变为 1 / 3。T9 有正式领取事件才算接单，T10 要等 T9 正式交付才会就绪。若 T9 仍失败，在原聊天说明失败用例并要求退回原负责人。

<a id="pi-preferences"></a>
### 单独派给 Pi 时如何选模型

| 时点 | 读取字段 | 如何使用 |
| --- | --- | --- |
| 预览 | `plan_targets` 返回的 `pi.workspace`、`pi.preferences.model` 和 `pi.preferences.effort` | 核对发起方工程根目录及保存的工程偏好。`pi.model` 和 `pi.effort` 只描述会话观测值 |
| 选择 | `pi.modelSelection` | `choose_in_panel` 提示先让用户[在面板选择](panel.md#pi-settings)，`project_preference` 表示已有工程偏好。保存后重新调用 `plan_targets` |
| 建草案 | `plan_draft` 的 `model` 和 `reasoningEffort` | 对全部目标均为 Pi 的新草案，省略这两个参数即可读取工程偏好。显式传值逐项覆盖，`inherit` 表示该项沿用会话设置 |
| 验收 | `plan_status` 中对应目标的 `deliveries[].pi.receipts.<任务号>` | 查 `reportedWorkspace`、`model`、`effort`，再单独核对领取和正式交付事件。缺失时保留未核验状态 |

修订草案时，省略的字段沿用上一版草案的设置。面板保存的偏好不会追溯更新已有草案。用户要在旧草案中换模型时，先重读工程偏好，明确传入新值并展示新修订，再请求确认。

`modelSelection` 是给发起方的提示。用户没有选过、也没有明确要求沿用时，应在创建计划前等用户选择。接入方须保留模型编号中的 `~` 等字符，避免把供应商别名改成另一个编号。[对照真实回执](pi-verification.md)

### 如何安排并发

例如，两端都依赖冻结的接口 T1。让 T2 和 T4 **分别只依赖 T1**。T1 通过验收就立即提交，T2、T4 随后可以并行。集成任务 T6 同时依赖 T2、T4。不要等到同一作者做完 T4 才提交 T1。需要独立并行时使用不同工作聊天，单一聊天的工作回合仍有先后顺序。

下面是一项工作在任务板使用的基本字段。`dependsOn` 指向同一工程中已有或同批发布的任务。自动分工的预览还需按工具声明填写交付物和工作类型。

```json
{
  "id": "T2",
  "assignee": "builder",
  "instruction": "按 T1 的契约实现标题搜索，只改 src/search.ts 和对应测试",
  "acceptance": "两个同名标题都能检索到，附测试命令与结果",
  "dependsOn": ["T1"]
}
```

### 工作回合和等待

`work_next(member, after?, waitSeconds?)` 默认阻塞 25 秒，单次可设 0 至 45 秒。每个参与者处理完当前批次后，将返回的 `cursor` 作为下一次的 `after`。过早推进游标可能漏掉尚未处理的消息。

| `status` | 调用方的下一步 |
| --- | --- |
| `work`、`resume` | 执行或恢复 `assignment`。核对 `work`、`inputs` 和 `clarifications`。返工另看 `rework` |
| `events` | 优先处理发给自己的提问，再处理其他消息，随后继续等待 |
| `timeout` | 此次等待期没有返回新工作。需要持续跟踪时续等，不能据此判断对方离线或仍在工作 |
| `complete` | 核对本次任务和交付。日后如有追加或退回，工程会重新进入执行状态 |

### 追加、返工与版本

- **追加工作**用 `work_assign`，分配新的任务号。已交付的 T1 保留。新增 T9 待领取时，依赖它的 T10 等待，工程不再显示全部完成。
- **退回原任务**由原协调者用 `work_rework`，传原任务号、最近一次的 `completionEvent` 和具体失败用例 `feedback`。同一次反馈重试只登记一次。原负责人再领取，提交时把 `assignment.rework.requestEvent` 填进 `work_finish.reworkEvent`。
- **保存文件**由原作者写入获准目录。在 `evidence.files` 中填写每个文件的绝对 `path` 和 64 位十六进制 `sha256`。将复测命令、结果和关键差异写入 `result`。文件内容留在工程里。计划派工的消息限制为 4096 个字符，源码或长正文请用文件交接。
- **独立核验**用 `originalHandoff` 对照首次批准的负责人、实际提交者和完成事件。`additionalTaskIds` 中的追加任务另查实际回执。`activity.revisions` 保留历次交付和反馈，`activity.handoffs` 可查文件记录。覆盖同名文件会改变磁盘内容，保留两版时建议使用不同路径或版本控制。

## MCP 工具索引

Codex 和 Antigravity 的完整适配器提供以下 26 个工具。其他宿主按能力加载子集。先看 `bridge_capabilities` 和宿主实际列出的工具。

| 计划与路由 | 用途 |
| --- | --- |
| `plan_targets` | 按工程、角色、宿主预览候选聊天、拟新建的会话或监听目标 |
| `plan_preview` | 只读核对分工、首批可执行项和跨成员交接 |
| `plan_draft` | 保存待确认的计划或生成修订 |
| `plan_execute` | 按确认版本派工。使用旧版 `project_plan` 的工程另可按 `project`、`workspace` 恢复受支持的原任务板 |
| `plan_runs` | 按目录查找近期运行，找回对应的 `draftId` |
| `plan_status` | 查 `chat.work`、`deliveries`、`activity`、`originalHandoff` 和进度页 |
| `plan_resume` | 已答复、依赖已就绪或工作中断后，通知原负责人继续 |
| `plan_retry` | 启动回执不明且确认目标未开始时，按原票补发 |
| `work_start` | 目标桌面聊天凭 `ticket` 报到并取得成员身份，随后还要领取具体任务 |

| 工程协作 | 用途 |
| --- | --- |
| `bridge_capabilities` | 确认宿主、任务库、构建和可用能力 |
| `work_listen` | 已运行的聊天按工程和宿主等候获批分工。多角色时指定 `agent` |
| `project_join` | 用 `project` 和 `agent` 加入手动工程或恢复原成员身份 |
| `project_plan` | 在手动加入的任务板发布已确认计划和工作项 |
| `project_context` | 读取上下文、任务、成员、交付与相关提问 |
| `project_send` | 定向发送或共享简短决定。重试沿用 `key` 和正文 |
| `work_assign` | 增派带唯一编号、验收要求和依赖的工作 |
| `work_next` | 原子领取、恢复工作或等待新事件 |
| `work_block` | 正在处理的负责人用稳定的 `questionId` 向指定成员提问 |
| `work_answer` | 按问题号答复。条件仍不具备时传 `resolved=false` 保留阻塞 |
| `work_defer` | 让正在处理的任务等待指定子任务，依赖完成后恢复 |
| `work_finish` | 正式交付本人已领取的工作，解锁依赖 |
| `work_rework` | 将具体失败用例挂回原任务、原负责人和原聊天 |

收件箱的 `connect`、`send`、`inbox`、`reply` 单独用于两端收发文字。[参数和重试说明](mailbox.md)

## 手动加入已有工程

使用自动派工时跳过这一步。需要手动组织多个已打开的工作聊天时，让每个成员使用同一个项目名和不同的成员名。

**发起聊天**

> 用 project_join 以 lead 加入「搜索改版」。用 project_plan 发布刚确认的计划。实现交给 builder，验收交给自己并依赖实现。持续用 work_next 处理问题和交付，领取验收后实际复测再提交。

**工作聊天**

> 用 project_join 以 builder 加入「搜索改版」。用 work_next 领取工作，读上游结果，需要澄清时用 work_block 向 lead 提问，完成后用 work_finish 提交文件和验证结果。处理完事件再推进游标，直到 complete。

## 数据位置

默认数据根目录是 `%LOCALAPPDATA%\HarnessBridge`。自定义时，两个适配器、派工服务、Pi 扩展和面板应指向相同位置。

| 文件 | 内容 |
| --- | --- |
| `dispatch.sqlite`、`dispatch-from-antigravity.sqlite` | 两个桌面方向的草案、工程绑定、启动票和投递记录 |
| `projects\<项目摘要>\project.sqlite` | 任务、成员、问题、答复、事件游标和正式交付 |
| `pi-sessions.sqlite` | Pi 会话、工程偏好、通知和目录回执 |
| `grok-listeners.sqlite` | Grok 桌面监听登记 |

本机任务库可能包含工作内容、路径和会话信息。公开复现时使用隔离工程和脱敏回执。排障优先查工具输出，避免直接修改数据库。
