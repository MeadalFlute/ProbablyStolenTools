# QuickSL 1.1.1：Beta 1.0.1.4 静态表刷新证据

2026-12-10 复核对象为 Steam `open_beta` build `27276218`（游戏 **1.0.1.4**，上一轮为 build `27211094` / 1.0.1.2）。`Assembly-CSharp.dll` 修改时间 2026-12-10 14:04:48，大小 5,408,008 bytes，MVID 为 `e3f29508-4345-4959-8823-cc6a2e414030`（上一轮 `08d70b0d-4e1e-445b-925f-c588438dfaca`），SHA-256 为 `852E61F38879ACC4D642EB8AD348680D494F1E21152FDEDC9D66E24E049AD2DF`。

游戏版本号取自 `Application.version`，本机 `Player.log` 中 1.1.0 实机会话报告 `version=1.1.0 game=1.0.1.4`，旧表因指纹不匹配拒绝建点。

其余三个模块未变：

| 模块 | MVID |
| --- | --- |
| `System.Core.dll` | `1fe326be-a1c1-4b65-a06e-3ff35952c0f7` |
| `UnityEngine.CoreModule.dll` | `806021f9-55ec-43bb-97cd-1adca41e00da` |
| `mscorlib.dll` | `34c8028f-8a39-4634-9d8f-0d77e409a1ae` |

## 官方保护名单未变

从新 `Assembly-CSharp.dll` 的 `ModScanner..cctor` 逐条提取 `ldstr`，`GuardTypes` 仍是 17 项，与 `SnapshotTraversalBoundary.IsProtectedOwner` 完全一致，本轮不需要扩充排除名单：

```
ModLoader, ModTrust, ModTrustRecord, ModFingerprint, ModTrustList, ModScanner,
ModCapability, ModSecurityDebug, ModSteamRules, ModSteamGuard, ModSteamAuth,
ModWorkshop, SteamManager, PaperBookRegistry, ModReflect, ModWindowControl,
GunModPlacements
```

同一 `.cctor` 内的 `ExecutableExtensions`、`ReflectionAllowedExternalPrefixes` 也只作扫描器常量，不参与快照边界。

## 静态表差异

新旧 Beta 单表逐类型、逐字段比对（`out/tablediff`，读 `SnapshotLayouts` 的 `Fields*` 方法里的 `ldtoken`/`ldstr` 序列）：

| | 旧表 | 新表 |
| --- | --- | --- |
| MVID | `08d70b0d…` | `e3f29508…` |
| 类型 | 2,190 | 2,199 |
| 字段 | 8,770 | 8,791 |
| 工厂 | 2,199 | 2,208 |
| bytes | 711,680 | 713,216 |

表内 3,131 / 2,861 的口径与这里的 2,199 不同：前者是 `KnownTypes` 计入泛型实例与合并后的规模，后者是去重后的声明类型数。

70 个新增类型、61 个删除类型里绝大多数是编译器生成的 `<>c__DisplayClass*` / `<...>d__*` 闭包类，因方法体改动而重新编号，属于噪声。真正落在业务类型上的变更只有两处：

- `PlayerStore` 新增 `System.Int32 dumpingGroundStashFailedSearches` 与 `StoreClientInstance endingClientInstance`。
- `ModManifest` 新增 `List<string> DefaultAssemblies`、`List<ModBuild> Builds`、`ModBuild ActiveBuild`，配套新增 `ModBuild`（`MinGameVersion` / `Folder` / `Assemblies`）。这是模组加载器的多构建目标元数据。

`PlayerStore` 是回溯根，两个新字段都会进入快照；`ModManifest` / `ModBuild` 只从 `ModLoader` 可达，而 `ModLoader` 已在保护名单内，因此永远不会被遍历，表中存在也不影响回溯。

## 新增字段的读写点

对新程序集全量方法体做 `FieldReference` 扫描：

| 字段 | 访问点 | 判断 |
| --- | --- | --- |
| `dumpingGroundStashFailedSearches` | `HiddenStashHelper.GetDiscoveryChance`（ldfld）、`HiddenStashHelper.RollDiscovery`（ldfld/stfld） | 影响隐藏储藏点发现概率的计数，属于应当回溯的玩法状态 |
| `endingClientInstance` | `PlayerStore.ExecuteGameOver`（stfld）、`PlayerStore.DismissCurrentClient`（ldfld/stfld） | 仅在结算/送客流程内使用的引用；建点被限定在已结算的 CLOSED / OPEN / MORNING 阶段，此时应为 null，恢复 null 无副作用 |

两个字段都不需要新增排除规则，`SemanticInventorySchemas` / `SemanticItemSchemas` 未改动。字段类型仍由运行时严格校验，若后续版本改型会显式拒绝而不是静默写错。

## 验证

- Beta 单表由生成器两次独立生成，逐字节一致：`C0500FA8E50BF168E5F93C9F54070EAC8C73319BA5285E1F495AA5E7EFF8C6F3`。
- 合并表（Beta `C0500FA8…` + 0.46D `391BD249F273907A8A1FFD1E1B63219ED08B4439FC30E1B0CC90044920BB0AD5`）输出 884,736 bytes / `8EA44620D0DFF6B2D36C3E3181A43BAE252F69D515A3946B9E6AEEC237113CDB`，两 profile 各自 `PASS exact profile preservation`（3,131 与 2,861 类型），工厂 4,199 去重至 2,540。
- 485 项 `CheckpointTests` 通过。
- Beta 1.0.1.4 下 `Test-SplitMono -QuickOnly`：单表 21 项、合并表 21 项全部 PASS，`BOUNDARY_AUDIT excluded=154 serialization=0 admittedWithoutLayout=0`，退出码 0。

## 未覆盖

- 0.46D 本轮未重新进游戏，沿用 2026-12-08 保留的精确 profile（MVID 与哈希均未变）。
- 实机行为（F9 建点、闭店与跨阶段回溯、隐藏储藏点、流年柜显示与拖放）仍需进游戏确认，离线夹具不能替代 Unity 验收。
- Mono 离线夹具会打印 `Your mono runtime and class libraries are out of sync`（指向 `UnityEngine.CoreModule.dll`）。该模块 MVID 本轮未变，属离线宿主与游戏 Mono 版本的既有提示，退出码仍为 0。
