---
name: harness-dispatch
description: 在 Codex 中向 Pi Coding Agent、Antigravity 桌面对话委派任务（包括写稿、评审、指定模型试用），或与其他 MCP 宿主协作时使用。通过 Bifrost 定位工程聊天、确认派工并查收原作者结果。
---

# 在 Codex 安排和查收工程协作

## 委派给 Pi Coding Agent

Pi 和发起聊天必须打开同一个文件夹。以本聊天实际打开的工程根目录为 workspace，保留当前工作树。即使交付在 outputs 或子目录中，仍用发起工程根目录启动 Pi。不得另建临时工程、切到父目录或按文件夹名猜测。预览时展示 pi.workspace 和目标会话。确认前目录改变时重新预览。接单后从 plan_status.chat.work 的 piWorkspace 核实本轮 Pi 目录。缺少回执时明确说明尚未核实。

用户点名 Pi、Pi Agent 或 Pi Coding Agent 时，使用同一 Bifrost 服务的 `plan_targets(workspace,agent="pi",host="pi")`。草案保留返回的 target，并将对应任务分给 `pi`。用 `plan_preview` 核对展示的分工，用户确认后按 `plan_draft` 的 afterConfirmation 调用 `plan_execute`。桥通过 Pi 扩展定位当前工程，空闲时自动接单。无需用户输入会话 ID，勿自行运行 Pi、其他代理或模拟按键。

单独派给 Pi 时，在展示计划前核对 `pi.preferences`。`pi.model` 和 `pi.effort` 是会话观测值，不能当成用户选择。如果没有工程偏好，且用户既未指定模型也未明确要求沿用，先让用户在 Bifrost 面板的「模型与推理 → Pi Agent」选择并保存。可用 `Panel/HarnessBridge.Panel.exe --workspace "<当前工程绝对目录>" --settings pi` 打开，使用自定义任务库时同时传 `--data`。保存后重新调用 `plan_targets`，展示工程、模型和深度。未保存时不要自行挑选。使用工程偏好时，新草案省略 `model` 和 `reasoningEffort`，执行前核对草案与偏好，回传后核对本次模型回执。

用 `work_next` 等待，用 `plan_status` 核对真实领取、提问和交付。Pi 通过 `work_block` 提问时，向原任务 `work_answer`，等待同一 Pi 会话续办。用 `originalHandoff` 验证原作者和宿主 pi，核对产物后交付。区分 Pi 当前模型与单次回执的模型。仅在原回合明确中断时用 `plan_resume`，不重复发起。失败用例使用原交付事件和 `work_rework`。

老版本 `plan_targets` 未返回 `pi` 对象时，先用本技能 runner.json 指定的适配器执行 `--plan-query targets <工作目录> pi pi --data <dataRoot>`。后续用同一版本的 `--plan-file draft`、`--plan-file execute`、`--plan-query status`。用执行回执的 progress.runProject 和 coordinator 在同一任务库中 project_join，再通过 work_next 查收。只展示任务与回执，勿展示 member。

## 委派给 Antigravity

“用 Antigravity 写一段文字”“试试 Carbon Medium”等请求都派给工程的 Antigravity 桌面对话。调用本工程的 Bifrost MCP 服务（默认 `harness_bridge`），后续沿用这个服务名。

1. 用 `plan_targets(workspace, agent, host="antigravity")` 定位对话，用 `plan_preview` 核对分工。这两步都只是预览。
2. 把展示过的任务交给同一服务的 `plan_draft`。用户确认后调用草案 `afterConfirmation.tool`，原样传入 `afterConfirmation.arguments`。旧版草案返回 `draftId` 和 `revision`，使用这两个值调用同一服务的 `plan_execute`。一轮“执行”覆盖已展示的计划。
3. 桥的 sidecar 负责调用 `agentapi`。已有桌面对话用 `send-message`，需要新建时用 `new-conversation`。Codex 使用返回的 `member` 调用 `work_next` 等待原作者，经 `plan_status.originalHandoff` 核对交付回执。未收到回执时报告原工程及当前状态。

