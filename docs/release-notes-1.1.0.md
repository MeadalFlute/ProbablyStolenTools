# QuickSL 1.1.0

从 1.0.5 更新到本版，主要变化如下。

## 闭店回溯

- 回溯内容现在包括卷帘门状态。
- 电话对话结束后，不再误报“延时回调未结束”。

## 顾客画面

- 回到节点后会补写顾客立绘的原始状态。

## 模组兼容

- **更合理的灯牌**：灯牌更新后，只要补丁还能用就不再弹「兼容补丁过时」；确实缺少接口时才提示，设置末尾「兼容性」仍可手动关闭。
- **酿酒拓展**：回溯会恢复“流年”柜区的物品、位置、朝向和占格，不再出现柜内物品与占格对不上。

## 游戏版本

- 通用版继续支持正式版 **0.46D**，Beta 支持到 **1.0.1.2**。
- 垃圾倾倒场的隐藏储藏点里放了物品，现在也会跟着店铺一起恢复。

## 独立工具箱

- 辅助功能已独立为 [Shift 工具箱](https://steamcommunity.com/sharedfiles/filedetails/?id=3848864649) 模组，QuickSL 现只负责回溯。需要此前附带功能的玩家，需要前往创意工坊单独下载“Shift 工具箱”；若工坊页面尚未开放，可先到 [GitHub 发布页](https://github.com/MeadalFlute/ShiftToolbox/releases) 获取。

---

## Update notes (English)

If you are updating from 1.0.5, these are the main changes.

### Shutter rewind

- Rewind now includes the shutter's state.
- Finishing a phone call no longer reports a false "pending delayed callback".

### Customer visuals

- Returning to a checkpoint restores the customer portrait's original state.

### Mod compatibility

- **Proper Signboards**: after the signboard mod updates, the patch no longer calls itself outdated while it still works; it only warns when interfaces are actually missing. You can still turn it off under Compatibility at the end of QuickSL settings.
- **Brewing Expansion**: rewind restores the items, positions, orientations and occupied cells of the Liunian cabinets, so items no longer disagree with the cells they occupy.

### Game version

- The universal build still supports stable **0.46D**; Beta support now covers **1.0.1.2**.
- Items left in the dumping ground's hidden stash are now restored along with the store.

### Separate toolbox

- Utility features now live in the separate [Shift Toolbox](https://steamcommunity.com/sharedfiles/filedetails/?id=3848864649) mod, and QuickSL handles rewind only. If you used those features before, subscribe to Shift Toolbox on the Workshop; if the Workshop page is not live yet, get it from the [GitHub releases](https://github.com/MeadalFlute/ShiftToolbox/releases).

---

## 安装

1. 退出游戏。
2. 解压 `ProbablyStolenTools.zip`，把 `ProbablyStolenTools` 文件夹整个放进游戏的 `Mods` 目录（覆盖旧版）。
3. 包内 4 个文件需要一起替换；`LICENSE` 放在压缩包根目录，不需要放进 `Mods`。

## Installation

1. Quit the game.
2. Extract `ProbablyStolenTools.zip` and drop the whole `ProbablyStolenTools` folder into the game's `Mods` directory, replacing the old version.
3. Replace all four files together. `LICENSE` sits at the archive root and does not belong in `Mods`.
