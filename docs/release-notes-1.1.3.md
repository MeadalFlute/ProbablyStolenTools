# QuickSL 1.1.3

从 1.1.0 更新到本版，主要变化如下。

## 游戏版本与静态表

- 支持 **1.0.2.2**：2026-12-23 起，Steam 正式版与 Beta 是同一构建。本版清单只声明 **1.0.2.2**，不再支持 0.46D、1.0.0.16、1.0.1.x 等旧构建。
- 同步 **1.0.2.2** 的静态布局表，包括本轮新增的存档与晨报 UI 字段。
- 游戏更新后如提示静态布局表不匹配，可使用单独发布的 **QuickSL 静态表更新工具** 自行生成并替换 helper；该工具是独立程序，不属于 Mod 包。

## 回到上一天

- 「回到上一天」默认快捷键由 **F5** 改为 **F10**，因为 1.0.2.x 原版使用 F5 存档。
- 旧配置里的 F5 若与游戏存档键冲突，会自动让位：改绑 F10；F10 已被占用时留空并提示。面板按钮仍可直接使用。
- 手动改键与恢复默认快捷键都会避让原版存档键，并检查 Shift 工具箱的实时占用；冲突时提示改选其他按键。

## 存档与回溯

- 在 1.0.2.2 中，游戏正在存档（自动存档、手动存档或按 F5）时，QuickSL 暂缓捕获内存节点、创建文件节点和回溯；存档结束后自动恢复，避免中途写入或恢复不一致的存档状态。
- 回溯店铺后，会恢复海报和店面装饰的状态并刷新对应画面；某个可选适配不可用或绑定失败时只停用该项，不影响其余回溯功能。
- 存档生命周期与游戏可重建的缓存字段不再进入快照，避免把中间状态写回存档。

---

## Update notes (English)

If you are updating from 1.1.0, these are the main changes.

### Game version and layouts

- Supports **1.0.2.2**. Since 2026-12-23 the Steam public and Beta branches are the same build. The manifests in this release declare **1.0.2.2** only; 0.46D, 1.0.0.16, 1.0.1.x and other older builds are no longer supported.
- Ships the **1.0.2.2** static layout table, including the new save and morning-report UI fields.
- If the game updates and reports a layout mismatch, use the separately released **QuickSL static layout generator** to regenerate and replace the helper. It is a standalone tool, not part of the mod package.

### Previous-day rewind

- The default **previous-day rewind** key changes from **F5** to **F10**, because the 1.0.2.x game uses F5 to save.
- An existing F5 binding that conflicts with the game's save key gives way automatically: it moves to F10, or is left unbound with a notice if F10 is already taken. The panel button remains available.
- Manual rebinding and resetting to defaults avoid the native save key and check Shift Toolbox's live bindings; conflicts are reported so another key can be chosen.

### Saving and rewind

- On 1.0.2.2, while the game is saving (autosave, manual save, or F5), QuickSL pauses memory-checkpoint capture, file-checkpoint creation and rewind. It resumes when saving finishes, so an in-progress save is not written or restored inconsistently.
- After rewinding the shop, poster and store-decoration state is restored and the corresponding visuals refresh. If an optional adapter is unavailable or fails to bind, only that feature is disabled; other rewind features keep working.
- Save lifecycle fields and caches the game rebuilds are no longer captured in checkpoints, so intermediate state is not written back into saves.

---

## 安装

1. 退出游戏。
2. 解压 `ProbablyStolenTools.zip`，把 `ProbablyStolenTools` 文件夹整个放进游戏的 `Mods` 目录（覆盖旧版）。
3. 包内 4 个文件需要一起替换；`LICENSE` 放在压缩包根目录，不需要放进 `Mods`。

## Installation

1. Quit the game.
2. Extract `ProbablyStolenTools.zip` and drop the whole `ProbablyStolenTools` folder into the game's `Mods` directory, replacing the old version.
3. Replace all four files together. `LICENSE` sits at the archive root and does not belong in `Mods`.
