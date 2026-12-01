# 协作工程与真机验收

| 工程 | 实现与分工 | 启动与复测 |
| --- | --- | --- |
| [方寸桌面](fangcun-desktop/) | Antigravity 实现桌面与窗口系统，Codex 实现应用、文件存储与集成 | 在目录里运行 `node start.mjs`，访问 `http://127.0.0.1:4173`。运行 `node --test` 复测。 |
| [Prism OS](prism-os/) | Antigravity 提供 3D 场景、窗口外观与应用。Codex 提供窗口内核、终端和跨模块回归。 | 运行 `npm ci`、`npm run dev`。运行 `npm test` 和 `npm run build` 验证测试与生产包。 |
| [松岚箭场](pineveil-archery/) | 虚构浏览器游戏。Antigravity 实现游戏物理模块和测试，Codex 实现场景、交互与集成。 | 用浏览器打开 `dist/index.html`。运行 `node --test tests/physics.test.cjs` 复测。 |

这些应用可直接从各自目录运行。若要复现双宿主分工，在 AGY 或 Codex 将同一示例目录作为工作区，按主项目的宿主配置启动协作桥。

中文明信片工程保留了原输入、AGY 交付的文件和随后复用同一聊天的回执。可用 Python 离线核对文件和任务记录。[中文明信片真机验收](chinese-postcard/)
