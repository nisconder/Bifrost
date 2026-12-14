# 协作示例与交付证据

[返回首页](../README.md) · [首次派工](../docs/quickstart.md) · [验收方法](../docs/development.md)

先用前两项核对已经保存的交付，再选感兴趣的应用运行。以下命令均在各自示例目录执行。离线校验只证明保留的文件和记录能够互相核对。验证本机刚装好的桥时，另用新的随机标记跑一次真实会话。

## 不调用模型，核对历史交付

| 工程 | 能核对的内容 | 命令 |
| --- | --- | --- |
| [Pi 跨夜工时](pi-agent/) | Pi 领取、询问休息时间、原会话返工和两次版本。另一组交付由 Codex 复核，总计 178 分钟 | `node verify.mjs` |
| [中文明信片](chinese-postcard/) | 原始输入、Antigravity 交付的文件、四次原作者提交和同一聊天的后续回执 | `python verify.py` |

## 运行三个应用

| 工程 | 分工 | 启动与复测 |
| --- | --- | --- |
| [方寸桌面](fangcun-desktop/) | Antigravity 负责桌面与窗口系统，Codex 负责应用、文件存储和集成 | `node start.mjs` 后访问 `http://127.0.0.1:4173`。另开终端运行 `node --test` |
| [Prism OS](prism-os/) | Antigravity 负责 3D 场景、窗口外观与应用，Codex 负责窗口内核、终端与跨模块回归 | 依次运行 `npm ci`、`npm run dev`。用 `npm test` 和 `npm run build` 验证 |
| [松岚箭场](pineveil-archery/) | Antigravity 负责浏览器游戏的物理模块与测试，Codex 负责场景、交互与集成 | 用浏览器打开 `dist/index.html`。用 `node --test tests/physics.test.cjs` 复测 |

复现原分工时，在两个宿主中打开同一示例目录，在计划里写清文件边界。要让 Pi 参与，也以这个目录为根，保留现有的工作树和历史交付。
