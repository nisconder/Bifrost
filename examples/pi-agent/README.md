# Pi Agent 跨夜工时

2026 年 12 月 14 日，Windows 上的 Pi 1.8.0 使用 `openrouter/moonshotai/kimi-k2.7-code` 和 `medium` 完成两组本机协作。输入的首行是每轮随机生成的标记，各时间段按分钟计。同一时刻起止计 0 分钟，结束早于开始计入次日。

| 会话 | 过程 | 结果 |
| --- | --- | --- |
| A | 领取 T1，提交事件 7。结项后追加 T3，提交事件 14。关闭进程，再退回 T3，原会话在 Windows Terminal 恢复，提交事件 19。 | 33、163、383 分钟，三次均核对了文件里的随机标记。 |
| B | Pi 读入 `shifts.txt`，通过 `work_block` 询问休息时间。Codex 在原任务答复 23 分钟后，Pi 续办，写入 `pi-result.json` 并交付。Codex 在 T2 复算并登记文件散列。 | 155 + 46 − 23 = 178 分钟。Pi 交付事件 13，Codex 验证事件 15。 |

在此目录运行 `node verify.mjs`。脚本会复算工时、比对交付文件的 SHA-256、检查记录中的宿主和事件顺序。事件号仅在各自工程内有序。为便于公开核对，记录使用 A、B 代替实际聊天编号。离线校验范围限于保留的文件和回执摘要。

## 复测本机扩展

从源码编译后，在仓库根目录执行下列命令。测试会启动真实的 Pi 进程、扩展和两个 Bifrost MCP 进程。模型端使用回环地址上的固定响应，验收模型和推理档位的切换、恢复以及工具调用。测试在临时目录使用独立 Pi 配置，不会操作桌面聊天。

```powershell
$bridge = '.\src\Mcp\bin\Release\net10.0\HarnessBridge.Mcp.exe'
node tests/acceptance/pi_local.mjs $bridge codex
node tests/acceptance/pi_local.mjs $bridge antigravity
```