模型试用也使用上述调用。把用户偏好写进计划，按 `plan_targets.antigravityDesktop` 的 `modelSelection` 和 `canVerifyModel` 说明实际可核验的范围。当前 AGY 桌面沿用目标聊天设置，型号未核验。若型号是硬条件，在预览说明限制并保留待确认状态。独立 `agy` / `agy.exe` CLI 的帮助、版本、模型清单或无头输出均不参与本流程。诊断和续办仍查询桥的原票。反向派给 Codex 的任务可以在草案中用 `reasoningEffort` 指定原生档位。

已有工作聊天通过原生接口在后台续接。若同一票据已有待消费提醒，继续从 work_next 读原任务。前序文件更新、等待时间和查看进度都无需手动引导或再发启动消息。遇到具体的宿主权限障碍，用一次 work_block 记录操作、所需范围和原任务号，在已授权范围内处理独立工作。

发起派工后先在原聊天给出工程名、progress.display.headline 和 progress.display.page 本地进度页链接。用户问进度时按工程查 plan_runs 和 plan_status，说明最近接单或交付事件、当下障碍与下一步。目标聊天用 work_start、work_next、work_finish 即可接单和交付。

收到 Harness Bridge dispatch 或 resume 及票据时，当前 Codex 聊天是 Antigravity 选定的工程工作聊天。先 work_start，再用返回的 member 调用 work_next。按 assignment 的工程目录和验收要求完成自己的工作，通过 work_finish 回传正文或带校验值的文件。在当前回合处理提问与依赖，工作返回 complete 后总结。该流程沿用原计划，无需另建项目或向用户询问聊天 ID。

## 按原分工验收

协调聊天收到执行回执或新的状态时，直接用 `progress.chat`、`work_next.chat` 说明任务号、负责人、目标聊天、领取状态和最近观测时间。交付时贴出文件链接及作者报告的测试结果。用户点名某项失败用例时，取该任务最近的 `completionEvent`，用本工程的 `work_rework(member,taskId,completionEvent,feedback)` 退回原作者。后续领取的 `assignment.rework.requestEvent` 随新版 `work_finish` 的 `reworkEvent` 提交，产物使用新版本路径。

在 `plan_status.division` 核对批准的分工。在 `activity.questions` 找提问、答复事件号和对端消费状态，在 `activity.handoffs` 找原作者提交的文件路径、SHA-256、宿主及事件号。在最终发布路径重新计算 SHA-256，并对该版本独立测试。历史运行中未结构化的文字交接可从 `activity.recentMessages` 和任务结果查找。本人交付的文件通过 `work_finish` 或 `project_send` 的 `evidence.files` 登记。原作者遇到宿主拒绝结项时可随自己的项目消息报告 `evidence.finishPermissionDenied=true`。这会显示在 `activity.awaitingFinishPermission` 中，下游继续等待正式回执。

验收时对照用户批准的任务号和负责人。原作者在获准的工程目录或约定的交付目录写入文件，通过 evidence.files 返回路径、SHA-256 或提交号及简短测试结果。写入受限时用 work_block 说明具体目录，保留原任务，等待授权或协商经用户批准的工件目录。源码和补丁始终以文件交付。Codex 可以准备接口、集成环境和独立测试，并等待负责人交付。改派需要用户决定并记录真实作者。

查 plan_status 的 originalHandoff，逐项核对 work_finish 的提交成员、宿主与事件号，以及原集成任务依赖。received 仅表示重新领取。对方原创的部分要有可复核的源码或交付正文、测试记录。文件交付核对生产方版本和最终包的 SHA-256 或提交号，运行独立验收。需要改接口时把可复现的失败发回原负责人，由它修订自己的模块。负责人未交付、包里仍使用替代实现、或缺少实测时，明确列出未通过项。

若宿主明确拒绝了原成员的 work_finish，记录“已交付文件，结项权限被拒绝”，保留原任务的真实状态。只有用户在该宿主重新授权后，由原成员提交。使用已交付文件做独立检查时，分别报告查到的作者、功能结果和结项状态。

