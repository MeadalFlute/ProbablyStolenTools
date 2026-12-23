# QuickSL 静态表更新工具（Windows x64）

QuickSL（ProbablyStolenTools）的独立离线辅助工具，**不是游戏 Mod**。当游戏更新后 QuickSL 提示静态布局表版本不匹配时，可用它按当前已安装的游戏程序集重新生成 `ProbablyStolenTools.StaticLayouts.dll`。

本工具与 QuickSL 1.1.3 从同一仓库提交构建，单独发布，不会随 Mod 安装包一起安装。

## 下载内容

附件 `ProbablyStolenTools-StaticLayoutGenerator-win-x64.zip` 是自包含的 Windows x64 单文件程序包，无需另外安装 .NET SDK 或运行时。解压整个压缩包到可写的普通文件夹；**不要把工具目录、其中的 exe 或 DLL 放进 `Mods`**。

压缩包内包含生成器 `StaticSnapshotLayouts.exe`、PowerShell 包装脚本 `Generate-StaticLayouts.ps1`、玩家说明、匹配源码、第三方许可和 `package.json` 构建信息。

## 使用方法

1. 退出游戏，把整个压缩包解压到一个可写文件夹，在该文件夹打开 PowerShell。
2. 将下面的示例路径换成包含 `Probably Stolen.exe` 的游戏目录：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Generate-StaticLayouts.ps1 -GameDir "E:\SteamLibrary\steamapps\common\Probably Stolen"
```

3. 默认只会在工具目录下的 `generated-日期` 中生成 `ProbablyStolenTools.StaticLayouts.dll`，同时打印 SHA-256；不会修改游戏文件、存档、主 Mod DLL 或 `manifest.xml`。
4. 备份旧 helper 后，用新生成的 DLL 替换实际 Mod 目录中的同名文件。默认目录是 `<游戏目录>\Mods\ProbablyStolenTools\`；创意工坊安装的目录可能不同。只替换 `ProbablyStolenTools.StaticLayouts.dll`，不要把旧 helper 的备份留在 `Mods` 中。
5. 如果使用的是上述默认目录，可在命令末尾加 `-Install` 自动备份并替换：旧 helper 会保存在生成目录的 `previous-helper.dll`，要回滚时退出游戏、复制回 Mod 目录并改名即可。
6. 启动游戏并确认加载；如加载器要求，按正常界面重新启用或批准模组。然后测试建点、恢复与物品位置。

## 限制

- 只为当前已安装游戏的 Mono 程序集生成固定布局表，不修改游戏程序集、存档或信任/批准记录。
- 不会自动适配任意第三方类型，也不修复已变化的游戏 API、不支持的字段、已移除类型或损坏的安装；生成成功不等于玩法兼容。
- 正式版和 Beta 的模块指纹不同，请在当前实际游玩的分支上为当前构建生成，不要把两个 helper 混进 `Mods`。
- 创意工坊更新可能覆盖 helper；更新后需要时再重新生成一次。如果仍失败，请附带屏幕上的具体异常、`PSTools.log`、游戏版本和 Mod 列表等待官方更新。

---

# QuickSL Static Layout Generator (Windows x64)

A standalone offline utility for QuickSL (ProbablyStolenTools), **not a mod**. Use it when a game update makes QuickSL report a static layout version mismatch, to regenerate `ProbablyStolenTools.StaticLayouts.dll` for the currently installed game assemblies.

The tool is built from the same commit as QuickSL 1.1.3 and released separately; it is not included in the mod package. The attached `ProbablyStolenTools-StaticLayoutGenerator-win-x64.zip` is self-contained for Windows x64 and needs no .NET SDK or runtime installed. Extract the whole archive to a writable folder; never put the tool, its exe or DLLs in `Mods`.

## Usage

1. Quit the game, extract the archive to a writable folder, and open PowerShell there.
2. Replace the example path with the game folder containing `Probably Stolen.exe`:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Generate-StaticLayouts.ps1 -GameDir "E:\SteamLibrary\steamapps\common\Probably Stolen"
```

3. By default the wrapper only creates `ProbablyStolenTools.StaticLayouts.dll` in a new `generated-<date>` folder beside the tool and prints its SHA-256. It does not modify game files, saves, the main mod DLL or `manifest.xml`.
4. Back up the old helper, then replace `ProbablyStolenTools.StaticLayouts.dll` in the actual mod folder (normally `<game folder>\Mods\ProbablyStolenTools\`; Workshop installs can differ). Keep old helper backups out of `Mods`.
5. With the default Mods folder, append `-Install` to have the wrapper back up the old helper as `previous-helper.dll` in the generated folder and install the new one. To roll back, quit the game and copy that backup over `ProbablyStolenTools.StaticLayouts.dll`.
6. Start the game, re-enable/approve normally if asked, and test checkpoint creation, restore and item positions.

## Limits

- Regenerates fixed layouts only for the installed game's Mono assemblies; it does not modify game assemblies, saves or trust/approval records.
- It does not support arbitrary third-party types or fix changed gameplay APIs, unsupported fields, removed types or a broken installation. Successful generation is not proof of gameplay compatibility.
- Public and Beta branches have different module fingerprints; generate for the branch and build you actually play. Never merge two helpers into `Mods`.
- Workshop updates can replace the helper; regenerate when needed. If failures continue, report the exact exception, `PSTools.log`, game version and mod list instead of bypassing validation.
