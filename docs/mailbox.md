# 双窗口演示和双向收件箱

[返回首页](../README.md) · [桌面聊天自动派工](quickstart.md) · [任务协议](protocol.md)

需要验证本机能否收发中文多行文字时，用两个演示窗口。只想让两条真实聊天互相提问时，用同名收件箱。需要自动分工、依赖、返工和交付记录时，直接走[工程派工](quickstart.md)，无需先配对收件箱。

## 两分钟试跑

安装 [.NET 10 x64 桌面和 ASP.NET Core 运行时](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)，双击 `Desktop\HarnessBridge.Desktop.exe`。左右两个 WPF 窗口各自运行在独立进程里，代表 Codex 和 Antigravity。此步骤不调用模型。

1. 左窗输入两行中文并点「发送」。看到「已送达」说明右端已把正文和任务号提交到 SQLite。
2. 右窗选中记录，点「回复此条」，输入答复后发送。
3. 左窗点「查收」，选中原记录核对正文、任务号和答复。交换方向再试一次。
4. 关闭右窗，从左窗再发一条。重新双击启动程序可补开缺少的窗口。选中失败记录，点「重试投递」，核对右窗只出现一条新消息。

## 在两个真实聊天里分别说什么

按[接入指南](quickstart.md)合并 Codex 和 Antigravity 的 MCP 配置。用同一个配对名，两边各自调用一次 `connect`。

| 在哪里说 | 发给聊天的指令 |
| --- | --- |
| Codex | 用 harness_bridge 的 connect，session 设为「联调」。告诉我 listening 和 peerReady。 |
| Antigravity | 用 harness_bridge 的 connect，session 也设为「联调」。 |
| Codex | 用 send 发送「请把 BF-83 原样回给我」。保留消息编号和对方的任务号。 |
| Antigravity | 用 inbox 查收，按收到的 taskId 调用 reply，原样回复标记。 |
| Codex | 用 inbox 查收刚才的答复。核对任务号和 BF-83。 |

先连接的一端可能同时返回 `listening=true` 和 `peerReady=false`。本端已经开始监听，另一端还未就绪。每端的默认端口只服务一对会话。宿主重启后，在原聊天使用原配对名重新连接。

## 四个工具和重试语义

| 工具 | 参数 | 结果 |
| --- | --- | --- |
| `connect` | `session`，默认 `default` | 监听状态和对端就绪状态 |
| `send` | `text`，重试时加原 `messageId` | 消息编号、投递状态、收件方任务号 |
| `inbox` | 无 | 未回复请求会继续显示，已查到的新答复返回一次 |
| `reply` | `taskId`、`text` | 在入站的原任务上写入答复，发送方下次查收可见 |

**对端离线**表示无法建立连接。**送达待确认**表示已经尝试发送，回执仍不确定。两种情况都用原正文和原 `messageId` 重试。收件方通过唯一约束找到之前的任务，避免重复投递。

## 通信与数据位置

本机端点绑定 `127.0.0.1`，使用 [A2A .NET SDK](https://github.com/a2aproject/a2a-dotnet) 的 A2A 1.0 JSON-RPC 和本机配对令牌。连接时读取 `/.well-known/agent-card.json`，核对角色、配对名和地址。后续复用 HTTP 连接。收件端提交事务后才响应 `SendMessage`。答复保存在同一任务的文本 Artifact，发件端通过 `GetTask` 取回。

| 模式 | 默认端口 | 默认数据目录 |
| --- | --- | --- |
| 演示窗口 | 46341、46342 | `%LOCALAPPDATA%\HarnessBridge\demo\<配对名摘要>` |
| 真实聊天收件箱 | 46351、46352 | `%LOCALAPPDATA%\HarnessBridge\live\<配对名摘要>` |

并行测试时，两端应使用相同的 `--data` 和 `--base-port`，并与其他测试对隔离。数据库内包含消息正文和本机配对信息，请勿随公开示例或日志一起分发。
