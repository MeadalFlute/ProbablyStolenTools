using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace ProbablyStolenTools
{
    /// <summary>
    /// 开业前文件检查点：只复制游戏自己写好的存档，文件回退通过主菜单重载。
    /// 整日回溯优先使用 CustomerCheckpoint 晨间锚点；F6 与面板共用节点选择。
    /// </summary>
    internal static class Rewind
    {
        internal sealed class Point
        {
            public string Label;
            public string Path;
            public int Cash;
            public int SlotId;
            public int State;      // 0=CLOSED 1=OPEN 2=MORNING；只有非 OPEN 的存档能被游戏正确载入
            public List<string> ClientIds;   // storeClientManager.clientStack 里顾客的 identifier（存档不保存，需自己补）
            public int Day = -1;
            public DateTime At;
            public bool IsDayStart;
            public bool IsQuickReload;
            public string RunId;
        }

        internal static readonly List<Point> Points = new List<Point>();
        internal static int PointRevision { get; private set; }
        internal static bool Busy;
        internal static bool Restoring => Busy || PendingMenuReload || PendingPoint != null;
        internal static readonly CheckpointLoadGate LoadGate = new();
        internal static float LoadStartedAt;
        internal static void NativeLoaded(PlayerStore store)
        {
            if (PendingPoint == null) return;
            bool matched = LoadGate.Loaded(StoreStation.GetDayCounter(), store.saveSlotId, store.runID);
            EventLog.Write($"[Rewind] native load completed day={StoreStation.GetDayCounter()} expectedDay={PendingPoint.Day} matched={matched}");
            if (!matched)
            {
                CancelPendingLoad();
                PanelNotice.Show(InspectionLocale.Text("载入日期、槽位或周目与节点不符，已取消回溯；恢复文件已保留。",
                    "Loaded day, slot or run does not match the checkpoint. Rewind cancelled; recovery file retained."), true);
            }
        }
        internal static void CancelPendingLoad()
        {
            if (NewGameData.Instance != null && NewGameData.Instance.saveFile == PendingLoadFile)
                NewGameData.Instance.saveFile = null;
            PendingPoint = null;
            PendingLoadFile = null;
            PendingMenuReload = false;
            LoadGate.Reset();
            Settling = false;
            Busy = false;
        }
        private static IntPtr _captureStore;
        private static int _captureDay = -1;
        private static IntPtr _indexedStore;
        private static int _indexedDay = -1;
        private static bool _needsFileAnchor;
        private static float _nextCapture;
        private static float _nextStorageCheck;
        private static string _lastStorageError;
        private static long _rejectedFileBytes;
        private static readonly CheckpointFileCatalog Catalog = new();
        internal static CheckpointDiskUsage DiskUsage { get; private set; }
        internal static long MaxDiskBytes => (long)Math.Clamp(Plugin.CfgMaxDiskMb?.Value ?? 256, 16, 16384) * 1024 * 1024;
        internal static void Saved() { _captureDay = -1; _nextCapture = Time.unscaledTime + 1f; }

        /// <summary>
        /// F7 reloads the slot through the menu, which can leave the persistent overlay
        /// alive while replacing the PlayerStore underneath it. Start a fresh capture
        /// identity without writing another save file or duplicating the day-start node.
        /// </summary>
        internal static void ResetAfterFileReload()
        {
            Busy = false;
            MemoryRestored();
            _needsFileAnchor = !OptionalModCompatibility.MemoryCheckpointsAllowed;
        }

        internal static void MemoryRestored()
        {
            // The native slot may still describe a later day. Do not parse it every
            // two seconds after an in-memory rewind; the next native save re-arms capture.
            var store = Plugin.Store();
            _captureStore = Id(store);
            _captureDay = store == null ? -1 : StoreStation.GetDayCounter();
            _nextCapture = Time.unscaledTime + 2f;
        }

        internal static void Tick()
        {
            if (!Plugin.CfgRewind.Value || Restoring
                || Time.unscaledTime < _nextCapture) return;
            _nextCapture = Time.unscaledTime + 2f;
            var store = Plugin.Store();
            if (store == null || MainMenuUIController.Instance != null || StoreUIManager.Instance == null) return;
            if (Time.unscaledTime >= _nextStorageCheck)
            {
                _nextStorageCheck = Time.unscaledTime + 60f;
                MaintainStorage();
            }
            int day = StoreStation.GetDayCounter();
            if (!OptionalModCompatibility.MemoryCheckpointsAllowed && (_indexedStore != Id(store) || _indexedDay != day))
                IndexDayStartPoints(store, day, Root);
            if (_needsFileAnchor && !Settling)
            {
                // One attempt only: a historical archive reload may leave the
                // active slot on a later day. Never reparse that file every tick.
                _needsFileAnchor = false;
                if (!Points.Exists(point => point.IsDayStart && point.State == 2 && point.Day == day
                    && point.SlotId == store.saveSlotId && point.RunId == store.runID)) Capture("开业前", true);
            }
            if (_captureStore == Id(store) && _captureDay == day) return;
            if (Capture("开业前", true))
            {
                _captureStore = Id(store);
                _captureDay = day;
            }
        }

        internal static string Root => Path.Combine(Application.persistentDataPath, "PSTools_Checkpoints");

        private static void IndexDayStartPoints(PlayerStore store, int day, string root)
        {
            try
            {
                Catalog.Refresh(root);
                bool changed = false;
                foreach (var entry in Catalog.Entries)
                {
                    var meta = entry.Metadata;
                    if (meta == null || meta.State != 2 || meta.Slot != store.saveSlotId || meta.RunId != store.runID
                        || meta.Day != day && !(Plugin.CfgKeepPreviousDay?.Value == true && meta.Day == day - 1)) continue;
                    if (Points.Exists(point => string.Equals(point.Path, entry.Path, StringComparison.OrdinalIgnoreCase))) continue;
                    Points.Add(new Point { Path = entry.Path, Label = "开业前", IsDayStart = true,
                        Day = meta.Day, State = meta.State, SlotId = meta.Slot, RunId = meta.RunId,
                        Cash = meta.Cash, At = new DateTime(entry.Ticks, DateTimeKind.Utc).ToLocalTime() });
                    changed = true;
                }
                if (changed) PointRevision++;
                _indexedStore = Id(store);
                _indexedDay = day;
            }
            catch (Exception e)
            {
                // The normal storage pass reports recurring directory errors; do
                // not retry this same context every two seconds or write a save.
                _indexedStore = Id(store);
                _indexedDay = day;
                EventLog.Write("[Rewind] day-start file index failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static void MaintainStorage(string newest = null)
        {
            try
            {
                int duplicates = Catalog.Deduplicate(Root, new[] { newest, PendingPoint?.Path });
                if (duplicates > 0)
                    EventLog.Write($"[Rewind] duplicate day-start files removed={duplicates}; distinct days retained");
                DiskUsage = CheckpointStorage.Prune(Root, Math.Clamp(Plugin.CfgMaxPoints.Value, 1, 1000),
                    MaxDiskBytes, new[] { newest, PendingPoint?.Path });
                if (Points.RemoveAll(point => !File.Exists(point.Path)) > 0) PointRevision++;
                if (DiskUsage.Deleted > 0)
                    EventLog.Write($"[Rewind] storage cleaned deleted={DiskUsage.Deleted} files={DiskUsage.Files} " +
                        $"bytes={DiskUsage.Bytes}/{MaxDiskBytes}");
                if (DiskUsage.Error != null && DiskUsage.Error != _lastStorageError)
                    EventLog.Write("[Rewind] storage cleanup failed: " + DiskUsage.Error);
                _lastStorageError = DiskUsage.Error;
            }
            catch (Exception e)
            {
                DiskUsage = DiskUsage with { Error = e.Message };
                if (_lastStorageError != e.Message) EventLog.Write("[Rewind] storage cleanup failed: " + e.Message);
                _lastStorageError = e.Message;
            }
        }

        // ---------- 槽位文件定位 ----------

        internal static string ActiveSlotPath(out int slotId)
        {
            slotId = -1;
            PlayerStore store = null;
            store = Plugin.Store();
            if (store == null) return null;

            try { slotId = store.saveSlotId; } catch { }

            if (slotId >= 0)
            {
                string p = Path.Combine(Application.persistentDataPath, "save_" + slotId + ".es3");
                if (File.Exists(p)) return p;
            }

            // 兜底：找最近的 save_*.es3
            try
            {
                string best = null;
                DateTime bestTime = DateTime.MinValue;
                foreach (var f in System.IO.Directory.GetFiles(Application.persistentDataPath, "save_*.es3"))
                {
                    var t = File.GetLastWriteTimeUtc(f);
                    if (t > bestTime) { bestTime = t; best = f; }
                }
                return best;
            }
            catch { return null; }
        }

        // ---------- 记录 ----------

        internal static bool Capture(string label, bool isDayStart = true)
        {
            if (!Plugin.CfgRewind.Value || Restoring || Settling || BetaSaveAndDecorations.Saving) return false;
            try
            {
                if (Plugin.Store() == null) return false;

                // 不再自己调 SaveGame()：那会把 CLOSED/OPEN 的中间态写进用户存档。
                // 只复制自然存档，并按文件内容验证日期、阶段与槽位。
                int slot;
                string active = ActiveSlotPath(out slot);
                if (active == null || !File.Exists(active))
                {
                    Plugin.LogSource.LogWarning($"[Rewind] active slot file not found (slot={slot}).");
                    return false;
                }

                var bytes = File.ReadAllBytes(active);
                var metadata = SaveMetadata.Read(System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
                // Metadata must describe the bytes copied, never the live (possibly later) state.
                if (metadata.Day != StoreStation.GetDayCounter() || metadata.State != 2 || metadata.Slot != slot
                    || string.IsNullOrEmpty(metadata.RunId) || metadata.RunId != Plugin.Store().runID)
                    return false;
                if (bytes.LongLength > MaxDiskBytes)
                {
                    if (_rejectedFileBytes != bytes.LongLength)
                    {
                        EventLog.Write($"[Rewind] file checkpoint failed: fileBytes={bytes.LongLength} exceeds disk budget={MaxDiskBytes}; existing checkpoints retained");
                        PanelNotice.Show(InspectionLocale.Text("存档节点超过磁盘容量上限，已跳过", "File checkpoint exceeds the disk budget; skipped"), true);
                    }
                    _rejectedFileBytes = bytes.LongLength;
                    return false;
                }
                _rejectedFileBytes = 0;
                System.IO.Directory.CreateDirectory(Root);
                if (!CheckpointStorage.SafeRoot(Root)) throw new IOException("Checkpoint directory is a link; capture skipped.");
                Catalog.Refresh(Root);
                var existing = isDayStart ? Catalog.Find(metadata) : null;
                string safe = Sanitize(label);
                string dst = existing?.Path ?? Path.Combine(Root, $"{DateTime.Now:yyyyMMdd_HHmmss_fffffff}_{safe}.es3");
                string staged = dst + ".tmp";
                if (File.Exists(staged)) throw new IOException("Checkpoint staging file already exists.");
                try
                {
                    File.WriteAllBytes(staged, bytes);
                    if (existing != null) File.Replace(staged, dst, null);
                    else File.Move(staged, dst);
                }
                finally { if (File.Exists(staged)) File.Delete(staged); }

                var p = new Point
                {
                    Label = label,
                    Path = dst,
                    Cash = metadata.Cash,
                    SlotId = slot,
                    State = metadata.State,
                    ClientIds = SnapshotClientIds(),
                    Day = metadata.Day,
                    At = DateTime.Now,
                    IsDayStart = isDayStart,
                    RunId = metadata.RunId,
                };
                Points.RemoveAll(point => string.Equals(point.Path, dst, StringComparison.OrdinalIgnoreCase));
                Points.Add(p);
                PointRevision++;

                MaintainStorage(dst);

                Plugin.LogSource.LogInfo($"[Rewind] checkpoint '{label}' {(existing == null ? "saved" : "updated")} " +
                    $"day={p.Day} ({Points.Count} total, cash={p.Cash}).");
                return true;
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogWarning($"[Rewind] capture failed: {e.GetType().Name}: {e.Message}");
                return false;
            }
        }

        // ---------- 回退 ----------

        internal static void RestoreLast()
        {
            for (int i = Points.Count - 1; i >= 0; i--)
            {
                if (Points[i].State != 1) { Restore(Points[i]); return; }
            }
            EventLog.Write("[Rewind] 没有可回退的节点（营业中的节点游戏无法恢复）。");
        }

        internal static bool UseWholeDayMemory => CustomerCheckpoint.AutoCapture && Plugin.CfgWholeDayMemory?.Value == true;

        internal static void RestoreDayStart()
        {
            var store = Plugin.Store();
            if (store == null) return;
            if (!UseWholeDayMemory) { GameSaveActions.Reload(); return; }
            var morning = CustomerCheckpoint.DayStart(StoreStation.GetDayCounter());
            if (morning != null) { CustomerCheckpoint.Restore(morning); return; }
            for (int i = Points.Count - 1; i >= 0; i--)
            {
                if (Points[i].IsDayStart && Points[i].State == 2 && Points[i].SlotId == store.saveSlotId
                    && Points[i].RunId == store.runID
                    && Points[i].Day == StoreStation.GetDayCounter()) { Restore(Points[i]); return; }
            }
            EventLog.Write("[Rewind] 还没有“开业前”的可用节点。");
            PanelNotice.Show("暂无今日开业前存档节点", true);
        }

        /// <summary>
        /// 回到上一天：从 PSTools_Checkpoints 里挑出「更早的、最近一次开业前」的存档文件。
        /// 与 F7 的区别只在于允许跨天（文件本身就是整份存档，跨天恢复没有额外风险）。
        /// </summary>
        internal static void RestorePreviousDay()
        {
            var store = Plugin.Store();
            if (store == null)
            {
                PanelNotice.Show("还没进店，无法回到上一天", true);
                return;
            }
            int today;
            try { today = StoreStation.GetDayCounter(); }
            catch { return; }

            if (UseWholeDayMemory && Plugin.CfgKeepPreviousDay?.Value == true)
            {
                var morning = CustomerCheckpoint.DayStart(today - 1);
                if (morning != null)
                {
                    EventLog.Write($"[Rewind] previous-day in-memory restore day={morning.Day}; history retained");
                    CustomerCheckpoint.Restore(morning);
                    return;
                }
                // Never silently invalidate a retained graph by replacing all runtime objects.
                if (CustomerCheckpoint.Nodes.Count > 0)
                {
                    EventLog.Write("[Rewind] previous-day file reload refused: morning graph unavailable; history retained");
                    PanelNotice.Show(InspectionLocale.Text(
                        "上一天的开业前内存节点不可用，已保留现有节点。\n可在面板选择上一天的其他节点。",
                        "Yesterday's morning checkpoint is unavailable; history retained.\nChoose another checkpoint from yesterday in the panel."), true);
                    return;
                }
            }

            Point best = null;
            try
            {
                if (!System.IO.Directory.Exists(Root)) { PanelNotice.Show("还没有任何存档节点", true); return; }
                Catalog.Refresh(Root);
                foreach (var file in System.IO.Directory.GetFiles(Root, "*.es3"))
                {
                    var meta = Catalog.ReadForRestore(file);
                    if (meta == null || meta.State != 2 || meta.Slot != store.saveSlotId || meta.Day >= today) continue;
                    if (!string.IsNullOrEmpty(meta.RunId) && meta.RunId != store.runID) continue;
                    var at = File.GetLastWriteTime(file);
                    if (best != null && (meta.Day < best.Day || (meta.Day == best.Day && at <= best.At))) continue;
                    best = new Point
                    {
                        Label = "上一天",
                        Path = file,
                        Cash = meta.Cash,
                        SlotId = meta.Slot,
                        State = meta.State,
                        Day = meta.Day,
                        At = at,
                        IsDayStart = true,
                        RunId = meta.RunId
                    };
                }
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogWarning("[Rewind] previous-day scan failed: " + e.Message);
            }

            if (best == null)
            {
                EventLog.Write($"[Rewind] 没有更早的开业前节点（today={today}）。");
                PanelNotice.Show("暂无更早的开业前存档", true);
                return;
            }

            EventLog.Write($"[Rewind] 回到上一天 day={best.Day}（today={today}）file={Path.GetFileName(best.Path)}");
            PanelNotice.Show($"回到第 {best.Day} 天");
            Restore(best, allowDayChange: true);
        }

        // ---------- 整日回退的二次确认 ----------

        internal enum WholeDayAction { None, DayStart, PreviousDay, QuickReload }

        internal static WholeDayAction PendingWholeDay = WholeDayAction.None;
        private static float _pendingUntil;

        internal static void RequestDayStart() => Request(WholeDayAction.DayStart);
        internal static void RequestPreviousDay() => Request(WholeDayAction.PreviousDay);
        internal static void RequestQuickReload() => Request(WholeDayAction.QuickReload);

        internal static bool RequiresFileReload(WholeDayAction action, bool hasMorningAnchor, bool hasRetainedNodes)
            => action == WholeDayAction.QuickReload || !UseWholeDayMemory
                || (action == WholeDayAction.PreviousDay
                    ? Plugin.CfgKeepPreviousDay?.Value != true || (!hasMorningAnchor && !hasRetainedNodes)
                    : !hasMorningAnchor);

        private static void Request(WholeDayAction action)
        {
            if (action == WholeDayAction.None) return;
            if (!Plugin.CfgConfirmWholeDay.Value) { Execute(action); return; }
            PendingWholeDay = action;
            _pendingUntil = Time.unscaledTime + 20f;

            var ui = StoreUIManager.Instance;
            var panel = ui == null ? null : ui.confirmPanelUIManager;
            bool hasMorningAnchor = false;
            if (action != WholeDayAction.QuickReload && UseWholeDayMemory && Plugin.Store() != null)
            {
                try
                {
                    int day = StoreStation.GetDayCounter() - (action == WholeDayAction.PreviousDay ? 1 : 0);
                    hasMorningAnchor = CustomerCheckpoint.DayStart(day) != null;
                }
                catch (Exception e)
                {
                    EventLog.Write("[Rewind] confirmation anchor unavailable: " + e.GetType().Name + ": " + e.Message);
                }
            }
            bool requiresFileReload = RequiresFileReload(action, hasMorningAnchor, CustomerCheckpoint.Nodes.Count > 0);
            if (panel == null)
            {
                if (requiresFileReload)
                {
                    PendingWholeDay = WholeDayAction.None;
                    PanelNotice.Show(InspectionLocale.Text("确认界面尚未就绪，未执行重载",
                        "Confirmation UI is unavailable; reload cancelled"), true);
                    return;
                }
                EventLog.Write("[Rewind] confirm panel unavailable; executing immediately.");
                Execute(action);
                PendingWholeDay = WholeDayAction.None;
                return;
            }

            string other = action == WholeDayAction.DayStart
                ? Plugin.KeyName(Plugin.CfgKeyPrevDay.Value)
                : Plugin.KeyName(Plugin.CfgKeyDay.Value);
            string what = action == WholeDayAction.QuickReload ? InspectionLocale.Text("快速重载存档", "Quick reload save")
                : action == WholeDayAction.DayStart ? InspectionLocale.Text("回到本日开业前", "Return to today's start")
                : InspectionLocale.Text("回到上一天", "Return to the previous day");
            string body = $"{what} 优先使用内存节点并保留回溯历史；文件读档会使旧内存节点失效。不改动当前存档文件。\n\n" +
                          $"点击下方按钮确认，或直接再按一次 {other} 确认。";
            if (requiresFileReload)
                body = InspectionLocale.Text(
                    $"{what} 将读取磁盘存档，未保存进度与全部内存节点将丢失。不会先保存当前进度。\n\n点击下方按钮确认，或再按一次 {other} 确认。",
                    $"{what}: reload from disk. Unsaved progress and all memory checkpoints will be lost. Current progress will not be saved first.\n\nConfirm below, or press {other} again.");
            if (action == WholeDayAction.QuickReload)
                body = InspectionLocale.Text("重载当前槽位最近保存的存档？未保存进度及全部内存回溯节点将丢失。不会先保存当前进度。",
                    "Reload the active slot's latest save? Unsaved progress and all memory checkpoints will be lost. Current progress will not be saved first.");
            try
            {
                panel.OpenPanel(body, ConfirmPending, CancelPending, false);
                EventLog.Write($"[Rewind] confirm requested: {what}"
                    + (action == WholeDayAction.QuickReload ? " (button confirmation)" : $" (confirm key {other})"));
            }
            catch (Exception e)
            {
                EventLog.Write($"[Rewind] confirm panel failed: {e.GetType().Name}: {e.Message}");
                PendingWholeDay = WholeDayAction.None;
                if (!requiresFileReload) Execute(action);
                else PanelNotice.Show(InspectionLocale.Text("无法显示确认界面，已取消重载",
                    "Could not show confirmation; reload cancelled"), true);
            }
        }

        internal static void ConfirmPending()
        {
            var action = PendingWholeDay;
            PendingWholeDay = WholeDayAction.None;
            if (action == WholeDayAction.None) return;
            EventLog.Write("[Rewind] confirm accepted.");
            Execute(action);
        }

        internal static void CancelPending()
        {
            if (PendingWholeDay == WholeDayAction.None) return;
            PendingWholeDay = WholeDayAction.None;
            EventLog.Write("[Rewind] confirm cancelled.");
        }

        private static void Execute(WholeDayAction action)
        {
            if (action == WholeDayAction.DayStart) RestoreDayStart();
            else if (action == WholeDayAction.PreviousDay) RestorePreviousDay();
            else if (action == WholeDayAction.QuickReload) GameSaveActions.Reload();
        }

        /// <summary>确认框被外部关掉或超时，清掉待确认状态。</summary>
        internal static void TickPending()
        {
            if (PendingWholeDay == WholeDayAction.None) return;
            var ui = StoreUIManager.Instance;
            var panel = ui == null ? null : ui.confirmPanelUIManager;
            bool visible = false;
            try { visible = panel != null && panel.panel != null && panel.panel.activeInHierarchy; } catch { }
            if (!visible || Time.unscaledTime > _pendingUntil)
            {
                PendingWholeDay = WholeDayAction.None;
                EventLog.Write("[Rewind] confirm dismissed.");
            }
        }


        internal static void Restore(Point p, bool allowDayChange = false, bool forceMenu = false)
        {
            if (BetaSaveAndDecorations.Saving)
            {
                PanelNotice.Show(InspectionLocale.Text("游戏正在存档，请稍后重试", "The game is saving. Try again shortly."), true);
                return;
            }
            // The expansion rebuilds its independent repositories via native load
            // hooks. An in-place graph/file reload is not an equivalent lifecycle.
            OptionalModCompatibility.Refresh();
            forceMenu |= OptionalModCompatibility.HasMemoryConflict;
            if (Busy) { PanelNotice.Show("上一次回溯仍在进行，请稍候", true); return; }
            if (PendingMenuReload || PendingPoint != null) { PanelNotice.Show("正在载入存档，请稍候", true); return; }
            if (CustomerCheckpoint.Restoring) { PanelNotice.Show("正在恢复顾客节点，请稍候", true); return; }
            if (Settling)
            {
                EventLog.Write("[Rewind] restore ignored: the previous reload is still settling.");
                PanelNotice.Show("上一个节点还在载入，请稍候", true);
                return;
            }
            if (p == null || !File.Exists(p.Path))
            {
                Plugin.LogSource.LogWarning("[Rewind] checkpoint file missing.");
                PanelNotice.Show("节点文件已丢失，无法回溯" + "\n详情请查看日志（设置中的“查看日志”）", true);
                return;
            }

            // 游戏存档不保存“当前顾客”，营业中(OPEN)的状态写回去会让当天变成 0 顾客并直接结算。
            if (p.State == 1 && !Plugin.CfgAllowOpen.Value)
            {
                EventLog.Write($"[Rewind] 跳过 '{p.Label}'：该节点处于营业中(OPEN)，游戏存档不支持中途恢复。");
                PanelNotice.Show("无法回溯：" + p.Label + " 是营业中节点，游戏存档不支持中途恢复" + "\n详情请查看日志（设置中的“查看日志”）", true);
                return;
            }

            Busy = true;
            try
            {
                int slot;
                string active = ActiveSlotPath(out slot);
                if (active == null || slot != p.SlotId
                    || (!allowDayChange && p.Day != StoreStation.GetDayCounter())
                    || p.RunId != Plugin.Store()?.runID)
                {
                    Plugin.LogSource.LogError("[Rewind] cannot locate active slot file.");
                    string why = active == null ? "找不到当前存档文件"
                        : slot != p.SlotId ? "当前存档槽位与节点不一致（" + slot + " != " + p.SlotId + "）"
                        : !allowDayChange && p.Day != StoreStation.GetDayCounter() ? "节点不是今天的（第 " + p.Day + " 天）"
                        : "存档进度标识不一致（可能已换档）";
                    PanelNotice.Show("无法回溯：" + why + "\n详情请查看日志（设置中的“查看日志”）", true);
                    return;
                }

                EventLog.Write($"[Rewind] restoring '{p.Label}' (mode={(forceMenu ? "menu" : Plugin.CfgRestoreMode.Value)})");

                // 只加载、不覆盖当前存档：把 NewGameData.saveFile 指向检查点文件，
                // 游戏自己经 SaveFiles.ResolveLoadFile() 读取；之后的写档仍由游戏按自己的节奏执行。
                // 用 ASCII 临时名放到存档根目录：检查点文件名含中文，避免 ES3 解析差异。
                const string stageName = "pstools_restore.es3";
                try { File.Copy(p.Path, Path.Combine(Application.persistentDataPath, stageName), true); }
                catch (Exception e) { EventLog.Write("[Rewind] stage copy failed: " + e.Message); return; }
                try { CheckpointStorage.Touch(Root, p.Path); } catch { }
                PendingLoadFile = stageName;

                // 给当前状态留一份备份（只复制，不改动原存档）
                try { File.Copy(active, active + ".pre_restore", true); } catch { }

                string mode = forceMenu ? "menu" : Plugin.CfgRestoreMode.Value;
                PendingPoint = p;
                LoadGate.Begin(new SaveMetadata(p.Day, p.Cash, p.State, p.SlotId, p.RunId));
                LoadStartedAt = Time.unscaledTime;
                if (mode == "menu")
                {
                    GoToMenuAndAutoLoad(slot);
                    return;
                }
                if (mode == "scene")
                {
                    ReloadScene(slot);
                    return;
                }

                bool loaded = false;
                try
                {
                    var data2 = NewGameData.Instance;
                    if (data2 != null && !string.IsNullOrEmpty(PendingLoadFile)) data2.saveFile = PendingLoadFile;
                    PlayerStore.Instance.LoadGame();
                    loaded = true;
                    Plugin.LogSource.LogInfo("[Rewind] LoadGame() returned.");
                }
                catch (Exception e)
                {
                    Plugin.LogSource.LogWarning($"[Rewind] LoadGame() threw: {e.GetType().Name}: {e.Message}");
                }

                // 自动模式：LoadGame 之后如果现金还是回退前那个值，说明内存没被覆盖，改用重载场景
                if (mode == "auto")
                {
                    int now = SafeCash();
                    if (!loaded || (now != p.Cash && now >= 0 && p.Cash >= 0))
                    {
                        EventLog.Write($"[Rewind] LoadGame() did not apply (cash now={now}, expect={p.Cash}); reloading scene.");
                        ReloadScene(slot);
                    }
                    else
                    {
                        EventLog.Write("[Rewind] LoadGame() applied (cash matched checkpoint).");
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogError($"[Rewind] restore failed: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                Busy = false;
            }
        }

        // ---------- 回主菜单再自动载入（唯一被实测证明可用的路径） ----------

        internal static bool PendingMenuReload;
        internal static int PendingSlot = -1;
        internal static Point PendingPoint;
        /// <summary>恢复期间要加载的检查点文件（相对存档目录）。为空表示按槽位正常加载。</summary>
        internal static string PendingLoadFile;
        /// <summary>上一次回溯的载入/收尾还没结束；此时拒绝新的回溯，避免两次载入互相踩状态。</summary>
        internal static bool Settling;

        private static void GoToMenuAndAutoLoad(int slotId)
        {
            PendingMenuReload = true;
            PendingSlot = slotId;
            try
            {
                try { PlayerPrefs.SetInt("activeSaveSlotId", slotId); PlayerPrefs.Save(); } catch { }
                EventLog.Write($"[Rewind] loading menu scene (index 0) to reload slot {slotId} ...");
                UnityEngine.SceneManagement.SceneManager.LoadScene(0);
            }
            catch (Exception e)
            {
                EventLog.Write($"[Rewind] menu reload failed ({e.GetType().Name}: {e.Message}); falling back to scene reload.");
                ReloadScene(slotId);
            }
        }

        private static void ReloadScene(int slotId)
        {
            try
            {
                try { PlayerPrefs.SetInt("activeSaveSlotId", slotId); PlayerPrefs.Save(); } catch { }
                var data3 = NewGameData.Instance;
                if (data3 != null && !string.IsNullOrEmpty(PendingLoadFile)) data3.saveFile = PendingLoadFile;
                var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                UnityEngine.SceneManagement.SceneManager.LoadScene(scene.name);
                EventLog.Write($"[Rewind] reloaded scene '{scene.name}'.");
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogError($"[Rewind] scene reload failed: {e.GetType().Name}: {e.Message}");
                EventLog.Write("[Rewind] save file restored; quit to main menu and load the slot manually.");
            }
        }

        // ---------- 工具 ----------

        private static int SafeCash()
        {
            try { return PlayerStore.Instance.GetCash(); } catch { return -1; }
        }

        private static int SafeState()
        {
            try { return (int)PlayerStore.Instance.storeState; } catch { return -1; }
        }

        /// <summary>读出当前等待队列里的顾客 id（存档不会保存这些，只能我们自己记）。</summary>
        internal static List<string> SnapshotClientIds()
        {
            var ids = new List<string>();
            try
            {
                var store = Plugin.Store();
                if (store == null) return ids;
                var mgr = store.storeClientManager;
                if (mgr == null) return ids;

                // 当前正在接待的顾客（不在 clientStack 里，回退后就会“少一个”）
                try
                {
                    var inst = store.currentClientInstance;
                    if (inst != null)
                    {
                        var bp = inst.GetClientBlueprint();
                        if (bp != null && !string.IsNullOrEmpty(bp.identifier))
                        {
                            ids.Add(bp.identifier);
                            Plugin.LogSource.LogInfo($"[Rewind] snapshot: current client = {bp.identifier}");
                        }
                    }
                }
                catch (Exception e)
                {
                    Plugin.LogSource.LogInfo($"[Rewind] currentClientInstance unavailable: {e.GetType().Name}");
                }

                var stack = mgr.clientStack;
                if (stack != null)
                {
                    int n = stack.Count;
                    for (int i = 0; i < n && i < 30; i++)
                    {
                        var c = stack[i];
                        if (c == null) continue;
                        var id = c.identifier;
                        if (!string.IsNullOrEmpty(id)) ids.Add(id);
                    }
                }
                Plugin.LogSource.LogInfo($"[Rewind] snapshot: {ids.Count} waiting client(s) [{string.Join(",", ids.ToArray())}]");
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogWarning($"[Rewind] SnapshotClientIds failed: {e.GetType().Name}: {e.Message}");
            }
            return ids;
        }
        private static string Sanitize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "cp";
            foreach (char c in Path.GetInvalidFileNameChars())
                s = s.Replace(c, '_');
            return s.Length > 40 ? s.Substring(0, 40) : s;
        }
    }

    internal static class EventLog
    {
        internal static string Path => System.IO.Path.Combine(Application.persistentDataPath, "PSTools.log");
        internal static bool Verbose => Plugin.CfgVerboseLog?.Value == true;

        internal static void Debug(string msg)
        {
            if (Verbose) Write(msg);
        }

        internal static void Write(string msg)
        {
            string line = WithBrand(msg);
            bool error = line.IndexOf("FAILED", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("failed:", StringComparison.OrdinalIgnoreCase) >= 0;
            string record = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {line}";
            try
            {
                RollingLog.Append(Path, record);
            }
            catch { }
            if (error)
            {
                try { RollingLog.Append(System.IO.Path.Combine(Application.persistentDataPath,
                    "PSTools_errors.log"), record, 1024 * 1024, 2); }
                catch { }
            }
            if (error) Plugin.LogSource?.LogError(line);
            else Plugin.LogSource?.LogInfo(line);
        }

        /// <summary>
        /// 统一日志头：原来的 [Customer]/[Rewind]/[Shutter] 等子系统标签保留为后缀，
        /// 前面加品牌前缀，得到 [QuickSL/Customer] 这种形式；没有标签的行加 [QuickSL]。
        /// </summary>
        private static string WithBrand(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return "[QuickSL]";
            if (msg[0] == '[')
            {
                int end = msg.IndexOf(']');
                if (end > 1 && end + 1 < msg.Length && msg[end + 1] == ' ')
                {
                    string tag = msg.Substring(1, end - 1);
                    if (tag.StartsWith("QuickSL", StringComparison.Ordinal)) return msg;
                    return "[QuickSL/" + tag + "]" + msg.Substring(end + 1);
                }
            }
            return "[QuickSL] " + msg;
        }
    }

    /// <summary>游戏自然保存后安排只读检查，等待其延迟写盘完成。</summary>
    internal static class RewindPatches
    {
        [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.SaveGame))]
        [HarmonyPostfix]
        public static void AfterSaveGame()
        {
            OverlayBootstrap.Ensure();
            Rewind.Saved();
        }
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.LoadGame))]
    internal static class RewindNativeLoadPatch
    {
#if MONO
        [HarmonyPrefix]
        private static void Prefix(out NativeLoadDiagnostics.Scope __state) => __state = NativeLoadDiagnostics.Enter();
        [HarmonyFinalizer]
        private static void Finalizer(NativeLoadDiagnostics.Scope __state, Exception __exception) =>
            NativeLoadDiagnostics.Exit(__state, true, __exception);
#endif
        [HarmonyPostfix]
        private static void Postfix(PlayerStore __instance)
        {
            Rewind.NativeLoaded(__instance);
#if MONO
            NativeSaveHistoryPatch.ReconcileActive(__instance.saveSlotId);
#endif
        }
    }

    /// <summary>热键 + 事件日志。IMGUI 在这个 build 里被裁掉了，UI 用日志替代。</summary>
    public class RewindOverlay : MonoBehaviour
    {
        private bool _inputBroken;

        // 自测状态机（Debug.SelfTest）
        private int _testStage;
        private float _testT;
        private bool _testOpened;

        // 回退：回菜单后自动载入
        private int _menuStage;
        private float _menuT;

        // 载入后的收尾（随机数 / 补顾客）
        private int _resumeStage;
        private float _resumeT;
        // 载入期间保留节点信息；PendingPoint 会提前清空，避免 Restoring 挡住新顾客的捕获
        private Rewind.Point _resumePoint;

        // 进店检查点
        private bool _bootDone;
        private float _bootTimer;

        // 轮询式检查点
        private int _lastState = -1;
        private bool _dayStartPending;
        private float _dayStartArmedAt;
        private bool _lastArrived;
        private int _lastStackCount = -1;

#if !MONO
        public RewindOverlay() : base(Il2CppInterop.Runtime.Injection.ClassInjector.DerivedConstructorPointer<RewindOverlay>())
        {
            Il2CppInterop.Runtime.Injection.ClassInjector.DerivedConstructorBody(this);
        }

        public RewindOverlay(IntPtr ptr) : base(ptr) { }
#endif

        private void Update()
        {
            try
            {
                OptionalModCompatibility.Tick();
#if MONO
                SignboardCompatibility.Tick();
                UpdateNotice.Tick();
#endif
                RunSelfTest();
                MenuReloadStep();
                PostLoadResume();
                Rewind.Tick();
                Rewind.TickPending();
                CustomerCheckpoint.Tick();
                Transaction.Tick();
                CashWatchdog.Tick();
            }
            catch (Exception e)
            {
                if (!_inputBroken)
                {
                    _inputBroken = true;
                    Plugin.LogSource.LogWarning($"[Overlay] update failed: {e}");
                }
            }

            if (_inputBroken) return;
            try
            {
                if (NightRunCompatibility.IsAway)
                {
                    if (CheckpointPicker.Active)
                    {
                        CheckpointPicker.Cancel();
                        CheckpointPicker.RevealPanel = false;
                    }
                    return;
                }
                if (CheckpointPanel.SuppressHotkeys || ToolboxBridge.PeerCapturing) return;
                if (CheckpointPicker.TickInput()) return;
                if (!StoreUIManager.IsAnyTyping())
                {
                    if (Plugin.Down(Plugin.CfgKeyQuickReload)) { GameSaveActions.RequestReload(); return; }
                    if (Plugin.Down(Plugin.CfgKeyReroll)) { GameSaveActions.Reroll(); return; }
                }
                if (Plugin.Down(Plugin.CfgKeyPrev))
                {
                    CheckpointPicker.Begin();
                    return;
                }

                if (Plugin.CfgKeyManual != null && Plugin.Down(Plugin.CfgKeyManual))
                    CustomerCheckpoint.CaptureManual();

                // 整日回退会覆盖存档槽位，默认先弹确认；确认框未关时，
                // 再按“相反”的那个热键直接确认（同键则取消），避免连按误触。
                bool dayKey = Plugin.Down(Plugin.CfgKeyDay);
                bool prevDayKey = Plugin.CfgKeyPrevDay != null && Plugin.Down(Plugin.CfgKeyPrevDay);

                if (Rewind.PendingWholeDay != Rewind.WholeDayAction.None)
                {
                    if (Rewind.PendingWholeDay == Rewind.WholeDayAction.DayStart && prevDayKey)
                    {
                        prevDayKey = false; dayKey = false;
                        Rewind.ConfirmPending();
                    }
                    else if (Rewind.PendingWholeDay == Rewind.WholeDayAction.PreviousDay && dayKey)
                    {
                        prevDayKey = false; dayKey = false;
                        Rewind.ConfirmPending();
                    }
                    else if (dayKey || prevDayKey)
                    {
                        prevDayKey = false; dayKey = false;
                        Rewind.CancelPending();
                    }
                }

                if (dayKey) Rewind.RequestDayStart();
                if (prevDayKey) Rewind.RequestPreviousDay();
            }
            catch (Exception e)
            {
                _inputBroken = true;
                Plugin.LogSource.LogWarning($"[Overlay] input broken: {e}");
            }
        }

        /// <summary>
        /// 观察式“进店”检查点：不依赖具体加载方法，等 PlayerStore 出现并稳定几秒后抓一次。
        /// </summary>
        private void BootCapture()
        {
            if (_bootDone) return;
            if (!Plugin.CfgRewind.Value) return;

            PlayerStore store = null;
            store = Plugin.Store();

            if (store == null)
            {
                _bootTimer = 0f;
                return;
            }

            _bootTimer += Time.deltaTime;
            if (_bootTimer < 3f) return;

            // 同样要等“今天还没人上门”，否则会把带顾客的中间态存成开业前节点。
            bool idle = false;
            try
            {
                idle = (int)store.storeState == 2 && !store.isClientArrived
                    && store.currentClientInstance == null && !store.isClientBeingArrested;
            }
            catch { }
            if (!idle)
            {
                if (_bootTimer < 25f) return;
                Plugin.LogSource.LogWarning("[Rewind] boot checkpoint skipped: a client was already present");
            }

            _bootDone = true;
            Rewind.Capture("进店", true);
        }

        /// <summary>
        /// 轮询式检查点：不依赖具体方法名，直接盯 PlayerStore 的状态变化。
        ///   storeState 进入 MORNING → 开业前
        ///   storeState 进入 OPEN    → 开门
        ///   isClientArrived 由 false 变 true → 某位顾客到来
        /// </summary>
        private void PollCheckpoints()
        {
            if (!Plugin.CfgRewind.Value) return;

            PlayerStore s = null;
            s = Plugin.Store();

            if (s == null)
            {
                _lastState = -1;
                _lastArrived = false;
                return;
            }

            if (Time.frameCount % 5 != 0) return; // 每 5 帧检查一次就够

            int state = -1;
            bool arrived = false;
            try { state = (int)s.storeState; } catch { }
            try { arrived = s.isClientArrived; } catch { }

            if (state != _lastState)
            {
                if (state == 2)
                {
                    // MORNING：要等“今天真的还没人上门”再拍，否则会把带顾客的中间态存成开业前节点，
                    // 恢复后就会出现“店里没人却既不能叫下一位、也遣散不掉”的幽灵顾客。
                    _dayStartPending = true;
                    _dayStartArmedAt = Time.unscaledTime;
                }
                else if (state == 1 && Plugin.CfgCaptureMidDay.Value)
                    Rewind.Capture("开门", false);                 // OPEN（默认不记：存档恢复不了）
                _lastState = state;
            }

            if (_dayStartPending)
            {
                bool idle = !arrived && s.currentClientInstance == null && !s.isClientBeingArrested
                    && !s.isHandlingShootout;
                if (idle)
                {
                    _dayStartPending = false;
                    Rewind.Capture("开业前", true);
                }
                else if (Time.unscaledTime - _dayStartArmedAt > 20f)
                {
                    _dayStartPending = false;
                    EventLog.Write("[Rewind] day-start checkpoint skipped: a client was already present for 20s");
                }
            }

            if (!Plugin.CfgCaptureMidDay.Value)
            {
                _lastArrived = arrived;
                return;
            }

            if (arrived && !_lastArrived)
                Rewind.Capture("顾客到来");

            // 队列人数变化也记一个点（这种时刻才带着顾客 id）
            int stackCount = -1;
            try
            {
                var mgr = s.storeClientManager;
                if (mgr != null && mgr.clientStack != null) stackCount = mgr.clientStack.Count;
            }
            catch { }
            if (stackCount != _lastStackCount)
            {
                if (stackCount > 0) Rewind.Capture($"队列{stackCount}人");
                _lastStackCount = stackCount;
            }

            _lastArrived = arrived;        }

        /// <summary>
        /// 存档载入之后：把当时的随机数状态塞回去，营业中(OPEN)的节点再补一位顾客，
        /// 让当天能继续跑而不是被判定为 0 顾客直接结算。
        /// </summary>
        private void PostLoadResume()
        {
            // A second verified reload can start before the old diagnostic tail ends.
            // Its load gate and metadata must take precedence over the previous point.
            if (Rewind.PendingPoint != null && !ReferenceEquals(Rewind.PendingPoint, _resumePoint))
            {
                _resumePoint = null;
                _resumeStage = 0;
            }
            var p = _resumePoint ?? Rewind.PendingPoint;
            if (p == null) { _resumeStage = 0; Rewind.Settling = false; return; }

            if (_resumeStage == 0)
            {
                if (Rewind.PendingMenuReload) return;
                if (!Rewind.LoadGate.Completed)
                {
                    if (Time.unscaledTime - Rewind.LoadStartedAt > 90f)
                    {
                        EventLog.Write("[Rewind] native load completion not verified within 90s; staged checkpoint retained, resume cancelled.");
                        PanelNotice.Show("回溯载入未确认完成，请查看日志", true);
                        Rewind.CancelPendingLoad();
                    }
                    return;
                }
                PlayerStore s = null;
                s = Plugin.Store();
                if (s == null) return;
                // 新存档已经就位：立刻清掉“恢复中”标记并重置节点系统，
                // 否则接下来几秒内到店的顾客会被 Restoring 挡掉、或稍后被延迟的重置清空。
                _resumePoint = p;
                Rewind.Settling = true;
                Rewind.PendingPoint = null;
                // 载入完成：恢复正常按槽位加载，避免下次“继续游戏”还去读检查点文件。
                try { if (NewGameData.Instance != null) NewGameData.Instance.saveFile = null; } catch { }
                Rewind.PendingLoadFile = null;
                Rewind.LoadGate.Reset();
                try { File.Delete(Path.Combine(Application.persistentDataPath, "pstools_restore.es3")); } catch { }
                Rewind.ResetAfterFileReload();
                ResetPollingAfterFileReload();
                CustomerCheckpoint.ResetAfterFileReload();
                _resumeStage = 1;
                _resumeT = Time.time;
                return;
            }

            if (_resumeStage == 1)
            {
                if (Time.time < _resumeT + 3f) return;

                if (p.IsQuickReload || OptionalModCompatibility.HasMemoryConflict)
                {
                    // This action requests an ordinary native load, not checkpoint repair.
                    // Do not reconstruct customers, dismiss them or modify the shutter.
                    EventLog.Write((p.IsQuickReload ? "[SaveActions]" : "[Compatibility]")
                        + " RELOAD OK native-load-verified; memory checkpoints expired; native post-load state preserved");
                    Rewind.Settling = false;
                    _resumePoint = null;
                    _resumeStage = 0;
                    return;
                }

                // 随机数状态：这个 build 的 interop 没有暴露 Random.State，先跳过。

                // 队列恢复：默认关闭。实测 SetupWaitingClient 会造出一个没有贴图的坏顾客，
                // 所以默认只做“回到当天开业前”的存档恢复。
                if (Plugin.CfgQueueRebuild.Value)
                {
                    int restoredN = 0;
                    if (p.ClientIds != null && p.ClientIds.Count > 0)
                    {
                        foreach (var id in p.ClientIds)
                        {
                            try
                            {
                                PlayerStore.Instance.SetupWaitingClient(id);
                                restoredN++;
                            }
                            catch (Exception e)
                            {
                                EventLog.Write($"[Rewind] SetupWaitingClient('{id}') failed: {e.GetType().Name}: {e.Message}");
                            }
                        }
                        EventLog.Write($"[Rewind] re-queued {restoredN}/{p.ClientIds.Count} client(s).");
                    }

                    try
                    {
                        PlayerStore.Instance.HandleFutureClientQueue();
                        EventLog.Write("[Rewind] HandleFutureClientQueue() called.");
                    }
                    catch (Exception e)
                    {
                        EventLog.Write($"[Rewind] HandleFutureClientQueue failed: {e.GetType().Name}: {e.Message}");
                    }

                    try
                    {
                        var mgr = PlayerStore.Instance.storeClientManager;
                        int n = (mgr != null && mgr.clientStack != null) ? mgr.clientStack.Count : -1;
                        EventLog.Write($"[Rewind] clientStack count after rebuild = {n}");
                    }
                    catch { }
                }
                else
                {
                    EventLog.Write("[Rewind] queue rebuild disabled - restored as a plain day-start save.");
                }

                _resumeStage = 2;
                _resumeT = Time.time;
                return;
            }

            if (_resumeStage == 2)
            {
                if (Time.time < _resumeT + 3f) return;
                try
                {
                    var store = PlayerStore.Instance;
                    int state = (int)store.storeState;
                    EventLog.Write($"[Rewind] post-load state: arrived={store.isClientArrived}, state={state}");
                    if (state == 2)
                    {
                        // 开业前的存档若残留“已有顾客到达”，恢复后会变成看不见、又赶不走的幽灵顾客：
                        // 叫下一位被 currentClientInstance 挡住，遣散又没有可互动实例。
                        if (store.currentClientInstance != null)
                        {
                            try
                            {
                                store.DismissCurrentClient(false, true, false);
                                EventLog.Write("[Rewind] cleared stale client instance at day start");
                            }
                            catch (Exception e)
                            {
                                EventLog.Write("[Rewind] clear stale client failed: " + e.Message);
                            }
                        }
                        if (store.isClientArrived)
                        {
                            store.isClientArrived = false;
                            EventLog.Write("[Rewind] cleared stale isClientArrived at day start");
                        }
                    }
                    // 载入时如果存档正好带着“卷帘门转场锁”，之后没有任何流程会把它减回去，
                    // 表现为按卷帘门完全没反应。这里在没有对话/移动时兜底清掉。
                    var dlg = DialogUIManager.Instance;
                    var mono = StoreClientMono.Instance;
                    bool idleForShutter = dlg != null && dlg.currentDialog == null && dlg.isConversationActiveFlag == 0
                        && !dlg.isWaitingForManualAdvance && (mono == null || !mono.IsMoving());
                    if (idleForShutter && store.lockShutterButtonFlag != 0)
                    {
                        EventLog.Write($"[Rewind] cleared stale lockShutterButtonFlag={store.lockShutterButtonFlag} after load");
                        store.lockShutterButtonFlag = 0;
                    }
                    if (!p.IsDayStart && p.State == 1 && Plugin.CfgAutoOpenAfterRestore.Value)
                    {
                        store.OpenShutter();
                        EventLog.Write("[Rewind] OpenShutter() called after restore.");
                    }
                }
                catch (Exception e)
                {
                    EventLog.Write($"[Rewind] post-load action failed: {e.GetType().Name}: {e.Message}");
                }
                // 重置已经在载入完成的瞬间做过，这里不能再做一次：会清掉期间刚捕获的顾客节点。
                // 载入与首轮修正都已完成，可以接受下一次回溯请求。
                Rewind.Settling = false;
                _resumeStage = 3;
                _resumeT = Time.time;
                return;
            }

            if (_resumeStage == 3)
            {
                if (Time.time < _resumeT + 5f) return;
                try
                {
                    if (EventLog.Verbose)
                        EventLog.Write($"[Rewind] +5s: arrived={PlayerStore.Instance.isClientArrived}, state={(int)PlayerStore.Instance.storeState}, cash={PlayerStore.Instance.playerCash}");
                }
                catch { }
                _resumeStage = 4;
                _resumeT = Time.time;
                return;
            }

            if (_resumeStage == 4)
            {
                if (Time.time < _resumeT + 15f) return;
                try
                {
                    if (EventLog.Verbose)
                        EventLog.Write($"[Rewind] +20s: arrived={PlayerStore.Instance.isClientArrived}, state={(int)PlayerStore.Instance.storeState}, cash={PlayerStore.Instance.playerCash}");
                }
                catch { }
                _resumeStage = 0;
                _resumePoint = null;
                Rewind.Settling = false;
            }
        }

        internal void ResetPollingAfterFileReload()
        {
            _lastState = -1;
            _lastArrived = false;
            _lastStackCount = -1;
            _bootDone = false;
            _bootTimer = 0f;
        }

        /// <summary>
        /// 回退的第二步：回到主菜单后自动 打开存档列表 → 载入目标槽位。
        /// </summary>
        private void MenuReloadStep()
        {
            if (!Rewind.PendingMenuReload)
            {
                _menuStage = 0;
                return;
            }

            if (_menuStage == 0)
            {
                var mm = MainMenuUIController.Instance;
                if (mm == null) return;
                EventLog.Write("[Rewind] menu reached, loading slot directly (skipping save UI).");
                if (DirectLoad(Rewind.PendingSlot))
                {
                    Rewind.PendingMenuReload = false;
                    _menuStage = 0;
                    return;
                }
                // 直接载入失败时退回原生读档面板流程
                try { mm.OnLoadGameClick(); }
                catch (Exception e) { EventLog.Write($"[Rewind] OnLoadGameClick failed: {e.GetType().Name}: {e.Message}"); }
                _menuStage = 1;
                _menuT = Time.time;
            }
            else if (_menuStage == 1)
            {
                if (Time.time < _menuT + 1.5f) return;

                var slots = FindSlots();
                var target = slots?.Find(s => s.slotId == Rewind.PendingSlot);
                if (target != null)
                {
                    EventLog.Write($"[Rewind] auto-loading slot {target.slotId}.");
                    try { target.OnLoadClick(); }
                    catch (Exception e) { EventLog.Write($"[Rewind] OnLoadClick failed: {e.GetType().Name}: {e.Message}"); }
                    Rewind.PendingMenuReload = false;
                    _menuStage = 0;
                    return;
                }

                // 正式版读档面板由 SaveUIManager 异步 PopulateSlots，且会混入按天历史条目；
                // 槽位元素可能还没生成或 slotId 对不上。等到超时仍找不到时，
                // 直接走 LoadSlot() 的内部路径（写 NewGameData.saveSlot → StartNewGameClick）。
                if (Time.time > _menuT + 6f)
                {
                    EventLog.Write($"[Rewind] slot element not found (pending={Rewind.PendingSlot}, elements={slots?.Count ?? 0}); using direct load path.");
                    if (DirectLoad(Rewind.PendingSlot))
                    {
                        Rewind.PendingMenuReload = false;
                        _menuStage = 0;
                    }
                    else if (Time.time > _menuT + 12f)
                    {
                        EventLog.Write("[Rewind] direct load path failed, abort.");
                        Rewind.PendingMenuReload = false;
                        Rewind.PendingPoint = null;
                        _menuStage = 0;
                    }
                }
            }
        }

        /// <summary>复刻 SaveSlotElement.LoadSlot()：设置目标槽位后由主菜单自己加载。</summary>
        private static bool DirectLoad(int slot)
        {
            try
            {
                var data = NewGameData.Instance;
                var mm = MainMenuUIController.Instance;
                if (data == null || mm == null) return false;
                data.saveSlot = slot;
                if (!string.IsNullOrEmpty(Rewind.PendingLoadFile)) data.saveFile = Rewind.PendingLoadFile;
                try { mm.saveUIManager?.CloseUI(); } catch { }
                mm.StartNewGameClick();
                EventLog.Write($"[Rewind] StartNewGameClick() issued for slot {slot}.");
                return true;
            }
            catch (Exception e)
            {
                EventLog.Write($"[Rewind] direct load failed: {e.GetType().Name}: {e.Message}");
                return false;
            }
        }

        /// <summary>
        /// 自动走一遍：载入存档 → 等检查点 → 回退 → 再等一会。
        /// 只在 Debug.SelfTest = true 时运行，用来做无人值守验证。
        /// </summary>
        private void RunSelfTest()
        {
            if (Plugin.CfgSelfTest == null || !Plugin.CfgSelfTest.Value) return;
            if (_testStage >= 3) return;

            if (_testStage == 0)
            {
                if (Time.time < 6f) return;
                var mm = MainMenuUIController.Instance;
                if (mm == null) return;

                EventLog.Write($"[SelfTest] menu found, previousSave={mm.IsPreviousSaveExist()} -> opening load panel.");
                mm.OnLoadGameClick();
                _testStage = 1;
                _testT = Time.time;
            }
            else if (_testStage == 1)
            {
                if (Time.time < _testT + 1.5f) return;

                var slots = FindSlots();
                if (slots == null || slots.Count == 0)
                {
                    if (Time.time > _testT + 12f)
                    {
                        EventLog.Write("[SelfTest] no save slots found, abort.");
                        _testStage = 4;
                    }
                    return;
                }

                var target = slots[0];
                var ids = new List<string>();
                foreach (var s in slots) ids.Add(s.slotId.ToString());
                EventLog.Write($"[SelfTest] slots=[{string.Join(",", ids.ToArray())}] loading slot {target.slotId}.");

                target.OnLoadClick();
                _testStage = 2;
                _testT = Time.time;
            }
            else if (_testStage == 2)
            {
                if (Time.time < _testT + 8f) return;

                if (!_testOpened)
                {
                    try
                    {
                        PlayerStore.Instance.OpenShutter();
                        EventLog.Write("[SelfTest] OpenShutter() called.");
                    }
                    catch (Exception e)
                    {
                        EventLog.Write($"[SelfTest] OpenShutter failed: {e.GetType().Name}: {e.Message}");
                    }
                    _testOpened = true;
                }

                // 等一个营业中(OPEN)的检查点出现，然后回退到它
                for (int i = Rewind.Points.Count - 1; i >= 0; i--)
                {
                    if (Rewind.Points[i].State != 1) continue;
                    var target = Rewind.Points[i];
                    EventLog.Write($"[SelfTest] OPEN checkpoint '{target.Label}' found; restoring it.");
                    _testStage = 3;
                    _testT = Time.time;
                    Rewind.Restore(target);
                    return;
                }

                if (Time.time > _testT + 60f)
                {
                    EventLog.Write("[SelfTest] no OPEN checkpoint after 60s, abort.");
                    _testStage = 4;
                }
            }
            else if (_testStage == 3)
            {
                if (Time.time < _testT + 12f) return;
                EventLog.Write("[SelfTest] finished.");
                _testStage = 4;
            }
        }

        private static List<SaveSlotElement> FindSlots()
        {
            var result = new List<SaveSlotElement>();
            try
            {
#if MONO
                var type = typeof(SaveSlotElement);
#else
                var type = Il2CppInterop.Runtime.Il2CppType.Of<SaveSlotElement>();
#endif
                var objs = Resources.FindObjectsOfTypeAll(type);
                if (objs == null) return result;
                foreach (var o in objs)
                {
                    var s = o.TryCast<SaveSlotElement>();
                    if (s != null) result.Add(s);
                }
            }
            catch (Exception e)
            {
                EventLog.Write($"[SelfTest] FindSlots failed: {e.GetType().Name}: {e.Message}");
            }
            return result;
        }
    }
}
