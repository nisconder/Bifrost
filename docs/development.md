# 构建、示例与验收

[返回首页](../README.md) · [安装程序包](quickstart.md) · [协议和数据](protocol.md)

本页的命令在 **Windows x64 源码仓库根目录** 执行，当前目录应有 `HarnessBridge.slnx`。如果下载的是编译好的程序包，直接按[首次接入](quickstart.md)配置即可。源码、示例和基准报告可在 [Bifrost 仓库](https://github.com/nisconder/Bifrost) 查看，功能和测试记录按各自版本区分。

`v0.2.0` 对应的源码可构建 Codex、Antigravity 和双窗口演示，预览版才包含 Pi、面板以及 Grok 桌面续办。如果仓库中没有 `Install-Pi.ps1` 和 `src\Panel`，请跳过本页标为预览的部分。

## 构建一个本机包和一份便携包

安装 [.NET 10 x64 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)，在 PowerShell 中执行下列命令。

```powershell
dotnet restore HarnessBridge.slnx --locked-mode
dotnet build HarnessBridge.slnx -c Release --no-restore -m:1
.\Publish.ps1 -PortableArchive .\artifacts\Bifrost-win-x64.zip
Get-FileHash .\artifacts\Bifrost-win-x64.zip -Algorithm SHA256
```

| 产物 | 使用场景 |
| --- | --- |
| `artifacts\HarnessBridge-Windows` | 本机构建。`configs` 使用本机绝对路径。只要本机包时运行 `.\Publish.ps1` |
| `artifacts\Bifrost-win-x64.zip` | 按依赖清单选取程序和 Windows x64 原生库，附带文档、配置模板、技能和扩展。接收方解压后要在自己的机器上生成配置 |

在一份新目录中解压 ZIP，核对程序、模板和 `README.md`。旧版打包脚本只附带架构图，完整文档见[在线手册](https://github.com/nisconder/Bifrost/tree/main/docs)。预览版附带离线文档和截图。运行 `.\Write-HostExamples.ps1` 后，检查两端配置是否指向**解压后**的同一个适配器。只做便携包检查时无需安装到日常聊天。

## 隔离回归

先按上节构建。以下命令根据当前源码选择用例，每个用例都在指定目录下新建独立文件夹。检查程序返回非零退出码时先处理该用例，避免误读后面的结果。

```powershell
$checks = '.\tests\Checks\bin\Release\net10.0-windows\HarnessBridge.Checks.exe'
$package = '.\artifacts\HarnessBridge-Windows'
$mcp = Join-Path $package 'Mcp\HarnessBridge.Mcp.exe'
$desktop = Join-Path $package 'Desktop\HarnessBridge.Desktop.exe'
$data = '.\artifacts\check-data'
$cases = @('reliability','mcp','project','dispatch','reverse','hosts','launcher','ui')
if (Test-Path -LiteralPath '.\tests\Checks\PiCheck.cs') { $cases += 'pi' }
if (Test-Path -LiteralPath '.\tests\Checks\PanelScenarioCheck.cs') { $cases += 'panel','panel-scenarios' }
foreach ($case in $cases) {
    $exe = if ($case -in 'launcher','ui') { $desktop } else { $mcp }
    & $checks $case $data $exe
    if ($LASTEXITCODE -ne 0) { throw "检查失败 $case" }
}
```

| 用例 | 能证明什么 |
| --- | --- |
| `reliability`、`mcp` | 双向收发、乱序答复、离线和回执丢失后按原编号重试 |
| `project`、`dispatch`、`reverse`、`hosts` | 任务和依赖、预览与确认、双向派工、回执、问答、跨宿主隔离。宿主投递使用本机夹具 |
| `pi` | 终端启动目录、同目录和会话校验、忙闲、拒绝、追加、退回、升级旧回执和反向派工 |
| `panel`、`panel-scenarios` | 工程偏好、任务状态、领取与交付、历史文件、错署名、Pi 目录回执和实际 WPF 控件。场景目录包含截图与 `refresh-ms.json` |
| `launcher`、`ui` | 两个独立 WPF 进程的启动和端到端界面延迟。需要交互式 Windows 桌面 |

## 在本机用 Pi 进程和固定响应验证目录（预览）

需要 Node.js 和已安装的 Pi Windows 启动器。保留上面的 `$mcp` 变量，在源码根目录执行。

```powershell
node .\tests\acceptance\pi_local.mjs $mcp codex
node .\tests\acceptance\pi_local.mjs $mcp antigravity
```

测试使用两个同名、路径不同的临时文件夹，路径包含中文、空格和 `#`。模拟发起端的 MCP 根目录声明，验证空目录列表、多根歧义、错误路径、确认前切换工程都不会误派。真实 Pi 进程加载扩展，使用相对路径读取发起端的随机标记并写回文件，再核对署名、模型档位、目录回执和 SHA-256。模型响应来自本机脚本。此测试不需要云端推理，不能替代两个真实桌面聊天的授权和回合验收。

另有一个可选的真实窗口检查。它调用正式启动器，打开会自动关闭的 Windows Terminal 和 Pi 交互窗口。测试用独立的 Pi 配置目录，不发起模型请求。检查终端工作目录、Pi 报告的目录、会话号及相对路径读写。结果保存在本轮检查目录的 `terminal.json`。

```powershell
& $checks pi-terminal $data
```

修改文档时，把要随包分发的文件名登记到 `docs/portable.txt`。运行 `python .\tests\Checks\test_portable_docs.py` 可核对本地链接、插图和示例 JSON。

## 示例和真机验收

[Codex → Pi 真机验收](pi-verification.md)记录了用户在面板保存工程偏好后的一次真实模型调用，以及单独执行的离线回执回归。复测步骤会使用所选模型的额度。

[示例工程](https://github.com/nisconder/Bifrost/tree/main/examples)里，`chinese-postcard` 留有可复核的交付记录。本地预览构建还包含 `pi-agent` 工时示例。

```powershell
python .\examples\chinese-postcard\verify.py
if (Test-Path -LiteralPath '.\examples\pi-agent\verify.mjs') {
    node .\examples\pi-agent\verify.mjs
}
```

要验证当前机器的真实通信，先用[首次收发自检](quickstart.md)做带随机标记的单项任务，再走一次多阶段协作。

1. 在同一工程的原聊天完成 T1。让原发起人追加 T9 和依赖 T9 的 T10。确认 T9 尚未领取时工程显示未完成。
2. 核对原工作聊天领取 T9，记录真实提交人、完成事件号、文件路径、SHA-256 和复测结果。由计划中负责 T10 的人亲自交付。
3. 在发起聊天点名 T9 的失败用例并退回。核对同一聊天、同一任务号、两次独立完成事件，以及第二版文件和新增测试。
4. 记录授权、等待、失败与重试。接单人不符、仅收到投递回执或发起人代做，都不能作为原分工通过的证据。

## 如何读性能结果

- **窗口收发**从实际 WPF 发送按钮的 Click 事件计到「已送达」绘制帧，包含另一进程的 SQLite 提交。预热 30 次，测 300 条 1 KiB 中文消息，核对收件数量。P95 目标为 50 毫秒。
- **面板刷新**从开始写入任务板计到 WPF 控件观察到变化并完成布局。`refresh-ms.json` 包含写入和采样开销。
- **模型回合**需要另记启动、投递、领取、推理和交付时间。保留所用宿主、模型、推理深度和授权状态，不能用本机回环结果代替。

源码的 `docs/benchmark-results.md` 记录历史测量，`tests/Checks/BENCHMARKS.md` 说明基准方法。复测请记录构建版本、硬件、样本量和失败次数，把隔离夹具和真实会话分开报告。
