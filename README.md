# Bifrost

让同一台 Windows 电脑上的 Codex 与 Antigravity 桌面对话合作。两端都能拟计划，你在发起聊天确认后，桥唤起工程对应的工作聊天，结果回到发起方。其他支持 stdio MCP 的本机宿主可以按工程加入。发布包也包含两个用于演示 A2A 收发的 WPF 窗口。

Windows x64 用户可以在发布页下载程序包、示例工程和 SHA-256 校验清单。运行程序需要 .NET 10 Desktop 与 ASP.NET Core Runtime，从源码构建需要 .NET 10 SDK。默认 MCP 服务名为 `harness_bridge`。[下载最新 Release](https://github.com/nisconder/Bifrost/releases/latest)

## 架构

![Bifrost 架构图。两个聊天通过各自的 MCP 适配器收发任务，后台服务按工程唤起原聊天，本地进度页读取 SQLite 中的任务与回执。](docs/architecture.png)

在任一端确认计划后，Bifrost 按工程目录找到对方的聊天。正在 `work_next` 等待的对端通过本机 A2A 收到通知。若对方已结束回合，后台派工服务通过宿主唤起原聊天。

两个聊天通过各自的 MCP 适配器领取任务、提问和交付。接收方先把消息写入 SQLite，再返回回执。进度页据此显示谁已接单、哪些任务已交付。依赖满足的任务可以并发执行。源码保存在共享工程目录，交付时传文件路径、SHA-256 和测试结果。两个适配器与 WPF 演示程序共用 `src/Core` 通信核心。

## 示例工程

方寸桌面、Prism OS 和松岚箭场各有独立的启动和测试入口。中文明信片工程另外保留了两轮真机派工的输入、成品、回执和离线核验脚本。[示例工程目录](examples/) · [中文明信片验收](examples/chinese-postcard/)

## 在一个工程里使用

在 AGY 里可以说「Codex 用高思考深度做内核，你做界面，先给我分工」。草案的 `reasoningEffort` 可填模型提供的档位，例如 `high`；`inherit` 沿用原聊天。确认后，桥把档位传给 Codex 的原生 `turn/start`，该宿主会在后续回合沿用。进度页分别显示计划值与宿主回执。桌面持有原聊天时，其队列只能沿用该聊天的档位；若与计划不符，进度页显示当前值并保留原任务。AGY 的现有对话由其自身的模型设置决定思考深度。

派工回执中的 `progress.display.page` 是本工程的本地进度页。页面显示投递尝试、接单者、当前任务、依赖和交付事件，会自动刷新。桥长时间未更新时页面会标出最后确认时间。AGY 原对话也会收到阻塞和恢复通知。在发起聊天说「查看进度」即可按工程查找。

跨宿主的下游在最后一个依赖提交时立即就绪。结项后追加任务会重新打开原任务板和进度页，按原票据通知负责人。进度页的“解锁 → 首次领取”列出对应事件和时刻。已有 Codex 聊天在后台收件；首次创建工程聊天时会请求在 Codex 桌面登记目录。可从进度页打开工程或原聊天。代码交付使用文件路径、校验值和简短测试结果，工程消息正文最多 4096 个字符。

工程计划可显式请求 `workspaceAccess="workspace-write"`。AGY 在确认前展示工程目录和 Codex 负责的文件边界。回复「执行」后，桥按该运行和目录向 Codex 请求工程内写入，进度页显示宿主返回的实际沙箱类型。文字收发使用默认权限。

AGY 发起工程协作时，优先在已挂载工程目录的 Project 聊天里启动。进度页分别显示 Codex 沙箱回执和 AGY 原聊天的工作区回执。AGY 未上报目录、明确上报空目录、或上报其他目录时，页面会写明。创建 scratch 文件夹只确定文件位置。目录外的文件操作仍受该宿主的权限设置约束。

AGY 已用共享任务板发布过计划时，在原聊天使用 `plan_execute(project, workspace)` 可以接续原项目。已提交的任务、负责人、依赖和交付事件都保存在原板。新发布的 `project_plan` 给成员 `codex` 分工时接受 `workspace` 并返回原生投递状态。Codex 桌面持有目标聊天时，桥用 `codex queue` 投递到原聊天。原作者在 `work_finish` 提交后，仍在等待的 AGY 会从 `work_next` 收到交付。已经结束回合的发起聊天由 AGY 的原生通知重新唤起。[Codex CLI](https://learn.chatgpt.com/docs/cli/reference) · [Antigravity Hooks](https://antigravity.google/docs/hooks)

**从 Antigravity 发起**　在打开工程的聊天说「和 Codex 一起做，先给我分工」。计划列出工程目录、目标聊天、各自的任务和验收条件。回复「执行」后，Antigravity 通过原生 sidecar 和已登录的 Codex CLI 启动同一工程聊天中的一个回合，持续查收任务结果。Codex 使用 work_start 报到、work_next 领取、work_finish 提交。工程绑定按派工方向分别保存。精确匹配工程的聊天只有一个时直接复用，多候选或首次无候选时为工程创建专用聊天。显式指定的聊天会在投递前重新核对目录。Codex 原回合还在进行时派工排队。

Codex 侧使用本机 App Server 的 thread/list、thread/resume、thread/start 与 turn/start。适配器从 PATH 或运行中的桌面安装目录发现 Codex，也支持用 HARNESSBRIDGE_CODEX_CLI 指定可执行文件的绝对路径。正式接单和交付记录见 plan_status.originalHandoff。宿主要求额外权限时，原任务保留以便续接。[Codex App Server](https://developers.openai.com/codex/app-server/)

**一次性接入**　将 Windows 发布包解压到固定目录，按下方「接入真实会话」配置两个宿主的 `harness_bridge` MCP。在发布目录运行 `.\Install-Dispatch.ps1`，为当前用户安装 Codex 技能、本地 Antigravity 插件 **Harness Bridge** 和负责唤起对话的 sidecar。在 Antigravity App 的 **Customizations → Installed** 可以找到插件。移动发布目录后请重跑安装并更新宿主的 MCP 路径。[Antigravity 插件文档](https://antigravity.google/docs/plugins/)

**派给 AGY 写稿或试模型**　在 Codex 说明任务和模型偏好。`plan_targets` 返回本工程的桌面对话、该用的 MCP 工具和预定的原生操作。`plan_draft` 返回 `afterConfirmation`，其中包含当前草案的 `plan_execute` 调用及参数。确认后由桥的 sidecar 调用 `agentapi send-message` 续接已有对话，或调用 `agentapi new-conversation` 建立专用对话。AGY 沿用桌面聊天设置，当前桥无法核验其实际型号。回到 Codex 可以查看原作者的交付回执。

**从需求到交付**　在工程的 Codex 聊天里可以这样提需求。

> 和 Antigravity 一起为这个工程实现中文关键词搜索，支持标题和正文，结果里高亮命中的文字。

双方共同开发时，第一版计划会列出每项工作的负责人、交付物、依赖和验收方法。以搜索为例，一方可以交付有样例的查询接口和标题、正文匹配测试，另一方用同一批样例实现结果展示和高亮。集成负责人用包含中文和重复命中的数据验证端到端行为。如果你指定「让 Antigravity 实现，Codex 负责评审」，计划就沿用这项分工。

看完计划只需回复 **执行**。Codex 从自己的工作目录取得绝对路径。优先复用这个目录里已确认绑定的成员对话。只有一位远端成员且该目录恰有一个已登记的桌面对话时，可以直接匹配。首次没有候选、或候选有多个且你没指定原聊天时，计划会写明确认后新建专用工作对话，并显示可在 Antigravity 搜索的标题 `Harness-Bridge-…`。若你提供具体链接或 ID，草案会锁定该原对话。工程名变化时仍可按目录和角色复用绑定，不同工作目录各自独立。

**如何发现已有聊天**　插件用 Antigravity 的 SessionStart 和 Stop 事件登记桌面对话 ID、准确的工作目录及最近登记时间。安装前就已闲置的聊天会在后续收到这些事件时登记。CLI 与 IDE 的同名工作目录不会被当作桌面聊天。新建工作对话使用 Antigravity 给 sidecar 配置的项目，具体工程路径随任务提供，文件操作遵从该宿主的正常权限。[Antigravity Hooks 文档](https://antigravity.google/docs/hooks/) · [Antigravity Sidecars 文档](https://antigravity.google/docs/sidecars/)

**执行了吗？文件在哪里？**　在原 Codex 聊天说「这个工程真的派工了吗？请列出每项状态，并给我最终文件的可打开链接。」Codex 按当前目录调用 `plan_runs`，再用 `plan_status` 查任务结果。草案、排队、已发出、已接单、完成分别对应 `draft`、`queued`、`sent`、`started`、`complete`。可在 `activity` 查看正式结项之前的文件交接与待授权事项。正式完成记录来自原负责人的 `work_finish`。只在聊天里讨论过的计划可能没有草案记录。升级前按项目名保存且没有工作目录字段的历史草案仍可凭原编号查询。

**投递恢复**　已有目标通过 `agentapi send-message` 唤起，新工作对话通过 `agentapi new-conversation` 创建。宿主的命令输出、该 sidecar 的原生创建事件，以及原聊天的 hook 都可确认新聊天编号。命令输出省略编号时，桥会在自己的事件目录中核对最初的完整派工消息和 MCP 服务名。进度页显示派工标题、已确认的聊天编号和接单状态。宿主回执有歧义时保留原票。目标编号确认后，确需重发时用 `plan_retry` 沿用原票。同一聊天按序接收多轮计划。绑定和投递状态保存在 `%LOCALAPPDATA%/HarnessBridge/dispatch.sqlite`。[Antigravity sidecar 事件目录](https://antigravity.google/docs/sidecars)

**已投递却没有接单**　Antigravity 拒绝原聊天的 `work_start` 时，这次接单请求即告结束。进度页显示最近一次拒绝的工具、时间和宿主步骤。同一张票在原聊天里再次调用时，新的拒绝会进入历史记录，投递次数保持不变。工具权限由原聊天所属的 Antigravity 工程管理。授权生效后，协调方可用原票重试，接单和交付由原负责人确认。[Antigravity 工程权限](https://antigravity.google/docs/projects#scoped-settings-and-permissions)

如果 `work_start` 报“未找到已投递的启动票据”，说明调用已经到达适配器。将错误里的任务库目录与派工服务的 `--data` 比对，修正两端的 MCP 服务名和目录后，用 `plan_retry` 重投原票。多套独立任务库应各用一个服务名。需要无人值守接单时，可在该 AGY 工程一次允许这个服务的 `work_start`、`work_next`、`work_finish`。这三项覆盖领取和提交，文件及命令仍遵循工程自身的权限设置。

新计划自动选聊天时，桥会核对已有工程绑定和聊天最近一次上报的工作区。原聊天移到了其他目录或明确卸载了工程，后续计划会重新匹配。原任务的票据继续指向原聊天。

**答复后如何续接**　等待中的 `work_next` 会收到 A2A 通知。SQLite 提交后，Windows 事件会同时通知对应的后台派工和进度监视进程。已确认空闲的 Antigravity 原聊天可以立即收到提醒；其活动状态未知时，后台保留 15 秒给原成员自行查收。Codex 原生投递会先检查目标聊天是否正忙。同一聊天按序处理，不同聊天可并发。进程重启或事件丢失时，后台会重新检查 SQLite。用 `plan_status` 可以区分宿主已接受提醒（`sent`）和成员实际领取（`received`）。[Antigravity Sidecar 接口](https://antigravity.google/docs/sidecars)

**如何验收原分工**　`plan_status.originalHandoff` 列出首次批准派工的每项任务、预期负责人和宿主、实际提交者和 `work_finish` 事件号。新增工作单列在 `additionalTaskIds`。负责人提交文件后，集成方核对交付源与最终包的文件哈希或提交号，并用最终版本独立复测。工作区只读时可用已经授权的工件目录交接文件，桥上传递路径和校验值。

**升级已有 Codex 聊天**　Codex 和 Antigravity 适配器提供 25 个 MCP 工具。仅项目通信的宿主只加载项目工具。已打开的聊天可能仍显示上一个版本。技能可通过 `--plan-preview` 在只读回合预览，确认后用 `--plan-file draft` 保存同一组任务。旧工具清单可通过 `--plan-file resume` 续接，通过 `--plan-query status` 只读查询。也可以在宿主的 MCP 列表重新加载 `harness_bridge`。

| 工具 | 用途 |
| --- | --- |
| `plan_preview` | 只读核对可派发的分工，返回工作项、起始任务和跨成员的交接。共同开发使用 `joint`，明确委派使用 `delegated`。 |
| `plan_targets` | 按工程目录和成员预览绑定、候选或待新建对话的标题。 |
| `plan_draft` | 保存或修订计划，记录具体的工作目录和目标策略。 |
| `plan_execute` | 确认展示的版本并派工。重复确认沿用同一次运行。 |
| `plan_runs` | 按目录查最近二十个计划，包含待确认、执行中和已完成的记录。 |
| `plan_status` | 查看投递、接单、工作对话标题、各项任务及实际交付。 |
| `plan_resume` | 在已确认计划的原聊天续接可领取的答复或依赖。按实际领取事件记录回执。 |
| `work_start` | Antigravity 凭启动票据接单，用 `work_next` 领取具体任务。 |
| `plan_retry` | 目标已知且回执不明时按原票据补发。 |

## 接入其他本机 harness

| 使用方式 | 启动适配器参数 | 确认计划后怎样接单 |
| --- | --- | --- |
| Codex 协调 | `--side codex` | 展示分工，按确认版本执行，查询问答和最终文件。 |
| Antigravity 桌面 | `--side antigravity` | 已安装的原生 sidecar 唤起已选聊天或创建专用聊天。 |
| Claude Code、Gemini CLI 及其他 stdio MCP 工作者 | `--side claude-code`、`--side gemini-cli` 或自定的小写宿主标识 | 已启动的工作聊天用 `work_listen` 按目录等待确认。接单后通过同一组项目工具收发。 |

1. 在发布目录运行 `Write-HostExamples.ps1` 生成指向本机可执行文件的配置。在 Claude Code 工程的 `.mcp.json` 合并 `configs/claude-code.json` 的条目。在 Gemini CLI 的 `settings.json` 合并 `configs/gemini-cli.json` 的条目。两端使用相同的本机数据目录。实际工具可用性和批准范围由各宿主管理。[Claude Code MCP](https://code.claude.com/docs/en/mcp) · [Gemini CLI MCP](https://geminicli.com/docs/tools/mcp-server/)
2. 在已启动的工作聊天说「用 harness_bridge 的 work_listen 等待当前工程已确认的工作，超时续等。接到后用 work_next 执行并交付。」桥按绝对目录和宿主匹配，只有同一宿主有多个角色时需要给出计划中的角色名。
3. 在 Codex 的计划中指定工作者，例如 `targets: [{"agent":"maker","host":"claude-code"}]`。也可先用 `plan_targets(workspace, agent, host)` 取得目标。回复「执行」后，已在等待的工作聊天自动领到本轮身份。尚未加入的宿主显示 `awaiting_join`。打开或唤起该产品自己的桌面聊天需要其原生接入。
4. 新宿主可先调用 `bridge_capabilities` 查看本适配器提供的功能。适配器以启动配置的宿主标识绑定获批角色。隔离验收 `hosts` 用独立 MCP 进程覆盖两种配置的通信流程。Claude Code 和 Gemini CLI 的产品登录、授权及桌面唤起需要分别做真机验收。

## 定位繁忙会话、问答和成品

为新宿主编写原生接入时，可以先在其本地插件中使用只读命令 `--plan-query runs <工程绝对路径> --data <数据目录>`，再用 `--plan-query status <draftId> --data <数据目录>` 核对工作。只有已确认的运行且该成员为 `awaiting_join` 时才需要触发该宿主的原生接口。以 `draftId`、宿主和角色组合去重，在对应的真实聊天中调用 `work_listen` 领取。原生接口的授权、目标聊天选择和送达回执需要针对该产品单独验证。

自动路由发现已绑定聊天正忙时，会在同一工程选择独立工作聊天，返回 `busy_workspace_chat`、目标标题和占用它的计划。待确认草案预留各自的目标。用户明确指定的既有聊天继续按顺序执行，`plan_status.deliveries[].waitingForDraft` 给出前序计划号。

`plan_status` 返回工程目录、协调成员、批准的结构化分工以及实际聊天。`activity.questions` 包含问题正文、答复、双方事件号和消费状态。`activity.recentMessages` 包含最近 32 条可见消息的前 600 字。旧计划中的问答也可以通过只读入口检查。

文件交付时，原负责人可以在 `project_send` 或 `work_finish` 中给出 `evidence.files`，每项包含绝对路径 `path` 和 64 位 `sha256`。同名文件更新时使用新的消息编号。发布负责人在正式产物上重新计算 SHA-256 并测试。`activity.handoffs` 保留作者、宿主、任务和版本。依赖任务完成后，下游领取工作时能从 `assignment.inputs[].evidence` 取得所用版本。

宿主拒绝结项时，原作者可用 `project_send` 向协调成员报告 `evidence.finishPermissionDenied=true`。文件仍可查，`activity.awaitingFinishPermission` 列出待授权任务，依赖继续等待该负责人的正式完成事件。旧版正文交接仍可从问答、消息和任务结果查阅。已有的文件交付不会在升级时自动补记为完成。

Antigravity 原生续接把“已接受提醒”和“原工作聊天已处理”分别记录。等候中的工作可由答复或依赖唤醒，定向新消息和提问也可触发提醒。已接受的提醒在一分钟后仍没被消费时，最多自动补发一次，沿用同一聊天、票据和事件。普通消息以工作成员确认的游标为收据。升级前的旧定向消息保留供查询，主动续接可按原事件处理。

## 手动加入项目

如果你要分别启动多个聊天，可以让每个参与聊天用 `project_join` 加入同一个项目。给每个聊天分配不同的成员名，例如 `lead`、`builder`、`reviewer`。同一宿主里的多个聊天也可以加入。

**给持有已定计划的 Codex 聊天**

> 作为 lead 加入 Harness Bridge 项目「搜索改版」。用 project_plan 发布我们刚确定的计划，写入仓库或工作树、涉及的文件、接口、约束和验收命令。把实现任务派给 builder，把依赖实现结果的验收任务派给自己，每项写清完成条件。在本轮持续调用 work_next，处理发给你的 question 时用 work_answer。领取验收任务后，读取依赖结果并实际验证，用 work_finish 交付。处理完一批事件后，把 cursor 作为下次 after；timeout 续等，complete 再收尾。

**给 Antigravity 工作聊天**

> 作为 builder 加入 Harness Bridge 项目「搜索改版」。在本轮持续用 work_next 领取和执行任务，从 assignment 读取上下文、验收条件和上游产物。需要同伴确认时用 work_block 给 lead 提问，继续处理其他可做任务。需要补充分工时用 work_assign，需要等子任务时用 work_defer。把共享决定用 project_send 写入项目，完成任务后用 work_finish 提交文件和验证结果。处理完事件后续传 cursor；timeout 续等，直到 complete。

要增加复核成员，在第三个聊天用新的成员名加入，并在分工中写同一个名字。可以先启动工作聊天，它会等候计划发布。两个聊天使用不同工作树时，在上下文和结果里写清工作树路径、分支或提交号，文件内容由对应的仓库提供。

| 工具 | 在协作中的用途 |
| --- | --- |
| `project_join(project, agent)` | 返回该成员的 `member` 句柄。后续调用使用自己的句柄。同一宿主重连时，用原项目名和成员名可恢复身份。 |
| `project_plan(member, plan, context, tasks)` | 原子发布已定计划和分工。任务字段为 `id`、`assignee`、`instruction`、`acceptance`、`dependsOn`。拒绝不存在的依赖和循环依赖。 |
| `project_context(member)` | 查看项目计划、共享记录、任务负责人、依赖和结果，也可找回与自己相关的提问、答复及进行中的任务。 |
| `project_send(member, key, text, to?, taskId?)` | 填 `to` 会定向送达，省略时追加到共享上下文。相同 `key` 和正文可安全重试。 |
| `work_assign(member, task)` | 在已有计划中增派工作。可以提前派给暂时离线的成员。 |
| `work_rework(member, taskId, completionEvent, feedback)` | 原协调者针对最近一次交付退回失败用例。同一反馈可安全重试。首次交付、反馈和新版工件保留在同一任务的 `activity.revisions`。 |
| `work_next(member, after?, waitSeconds?)` | 原子领取或恢复自己的一项工作，也返回本批定向事件和游标。默认阻塞 25 秒，单次上限 45 秒，可取消。 |
| `work_block` / `work_answer` | 按 `questionId` 向指定成员提问。权限等条件仍未就绪时，用 `resolved=false` 登记进展并保持阻塞。条件满足后答复同一问题，由原负责人续办。 |
| `work_defer(member, taskId, dependsOn)` | 已领取的任务等待指定子任务。所有依赖完成后，重新领取的任务会携带其结果。 |
| `work_finish(member, taskId, result)` | 交付实际结果，通知同伴，让依赖完整的下游任务可以开始。 |

在已绑定的 AGY 工程聊天中，确认单项委派后说「执行」。在同一聊天说「T9 现在在做什么」可以查看原负责人、目标聊天、最后一次观测到的动作及时间。交付时附文件、校验值和测试结果。在原聊天说「T9 的这个用例还失败，退回修」会把反馈挂回原任务。进度页的「动作与交付详情」保留历次产物，也提供原 Codex 聊天链接。

**等待与恢复**　`work_next` 返回 `work` 或 `resume` 时执行任务，返回 `events` 时处理消息与问题。只有在处理完当前批次后才传回该 `cursor`。重复读取可能重放同一批事件，写入时沿用原任务号、消息编号或问题编号。已经领取但尚未完成的工作会带原编号恢复。`timeout` 表示本次等候期限已到，已启动的成员可立即续等。`complete` 表示计划中的全部任务都已提交结果。

宿主需要保留一个正在执行的聊天回合来运行等待循环。关闭聊天或退出宿主后，已提交的任务和消息保存在本机。回来后说「以原成员名加入原项目，读取 project_context，然后继续 work_next 到 complete」。首次使用工具时，请处理宿主显示的授权提示。

**数据与通信**　每个项目在 `%LOCALAPPDATA%/HarnessBridge/projects/<项目摘要>/project.sqlite` 中保存计划、成员、事件游标、待办、阻塞问题和交付结果。SQLite 事务提交后，适配器通过经 Agent Card 核验、带认证的本机 A2A 1.0 消息唤醒在线等待者。每个适配器使用动态环回端口，项目成员可以超过两个。事件正文按收件人从项目库读取。若进程在提交后、通知前退出，等待者会定时复查已提交的记录。

## 运行两个窗口

在 Windows x64 发布目录双击 `Desktop/HarnessBridge.Desktop.exe`。左窗代表 Codex，右窗代表 Antigravity。需要 .NET 10 x64 Windows Desktop Runtime 和 ASP.NET Core Runtime。两者随 .NET 10 x64 SDK 一起安装。

1. 在左窗写一段多行文本，点「发送」。显示「已送达」时，右端已经把正文和任务号写入 SQLite。
2. 在右窗选中该记录，点「回复此条」，输入内容并发送。
3. 回左窗点「查收」，选中记录即可看到答复。也可以由右窗先发起。
4. 关掉右窗，再从左窗发送。重新双击启动程序会补开缺少的窗口。在左窗选中失败记录点「重试投递」，沿用原来的消息编号。

## 接入真实会话

发布目录的 `configs/codex.toml` 和 `configs/antigravity.json` 含发布时生成的绝对路径。移动发布目录后，在新目录运行 `.\Write-HostExamples.ps1` 重新生成配置。这个脚本只写发布目录下的示例。

- **Codex**。在桌面设置的 MCP 列表添加 stdio 服务 `harness_bridge`，或将 TOML 示例合并到 Codex 配置。可执行文件为 `Mcp/HarnessBridge.Mcp.exe`，参数依次为 `--side`、`codex`。[Codex MCP 文档](https://learn.chatgpt.com/docs/extend/mcp?surface=app)
- **Antigravity**。从 Customizations → Installed → MCP Servers 打开当前配置，把 JSON 示例中的 `harness_bridge` 条目合并到 `mcpServers` 下。参数为 `--side`、`antigravity`。保存后刷新该服务或打开新聊天。[Antigravity MCP 文档](https://antigravity.google/docs/mcp)

如需使用双向收件箱，在两个要配对的聊天里分别说「调用 harness_bridge 的 connect，session 用 联调」。先连接的一端可能返回 `peerReady=false`，同时 `listening=true` 表示它已能接收。两端都连接后，在 Codex 说「把问题发给 Antigravity」，在 Antigravity 说「查收并回复」，回 Codex 说「查收答复」。在各自聊天中处理宿主显示的工具授权。此收件箱的每个角色使用一个固定监听端口，为一对会话服务。宿主重启后，在原聊天用相同配对名再次连接。

| 工具 | 参数 | 返回与用途 |
| --- | --- | --- |
| `connect` | `session` 可省略，默认为 `default` | 启动本端，返回监听与对端就绪状态 |
| `send` | `text`，重试时带原 `messageId` | 返回投递状态、消息编号、收件端任务号 |
| `inbox` | 无 | 返回待回复请求和首次查到的新答复。待回复请求一直保留到回复 |
| `reply` | `taskId`、`text` | 完成对应的入站任务，对端下次查收会拿到原文 |

## 通信和本地数据

WPF 与 MCP 适配器共用 C# 通信核心。两端在 `127.0.0.1` 发布 Agent Card，使用官方 A2A 1.0 JSON-RPC 绑定和本机配对令牌。首次连接读取 `/.well-known/agent-card.json`，核对角色、配对名称和地址。业务请求复用 HTTP 连接。[A2A .NET SDK](https://github.com/a2aproject/a2a-dotnet) · [MCP C# SDK](https://csharp.sdk.modelcontextprotocol.io/concepts/getting-started.html)

- 接收端在一个 SQLite 事务里保存消息和任务号，提交之后响应 `SendMessage`。回复作为同一任务的文本 Artifact，通过 `GetTask` 返回。
- 「对端离线」表示本次无法建立投递连接。「送达待确认」表示已尝试投递但回执不确定。这两种状态都支持人工按原编号重试。接收端用唯一约束恢复已有任务号。
- 默认数据保存在 `%LOCALAPPDATA%/HarnessBridge/{demo|live}/<配对名摘要>/`。每端有独立数据库，保留已提交的消息、答复和投递状态。两个模式各使用一个端口对，演示为 46341/46342，真实会话为 46351/46352。需要并行测试时，两端传入一致的 `--data` 和 `--base-port`。

## 从源码构建

需要把工具交给其他 Windows x64 用户时，运行 `./Publish.ps1 -PortableArchive ./artifacts/HarnessBridge-Portable-win-x64.zip`。分发包按 .NET 依赖清单收录程序和 Windows x64 原生库，附带技能和通用配置模板。接收者完整解压后运行 `Write-HostExamples.ps1`，工程中的示例即可指向该机器上的安装路径。安装 Antigravity 原生派工时，`Install-Dispatch.ps1` 也会生成这些示例。

在含 `HarnessBridge.slnx` 的目录用 .NET 10 SDK 执行以下命令。发布脚本生成可执行文件和使用绝对路径的四份配置。

```powershell
dotnet restore HarnessBridge.slnx --locked-mode
dotnet build HarnessBridge.slnx -c Release --no-restore -m:1
.\Publish.ps1
```

`tests/Checks` 的八项回归检查使用上一步的发布目录。每次运行创建独立的测试目录和本机端口。`dispatch` 同时核对共同开发与明确委派、只读预览、跨成员交接，以及草案和实际接单的负责人、交付物与验收条件。投递测试使用隔离的 `agentapi` 检查确认、定向投递、同聊天排队、回执丢失和已有聊天的兼容入口。

双向派工、进度页、WPF、真实桌面对话，以及与 NexusRelay、agent-intercom 的同机协议往返实测，见[Windows 性能验收报告](docs/benchmark-results.md)。

```powershell
dotnet run --project tests/Checks -c Release --no-build -- reliability artifacts/check-data
dotnet run --project tests/Checks -c Release --no-build -- mcp artifacts/check-data artifacts/HarnessBridge-Windows/Mcp/HarnessBridge.Mcp.exe
dotnet run --project tests/Checks -c Release --no-build -- project artifacts/check-data artifacts/HarnessBridge-Windows/Mcp/HarnessBridge.Mcp.exe
dotnet run --project tests/Checks -c Release --no-build -- dispatch artifacts/check-data artifacts/HarnessBridge-Windows/Mcp/HarnessBridge.Mcp.exe
dotnet run --project tests/Checks -c Release --no-build -- reverse artifacts/check-data artifacts/HarnessBridge-Windows/Mcp/HarnessBridge.Mcp.exe
dotnet run --project tests/Checks -c Release --no-build -- hosts artifacts/check-data artifacts/HarnessBridge-Windows/Mcp/HarnessBridge.Mcp.exe
dotnet run --project tests/Checks -c Release --no-build -- launcher artifacts/check-data artifacts/HarnessBridge-Windows/Desktop/HarnessBridge.Desktop.exe
dotnet run --project tests/Checks -c Release --no-build -- ui artifacts/check-data artifacts/HarnessBridge-Windows/Desktop/HarnessBridge.Desktop.exe
```

UI 检查在发送方触发实际 WPF 按钮的 Click 事件，等到「已送达」的绘制帧处理完成后停止计时。独立的接收方窗口逐条提交 SQLite。预热 30 次，再测 300 条 1 KiB 中文消息，并核对收件数量。P95 目标为 50 毫秒。
