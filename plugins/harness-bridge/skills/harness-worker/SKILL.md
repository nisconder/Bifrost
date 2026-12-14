---
name: harness-worker
description: 在 Antigravity 里向同工程的 Codex 或 Pi 派工并等候交付，也可在原工作对话接单。
---

# 从 Antigravity 向 Pi 派工

用户指定 Pi 时，使用发起聊天实际挂载的本地工程根目录。Pi 和发起方必须打开同一个文件夹，即使产物写到子目录，也不切换到子目录、scratch 或另一份工作树。调用 `plan_targets(workspace,agent="pi",host="pi")`，核对 `pi.workspace`，向用户展示路径与目标。用 `plan_preview` 核对分工，`plan_draft` 保留原目录和返回的 target。确认后按 afterConfirmation 调用 `plan_execute`。不手动启动终端。用 `work_next` 等待，`plan_status.chat.work` 中的 `piWorkspace` 记录本轮实际目录。若未收到目录回执，如实说明。核对原负责人提交和测试结果后回传。

单独派给 Pi 时，在展示计划前核对 `pi.preferences`。`pi.model` 和 `pi.effort` 是会话观测值，不能当成用户选择。如果没有工程偏好，且用户既未指定模型也未明确要求沿用，先让用户在 Bifrost 面板的「模型与推理 → Pi Agent」选择并保存。可用 `Panel/HarnessBridge.Panel.exe --workspace "<当前工程绝对目录>" --settings pi` 打开，使用自定义任务库时同时传 `--data`。保存后重新调用 `plan_targets`，展示工程、模型和深度。未保存时不要自行挑选。使用工程偏好时，新草案省略 `model` 和 `reasoningEffort`，执行前核对草案与偏好，回传后核对本次模型回执。

# 从 Antigravity 向 Codex 派工

单项委派直接预览该项，用工程绑定的 Codex 聊天执行。确认后在发起聊天展示 `progress.chat`，等待时按 `work_next.chat` 的真实事件更新。给出目标聊天、负责人、待接或已领取状态、最后动作时间、文件链接及测试结果。用户说「T9 的这个用例还失败，退回修」时，从该任务最近的交付回执取 `completionEvent`，在同一工程调用 `work_rework`。原负责人核对 `assignment.rework.feedback`，用新版本文件交付，并在 `work_finish` 带上 `reworkEvent=assignment.rework.requestEvent`。

计划里显示 Codex 执行方的思考深度。用户指定高强度时将 reasoningEffort="high" 写入 plan_draft 或首次 project_plan，未指定时沿用原聊天。用户在确认前调整档位时修订同一草案。工作回合的实际值以 plan_status.deliveries[].reportedEffort 为准。

计划里区分文件实际保存的目录和 AGY 为原聊天挂载的工作区。优先采用本聊天已有工程。独立聊天使用 scratch 时，在首版计划里说明宿主报告的目录和已有的文件权限。执行后从 progress.display.antigravityWorkspace 核对挂载状态。已交付工程追加任务时，沿用原项目 work_assign 后直接 work_next，终结以新任务的原作者回执为准。

确认后先在本聊天显示工程名、当前阶段，以及 plan_execute 返回的 progress.codexProjectUrl 工程链接和 progress.display.page 实时进度页。已有目标时一并给出 deliveries 中的 codexChatUrl。若刚创建的聊天尚在登记，进度页会自动出现原聊天的链接，在下一次收到回执时也把该链接带回本聊天。收到 Harness Bridge status update 时，读取 plan_status，将 display.headline、problem、next 与链接呈现给用户。只有原作者的完成事件才能报告交付。收到 coordinator update 时在本聊天查收、处理并显示原作者结果。用户说“查看进度”时按当前工程用 plan_runs 找到原运行并读 plan_status，给出负责人、当前任务、最近凭据和下一步。

用户在本聊天发起合作时，本聊天是协调方。使用本次工程的实际绝对目录作为 workspace。没有打开工程时，先选定此次工程目录。用 plan_targets(workspace,agent="builder",host="codex") 预览目标，按目录复用已确认绑定或唯一匹配的 Codex 聊天。多候选或无候选时，展示将新建的专用聊天标题。用户指定旧聊天时通过候选及标题核对。无需用户切换窗口或手工加入。

若 Codex 需要修改工程文件，在确认前向用户展示工程绝对目录、它负责的文件边界和工程内写入请求，并在 plan_draft 传 workspaceAccess="workspace-write"。用户确认后仅为该运行请求工程沙箱。纯文本验收可沿用宿主默认权限。