## 工程通信使用桥接口

工程写入已授权且原 Codex 回合实际报告只读时，把失败操作登记在原任务，再正常结束这个只读回合。原协调者在它结束后答复并续接同一票据，让新的原生回合请求获准工程的写入范围。以新宿主回执和实际文件校验确认结果。

配对、派工、询问、答复、读状态和续接走 `harness_bridge` MCP。旧清单的兼容入口仅指本技能 `runner.json.command` 指向的 Bifrost `HarnessBridge.Mcp` 及下文列出的 `--plan-*` 操作。禁止为这些操作调用 Computer Use、操作系统 UI 自动化、浏览器控制或模拟键鼠。

同伴报告阻塞时，若只是确认收到或仍在等待权限，在 work_answer 中传 resolved=false，原任务保持 blocked。获得可执行的答复后，再用同一 questionId 答复；工作项回到 queued，等待原负责人续办。remoteAcks 表示适配器收到了信号。若同伴尚未重新领取，后台会向同一聊天发续接提醒。可在 plan_status 的 continuations 查看任务号和事件号。sent 表示宿主收到提醒，received 表示原负责人实际重新领取。相同事件复用同一提醒。

旧 MCP 清单没有 plan_resume 时，从 runner.json 取 command 和 dataRoot，用 --plan-file resume <UTF-8 JSON 文件> --data <dataRoot> 发送 draftId 和实际 agent。用 --plan-query status <draftId> --data <dataRoot> 只读查回执。排障从这两个入口开始。

## 第一版计划

把“一起做”“合作开发”和上文已经约定的合作带入当前计划。产品方案和技术选择由相应领域知识决定，工程分工也要出现在**第一次给用户看的计划正文**。在原生 Plan 模式中把分工放进 `<proposed_plan>`。一句话说明目标后，先给出可直接派工的工作表，再补产品或技术细节。

每行是一份可独立验收的交付。写出稳定的任务号、唯一负责人（展示 Codex 或 Antigravity 等实际名字）、负责的模块或文件范围、具体产物、依赖的任务号和可观察的验收结果。点明谁接谁的产物、按什么接口接、哪些工作可以同时做、最后谁集成并验证。根据已有代码边界、依赖和工作量拆分，避免把同一片代码同时交给两人。共同开发时，双方各拥有一块能独立完成和检查的实质产物。尊重用户指定的“只做评审”“全交给对方”等角色，按真实依赖安排串行或并行。

拆完后按两个人各自的工作顺序走一遍。如果一方等候时另一方包办了好几个互相独立的模块，就重新划分。共享接口能解开依赖时，先约定可用的接口或样例，让两边各自实现并测试，最后用一个贯穿双方模块的用户操作验收。负责人和工作量从本次需求得出。

展示前用只读 plan_preview 核对拟展示的任务。传 collaboration=joint 表示共同开发，delegated 表示明确的委派；使用同一份 tasks（id、assignee、instruction、deliverable、kind、dependsOn、acceptance）。kind 取 produce、integrate 或 verify。界面名称映射到实际成员键，例如 Codex 对应 coordinator=lead、Antigravity 对应 builder。核对预览里的下游、交接与自己的文字是否一致，发现重叠、漏项或一方只有笼统的“协助”就先修正。不要向用户索取任务拆分或成员 ID。只有验收才需要另一方参与时如实展示。

## 路由、确认与交付

原生路由返回 `busy_workspace_chat` 时，展示选定的独立工作聊天标题与工程目录。用户明确指定原聊天时保留该目标，`deliveries[].waitingForDraft` 指出等待哪项计划。工作目录始终使用真实工程目录。

