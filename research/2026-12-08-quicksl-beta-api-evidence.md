# QuickSL 1.0.11：Beta API 回归证据

2026-12-08 复核对象为 Steam `open_beta` build `27211094`（游戏 1.0.1.2）。`Assembly-CSharp.dll` 的 MVID 是 `08d70b0d-4e1e-445b-925f-c588438dfaca`，SHA-256 是 `A9C1024E12FD1D37B8BFF7308564A613D15B5074943BEB1FB9355AA67ED9B2D6`。

扫描使用通用包 manifest 所列的两份 DLL，与本机 `Mods/ProbablyStolenTools/` 逐个核对一致：

| 文件 | SHA-256 |
| --- | --- |
| `ProbablyStolenTools.dll` | `F4823ACB1F9A681B7CFE105CB478ABFE0FFED80317D261CB4CECD8E29B0C0658` |
| `ProbablyStolenTools.StaticLayouts.dll` | `5A7601E852275C38AEACC49F69AF12FF2795ACC7FAEAC56F5B26DE43BFDA49D1` |

上游 [APIChanges.zh-CN.md](https://raw.githubusercontent.com/dragonpan2/probably-stolen-modding/2cc18fa0516c7b80673c6996936dd9102e6523d3/APIChanges.zh-CN.md) 固定提交为 `2cc18fa0516c7b80673c6996936dd9102e6523d3`，原始字节 SHA-256 为 `A2A26C31439CF899656A72649BF98C01483E60873AFC2D36ADB5A5D1053E3C75`。用 GitHub Contents API 按该提交重新下载，得到相同哈希。复核命令：

```powershell
$pin = '2cc18fa0516c7b80673c6996936dd9102e6523d3'
$url = "https://api.github.com/repos/dragonpan2/probably-stolen-modding/contents/APIChanges.zh-CN.md?ref=$pin"
$copy = Join-Path ([IO.Path]::GetTempPath()) "quicksl-APIChanges-$pin.md"
curl.exe --fail --silent --show-error -L -H 'Accept: application/vnd.github.raw+json' $url -o $copy
if ($LASTEXITCODE -ne 0) { throw 'Unable to download the pinned API changelog.' }
Get-FileHash -Algorithm SHA256 $copy
```

从 QuickSL 仓库根复跑（游戏目录和候选包路径可替换；候选包目录须包含两份 DLL 及原 manifest）：

```powershell
$env:UseAppHost = 'false'
$env:NuGetAudit = 'false'
$game = 'E:/SteamLibrary/steamapps/common/Probably Stolen'
$pkg = 'out/quicksl-1.0.11-universal/ProbablyStolenTools'
$mono = 'tests/CapabilityMigrationProbe'

dotnet build "$mono/MonoHost" -c Release
dotnet build "$mono/MonoFixture" -c Release
dotnet "$mono/MonoHost/bin/Release/net8.0/MonoHost.dll" $game `
  "$mono/MonoFixture/bin/Release/netstandard2.1/MonoFixture.dll" "$pkg/ProbablyStolenTools.dll"

# ReleaseCompatibility 使用此隔离的宿主表测试对象图；官方能力扫描仍读包内实际 DLL。
dotnet run -c Release --project tools/StaticSnapshotLayouts -- $game `
  out/static-layouts-net8/ProbablyStolenTools.StaticLayouts.dll --host
dotnet run -c Release --project tests/ReleaseCompatibility -- $game `
  "$pkg/ProbablyStolenTools.dll" "$pkg/manifest.xml"
```

| 检查 | 本次复跑结果 |
| --- | --- |
| 原生版本匹配 | 声明 `1.0.1.2` 匹配实装 `1.0.1.2`，不匹配假设的 `1.0.1.3`；声明 `1.0.1` 匹配两者。 |
| Mono 合并表实际 Beta 分支 | `EmporiumEntry` 表含 `<stashHolderElement>k__BackingField`。 |
| Mono 对象图 | 从 `EmporiumEntry` 和 `PlayerStore` 的标记捕获，修改后恢复停放网格、储藏柜、柜内物品、原版配件槽、父仓、配件数量与形状。三个原版包装委托按原实例恢复；其保护类型目标保留身份，快照槽数均为零。 |
| 全部定向回归 | Mono 夹具 21 组 PASS；契约 45 项 PASS。两者退出码均为 0。 |
| 官方能力扫描 | 4,358 个方法，`Capabilities=files`，`HardFlags` 和 `Error` 为空。 |

原始复跑日志可在本机 `out/20261208-beta-api-review/followup-mono.log`、`followup-contracts.log` 查阅；断言和结果摘要保存在仓库的 `tests/` 与本文。离线 Mono 夹具未加载 Unity 原生运行时，也未执行原版配件回调；配件画面、实际拖影和返店后操作停放储藏柜仍需进游戏。已知 0.46D 程序集单独跳过新增 Beta 专项，本次没有重跑 0.46D。

`out/20261208-beta-refresh/generate-beta.log` 记录的是保护名单更新前的单表（3,136 类型、8,791 字段、713,728 字节）。最终 Beta 单表为 3,120 类型、8,770 字段、711,680 字节，见 `beta-suite.log`、`deploy.log`。普通构建目录 `src/ProbablyStolenTools/bin/Release/Mono/` 的单表（`2ADEE55F…`）只用于 Beta，不能替代候选包内的双版本合并表。
