# 松岚箭场 · Pineveil Archery

解压整个项目，双击 `dist/index.html` 即可进入靶场。游戏在浏览器本地运行，所有场景素材均随包附带。

## 游玩

鼠标移动准星，按住左键蓄力，松手发射。触屏可在画面任意位置按住，拖动调整准星后抬手。键盘使用方向键瞄准，按住空格蓄力，松开发射。Esc 取消当前蓄力。每局六箭，结算卡会绘出命中点。个人最佳与音效偏好保存在当前浏览器。

## 项目结构

- `dist/physics.js` 和 `tests/physics.test.cjs` 由 Antigravity 编写，负责虚构游戏空间中的箭矢运动、碰撞和环数。
- `dist/scene.js` 绘制实时靶面、风旗、弓身与飞行箭迹。`dist/game.js` 管理输入、音效与六箭回合。场景、界面和整合由 Codex 完成。
- `dist/assets/valley.png` 是使用内置 ImageGen 创作的松林山谷原画。`dist/assets/crest.svg` 是箭场徽章。

在项目根目录运行 `node --test tests/physics.test.cjs` 可复验物理模块。

<details>
<summary>山谷原画的完整生成提示词</summary>

Use case: stylized-concept. Environment art for the playfield of a premium, quiet outdoor archery sport video game, a single ultra-wide landscape (2.4:1). An exquisite alpine pine valley at clear morning: strong overlapping silhouettes, dramatic chiseled granite ridges across the distant left and middle, cooler misty blue far mountains seen through an open central valley, groups of individually drawn dark spruce along the left and right flanks, one handsome framing pine on the far right, one on the far left. A pale warm disk of sunlight in a muted jade blue sky in the upper right. Lower 42 percent is an open level honey-ochre and sage grassy meadow with fine graphic grass tufts and long blue-green shadows, clear and uninterrupted in the middle where a live game target will later be composited. Horizon near halfway down. Subtle atmospheric perspective, a receding range of trees, bold sophisticated shapes, subtly grainy gouache and fine screenprinted travel-poster textures; discerning national-park illustrated field-guide art. Subdued spruce teal, cool cobalt and eucalyptus in the distance, warm straw highlights in front, restrained clean palette. Edge-to-edge illustration with crisp hand-painted silhouettes and genuine sense of depth. Quiet empty central area but plenty of painterly interest at the edges. No lettering, logos, frames, watermarks, graphic overlays, people, equipment, archery targets, fences, arrows or bows. An actual environment asset, not a UI mockup.
</details>