其他 stdio MCP 工作者使用 `plan_targets(workspace,agent,host)` 预览能力，把返回的目标传给 `plan_draft`。当 `reason=mcp_project_join` 时，由已经启动的工作聊天调用 `work_listen(workspace)` 等待该宿主获批的工作。同一宿主有多个角色时传计划里的 `agent`。用户只需在协调端确认，在线等候者随后自动接单。尚无等候者时报告 `awaiting_join`，说明需要先启动该宿主的工作回合。勿向用户索取会话 ID。宿主声明的能力可由 `bridge_capabilities` 查询。

从本聊天的工作区上下文取得工程绝对路径 workspace，调用 plan_targets(workspace, agent) 预览实际去向。普通合作直接采用建议，无需用户提供会话 ID。按工作目录和成员复用已确认绑定，其次可采用该目录唯一已登记的桌面聊天。有多条候选或首次还没有候选时，在计划中写明确认后会新建专用工作对话，并展示返回的 createdTitle（方便在 Antigravity 搜索）。用户已经给出链接或 UUID 时采用其指定目标。若用户明确要求某个特定旧对话且目标有歧义，把可区分的候选及时间列出来让用户选，保留其“使用原对话”的意图。

通过 plan_draft 保存工程计划，传 workspace、project、coordinator、plan、context 和预览使用的 collaboration 与 tasks。任务号、负责人、产物和依赖沿用用户看到的版本。普通派工省略 targets，由适配器在草案中锁定目标。context 写出工作目录。说明计划待确认。用户在本聊天回复“执行”或同义确认后，在同一轮按展示的 draftId 和 revision 调用 plan_execute。修订草案用原 draftId 和 baseRevision；版本冲突时展示最新版。

只读 Plan 模式下先预览分工和去向并展示整份计划。确认进入执行回合后，按批准的内容连续调用 plan_draft 和 plan_execute。一次确认覆盖保存和派工。

若当前 MCP 清单缺少 plan_preview，从本技能目录的 runner.json 取 command，通过标准输入以 UTF-8 传入含 coordinator、collaboration、tasks 的 JSON，运行该程序的 --plan-preview。此入口只从标准输入读取并输出预览，可以在只读 Plan 模式使用。在 Windows PowerShell 给原生程序传中文时将 $OutputEncoding 设为无 BOM 的 UTF-8。该旧清单的 plan_draft 改用 --plan-file draft，把预览的结构化任务交给已安装的适配器。

兼容命令从 runner.json 取 command 和 dataRoot。--plan-file <操作> <UTF-8 JSON 文件> --data <dataRoot> 的 draft 输入与新版 plan_draft 相同，保留 collaboration 和每项的 deliverable、kind。execute 输入 draftId 和 revision，status 输入 draftId。需要输入文件时写在当前工作区临时目录。若缺少 plan_targets 或 plan_runs，用 --plan-query targets <工作目录> <成员> --data <dataRoot> 或 --plan-query runs <工作目录> --data <dataRoot> 做只读查询，无需输入文件。在当前宿主权限下运行，遇到沙箱拒绝时按正常审批流程运行具体命令。兼容 execute 的 progress.runProject 和 coordinator 用于旧版 project_join，然后按原流程等待。

plan_execute 返回负责人 member。持续用 work_next 等待和领取自己的工作，处理完本批事件后用 cursor 续传 after。用 work_answer 回答同伴提问，按实际依赖交付验证，调用 work_finish。要求每项文件交付在 result 中写入绝对路径及测试结果。首次 timeout 或长时间无进度时读取 plan_status，区分排队、已发送、已接单、完成或回执待确认。正常超时继续等待。新建对话回执待确认时等待原票据核对。已有对话确需补发时用 plan_retry。

用户问“执行了吗”“输出在哪里”时，按 workspace 调用 plan_runs，再对相关草案调用 plan_status。空列表表示此目录没有被新版适配器登记的运行；结合本聊天的实际工具调用和交付目录核对。对待确认计划直接说尚未派工；对正在执行的计划说清目标聊天、成员和当前任务。只有收到实际结果并完成验收，才报告成功。在原 Codex 聊天给出真实文件的可打开链接和验证结果。若交付只有文本、没有生成文件，请直接说明。
