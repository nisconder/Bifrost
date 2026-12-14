# Bifrost

**在一个聊天里分工、跟进和验收。** 用 Bifrost 协调同一台 Windows 电脑上的 Codex 和 Antigravity。你在发起聊天确认计划，原负责人在工程里完成任务，交付记录和测试结果回到发起方。

[下载 Windows 版](https://github.com/nisconder/Bifrost/releases) · [首次安装](docs/quickstart.md) · [查看示例](https://github.com/nisconder/Bifrost/tree/main/examples) · [排查卡点](docs/troubleshooting.md) · [性能实测](https://github.com/nisconder/Bifrost/blob/main/docs/benchmark-results.md)

| 版本 | 可以做什么 |
| --- | --- |
| [v0.2.0](https://github.com/nisconder/Bifrost/releases/tag/v0.2.0) | Codex 与 Antigravity 双向派工，原聊天问答和返工，本地 HTML 进度页，其他 stdio MCP 宿主手动接入 |
| 本地预览 | [协作面板](docs/panel.md)、[Pi 同目录派工与工程选模](docs/hosts.md#pi)、[Grok 桌面续办](docs/hosts.md#grok)。本次公开使用说明和[Pi 实测](docs/pi-verification.md)，预览功能的实现仍在本地 |

![Bifrost 协作面板。Antigravity 发起，Codex 已领取 T9，T10 正在等待 T9。](docs/panel-working.png)

*预览版面板，画面来自隔离测试工程。右上角的 1 / 3 表示只有 T1 已交付。T9 已领取，T10 仍在等它。*

## Codex 和 Antigravity 互相派工

在解压目录运行 `.\Install-Dispatch.ps1`，按[首次安装](docs/quickstart.md)把生成的两份 `harness_bridge` 配置分别合并到 Codex 和 Antigravity。两端打开同一个工程目录，然后在发起聊天说出需求。例如，在 Antigravity 里输入下面这段话。

> 用 Bifrost 和 Codex 一起做中文搜索。Codex 负责标题、正文匹配和单元测试，你负责结果高亮和集成验收。先列出双方会改的文件、交接接口、依赖和验收方法，等我确认。

核对工程目录、目标聊天和分工，回复 **执行**。已有绑定会优先复用。需要新建专用聊天时，先在计划里确认去向。宿主可能要求首次授权。一般无需填写会话 ID，也无需手动转发启动消息。

## 从当前聊天派给 Pi（本地预览）

1. [接入 Pi 扩展](docs/hosts.md#pi)。只需配置发起方的 MCP 和 Pi 扩展，Codex 或 Antigravity 均可发起。
2. 在[协作面板](docs/panel.md#pi-settings)选中当前工程，打开「模型与推理 → Pi Agent」。点「请选择模型」，搜索并选好型号，再选推理深度，点「保存工程默认值」。
3. 回到发起聊天，发送下面这段话。确认模型、档位和两个目录都正确后，回复 **执行**。

> 用 Bifrost 把 T1 交给 Pi，按当前工程已保存的模型和推理深度执行。让 Pi 用相对路径读取 README.md 的首个标题，原样回传，不改文件。先展示发起目录、Pi 目标目录、模型和档位，等我确认。缺少工程偏好时先让我选。

到「任务进度」核对 Pi 实际回报的工程根目录，在「交付与文件」查看 T1 的原提交者和结果。专用 Pi 会话完成后可能切回旧模型。要判断本次用了什么，查 **T1 的模型回执**。[查看真实派工的时间线和复测方法](docs/pi-verification.md)

## 做到哪了

在原聊天直接问，或让它给出本次运行的 [HTML 进度页](docs/protocol.md#progress)。预览版还可以打开 `Panel\HarnessBridge.Panel.exe`。

| 你想知道 | 在原聊天里说 | 在预览版面板里看 |
| --- | --- | --- |
| 谁接单了 | T9 谁在做？给我原聊天、最近动作和时间。 | 「任务进度」里的负责人、领取记录与活动时间线 |
| 为什么停了 | 哪一步在等谁？列出已经确认的阻塞原因。 | 「需处理」和「问答」 |
| 文件在哪里 | 给我最新交付文件的链接、改动摘要和实测结果。 | 「交付与文件」里的版本、文件和回执 |
| 怎么退回 | T9 搜索重复标题时漏了第二条。退回原负责人修，保留第一版。 | 原任务的退回原因、新版本和复测结果 |

**已投递只说明消息发了出去。** 任务要有领取记录才算接单。收到文件后，还要核对原负责人提交的回执和实际测试结果。

## 支持哪些宿主

| 宿主 | 接单方式 | 模型和推理深度 |
| --- | --- | --- |
| Codex | 按工程复用聊天，或创建专用聊天 | 草案可指定推理深度，实际设置以宿主回执为准。预览版面板可设工程默认值 |
| Antigravity 桌面 | 由桌面后台服务唤起工作聊天 | 在目标聊天里选择 |
| Pi Coding Agent（预览） | 扩展连接当前会话，或按配置启动专用会话 | 面板读取 Pi 的模型清单，可为单独派给 Pi 的计划设默认值 |
| Grok Build 桌面（预览） | 工程聊天先接入，已待机的聊天可续办。仅打开预填消息仍待领取 | 在目标聊天里选择 |
| 其他 stdio MCP 宿主 | 已运行的工作聊天通过 `work_listen` 等待 | 由宿主决定 |

Bifrost 用本机 MCP 适配器、SQLite 任务板和 A2A 通知协调工作。源码留在获准的工程目录，桥上传递文件路径、SHA-256 和简短测试结果。宿主各自管理登录、模型调用和文件权限。

[在线图文手册](https://github.com/nisconder/Bifrost/tree/main/docs) · [架构和工具索引](docs/protocol.md) · [双窗口收发演示](docs/mailbox.md) · [构建、示例和性能验收](docs/development.md) · [MIT 许可](LICENSE) · [第三方说明](THIRD-PARTY-NOTICES.txt)