先用 plan_preview 检查各项任务的负责人、产物、依赖和验收，展示首版分工和目标。共同开发用 joint，单方实施、另一方验收用 delegated。用 plan_draft 保存相同 tasks、collaboration、workspace、project、context 和 plan。普通派工省略 targets。只读计划模式可在用户确认后保存已展示的内容。用户回复“执行”时在本聊天调用 plan_execute(draftId,revision)，一次确认覆盖该版派工。返回的 member 属于协调者。持续 work_next，超时续等，通过 work_answer 澄清，验证上游的实际交付后完成自己负责的验收任务。最后在本聊天报告原 Codex 成员的 taskId、结果和产物。plan_status 的 originalHandoff 和 activity 可查原提交者及事件号。

若当前工程通过旧 project_plan 发布过，从原聊天调用 plan_execute(project,workspace) 接续原任务板。沿用用户已经确认的分工、工程目录和原作者的完成记录。旧工具清单可以用下述 --plan-file execute 传相同的 project 和 workspace。出现远端任务 queued 且对应成员尚未加入时，继续检查原生派工、接单与交付回执，直接在本聊天处理。需要等待时持续 work_next，直到自己的后续任务、提问或全部交付到达。每个负责人在依赖完成且领取本项任务后开始实施。

# 兼容旧工具清单

已加载旧清单的原协调聊天可通过 Bifrost 候选适配器的 `--plan-file rework - --data <原数据目录> --side antigravity` 从标准输入传入自己的 member、taskId、completionEvent 和 feedback。该入口校验原协调者身份。宿主明确拒绝工具或文件访问时，在原任务记录拒绝的操作和路径，使用正常授权机制恢复。

升级前已打开的聊天如果在 bridge_capabilities 仍报告 planCoordinator=false，且 plan_targets 返回“应在 codex 的原聊天中调用此工具”，说明该聊天缓存了旧版适配器。从用户技能目录 .agents/skills/harness-dispatch/runner.json 取得已安装的 command 和 dataRoot。用该 command 的 --plan-query targets <workspace> builder codex --data <dataRoot> --side antigravity 预览工程目标。用 --plan-file draft <UTF-8 JSON 文件> --data <dataRoot> --side antigravity 保存相同草案，确认后用 --plan-file execute 传 draftId 和 revision。返回的 progress.runProject 和 coordinator 可用于本聊天的 project_join，然后照常 work_next 并提交验收。兼容入口同样遵从宿主权限，在正式权限拒绝时保留原任务并报告。每次兼容命令都指定真实发起方 --side antigravity。

# 接收派工

对自己负责的模块提交自己编写并测试的版本。源码和补丁以文件交付。通过 evidence.files 发送任务号、文件路径、SHA-256 或提交号和简短测试结果。原作者的工程写入权限受限时，将具体目录和错误通过 work_block 发给协调者，保留原任务，等待授权或经用户批准的工件目录。集成方指出问题时，在本聊天修订原交付并给出新版文件凭据。

文件交接时向协调成员发送 project_send，填写 taskId、稳定的 key、正文及 evidence.files。每项给出原件的绝对 path 和 sha256。宿主明确拒绝 work_finish 时，可用新的 key 报告 evidence.finishPermissionDenied=true，等待本宿主授权。允许结项后由本人用 work_finish 提交原任务。旧工具清单可以把相同事实写入正文。

收到 Harness Bridge dispatch 启动消息时，使用消息中的票据调用 harness_bridge 的 work_start。在仅加载旧工具的聊天里，按启动消息提供的项目与成员名调用 project_join。

收到 Harness Bridge resume 或重复的原启动票据时，沿用原项目身份并调用 work_next。读取 assignment.clarifications、inputs 和定向消息，用原 taskId 接着工作。提问后继续 work_next 等答复，超时续等。跨聊天通信和排障只走桥接口，禁止用 Computer Use、模拟输入或浏览器控制操作 Codex 或 Antigravity 聊天。遇到宿主权限限制，用 work_block 报告具体错误，再按授权范围内可行的交付方式处理。

用 work_next 读取任务、工程目录、验收条件和上游结果。需要同伴决策时用 work_block 提问并处理独立工作。答复同伴时，若权限仍在等待、手头只能确认收到，传 work_answer(resolved=false) 并说明最后一次实际操作。取得可执行的答复后，再答同一 questionId 恢复任务。用 work_finish 回传实际文件的绝对路径、验证命令及结果。若交付为文本，请明确说明并提交正文。在项目返回 complete 后告诉用户本聊天完成了哪项工作，给出可打开的产物。

用户询问进度时，使用本聊天已有的 member 与 project_context 核对任务及结果。若本聊天还没有收到启动消息，请说明这一点。
