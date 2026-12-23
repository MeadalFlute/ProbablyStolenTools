using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using HarmonyLib;
#if !MONO
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
#endif
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ProbablyStolenTools
{
    internal static class CustomerCheckpoint
    {
        private static readonly CustomerBoundary Boundary = new();
        private static readonly CheckpointHistory<Snapshot> History = new(20, node => !node.IsDayStart,
            node => node.Day, ArchiveAbandoned);
        internal sealed class AbandonedNode
        {
            internal int Day, Cash;
            internal string Label;
        }
        internal static readonly List<AbandonedNode> Abandoned = new();
        private static void ArchiveAbandoned(Snapshot node)
        {
            Abandoned.Add(new AbandonedNode { Day = node.Day, Cash = node.Cash, Label = Name(node) });
            if (Abandoned.Count > 80) Abandoned.RemoveAt(0);
        }
        private static int _morningAttemptDay = -1;
        private static Snapshot _active;
        internal static Snapshot ClosedNode { get; private set; }
        private static bool _closeCapturePending; // Schedules an automatic node; never a restore guard.
        private static readonly CheckpointReturnGate ReturnGate = new();
        private static bool _outside => ReturnGate.Outside;
        private static float _arrivedAt;
        private static float _closeAfter, _settledSince;
        private static long _nextId;
        private static readonly Dictionary<IntPtr, GameItemElement> RetainedItems = new();
        private static readonly Dictionary<IntPtr, GameItemElement> Deleted = new();
        private static readonly CheckpointCallbackTracker PendingCallbacks = new();
        private static bool _armed;
        private static bool _faulted;
        private static long _epoch;
        private static Snapshot _visualProbe;
        private static int _visualProbeFrame;
        private static long _visualProbeEpoch;
#if MONO
        private static bool _semanticShadowAttempted;
        private static bool _entityBoundaryAttempted;
        private static readonly SemanticCheckpointSampling EntitySamples = new();
#endif
        internal static bool Restoring { get; private set; }
        internal static bool PatchesReady;
        internal static bool MaintenanceEnabled => Plugin.CfgCustomerCheckpoint?.Value == true && PatchesReady;
        internal static bool Enabled => MaintenanceEnabled && OptionalModCompatibility.MemoryCheckpointsAllowed;
        internal static bool AutoCapture => Enabled && Plugin.CfgAutoCheckpoints?.Value == true;
        internal static string Status { get; private set; } = "Waiting for a new customer";
        internal static IReadOnlyList<Snapshot> Nodes => History.Items;
        internal static int CustomerCount => Nodes.Count(node => node.Day == Boundary.Day && !node.IsDayStart && (!node.IsClosed || node.IsManual || node.IsReturn));
        internal static bool IsFuture(Snapshot node) => History.IsFuture(node);
        private static int _failureRevision;
        private static string _failureNoticeKey;
        internal static string LastCaptureError { get; private set; }
        internal static int Revision => unchecked(History.Revision + _failureRevision);
        internal static long ActiveId => _active?.Id ?? 0;

        /// <summary>一次捕获失败的记录：面板里以“损坏”节点显示，悬停看原因。</summary>
        internal sealed class Failure
        {
            internal string Label;
            internal string Reason;
            internal DateTime At;
            internal int Day;
        }

        internal static readonly List<Failure> Failures = new List<Failure>();

        private static void RecordFailure(bool closed, bool manual, Exception e, bool dayStart = false, bool returned = false)
        {
            try
            {
                string label = returned ? InspectionLocale.Text("返店", "Returned")
                    : dayStart ? InspectionLocale.Text("开业前", "Day start") : manual ? InspectionLocale.Text("手动", "Manual")
                    : closed ? InspectionLocale.Text("闭店", "Closed") : InspectionLocale.Text("顾客", "Customer");
                if (!closed && !manual && !dayStart && !returned)
                {
                    try
                    {
                        var client = Plugin.Store()?.currentClientInstance;
                        if (client != null) label = client.GetClientBlueprint().identifier ?? label;
                    }
                    catch { }
                }
                string reason = CheckpointFailureMessage.Describe(e, LocalePolicy.IsLanguage(InspectionLocale.Code, "zh"));
                Failures.Insert(0, new Failure { Label = label, Reason = reason, At = DateTime.Now, Day = Boundary.Day });
                LastCaptureError = reason;
                _failureRevision++;
                string noticeKey = reason;
                if (manual || noticeKey != _failureNoticeKey)
                {
                    PanelNotice.Show(InspectionLocale.Text("节点建立失败，已保留旧节点：", "Checkpoint skipped; previous checkpoints retained: ")
                        + label + "\n" + reason, true);
                    EventLog.Write("[Snapshot] capture failure guidance: " + reason.Replace("\n", " | ")
                        + " project=" + CheckpointFailureMessage.ProjectUrl);
                }
                _failureNoticeKey = noticeKey;
                while (Failures.Count > 5) Failures.RemoveAt(Failures.Count - 1);
            }
            catch { }
        }
        internal sealed class Snapshot : IDisposable
        {
#if MONO
            internal SignboardCompatibility Signboards;
#endif
            internal long Id;
            internal string Label;
            internal string DisplayName;
            internal bool IsClosed;
            internal bool IsManual;
            internal bool IsDayStart;
            internal bool IsReturn;
            internal int StoreState;
            internal int? SettledShutterLock;
            internal string ExpiredReason;
            internal int Day, Cash, Scene;
            internal IntPtr Store, Client;
            internal DateTime At;
            internal StateGraph Graph;
#if MONO
            internal SemanticTagShadow SemanticTags;
            internal SemanticEntityShadow SemanticEntities;
            internal SemanticCaptureOracle BlockOracle;
            internal int EntityBlockOwners, EntityBlockSlots, EntityRuntimeSlots;
#endif
            internal readonly Dictionary<IntPtr, GameItemElement> Items = new();
            internal readonly Dictionary<IntPtr, GameItemElement> RenderedItems = new();
            internal readonly Dictionary<IntPtr, PixelWindow> Windows = new();
            internal readonly List<VisualState> Visuals = new();
            internal Il2CppSystem.Random Random;
            internal UnityRandomState.State UnityRandom;
            internal CustomerVisual Customer;
            internal ShopPhaseVisual Shop;
            public void Dispose()
            {
#if MONO
                Signboards = null;
#endif
                Graph?.Dispose(); Graph = null;
#if MONO
                SemanticTags?.Dispose(); SemanticTags = null;
                SemanticEntities?.Dispose(); SemanticEntities = null;
                BlockOracle?.Dispose(); BlockOracle = null;
#endif
                Items.Clear(); RenderedItems.Clear(); Windows.Clear(); Visuals.Clear();
                Random = null; Customer = null; Shop = null;
            }
        }

        internal static void Arrival()
        {
            if (!AutoCapture || Restoring || Rewind.Restoring || _faulted) return;
            Observe();
            if (Boundary.Client == IntPtr.Zero || Boundary.Attempted) return;
            var intent = Plugin.Store().currentClientInstance.GetClientBlueprint().clientIntent;
            if (!CustomerIntent.Ordinary(intent))
            {
                // 对话/剧情类顾客不建立节点，但不能连累当天已经存在的节点：
                // 之前这里走 Invalidate() → Clear()，一来剧情顾客就把整天的节点清空了，
                // 表现就是“突然没有节点可用”。
                _armed = false;
                Boundary.MarkAttempt();
                Status = "Unsupported customer type: " + intent;
                EventLog.Write("[Customer] unsupported customer type " + intent
                    + ": no checkpoint for this client, existing nodes kept.");
                return;
            }
            _armed = true;
            _captureSince = 0;
            SettleLog.Reset();
            _arrivedAt = Time.unscaledTime;
            Status = "Waiting for the customer's opening dialogue";
            TryCapture();
        }

        internal static void Tick()
        {
            if (Restoring) return;
            if (Plugin.Store() != null) InspectionLocale.LogState();
            Observe();
            if (_visualProbe != null && Time.frameCount >= _visualProbeFrame)
            {
                var probe = _visualProbe;
                _visualProbe = null;
                if (_visualProbeEpoch == _epoch && ReferenceEquals(probe, _active))
                {
                    probe.Customer.Log(probe.Id, "next-frame");
                    var store = Plugin.Store();
                    if (probe.Client != IntPtr.Zero && Ptr(store?.currentClientInstance) == probe.Client
                        && store.isClientArrived && StoreClientMono.Instance?.IsMoving() == false)
                        probe.Customer.ReportMissingPortrait(probe.Id, "next-frame");
                }
            }
            if (!Enabled && (History.Items.Count > 0 || Abandoned.Count > 0 || ClosedNode?.Graph != null))
                Clear("已禁用");
#if MONO
            if (Enabled && !Rewind.Restoring && !Rewind.Settling) ReleaseOverdueClosedCallbacks();
#endif
            if (!AutoCapture)
            {
                _armed = false;
                _closeCapturePending = false;
                _captureSince = _settledSince = 0;
                ReturnGate.CancelPending();
                SettleLog.Reset();
                if (MaintenanceEnabled) ShutterWatchdog();
                return;
            }
            TryCaptureDayStart();
            TryCaptureReturn();
            if (_armed && Time.unscaledTime >= _nextCapturePoll)
            {
                _nextCapturePoll = Time.unscaledTime + 0.1f;
                TryCapture();
            }
            if (_closeCapturePending) TryCaptureClosed();
            ShutterWatchdog();
        }

        // ---------- 卷帘门锁看门狗 ----------
        // 正式版里闭店按钮的提示由 StoreShutterButton.GetTooltip 决定：
        // storeState == 1 且 lockShutterButtonFlag != 0 时显示“请稍候”。
        // 这个计数由游戏在对话/转场里自增自减，一旦某条中断路径漏了递减，
        // 玩家就会永远闭不了店。这里只在“没有任何正当理由”时兜底清零。
        private static float _shutterSince, _shutterLogAt;
        private static int _shutterRepairs;

        private static void ShutterWatchdog()
        {
            var store = Plugin.Store();
            int state = store == null ? -1 : (int)store.storeState;
            // 早市(2) 与营业(1) 都可能被残留锁挡住：早市时按卷帘门不会有任何反应。
            if (store == null || (state != 1 && state != 2) || store.lockShutterButtonFlag == 0)
            {
                _shutterSince = 0;
                return;
            }

            var dialog = DialogUIManager.Instance;
            var mono = StoreClientMono.Instance;
            var ui = StoreUIManager.Instance;
            bool legitimatelyBusy = (dialog != null && (dialog.currentDialog != null || dialog.isConversationActiveFlag != 0))
                || (mono != null && mono.IsMoving())
                || store.isHandlingShootout || store.isClientBeingArrested
                || (ui != null && (ui.isAboutToStartMainDialog || ui.isShootingMode))
                || ItemInteractionBusy()
                || GameFields.PhoneBusy(PhoneUIManager.Instance);
            if (legitimatelyBusy)
            {
                _shutterSince = 0;
                return;
            }

            if (_shutterSince == 0) { _shutterSince = Time.unscaledTime; return; }
            float held = Time.unscaledTime - _shutterSince;

            // 每 3 秒留一条证据，方便报告者直接把这个数字发回来。
            if (held >= 3f && Time.unscaledTime - _shutterLogAt >= 3f)
            {
                _shutterLogAt = Time.unscaledTime;
                EventLog.Write($"[Shutter] still locked lockShutterButtonFlag={store.lockShutterButtonFlag} " +
                               $"held={held:0.0}s state={(int)store.storeState} " +
                               $"client={(store.currentClientInstance != null ? 1 : 0)}");
            }

            if (held < (state == 2 ? 15f : 10f)) return;
            if (!Plugin.CfgRepairStuckShutter.Value) return;

            int before = store.lockShutterButtonFlag;
            store.lockShutterButtonFlag = 0;
            _shutterSince = 0;
            _shutterRepairs++;
            EventLog.Write($"[Shutter] cleared stale lock after {held:0.0}s (was {before}, repairs={_shutterRepairs})");
        }

        private static void Observe()
        {
            var store = Plugin.Store();
            var client = store?.currentClientInstance;
            int day = store == null ? -1 : StoreStation.GetDayCounter();
            int scene = SceneManager.GetActiveScene().handle;
            bool contextChanged = scene != Boundary.Scene || day != Boundary.Day || Ptr(store) != Boundary.Store;
            if (contextChanged)
            {
                bool nextDay = Plugin.CfgKeepPreviousDay?.Value == true && store != null && !_faulted
                    && scene == Boundary.Scene && Ptr(store) == Boundary.Store
                    && Boundary.Day >= 0 && day == Boundary.Day + 1;
                string context = $"[Customer] CONTEXT CHANGED scene={Boundary.Scene}->{scene} day={Boundary.Day}->{day} " +
                    $"store={Boundary.Store}->{Ptr(store)} nodes={History.Items.Count} -> " + (nextDay ? "keep previous day" : "cleared");
                if (History.Items.Count > 0) EventLog.Write(context);
                else EventLog.Debug(context);
                ++_epoch;
                PendingCallbacks.Clear();
                if (nextDay)
                {
                    // Sleeping after a rewind creates a new timeline, not a second copy of tomorrow.
                    History.CommitBranch();
                    History.RemoveWhere(node => node.Day < day - 1 || node.Day > day);
                    Abandoned.RemoveAll(node => node.Day < day - 1 || node.Day > day);
                    _morningAttemptDay = -1;
                    if (ClosedNode?.Graph == null) ClosedNode = null;
                    RebuildRetainedItems();
                    _active = null;
                    _armed = false;
                    _closeCapturePending = false;
                    _captureSince = 0;
                    _settledSince = 0;
                    ReturnGate.CancelPending();
                    SettleLog.Reset();
                    Failures.Clear();
                    _failureRevision++;
                }
                else
                {
                    Clear();
                    if (ClosedNode?.Day != day) ClosedNode = null;
                }
                if (!nextDay) ReturnGate.Reset();
                ToolboxBridge.Reset();
                _faulted = false;
            }
            if (Plugin.CfgKeepPreviousDay?.Value != true && History.Items.Any(node => node.Day != day))
            {
                History.RemoveWhere(node => node.Day != day);
                if (ClosedNode?.Graph == null) ClosedNode = null;
                RebuildRetainedItems();
            }
            if (Boundary.Observe(Ptr(store), Ptr(client), day, scene))
            {
                _active = null;
                _armed = false;
                Status = "Waiting for a new customer";
            }
        }

        internal static string Name(Snapshot node)
        {
            if (node.IsDayStart) return InspectionLocale.Text("开业前", "Day start");
            if (node.IsManual) return InspectionLocale.Text("手动", "Manual");
            if (node.IsReturn) return InspectionLocale.Text("返店", "Returned");
            if (node.IsClosed) return InspectionLocale.Text("闭店", "Closed");
            // displayName is the exact resolved name used by the game's dialogue/recorder.
            return string.IsNullOrWhiteSpace(node.DisplayName) ? InspectionLocale.Text("顾客", "Customer") : node.DisplayName;
        }

        internal static void Closing()
        {
            if (!Enabled || Restoring) return;
            Observe();
            _active = null;
            _armed = false;
            _closeCapturePending = AutoCapture;
            _closeAfter = Time.unscaledTime + 1f;
            _settledSince = 0;
        }

        internal static void Leaving()
        {
            if (Restoring) return;
            if (Plugin.CfgKeepPreviousDay?.Value == true && !_faulted)
            {
                _armed = false;
                _closeCapturePending = false;
                EventLog.Write($"[Customer] LEFT SHOP nodes={History.Items.Count} retained; restore suspended until return");
            }
            else Clear("已离店");
            ReturnGate.Leave();
            Status = Plugin.CfgKeepPreviousDay?.Value == true
                ? "Outside; checkpoints retained until return." : "Left the shop; in-memory checkpoints expired.";
        }

        private static float _returnNextLog;
        private static string _returnBlocker;
        internal static void Returned()
        {
            bool outside = ReturnGate.Outside;
            ReturnGate.Return();
            if (!AutoCapture) { ReturnGate.CancelPending(); return; }
            if (!outside) return;
            _returnBlocker = null;
            _returnNextLog = Time.unscaledTime + 5f;
            EventLog.Write("[Customer] RETURN SHOP; waiting for stable checkpoint boundary");
        }

        private static void TryCaptureReturn()
        {
            if (!AutoCapture || !ReturnGate.Pending || BetaSaveAndDecorations.Saving) return;
            var store = Plugin.Store();
            var ui = StoreUIManager.Instance;
            var dialog = DialogUIManager.Instance;
            bool settled = !_faulted && !Rewind.Restoring && !Rewind.Settling && store != null
                && (int)store.storeState >= 0 && (int)store.storeState <= 2
                && ui != null && !ui.isShootingMode
                && ui.blackscreen?.gameObject.activeSelf != true
                && MainMenuUIController.Instance == null && !StoreUIManager.IsAnyTyping()
                && dialog != null && dialog.currentDialog == null && dialog.isConversationActiveFlag == 0
                && !dialog.isWaitingForManualAdvance && PendingCallbacks.Count == 0
                && !store.isHandlingShootout && !store.isClientBeingArrested
                && CheckpointReturnGate.ShutterReady((int)store.storeState, store.lockShutterButtonFlag)
                && store.playerLocation == PlayerStore.PlayerLocation.IN_STORE
                && (StoreClientMono.Instance != null ? !StoreClientMono.Instance.IsMoving() : store.currentClientInstance == null)
                && ShopPhaseVisual.IsSettled(requireClosed: store.storeState == PlayerStore.StoreState.CLOSED)
                && !ItemInteractionBusy() && !GameFields.PhoneBusy(PhoneUIManager.Instance);
#if MONO
            settled &= !SaveManager.IsDecoding && !CurrentConverterHelper.isNightCycle
                && EndOfDayUIManager.Instance?.IsOpen != true
                && AdvCalendarUIManager.Instance?.UIPanel?.activeSelf != true
                && StartOfDayUIManager.Instance?.UIPanel?.activeSelf != true;
#endif
            if (ReturnGate.Poll(settled && OptionalCaptureReady(store), Time.unscaledTime))
                Capture(store, (int)store.storeState == 0, returned: true);
            else if (!settled && Time.unscaledTime >= _returnNextLog)
            {
                _returnNextLog = Time.unscaledTime + 5f;
                string reason = $"state={store?.storeState} lock={store?.lockShutterButtonFlag} location={store?.playerLocation}"
                    + $" faulted={_faulted} restoring={Rewind.Restoring} settling={Rewind.Settling} closeCapturePending={_closeCapturePending}"
                    + $" black={ui?.blackscreen?.gameObject.activeSelf} typing={StoreUIManager.IsAnyTyping()} menu={MainMenuUIController.Instance != null}"
                    + $" dialog={dialog?.currentDialog != null}/{dialog?.isConversationActiveFlag}/{dialog?.isWaitingForManualAdvance}"
                    + $" callbacks={PendingCallbacks.Count} moving={StoreClientMono.Instance?.IsMoving()} shutter="
                    + (store == null ? "noStore" : CurrentShutterBoundary(store).ToString())
                    + $" items={ItemInteractionBusy()} phone={GameFields.PhoneBusy(PhoneUIManager.Instance)}";
#if MONO
                reason += $" decoding={SaveManager.IsDecoding} night={CurrentConverterHelper.isNightCycle}"
                    + $" endUI={EndOfDayUIManager.Instance?.IsOpen} calendar={AdvCalendarUIManager.Instance?.UIPanel?.activeSelf}"
                    + $" startUI={StartOfDayUIManager.Instance?.UIPanel?.activeSelf}";
#endif
                if (reason != _returnBlocker)
                {
                    _returnBlocker = reason;
                    EventLog.Write("[Customer] RETURN WAIT " + reason);
                }
            }
        }

#if MONO
        internal static void Shutdown()
        {
            Clear("Mod disabled");
            SnapshotFieldReader.ClearCache();
            ClosedNode = null;
            PendingCallbacks.Clear();
            Boundary.Reset();
            ++_epoch;
        }
#endif

        /// <summary>
        /// F7 reloads the save through a menu scene while this overlay survives.
        /// All old object references belong to the previous runtime and must not
        /// be allowed to block the first customer of the newly loaded day.
        /// </summary>
        internal static void ResetAfterFileReload()
        {
            if (Restoring) return;
#if MONO
            _semanticShadowAttempted = false;
            _entityBoundaryAttempted = false;
            EntitySamples.Reset();
#endif
            Failures.Clear();
            LastCaptureError = null;
            _failureNoticeKey = null;
            _failureRevision++;
            _captureSince = 0;
            SettleLog.Reset();
            ReleaseAllSnapshotViews();
            History.Clear();
            Abandoned.Clear();
            _morningAttemptDay = -1;
            if (ClosedNode != null)
            {
                ClosedNode.Dispose();
                ClosedNode = null;
            }
            RetainedItems.Clear();
            Deleted.Clear();
            _active = null;
            _armed = false;
            _closeCapturePending = false;
            _closeAfter = 0;
            _settledSince = 0;
            ReturnGate.Reset();
            _faulted = false;
            ++_epoch;
            PendingCallbacks.Clear();
            Boundary.Reset();
            ToolboxBridge.Reset();
            Status = "Waiting for a new customer";
        }

        // A native reload replaces object identities. Retain a live morning graph instead,
        // so whole-day navigation can use the same reversible history as customer nodes.
        private static void TryCaptureDayStart()
        {
            if (!AutoCapture || BetaSaveAndDecorations.Saving) return;
            var store = Plugin.Store();
            if (_outside || _faulted || Rewind.Restoring || Rewind.Settling || Restoring || store == null
                || (int)store.storeState != 2 || _morningAttemptDay == Boundary.Day
                || History.Items.Any(node => node.Day == Boundary.Day && node.IsDayStart)) return;
#if MONO
            if (SaveManager.IsDecoding || CurrentConverterHelper.isNightCycle
                || EndOfDayUIManager.Instance?.IsOpen == true
                || AdvCalendarUIManager.Instance?.UIPanel?.activeSelf == true
                || StartOfDayUIManager.Instance?.UIPanel?.activeSelf == true) return;
#endif
            var dialog = DialogUIManager.Instance;
            if (MainMenuUIController.Instance != null || StoreUIManager.Instance == null
                || StoreUIManager.IsAnyTyping()
                || StoreUIManager.Instance.blackscreen?.gameObject.activeSelf == true
                || dialog == null || dialog.currentDialog != null || dialog.isConversationActiveFlag != 0
                || dialog.isWaitingForManualAdvance || PendingCallbacks.Count != 0
                || store.lockShutterButtonFlag != 0 || store.isClientBeingArrested || store.isHandlingShootout
                || StoreClientMono.Instance == null || StoreClientMono.Instance.IsMoving()
                || !ShopPhaseVisual.IsSettled() || ItemInteractionBusy()
                || GameFields.PhoneBusy(PhoneUIManager.Instance)) return;
            if (!OptionalCaptureReady(store)) return;
            _morningAttemptDay = Boundary.Day;
            Capture(store, false, dayStart: true);
        }

        internal static Snapshot DayStart(int day) =>
            History.Items.LastOrDefault(node => node.Day == day && node.IsDayStart && node.Graph != null);

        private static void TryCaptureClosed()
        {
            if (!AutoCapture || !_closeCapturePending || _outside || _faulted || Rewind.Restoring
                || BetaSaveAndDecorations.Saving
                || Rewind.Settling || Time.unscaledTime < _closeAfter) return;
            var store = Plugin.Store();
            if (store == null) return;
            if (store.storeState != PlayerStore.StoreState.CLOSED) { _closeCapturePending = false; return; }
            if (ClosedCheckpointBlocker(store) != null || !OptionalCaptureReady(store)) { _settledSince = 0; return; }
            if (_settledSince == 0) { _settledSince = Time.unscaledTime; return; }
            if (Time.unscaledTime - _settledSince < 0.5f) return;
            _closeCapturePending = false;
            Capture(store, true);
        }

        private static string ClosedCheckpointBlocker(PlayerStore store)
        {
            if (_outside || store.playerLocation != PlayerStore.PlayerLocation.IN_STORE) return "outside";
            if (store.isHandlingShootout) return "shootout";
            if (store.isClientBeingArrested) return "arrested";
            string shutter = ShutterBlockerKey(CurrentShutterBoundary(store));
            if (shutter != null) return shutter;
            if (PendingCallbacks.Count != 0) return "callbacks";
            var dialog = DialogUIManager.Instance;
            if (dialog == null || dialog.currentDialog != null || dialog.isConversationActiveFlag != 0
                || dialog.isWaitingForManualAdvance) return "dialogBusy";
            // Even an empty shop snapshot captures the shared customer renderer and hierarchy.
            var mono = StoreClientMono.Instance;
            if (mono == null || mono.image == null) return "noClientMono";
            if (mono.IsMoving()) return "clientMoving";
            if (ItemInteractionBusy()) return "dragging";
            if (GameFields.PhoneBusy(PhoneUIManager.Instance)) return "phoneBusy";
            var ui = StoreUIManager.Instance;
            if (ui == null) return "noUI";
            if (ui.isShootingMode) return "shootingMode";
            if (ui.blackscreen?.gameObject.activeSelf == true || MainMenuUIController.Instance != null) return "dayTransition";
            if (StoreUIManager.IsAnyTyping()) return "typing";
#if MONO
            if (SaveManager.IsDecoding) return "dayTransition";
            if (CurrentConverterHelper.isNightCycle) return "nightCycle";
            if (EndOfDayUIManager.Instance?.IsOpen == true) return "nightReport";
            if (AdvCalendarUIManager.Instance?.UIPanel?.activeSelf == true
                || StartOfDayUIManager.Instance?.UIPanel?.activeSelf == true) return "morningReport";
#endif
            // The about-to-start dialogue flag can outlive its callback. The real
            // dialogue, callbacks and shutter endpoints are checked separately.
            return null;
        }

        private static ShutterBoundary CurrentShutterBoundary(PlayerStore store)
            => CheckpointShutterLock.Boundary(store,
                ShopPhaseVisual.IsSettled(requireClosed: store.storeState == PlayerStore.StoreState.CLOSED));

        private static string ShutterBlockerKey(ShutterBoundary boundary) => boundary switch
        {
            ShutterBoundary.InMotion => "shutterInMotion",
            ShutterBoundary.TemporaryLock => "shutterTemporaryLock",
            ShutterBoundary.AbnormalLock => "shutterAbnormalLock",
            _ => null
        };

        private static string CheckpointBlockerText(string key, PlayerStore store) => key switch
        {
            "shutterInMotion" => InspectionLocale.Text("卷帘门或挡板尚未到位", "The shutter or barrier has not reached its endpoint"),
            "shutterTemporaryLock" => InspectionLocale.Text("当前卷帘门仍有临时锁", "The shutter is still temporarily locked"),
            "shutterAbnormalLock" => InspectionLocale.Text(
                $"卷帘门锁值异常（{store.lockShutterButtonFlag}）。若持续出现，请重新载入存档。",
                $"Unexpected shutter lock count ({store.lockShutterButtonFlag}). Reload your save if it persists."),
            "callbacks" => InspectionLocale.Text($"还有 {PendingCallbacks.Count} 个延时回调未结束",
                $"{PendingCallbacks.Count} delayed callbacks are still pending"),
            "dialogBusy" => InspectionLocale.Text("对话尚未结束或对话界面未就绪", "Dialogue is still active or not ready"),
            "typing" => InspectionLocale.Text("请先结束输入", "Finish typing first"),
            _ => BlockerText(key)
        };

        private static string CallbackBoundaryDetails() =>
            $" callbacks={PendingCallbacks.Count}" + (PendingCallbacks.Count == 0 ? "" : " sources=[" + PendingCallbacks.Describe() + "]");

        private static bool IsSettled(PlayerStore store)
        {
            var ui = StoreUIManager.Instance;
            var dialog = DialogUIManager.Instance;
            // 不再要求 !isAboutToStartMainDialog：那是“0.25 秒后开主对话”的瞬态标志，
            // 一旦游戏自己的延时回调没跑完（mod 环境里并不罕见），它会一直为 true，
            // 导致节点永远建不起来。真正要等的是“没有对话、顾客没在移动”。
            return store != null && store.currentClientInstance != null && store.isClientArrived
                && (int)store.storeState == 1 && !store.isClientBeingArrested && !store.isHandlingShootout
                && ui != null && !ui.isShootingMode
                && !ItemInteractionBusy()
                && StoreClientMono.Instance != null && !StoreClientMono.Instance.IsMoving()
                && dialog != null && dialog.currentDialog == null && dialog.isConversationActiveFlag == 0;
        }

        private static float _captureSince;
        private static float _nextCapturePoll;

        /// <summary>玩家手动建立节点（默认 F9）：复用顾客节点的捕获逻辑，不依赖是否有顾客在场。</summary>
        internal static void CaptureManual()
        {
            OptionalModCompatibility.Refresh();
            if (!OptionalModCompatibility.MemoryCheckpointsAllowed)
            { PanelNotice.Show(OptionalModCompatibility.MemoryCheckpointWarning, true); return; }
            if (!Enabled) { PanelNotice.Show("无法建立节点：回溯功能已关闭", true); return; }
            if (Restoring || Rewind.Restoring || Rewind.Busy)
            { PanelNotice.Show("无法建立节点：正在恢复存档或节点", true); return; }
            if (BetaSaveAndDecorations.Saving)
            { PanelNotice.Show(BlockerText("saving"), true); return; }
            if (_faulted) { PanelNotice.Show("无法建立节点：上次恢复失败，请重新载入游戏", true); return; }
            var store = Plugin.Store();
            if (store == null) { PanelNotice.Show("无法建立节点：商店数据未就绪", true); return; }
            bool closed = store.storeState == PlayerStore.StoreState.CLOSED;
            if (closed)
            {
                string blocker = ClosedCheckpointBlocker(store);
                if (blocker != null)
                {
                    EventLog.Write($"[Customer] F9 refused (closed): {blocker}"
                        + $" currentState={(int)store.storeState} currentLock={store.lockShutterButtonFlag}"
                        + $" shutter={CurrentShutterBoundary(store)}" + CallbackBoundaryDetails());
                    PanelNotice.Show(InspectionLocale.Text("无法建立节点：", "Cannot create checkpoint: ")
                        + CheckpointBlockerText(blocker, store), true);
                    return;
                }
            }
            else if (ItemInteractionBusy())
            { PanelNotice.Show("无法建立节点：正在框选或拖拽物品", true); return; }
            if (!OptionalCaptureReady(store))
            { PanelNotice.Show(InspectionLocale.Text("无法建立节点：灯牌模组尚未就绪或正在忙碌，请稍后重试；若持续出现，请重新载入。",
                "Cannot create checkpoint: signboards are not ready or busy. Retry shortly; reload if this persists."), true); return; }
            if (Time.unscaledTime - _lastManualAt < 1.5f) return;
            _lastManualAt = Time.unscaledTime;
            Observe();
            Capture(store, closed, true);
        }

        private static float _lastManualAt;

        private static int? CaptureSettledShutterLock(PlayerStore store)
        {
            var dialog = DialogUIManager.Instance;
            bool closed = store.storeState == PlayerStore.StoreState.CLOSED;
            bool settled = (!closed || PendingCallbacks.Count == 0)
                && dialog != null && dialog.currentDialog == null && dialog.isConversationActiveFlag == 0
                && !dialog.isWaitingForManualAdvance && ShopPhaseVisual.IsSettled(requireClosed: closed);
            return CheckpointShutterLock.SettledCount(store, settled);
        }

        internal static void TryCapture()
        {
            if (!_armed || !AutoCapture || Restoring || Rewind.Restoring || Boundary.Attempted || _faulted) return;
            if (BetaSaveAndDecorations.Saving) { _captureSince = 0; return; }
            var store = Plugin.Store();
            if (!IsSettled(store) || !OptionalCaptureReady(store)) { _captureSince = 0; WatchSettle(store); return; }
            // 节点必须建立在“开场对话已经播完”之后：卖货顾客的商品是那段对话里才摆上柜台的，
            // 抢在对话前落盘，回溯后就会只剩一个空柜台（商品全部消失）。
            if (!OpeningDialogueDone(store) && Time.unscaledTime - _arrivedAt < 8f)
            {
                _captureSince = 0;
                WatchSettle(store);
                return;
            }
            // 判定条件需要连续稳定一小段时间，避免在到店动画/对话切换的那一帧落盘。
            if (_captureSince == 0) { _captureSince = Time.unscaledTime; return; }
            if (Time.unscaledTime - _captureSince < 0.25f) return;
            _captureSince = 0;
            Boundary.MarkAttempt();
            _armed = false;
            Capture(store, false);
        }

        private static bool OpeningDialogueDone(PlayerStore store)
        {
            try
            {
                var blueprint = store?.currentClientInstance?.GetClientBlueprint();
                return blueprint == null || blueprint.isMainDialogueStarted;
            }
            catch { return true; }
        }

        private static bool _optionalGateFaulted;
        private static bool OptionalCaptureReady(PlayerStore store)
        {
#if MONO
            // A failed readiness probe must not break hotkeys or admit an incomplete checkpoint.
            try
            {
                return SignboardCompatibility.CaptureReady(store);
            }
            catch (Exception e)
            {
                if (!_optionalGateFaulted)
                {
                    _optionalGateFaulted = true;
                    EventLog.Write("[Compatibility] optional capture gate failed ("
                        + e.GetType().Name + ": " + e.Message + "); checkpoint deferred; hotkeys remain available.");
                }
                return false;
            }
#else
            return true;
#endif
        }

        private static NativeStateAccess Access(PlayerStore store, out List<IntPtr> roots, bool entityBlocks = true)
        {
#if MONO
            var access = new NativeStateAccess(typeof(UnityEngine.Object), "Assembly-CSharp", true, true, true,
                Plugin.CfgIntArrayBlocks?.Value == true);
            access.SkipUnchangedScalars = Plugin.CfgSkipUnchangedScalars?.Value == true;
            access.TypedScalarComparisons = Plugin.CfgTypedScalarComparisons?.Value == true;
            access.DirectReferenceComparisons = Plugin.CfgDirectReferenceComparisons?.Value == true;
            if (Plugin.CfgSemanticTagBlocks?.Value == true) SemanticTagBlock.Enable(access);
            if (entityBlocks && Plugin.CfgSemanticEntityBlocks?.Value == true) SemanticEntityBlocks.Enable(access);
#else
            var access = new NativeStateAccess();
#endif
            var rootList = new List<IntPtr>();
            roots = rootList;
#if MONO
            void Root(object obj, params string[] fields)
#else
            void Root(Il2CppObjectBase obj, params string[] fields)
#endif
            {
                var p = Ptr(obj);
                access.AddRoot(p, fields);
                rootList.Add(p);
            }
            Root(store);
#if MONO
            var signboardInventory = SignboardCompatibility.Root();
            if (signboardInventory != null) Root(signboardInventory);
#endif
            Root(StoreStation.Instance);
            // These MonoBehaviours contain business roots; Unity's native component state is excluded.
            Root(EmporiumEntry.Instance);
            Root(BargainUIManager.Instance, "trackedClient", "baseTradeRepMultiplier", "discountOffered",
                "discountPercent", "markupOffered", "markupPercent", "markupApplied", "blackmailOffered",
                "blackmailApplied", "buyingMarkupOffered", "buyingMarkupPercent", "buyingDiscountOffered",
                "buyingDiscountPercent", "buyingDiscountApplied", "threatenOffered", "threatenApplied",
                "repPreviewActive", "repPreviewType", "repPreviewPercent");
            Root(DialogUIManager.Instance, "currentDialog", "isConversationActiveFlag", "isSkipCurrentDialog",
                "isWaitingForManualAdvance", "isAutoAdvancePending", "isEndPending",
                "displayingUncompletedDialog", "scheduledEndActionLines", "isSecMonologuePlaying");
            Root(InspectionUIManager.Instance, "currentInspectingItem", "pendingConfrontItemId",
                "pendingConfrontType", "isEditingAppraisalField");
            Root(NegociationUIManager.Instance, "currentNegociatedItem");
            Root(StoreUIManager.Instance, "isAboutToStartMainDialog", "isReportedAug", "isTyping");
            Root(StoreShutterButton.Instance, "isClosed", "elapsedTime");
            var mono = StoreClientMono.Instance;
            Root(mono, "idleDecisionClient", "idleSuppressed", "idleShakeHorizontal", "defaultIdleAxis",
                "defaultIdleAmplitude", "defaultIdleFrequency", "ignoreOnLeftFlag", "fadeMode", "walkingIn",
                "leaveTimeScale");
            var idleAnimator = GameFields.Get<IdleAnimator>(mono, "idleAnimator");
            if (idleAnimator != null)
                Root(idleAnimator, "amplitude", "frequency", "axis", "originalPosition",
                    "hasOriginal", "timer", "playing");
            Root(PhoneUIManager.Instance, "currentNumber", "isCalling", "callingTimer", "callTimerRoll",
                "isTalking", "sequenceTimer", "currentPhoneClient");
            if (GameMaster.current != null) Root(GameMaster.current, "worldTags");
            var random = RNG.random;
            if (random != null) rootList.Add(Id(random));
            return access;
        }

        /// <summary>把门控键翻译成玩家/维护者都看得懂的具体原因。</summary>
        private static string BlockerText(string key)
        {
            switch (key)
            {
                case "noStore": return "商店数据未就绪";
                case "saving": return InspectionLocale.Text("游戏正在存档，请稍后重试", "The game is saving. Try again shortly.");
                case "storeChanged": return "商店实例已变化";
                case "sceneChanged": return "已切换场景";
                case "dayChanged": return "不在保留的相邻日期内，或跨天回溯已关闭";
                case "nightCycle": return "正在结算夜间工作";
                case "dayTransition": return "跨天黑屏尚未结束";
                case "nightReport": return "请先关闭睡前结算界面";
                case "morningReport": return "请先关闭晨报／日历";
                case "gameOver": return "游戏已经结束";
                case "hopperBusy": return "自动漏斗传输尚未结束";
                case "arrested": return "顾客正在被逮捕";
                case "shootout": return "正在发生枪战";
                case "outside": return "当前在店外";
                case "noUI": return "商店界面未就绪";
                case "shootingMode": return "处于射击模式";
                case "noClientMono": return "顾客模型未就绪";
                case "clientMoving": return "顾客正在移动";
                case "dragging": return "正在框选或拖拽物品";
                case "phoneBusy": return "正在通话";
                case "differentClient": return "当前顾客不是该节点记录的顾客";
                default:
                    if (key.StartsWith("state=", StringComparison.Ordinal))
                        return "当前不在可回溯的店铺状态（state=" + key.Substring(6) + "）";
                    if (key.StartsWith("targetState=", StringComparison.Ordinal))
                        return "目标节点的店铺状态无法恢复（state=" + key.Substring(12) + "）";
                    return key;
            }
        }
        private static int MaxSnapshotObjects => Clamp(Plugin.CfgMaxObjects?.Value ?? 200000, 1000, 1000000);
        private static int MaxSnapshotSlots => Clamp(Plugin.CfgMaxSlots?.Value ?? 3000000, 10000, 8000000);
        private static long MaxSnapshotBytes => (long)Clamp(Plugin.CfgMaxBytesMb?.Value ?? 256, 16, 2048) * 1024 * 1024;
        private static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;

        private static float _settleLogAt;
        private static readonly DiagnosticGate SettleLog = new();

        /// <summary>节点迟迟建不起来时，把每个判定条件打出来，便于定位到底卡在哪一步。</summary>
        private static void WatchSettle(PlayerStore store)
        {
            if (!EventLog.Verbose) return;
            if (Time.unscaledTime < _settleLogAt) return;
            _settleLogAt = Time.unscaledTime + 1f;
            try
            {
                var ui = StoreUIManager.Instance;
                var dialog = DialogUIManager.Instance;
                var mono = StoreClientMono.Instance;
                string B(bool v) => v ? "1" : "0";
                string state =
                    "client=" + B(store != null && store.currentClientInstance != null) +
                    " arrived=" + B(store != null && store.isClientArrived) +
                    " state=" + (store == null ? -1 : (int)store.storeState) +
                    " arrest=" + B(store != null && store.isClientBeingArrested) +
                    " shoot=" + B(store != null && store.isHandlingShootout) +
                    " lockShutter=" + (store == null ? -1 : store.lockShutterButtonFlag) +
                    " ui=" + B(ui != null) +
                    " aboutStart=" + B(ui != null && ui.isAboutToStartMainDialog) +
                    " shootMode=" + B(ui != null && ui.isShootingMode) +
                    " mono=" + B(mono != null) +
                    " moving=" + (mono == null ? -1 : (mono.IsMoving() ? 1 : 0)) +
                    " dlg=" + B(dialog != null) +
                    " cur=" + B(dialog != null && dialog.currentDialog != null) +
                    " conv=" + (dialog == null ? -1 : dialog.isConversationActiveFlag) +
                    " openingDone=" + B(OpeningDialogueDone(store)) +
                    " pending=" + PendingCallbacks.Count +
                    " itemInteraction=" + B(ItemInteractionBusy());
                if (SettleLog.ShouldWrite(state, Time.unscaledTime, out int suppressed))
                    EventLog.Write("[Customer] settle wait: " + state + " repeatedSuppressed=" + suppressed);
            }
            catch (Exception e) { EventLog.Write("[Customer] settle watch failed: " + e.Message); }
        }

        private static void Capture(PlayerStore store, bool closed, bool manual = false, bool dayStart = false, bool returned = false)
        {
            OptionalModCompatibility.Refresh();
            if (!OptionalModCompatibility.MemoryCheckpointsAllowed) return;
            if (!manual && !AutoCapture) return;
            Snapshot candidate = null;
            var timing = System.Diagnostics.Stopwatch.StartNew();
            string phase = "access";
            string entitySample = "none";
#if MONO
            long identitySweepTicks = ManagedObjects.SweepTicks;
            long identitySweeps = ManagedObjects.SweepCount;
            long identityVisited = ManagedObjects.SweepVisited;
            int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
#endif
            try
            {
                var access = Access(store, out var roots);
                long tAccess = timing.ElapsedMilliseconds;
                candidate = new Snapshot
                {
                    Id = ++_nextId,
                    Label = returned ? "returned" : dayStart ? "day-start" : manual ? "手动" : closed ? "closed" : store.currentClientInstance.GetClientBlueprint().identifier,
                    DisplayName = returned || dayStart || manual || closed ? null : store.currentClientInstance.GetClientBlueprint().displayName,
                    IsClosed = closed,
                    IsManual = manual,
                    IsDayStart = dayStart,
                    IsReturn = returned,
                    StoreState = (int)store.storeState,
                    SettledShutterLock = CaptureSettledShutterLock(store),
                    Day = Boundary.Day, Scene = Boundary.Scene, Store = Boundary.Store, Client = Boundary.Client,
                    Cash = store.GetCash(), At = DateTime.Now, Random = RNG.random
                };
                phase = "walk";
#if MONO
                candidate.Signboards = SignboardCompatibility.Capture(store);
                long readerCompileBefore = SnapshotFieldReader.CompileTicks;
#endif
                candidate.Graph = StateGraph.Capture(access, roots, MaxSnapshotObjects, MaxSnapshotSlots, MaxSnapshotBytes);
                long tWalk = timing.ElapsedMilliseconds;
#if MONO
                bool blockMode = access.EntityBlocks != null;
                bool developmentChecks = Plugin.CfgSemanticDevelopmentChecks?.Value == true;
                candidate.EntityBlockOwners = access.EntityBlocks?.BlockCount ?? 0;
                candidate.EntityBlockSlots = access.EntityBlocks?.SlotCount ?? 0;
                candidate.EntityRuntimeSlots = access.EntityBlocks?.RuntimeSlotCount ?? 0;
                if (blockMode && SemanticEntityBlocks.SchemaFailure != null)
                    EventLog.Write("[SemanticEntities] SINGLEPASS SCHEMA FALLBACK: " + SemanticEntityBlocks.SchemaFailure);
                long walkReaderCompileMs = SnapshotFieldReader.CompileMilliseconds(
                    SnapshotFieldReader.CompileTicks - readerCompileBefore);
#endif
                phase = "items";
                // Morning/closed views have no walking customer to seek. Native paths can be
                // recreated overnight; they must not invalidate an otherwise intact empty view.
                candidate.Customer = new CustomerVisual(capturePaths: (int)store.storeState == 1);
                candidate.Customer.Log(candidate.Id, "capture");
                candidate.Shop = new ShopPhaseVisual();
                var visualIds = new HashSet<IntPtr>();
                if (candidate.Graph.SlotCount == 0) throw new InvalidOperationException("Empty business-state graph.");
                UnityRandomState.Capture(out candidate.UnityRandom);
                foreach (var id in candidate.Graph.Objects)
                {
#if MONO
                    var instance = ManagedObjects.Get(id);
                    if (instance is GameItemElement)
#else
                    if (Is<GameItemElement>(id))
#endif
                    {
#if MONO
                        var item = (GameItemElement)instance;
#else
                        var item = new GameItemElement(id);
#endif
                        candidate.Items.Add(id, item);
                        if (item.IsDestroyed())
                        {
                            if (EventLog.Verbose)
                                EventLog.Write($"[Customer] RENDERLESS item={item.identifier} uniqueId={item.uniqueId} " +
                                    $"inventoryMember={IsInventoryMember(item)} source={candidate.Graph.SourceOf(id)}");
                            // 正式版存在没有渲染体、却仍是背包成员的物品（如 cassette_player）。
                            // 它们只参与业务状态，不参与视图恢复；此处跳过而不是中止整次捕获，
                            // 否则 F6 节点会一直存不下来（表现为"回溯只有旧节点"）。
                            continue;
                        }
                        candidate.RenderedItems.Add(id, item);
                        AddVisual(candidate, item.handler, visualIds);
                        AddVisual(candidate, item.middle, visualIds);
                        AddVisual(candidate, item.rotator, visualIds);
                        AddVisual(candidate, item.background, visualIds);
                        AddVisual(candidate, item.inner, visualIds);
                        AddVisual(candidate, item.fakeMiddle, visualIds);
                        AddVisual(candidate, item.fakeRotator, visualIds);
                        AddVisual(candidate, item.fakeBackground, visualIds);
                        AddVisual(candidate, item.fakeInner, visualIds);
                    }
#if MONO
                    else if (instance is PixelElement element)
                    {
                        AddVisual(candidate, element.handler, visualIds);
                        AddVisual(candidate, element.inner, visualIds);
                    }
#endif
#if MONO
                    if (instance is PixelWindow)
#else
                    if (Is<PixelWindow>(id))
#endif
                    {
#if MONO
                        var window = (PixelWindow)instance;
#else
                        var window = new PixelWindow(id);
#endif
                        candidate.Windows.Add(id, window);
                        AddVisual(candidate, window.handler, visualIds);
                        AddVisual(candidate, window.inner, visualIds);
                    }
                }
                if (candidate.RenderedItems.Count == 0) throw new InvalidOperationException("No live inventory items reached from snapshot roots.");
                long tItems = timing.ElapsedMilliseconds;
                long semanticCaptureVerifyMs = -1;
                phase = "semantic-shadow";
#if MONO
                if (developmentChecks && !blockMode && !_semanticShadowAttempted && Plugin.CfgSemanticTagShadow?.Value == true)
                {
                    _semanticShadowAttempted = true;
                    var shadowClock = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        candidate.SemanticTags = SemanticTagShadow.Capture(candidate.Graph,
                            MaxSnapshotObjects, MaxSnapshotSlots, MaxSnapshotBytes);
                        semanticCaptureVerifyMs = shadowClock.ElapsedMilliseconds;
                    }
                    catch (Exception e)
                    {
                        EventLog.Write($"[SemanticTags] CAPTURE FAILED id={candidate.Id} readOnly=true " +
                            $"legacyAuthoritative=true elapsedMs={shadowClock.ElapsedMilliseconds}: " + e);
                    }
                }
#endif
                long tSemantic = timing.ElapsedMilliseconds;
                phase = "entity-boundary-audit";
                string entityAudit = null;
#if MONO
                if (developmentChecks && !blockMode && !_entityBoundaryAttempted && Plugin.CfgSemanticEntityAudit?.Value == true)
                {
                    _entityBoundaryAttempted = true;
                    var auditClock = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        entityAudit = SemanticEntityBoundaryShadow.Capture(candidate.Graph, MaxSnapshotObjects).Summary;
                    }
                    catch (Exception e)
                    {
                        EventLog.Write($"[SemanticEntities] AUDIT FAILED id={candidate.Id} readOnly=true " +
                            $"legacyAuthoritative=true elapsedMs={auditClock.ElapsedMilliseconds}: " + e);
                    }
                }
#endif
                long tEntityAudit = timing.ElapsedMilliseconds;
                phase = "entity-records";
                long blockOracleMs = 0;
#if MONO
                if (developmentChecks && blockMode
                    && EntitySamples.TryBegin(manual, Plugin.CfgSemanticManualSample?.Value == true, out entitySample))
                {
                    phase = "entity-block-oracle";
                    var oracleClock = System.Diagnostics.Stopwatch.StartNew();
                    var oracleAccess = Access(store, out var oracleRoots, false);
                    candidate.BlockOracle = new SemanticCaptureOracle(candidate.Graph,
                        StateGraph.Capture(oracleAccess, oracleRoots, MaxSnapshotObjects, MaxSnapshotSlots, MaxSnapshotBytes));
                    blockOracleMs = oracleClock.ElapsedMilliseconds;
                }
                if (developmentChecks && !blockMode && Plugin.CfgSemanticEntityRecords?.Value == true
                    && EntitySamples.TryBegin(manual, Plugin.CfgSemanticManualSample?.Value == true, out entitySample))
                {
                    var recordClock = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        candidate.SemanticEntities = SemanticEntityShadow.Capture(candidate.Graph,
                            MaxSnapshotObjects, MaxSnapshotSlots, MaxSnapshotBytes);
                        if (Plugin.CfgSemanticShapeRestore?.Value == true)
                        {
                            try
                            {
                                candidate.SemanticEntities.EnableShapeRestore(candidate.Graph,
                                    MaxSnapshotObjects, MaxSnapshotSlots, MaxSnapshotBytes);
                            }
                            catch (Exception e)
                            {
                                EventLog.Write($"[SemanticEntities] SHAPE PILOT UNAVAILABLE id={candidate.Id} " +
                                    "legacyAuthoritative=true: " + e);
                            }
                        }
                        if (Plugin.CfgSemanticWindowRestore?.Value == true)
                        {
                            try
                            {
                                candidate.SemanticEntities.EnableWindowRestore(candidate.Graph,
                                    MaxSnapshotObjects, MaxSnapshotSlots, MaxSnapshotBytes);
                            }
                            catch (Exception e)
                            {
                                EventLog.Write($"[SemanticEntities] WINDOW PILOT UNAVAILABLE id={candidate.Id} " +
                                    "legacyAuthoritative=true: " + e);
                            }
                        }
                        if (Plugin.CfgSemanticItemRestore?.Value == true)
                        {
                            try
                            {
                                candidate.SemanticEntities.EnableItemRestore(candidate.Graph,
                                    MaxSnapshotObjects, MaxSnapshotSlots, MaxSnapshotBytes);
                            }
                            catch (Exception e)
                            {
                                EventLog.Write($"[SemanticEntities] ITEM PILOT UNAVAILABLE id={candidate.Id} " +
                                    "legacyAuthoritative=true: " + e);
                            }
                        }
                        if (Plugin.CfgSemanticInventoryRestore?.Value == true)
                        {
                            try
                            {
                                candidate.SemanticEntities.EnableInventoryRestore(candidate.Graph,
                                    MaxSnapshotObjects, MaxSnapshotSlots, MaxSnapshotBytes);
                            }
                            catch (Exception e)
                            {
                                EventLog.Write($"[SemanticEntities] INVENTORY PILOT UNAVAILABLE id={candidate.Id} " +
                                    "legacyAuthoritative=true: " + e);
                            }
                        }
                        if (Plugin.CfgSemanticRuntimeRestore?.Value == true)
                        {
                            try
                            {
                                candidate.SemanticEntities.EnableRuntimeRestore(candidate.Graph,
                                    MaxSnapshotObjects, MaxSnapshotSlots);
                            }
                            catch (Exception e)
                            {
                                EventLog.Write($"[SemanticEntities] RUNTIME PILOT UNAVAILABLE id={candidate.Id} " +
                                    "legacyAuthoritative=true: " + e);
                            }
                        }
                    }
                    catch (Exception e)
                    {
                        EventLog.Write($"[SemanticEntities] RECORD CAPTURE FAILED id={candidate.Id} readOnly=true " +
                            $"sample={entitySample} legacyAuthoritative=true elapsedMs={recordClock.ElapsedMilliseconds}: " + e);
                    }
                }
#endif
                long tEntityRecords = timing.ElapsedMilliseconds;
                phase = "verify";
#if MONO
                long captureCompareCompileBefore = SnapshotFieldReader.CompareCompileTicks;
#endif
                var diff = candidate.Graph.Differences();
                if (diff.Count != 0) throw new InvalidOperationException("Capture changed while reading: " + string.Join(", ", diff));
                long tVerify = timing.ElapsedMilliseconds;
                if (entityAudit != null)
                    EventLog.Write($"[SemanticEntities] BOUNDARY id={candidate.Id} " + entityAudit);
#if MONO
                if (candidate.BlockOracle != null)
                    EventLog.Write($"[SemanticEntities] SINGLEPASS CAPTURE MATCH id={candidate.Id} sample={entitySample} " +
                        $"oracleMs={blockOracleMs} entityOwners={candidate.EntityBlockOwners} " +
                        $"entitySlots={candidate.EntityBlockSlots - candidate.EntityRuntimeSlots} runtimeOwnerSlots={candidate.EntityRuntimeSlots} " +
                        $"oldPayload=development-only actualWriter=single-pass fullCoverage=true");
                if (candidate.SemanticEntities != null)
                    EventLog.Write($"[SemanticEntities] RECORD CAPTURE MATCH id={candidate.Id} readOnly=true " +
                        $"sample={entitySample} captureVerifyMs={tEntityRecords - tEntityAudit} {candidate.SemanticEntities.Summary}");
                if (candidate.SemanticTags != null)
                {
                    EventLog.Write($"[SemanticTags] CAPTURE MATCH id={candidate.Id} readOnly=true " +
                        $"captureVerifyMs={semanticCaptureVerifyMs} {candidate.SemanticTags.Summary}");
                    EventLog.Write($"[SemanticTags] OWNERSHIP id={candidate.Id} readOnly=true " +
                        candidate.SemanticTags.OwnershipSummary);
                }
#endif
                phase = "history";
                if (closed && !manual && !returned)
                {
                    if (ClosedNode?.Day == candidate.Day) History.Remove(ClosedNode);
                    ClosedNode = candidate;
                }
                LogItemGeometry(candidate, "capture");
                long tBeforeHistory = timing.ElapsedMilliseconds;
                History.Add(candidate, commitBranch: returned || !dayStart && (!closed || manual));
                long tHistory = timing.ElapsedMilliseconds;
                if (ClosedNode?.Graph == null) ClosedNode = null;
                _active = candidate;
                candidate = null;
                LastCaptureError = null;
                _failureNoticeKey = null;
                _failureRevision++;
                RebuildRetainedItems();
                long tRetain = timing.ElapsedMilliseconds;
                phase = "finish";
                // 手动节点不能改写“当前顾客已捕获”的边界，否则会挡掉该顾客稍后的自动节点。
                if (!manual && !dayStart && !returned) Boundary.MarkReady();
                Status = "Checkpoint: " + Name(_active);
                if (manual) PanelNotice.Show("已建立手动节点 #" + _active.Id);
#if MONO
                string readers = $" backend={access.BlockMode} tagBlocks={_active.Graph.BlockCount - access.IntArrayBlockCount - _active.EntityBlockOwners} " +
                    $"entityBlocks={_active.EntityBlockOwners} entityBlockSlots={_active.EntityBlockSlots} " +
                    $"entityRuntimeSlots={_active.EntityRuntimeSlots} entitySchemaFallbacks={access.EntityBlocks?.FallbackCount ?? 0} " +
                    $"identitySweepMs={(ManagedObjects.SweepTicks - identitySweepTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0} " +
                    $"identitySweeps={ManagedObjects.SweepCount - identitySweeps} identityVisited={ManagedObjects.SweepVisited - identityVisited} " +
                    $"gc={GC.CollectionCount(0) - gc0}/{GC.CollectionCount(1) - gc1}/{GC.CollectionCount(2) - gc2} " +
                    $"developmentChecks={developmentChecks} blockOracleMs={blockOracleMs} " +
                    $"intArrayBlocks={access.IntArrayBlockCount} intArraySlots={access.IntArraySlotCount}";
                if (EventLog.Verbose)
                    readers += $" walkReaderCompileMs={walkReaderCompileMs} " +
                    $"typedComparisons={access.TypedComparisonCount} " +
                    $"referenceComparisons={access.ReferenceComparisonCount} " +
                    $"verifyCompareCompileMs={SnapshotFieldReader.CompileMilliseconds(SnapshotFieldReader.CompareCompileTicks - captureCompareCompileBefore)} " +
                    SnapshotFieldReader.Summary + " " + access.ArraySchemaSummary + " " + access.WorkloadSummary();
#else
                string readers = "";
#endif
                long tFinish = timing.ElapsedMilliseconds;
                EventLog.Write($"[Customer] CAPTURE id={_active.Id} client={_active.Label} history={CustomerCount}/20 " +
                    $"objects={_active.Graph.ObjectCount} slots={_active.Graph.SlotCount} bytes={_active.Graph.ByteCount} " +
                    $"items={_active.Items.Count} renderedItems={_active.RenderedItems.Count} windows={_active.Windows.Count} " +
                    $"arrivalWaitSeconds={(manual || closed || returned ? 0 : Time.unscaledTime - _arrivedAt):0.00} " +
                    $"captureMs={tFinish} " +
                    $"ms(access={tAccess},walk={tWalk - tAccess},items={tItems - tWalk}," +
                    $"semanticShadow={tSemantic - tItems},entityAudit={tEntityAudit - tSemantic}," +
                    $"entityRecords={tEntityRecords - tEntityAudit},verify={tVerify - tEntityRecords},prepareHistory={tBeforeHistory - tVerify}," +
                    $"history={tHistory - tBeforeHistory},retain={tRetain - tHistory}," +
                    $"finish={tFinish - tRetain},total={tFinish})" + readers);
                TraceBargain("CAPTURE");
            }
            catch (Exception e)
            {
                candidate?.Dispose();
                if (!returned) Boundary.Invalidate();
                Status = "Capture failed: " + e.Message;
                EventLog.Write($"[Customer] CAPTURE FAILED phase={phase} elapsedMs={timing.ElapsedMilliseconds} " +
                    $"manual={manual} closed={closed} returned={returned} " +
                    $"limits(objects={MaxSnapshotObjects},slots={MaxSnapshotSlots},bytes={MaxSnapshotBytes}): " + e);
                RecordFailure(closed, manual, e, dayStart, returned);
            }
        }

        internal static void Restore()
        {
            Observe();
            Restore(_active);
        }

        internal static void Restore(Snapshot target)
        {
            if (Restoring || Rewind.Restoring) return;
            OptionalModCompatibility.Refresh();
            if (!OptionalModCompatibility.MemoryCheckpointsAllowed)
            { PanelNotice.Show(OptionalModCompatibility.MemoryCheckpointWarning, true); return; }
            Observe();
            if (_faulted)
            {
                PanelNotice.Show("回溯失败后需先重新载入游戏\n详情请查看日志（设置中的“查看日志”）", true);
                return;
            }
            if (!Enabled || target?.Graph == null || (!History.Items.Contains(target) && target != ClosedNode))
            {
                EventLog.Write("[Customer] F6 unavailable: " + Status + ". No save-file fallback.");
                string why = Failures.Count > 0 ? "（最近一次建立失败：" + Failures[0].Reason + "）" : "";
                PanelNotice.Show("暂无可用节点" + why + "\n详情请查看日志（设置中的“查看日志”）", true);
                return;
            }
            var store = Plugin.Store();
            var ui = StoreUIManager.Instance;
            var phone = PhoneUIManager.Instance;
            // 逐项记录阻塞原因：以前统一提示“请先结束当前操作”，出事时看不出是哪一条。
            // 这里不再看 isAboutToStartMainDialog —— 那个瞬态标志在 mod 环境里会卡住为 true，
            // 会让所有回溯无条件被拒绝。
            var blockers = new List<string>();
            if (BetaSaveAndDecorations.Saving) blockers.Add("saving");
            bool crossClient = false;
            if (store == null) blockers.Add("noStore");
            else
            {
                if (target.Store != Ptr(store)) blockers.Add("storeChanged");
                if (target.Scene != Boundary.Scene) blockers.Add("sceneChanged");
                bool crossDay = target.Day != Boundary.Day;
                if (crossDay && (Plugin.CfgKeepPreviousDay?.Value != true || Math.Abs((long)target.Day - Boundary.Day) != 1))
                    blockers.Add("dayChanged");
                var state = store.storeState;
                var targetState = (PlayerStore.StoreState)target.StoreState;
                if (!CheckpointShutterLock.IsRewindPhase(state)) blockers.Add("state=" + (int)state);
                if (!CheckpointShutterLock.IsRewindPhase(targetState)) blockers.Add("targetState=" + target.StoreState);
                // A settled morning can restore any retained shop phase; no need to open a new branch first.
                if (crossDay || state == PlayerStore.StoreState.MORNING || targetState == PlayerStore.StoreState.MORNING)
                {
#if MONO
                    if (CurrentConverterHelper.isNightCycle) blockers.Add("nightCycle");
                    if (ui?.blackscreen != null && ui.blackscreen.gameObject.activeSelf) blockers.Add("dayTransition");
                    if (EndOfDayUIManager.Instance?.IsOpen == true) blockers.Add("nightReport");
                    if (AdvCalendarUIManager.Instance?.UIPanel?.activeSelf == true
                        || StartOfDayUIManager.Instance?.UIPanel?.activeSelf == true) blockers.Add("morningReport");
                    if (GameOverUIManager.Instance?.IsShowing == true) blockers.Add("gameOver");
                    if (ModReflect.GetStatic<bool>(typeof(HopperHelper), "batchQueued")
                        || ModReflect.GetStatic<bool>(typeof(HopperHelper), "batchRunning")
                        || ModReflect.GetStatic<bool>(typeof(HopperHelper), "transferring")) blockers.Add("hopperBusy");
#endif
                }
                if (store.isClientBeingArrested) blockers.Add("arrested");
                if (store.isHandlingShootout) blockers.Add("shootout");
                // 允许回到更早的顾客节点：PlayerStore.currentClientInstance 在快照里，
                // 恢复后当前顾客会被换成节点记录的那一位，模型贴图也随 CustomerVisual 一起还原。
                // 这里只记录“跨顾客”，不再拦截。
                crossClient = !target.IsClosed && target.Client != IntPtr.Zero && store.currentClientInstance != null
                    && target.Client != Ptr(store.currentClientInstance);
            }
            if (_outside) blockers.Add("outside");
            if (ui == null) blockers.Add("noUI");
            else if (ui.isShootingMode) blockers.Add("shootingMode");
            if (StoreClientMono.Instance == null) blockers.Add("noClientMono");
            else if (StoreClientMono.Instance.IsMoving()) blockers.Add("clientMoving");
            if (ItemInteractionBusy()) blockers.Add("dragging");
            if (GameFields.PhoneBusy(phone)) blockers.Add("phoneBusy");
            if (blockers.Count != 0)
            {
                string detail = string.Join("、", blockers.Select(BlockerText));
                long currentClient = 0;
                try { currentClient = Ptr(store?.currentClientInstance).ToInt64(); } catch { }
                EventLog.Write("[Customer] F6 refused: " + string.Join(", ", blockers) + " (" + detail + ")"
                    + " target=" + Name(target) + " targetClient=0x" + target.Client.ToInt64().ToString("X")
                    + " currentClient=0x" + currentClient.ToString("X"));
                PanelNotice.Show("无法回溯：\n" + string.Join("\n", blockers.Select(BlockerText))
                    + "\n详情请查看日志（设置中的“查看日志”）", true);
                return;
            }
            if (crossClient)
            {
                long currentClient = 0;
                try { currentClient = Ptr(store.currentClientInstance).ToInt64(); } catch { }
                EventLog.Write("[Customer] F6 cross-client rewind: target=" + Name(target)
                    + " targetClient=0x" + target.Client.ToInt64().ToString("X")
                    + " currentClient=0x" + currentClient.ToString("X"));
            }
            bool changingPhase = (int)store.storeState != target.StoreState || target.Day != Boundary.Day;
            bool currentlyClosed = store.storeState == PlayerStore.StoreState.CLOSED;
            var phaseDialog = DialogUIManager.Instance;
            if (changingPhase || currentlyClosed)
            {
                var phaseBlockers = new List<string>();
                if (PendingCallbacks.Count != 0) phaseBlockers.Add("还有 " + PendingCallbacks.Count + " 个延时回调未结束");
                if (phaseDialog == null) phaseBlockers.Add("对话界面未就绪");
                else
                {
                    if (phaseDialog.currentDialog != null) phaseBlockers.Add("对话进行中");
                    if (phaseDialog.isConversationActiveFlag != 0) phaseBlockers.Add("对话未结束");
                    if (phaseDialog.isWaitingForManualAdvance) phaseBlockers.Add("等待手动继续对话");
                }
                string shutterBlocker = ShutterBlockerKey(CurrentShutterBoundary(store));
                if (shutterBlocker != null) phaseBlockers.Add(CheckpointBlockerText(shutterBlocker, store));
                if (changingPhase && !target.SettledShutterLock.HasValue)
                    phaseBlockers.Add(InspectionLocale.Text("目标节点的卷帘门尚未稳定", "The shutter had not settled at this checkpoint"));
                if (phaseBlockers.Count != 0)
                {
                    string phaseDetail = string.Join("、", phaseBlockers);
                    EventLog.Write("[Customer] F6 refused (shutter boundary): " + phaseDetail
                        + $" currentState={(int)store.storeState} currentLock={store.lockShutterButtonFlag}"
                        + $" targetId={target.Id} targetState={target.StoreState} targetLock={target.SettledShutterLock?.ToString() ?? "unset"}"
                        + CallbackBoundaryDetails());
                    PanelNotice.Show((changingPhase ? "无法切换营业状态：\n" : "无法回溯：\n") + string.Join("\n", phaseBlockers)
                        + "\n详情请查看日志（设置中的“查看日志”）", true);
                    return;
                }
            }

            StateGraph current = null;
            bool wrote = false;
            bool completed = false;
            string phase = "preflight";
            var timing = System.Diagnostics.Stopwatch.StartNew();
            long tValidate = 0, tCensus = 0, tPreflight = 0, tWrite = 0, tRefresh = 0;
            long tReconcile = 0, tVerify = 0, tSemanticVerify = 0, tCleanup = 0;
            long tReconcileScan = 0, tReconcileWrite = 0, tReconcileViews = 0, tGeometry = 0;
            bool reconcileRewrite = false;
            int reconcileReportedDiff = 0;
            string reconcileSources = "";
            StateGraph.Reconciliation reconciliation = null;
            bool finalRepairFallback = false;
            int censusObjects = 0, censusSlots = 0;
            int censusTagProbes = 0;
            int finalDifferences = -1;
            int shapePilotOwners = 0;
            int windowPilotOwners = 0;
            int itemPilotOwners = 0;
            int inventoryPilotOwners = 0;
            bool runtimePilot = false;
            int runtimePilotSlots = 0;
            (long Checked, long Skipped) runtimeScalarWrites = default;
            long censusBytes = 0;
            string workload = "";
            string preflightMode = "";
            var scalarWritesBefore = target.Graph.ScalarWrites;
            long typedComparisonsBefore = target.Graph.TypedComparisonCount;
            long referenceComparisonsBefore = target.Graph.ReferenceComparisonCount;
#if MONO
            long compareCompileBefore = SnapshotFieldReader.CompareCompileTicks;
            var runtimeWritesBefore = target.SemanticEntities?.RuntimeScalarWrites ?? default;
#endif
            Restoring = true;
            float scale = Time.timeScale;
            // Shadow payloads are only produced while development checks are on; their pilot
            // writers must never take over after the user turns the flag back off mid-session.
            bool developmentChecks = Plugin.CfgSemanticDevelopmentChecks?.Value == true;
            try
            {
#if MONO
                SignboardCompatibility.ValidateCheckpoint(target.Signboards);
                ToolboxBridge.Reset();
#endif
                // Preflight before any mutation, including current objects created since the checkpoint.
                foreach (var view in target.Visuals) view.Validate();
                target.Customer.Validate();
                target.Shop.Validate();
                target.Customer.Log(target.Id, "before-restore");
                tValidate = timing.ElapsedMilliseconds;
                phase = "census";
                var access = Access(store, out var roots, false);
#if MONO
                if (Plugin.CfgSemanticTagCensus?.Value == true) SemanticTagBlock.EnableCensus(access);
#endif
                current = StateGraph.CensusForRestore(access, roots, MaxSnapshotObjects, MaxSnapshotSlots, MaxSnapshotBytes);
#if MONO
                censusTagProbes = access.CensusValueObjectCount;
#endif
                tCensus = timing.ElapsedMilliseconds;
                censusObjects = current.ObjectCount;
                censusSlots = current.SlotCount;
                censusBytes = current.ByteCount;
#if MONO
                if (Plugin.CfgVerboseLog?.Value == true) workload = " " + access.WorkloadSummary();
#endif
                phase = "target-preflight";
                preflightMode = target.Graph.ValidateRestore();
#if MONO
                // Validate independent retention before the first business write; live differences are expected here.
                target.BlockOracle?.ValidateRetention();
#endif
                TraceBargain("BEFORE RESTORE");
                var newItems = new List<GameItemElement>();
                var newWindows = new List<PixelWindow>();
                foreach (var id in current.Objects)
                {
#if MONO
                    var instance = ManagedObjects.Get(id);
                    if (instance is GameItemElement newItem && !target.Items.ContainsKey(id))
                        newItems.Add(newItem);
                    if (instance is PixelWindow newWindow && !target.Windows.ContainsKey(id))
                        newWindows.Add(newWindow);
#else
                    if (Is<GameItemElement>(id) && !target.Items.ContainsKey(id))
                        newItems.Add(new GameItemElement(id));
                    if (Is<PixelWindow>(id) && !target.Windows.ContainsKey(id))
                        newWindows.Add(new PixelWindow(id));
#endif
                }
                tPreflight = timing.ElapsedMilliseconds;
                phase = "selection-reset";
#if MONO
                // Native selectedHomes and ghost offsets belong to the abandoned timeline.
                // Active gestures were refused above; Cancel here only clears a static selection.
                var selection = ItemMultiSelectHandler.current;
                if (selection != null && selection.HasSelection)
                {
                    selection.Cancel();
                    EventLog.Debug("[Customer] cleared native selection before restore id=" + target.Id);
                }
#endif
                phase = "write";
                Time.timeScale = 0;
                wrote = true;
#if MONO
                target.Signboards?.RestoreMetadata();
#endif
                ++_epoch;
                PendingCallbacks.Clear();
                var dialog = DialogUIManager.Instance;
                dialog.StopAllTrackedDialogueCoroutines();
                GameFields.Set(dialog, "conversationEpoch", GameFields.Get<int>(dialog, "conversationEpoch") + 1);
                GameFields.Set(dialog, "advanceSerial", GameFields.Get<int>(dialog, "advanceSerial") + 1);
                dialog.HideAllDialogUI();
                // Never call InterruptDialog: it can execute endAction on the abandoned timeline.
                int countersBefore = EventLog.Verbose ? CounterCount() : -1;
#if MONO
                runtimePilot = developmentChecks && Plugin.CfgSemanticRuntimeRestore?.Value == true && target.SemanticEntities != null
                    && target.SemanticEntities.TryRestoreRuntime(target.Graph,
                        Plugin.CfgSemanticShapeRestore?.Value == true, Plugin.CfgSemanticWindowRestore?.Value == true,
                        Plugin.CfgSemanticItemRestore?.Value == true, Plugin.CfgSemanticInventoryRestore?.Value == true);
                if (developmentChecks && (runtimePilot || (target.SemanticEntities != null && target.SemanticEntities.TryRestoreEntities(target.Graph,
                    Plugin.CfgSemanticShapeRestore?.Value == true, Plugin.CfgSemanticWindowRestore?.Value == true,
                    Plugin.CfgSemanticItemRestore?.Value == true, Plugin.CfgSemanticInventoryRestore?.Value == true))))
                {
                    if (runtimePilot)
                    {
                        runtimePilotSlots = target.SemanticEntities.RuntimePilotSlots;
                        var writes = target.SemanticEntities.RuntimeScalarWrites;
                        runtimeScalarWrites = (writes.Checked - runtimeWritesBefore.Checked, writes.Skipped - runtimeWritesBefore.Skipped);
                    }
                    if (Plugin.CfgSemanticShapeRestore?.Value == true)
                        shapePilotOwners = target.SemanticEntities.ShapePilotOwners;
                    if (Plugin.CfgSemanticWindowRestore?.Value == true)
                        windowPilotOwners = target.SemanticEntities.WindowPilotOwners;
                    if (Plugin.CfgSemanticItemRestore?.Value == true)
                        itemPilotOwners = target.SemanticEntities.ItemPilotOwners;
                    if (Plugin.CfgSemanticInventoryRestore?.Value == true)
                        inventoryPilotOwners = target.SemanticEntities.InventoryPilotOwners;
                }
                else
#endif
                    target.Graph.Restore();
                if (changingPhase)
                {
                    phase = "shutter-lock";
                    int previousLock = store.lockShutterButtonFlag;
                    int restoredLock = target.SettledShutterLock.Value;
                    CheckpointShutterLock.Restore(store, restoredLock);
                    if (previousLock != restoredLock)
                        EventLog.Write($"[Shutter] checkpoint id={target.Id} state={store.storeState} phase lock {previousLock}->{restoredLock}");
                }
                RNG.random = target.Random;
                tWrite = timing.ElapsedMilliseconds;
                phase = "native-refresh";
                foreach (var id in target.RenderedItems.Keys) Deleted.Remove(id);
                foreach (var view in target.Visuals) view.Restore();
                target.Shop.Restore();
                target.Customer.Restore();
                // VisualState restores the actual captured render parent. A data
                // inventory may render through a window or another native host.
                LogItemGeometry(target, "restore-pre");
                foreach (var item in target.RenderedItems.Values)
                {
                    GameFields.ResetItemLayout(item);
                    item.ValidatePartialSprite();
                    item.Validate();
                }
                try { OverlayHandler.current?.UpdateInventoryStateUIImmediately(); } catch { }
                var inspect = InspectionUIManager.Instance;
                if (inspect.panel != null) inspect.panel.SetActive(false);
                if (inspect.appraisalPanel != null) inspect.appraisalPanel.SetActive(false);
                if (inspect.confrontPanel != null) inspect.confrontPanel.SetActive(false);
                if (phone?.phonePanel != null) phone.phonePanel.SetActive(false);
                // Refresh only visual surfaces, never replay arrival/trade/inventory callbacks.
                NegociationUIManager.Instance.RefreshUI();
                // Update also recomputes Button.interactable, which is outside the business graph.
                // It uses the game's original per-customer eligibility and dialogue/transition guards.
#if MONO
                BargainUIManager.Instance.RefreshUI();
#else
                BargainUIManager.Instance.Update();
#endif
                UnityRandomState.Restore(target.UnityRandom);
                tRefresh = timing.ElapsedMilliseconds;
                phase = "reconcile-scan";
                reconciliation = target.Graph.PrepareReconciliation(Plugin.CfgOwnerReconcile?.Value == true);
                var diff = reconciliation.Differences;
                if (diff.Count != 0) reconcileSources = string.Join(" | ", diff);
                tReconcileScan = timing.ElapsedMilliseconds;
                reconcileReportedDiff = diff.Count;
                phase = "reconcile-write";
                reconcileRewrite = reconciliation.ChangedSlots != 0;
                // Restore complete changed owners, or the full graph when the plan cannot opt in.
                reconciliation.Apply();
                tReconcileWrite = timing.ElapsedMilliseconds;
                // A second business write above can change shape/origin again.
                // Restore native views and finish geometry only after that write.
                phase = "reconcile-views";
                foreach (var view in target.Visuals) view.Restore();
                tReconcileViews = timing.ElapsedMilliseconds;
                phase = "reconcile-geometry";
                RestoreItemGeometry(target);
                tGeometry = timing.ElapsedMilliseconds;
                // 旋转/翻转/锚点/尺寸以快照里的原生 RectTransform 为准：几何恢复之后再套一次，
                // 避免 UpdateRectTransform() 用被清零的 modifiedShape.orientation 覆盖旋转。
                phase = "reconcile-transforms";
                foreach (var view in target.Visuals) view.RestoreTransforms();
                target.Customer.RestoreTransforms();
                target.Customer.RestoreRenderer();
                tReconcile = timing.ElapsedMilliseconds;
                phase = "final-verify";
                diff = target.Graph.VerifyReconciliation(reconciliation, () =>
                {
                    phase = "final-fallback-views";
                    foreach (var view in target.Visuals) view.Restore();
                    phase = "final-fallback-geometry";
                    RestoreItemGeometry(target);
                    phase = "final-fallback-transforms";
                    foreach (var view in target.Visuals) view.RestoreTransforms();
                    target.Customer.RestoreTransforms();
                    target.Customer.RestoreRenderer();
                    phase = "final-fallback-verify";
                }, out finalRepairFallback);
                finalDifferences = diff.Count;
                if (diff.Count != 0)
                    throw new InvalidOperationException("Final restore differs from checkpoint: " + string.Join(", ", diff));
                tVerify = timing.ElapsedMilliseconds;
#if MONO
                if (target.BlockOracle != null)
                {
                    phase = "entity-block-oracle-verify";
                    target.BlockOracle.VerifyRestore();
                    EventLog.Write($"[SemanticEntities] SINGLEPASS RESTORE MATCH id={target.Id} " +
                        $"entityOwners={target.EntityBlockOwners} actualWriter=single-pass oracle=independent-legacy diff=0");
                }
                target.SemanticTags?.ObserveRestore(target.Id);
                target.SemanticEntities?.ObserveRestore(target.Id);
#endif
                tSemanticVerify = timing.ElapsedMilliseconds;
#if MONO
                phase = "signboards-save-cache";
                target.Signboards?.RefreshSaveCache();
#endif
                phase = "cleanup";
                LogItemGeometry(target, "restore-post");
                // Only discard abandoned views after the restored business graph passes validation.
                foreach (var w in newWindows)
                    if (w.handler != null) w.handler.gameObject.SetActive(false);
                foreach (var item in newItems) DiscardRenderer(item);
                if (countersBefore >= 0)
                {
                    int countersAfter = CounterCount();
                    if (countersAfter != countersBefore)
                        EventLog.Write($"[Customer] restore counter items {countersBefore} -> {countersAfter} (discarded views={newItems.Count})");
                }
                // Hidden retained objects may no longer be reachable from the current business graph.
                foreach (var pair in RetainedItems)
                    if (!target.RenderedItems.ContainsKey(pair.Key)) DiscardRenderer(pair.Value);
                foreach (var node in LiveNodes())
                    foreach (var w in node.Windows)
                        if (!target.Windows.ContainsKey(w.Key) && w.Value.handler != null)
                            w.Value.handler.gameObject.SetActive(false);
                History.Select(target);
                _active = target;
                if (target.IsDayStart) _morningAttemptDay = target.Day;
                _armed = false;
                _closeCapturePending = false;
                ReturnGate.CancelPending();
                Boundary.Observe(target.Store, target.Client, target.Day, target.Scene);
                ClosedNode = History.Items.LastOrDefault(node => node.Day == target.Day && node.IsClosed && !node.IsManual && !node.IsReturn)
                    ?? History.Items.LastOrDefault(node => node.IsClosed && !node.IsManual && !node.IsReturn);
                Boundary.MarkReady();
                RebuildRetainedItems();
                ToolboxBridge.Reset();
                // The recorder is a view of dialogHistory; refresh it without treating
                // an optional UI failure as a partially failed native restore.
                try { RecorderUIManager.Instance?.RefreshUI(); }
                catch (Exception e) { Plugin.LogSource.LogWarning("[Recorder] refresh failed: " + e.Message); }
                try { BetaSaveAndDecorations.RefreshViews(); }
                catch (Exception e) { Plugin.LogSource.LogWarning("[Shop decorations] refresh failed: " + e.Message); }
                Rewind.MemoryRestored();
                Status = "Restored checkpoint: " + Name(target);
                PanelNotice.Show("已回溯至 " + Name(target));
                TraceBargain("AFTER RESTORE");
                target.Customer.Log(target.Id, "restored");
                if (target.Client != IntPtr.Zero)
                    target.Customer.ReportMissingPortrait(target.Id, "restored");
                if (EventLog.Verbose || target.Client != IntPtr.Zero)
                {
                    _visualProbe = target;
                    _visualProbeFrame = Time.frameCount + 2;
                    _visualProbeEpoch = _epoch;
                }
                tCleanup = timing.ElapsedMilliseconds;
                completed = true;
            }
            catch (Exception e)
            {
                EventLog.Write("[Customer] RESTORE FAILED" + (wrote ? " AFTER WRITE" : " (preflight)") +
                    $" phase={phase} elapsedMs={timing.ElapsedMilliseconds}: " + e);
                if (wrote)
                {
                    // A partial write may have relinked these items. Never destroy their retained views.
                    // Keep all pinned objects/views after a partial native write; release on scene reload.
                    _active = null;
                    _armed = false;
                    Boundary.Invalidate();
                    _faulted = true;
                    Status = "Restore failed; reload the game.";
                }
                PanelNotice.Show(wrote ? "回溯失败，请重新载入游戏" : "节点无法恢复，未写入状态", true);
            }
            finally
            {
                Exception releaseError = null;
                try { current?.Dispose(); }
                catch (Exception e) { releaseError = e; }
                finally
                {
                    Time.timeScale = scale;
                    Restoring = false;
                }
                if (completed)
                {
                    long tFinish = timing.ElapsedMilliseconds;
#if MONO
                    string comparisonDiagnostic = $"entityBlocks={target.EntityBlockOwners} entityBlockSlots={target.EntityBlockSlots} " +
                        $"entityRuntimeSlots={target.EntityRuntimeSlots} blockOracle={target.BlockOracle != null}";
#else
                    string comparisonDiagnostic = "";
#endif
                    string writeDiagnostic = "";
                    if (EventLog.Verbose)
                    {
                        writeDiagnostic = $"shapePilotOwners={shapePilotOwners} windowPilotOwners={windowPilotOwners} itemPilotOwners={itemPilotOwners} inventoryPilotOwners={inventoryPilotOwners} " +
                        $"runtimePilot={runtimePilot} runtimePilotSlots={runtimePilotSlots} " +
                        $"runtimeScalarWrites(checked={runtimeScalarWrites.Checked},skipped={runtimeScalarWrites.Skipped}) " +
                        $"typedComparisons={target.Graph.TypedComparisonCount - typedComparisonsBefore} " +
                        $"referenceComparisons={target.Graph.ReferenceComparisonCount - referenceComparisonsBefore} " +
                        $"ordinaryScalarWrites(checked={target.Graph.ScalarWrites.Checked - scalarWritesBefore.Checked}," +
                        $"skipped={target.Graph.ScalarWrites.Skipped - scalarWritesBefore.Skipped}) ";
#if MONO
                        writeDiagnostic += $"compareCompileMs={SnapshotFieldReader.CompileMilliseconds(SnapshotFieldReader.CompareCompileTicks - compareCompileBefore)} ";
#endif
                    }
                    EventLog.Write($"[Customer] RESTORE OK id={target.Id} client={target.Label} history={CustomerCount}/20 diff={finalDifferences} " +
                        $"releaseOk={releaseError == null} {comparisonDiagnostic} " + writeDiagnostic +
                        $"census(objects={censusObjects},slots={censusSlots},bytes={censusBytes},exactTagProbes={censusTagProbes}) " +
                        $"censusMode={current.CensusMode} preflightMode={preflightMode} " +
                        $"ms(validate={tValidate},census={tCensus - tValidate},preflight={tPreflight - tCensus}," +
                        $"write={tWrite - tPreflight},refresh={tRefresh - tWrite},reconcile={tReconcile - tRefresh}," +
                        $"finalVerify={tVerify - tReconcile},semanticVerify={tSemanticVerify - tVerify}," +
                        $"cleanup={tCleanup - tSemanticVerify}," +
                        $"release={tFinish - tCleanup},total={tFinish}) " +
                        $"reconcileDetail(rewrite={reconcileRewrite},reportedDiff={reconcileReportedDiff}," +
                        $"scan={tReconcileScan - tRefresh},write={tReconcileWrite - tReconcileScan}," +
                        $"views={tReconcileViews - tReconcileWrite},geometry={tGeometry - tReconcileViews}," +
                        $"transforms={tReconcile - tGeometry}) " +
                        $"repair(mode={reconciliation.Mode},reason={(reconciliation.Reason.Length == 0 ? "eligible" : reconciliation.Reason)}," +
                        $"changedSlots={reconciliation.ChangedSlots},trackedOwners={reconciliation.TrackedOwners}," +
                        $"plannedSlots={reconciliation.PlannedSlots},finalFallback={finalRepairFallback})" + workload);
                }
                if (releaseError != null)
                    EventLog.Write($"[Customer] CENSUS RELEASE FAILED restoreCompleted={completed} " +
                        $"id={target.Id} phase=release elapsedMs={timing.ElapsedMilliseconds}: " + releaseError);
                if (reconcileSources.Length != 0 && (EventLog.Verbose || !completed
                    || releaseError != null || finalRepairFallback || reconciliation?.Mode == "full"))
                    EventLog.Write($"[Customer] RECONCILE DIFF id={target.Id} restoreCompleted={completed} " +
                        $"reportedDiff={reconcileReportedDiff} sampleLimit=12 scanLimit=12 " +
                        $"scope=captured-graph-only values=omitted sample=[{reconcileSources}]");
                if (reconciliation != null && reconciliation.FallbackSummary.Length != 0)
                    EventLog.Write($"[Customer] REPAIR FULL FALLBACK id={target.Id} restoreCompleted={completed} " +
                        $"reason=final-diff values=omitted sample=[{reconciliation.FallbackSummary}]");
            }
        }

        internal static string SaveActionBlocker()
        {
            if (BetaSaveAndDecorations.Saving) return BlockerText("saving");
            var store = Plugin.Store();
            var ui = StoreUIManager.Instance;
            if (store == null || ui == null || MainMenuUIController.Instance != null)
                return InspectionLocale.Text("请先进入商店", "Enter the shop first");
            if (Rewind.Restoring || Rewind.Settling || Restoring
                || Rewind.PendingWholeDay != Rewind.WholeDayAction.None)
                return InspectionLocale.Text("请先完成当前读档、回溯或确认", "Finish the current load, rewind or confirmation first");
#if MONO
            if (SaveManager.IsDecoding || CurrentConverterHelper.isNightCycle
                || EndOfDayUIManager.Instance?.IsOpen == true
                || AdvCalendarUIManager.Instance?.UIPanel?.activeSelf == true
                || StartOfDayUIManager.Instance?.UIPanel?.activeSelf == true
                || GameOverUIManager.Instance?.IsShowing == true
                || ModReflect.GetStatic<bool>(typeof(HopperHelper), "batchQueued")
                || ModReflect.GetStatic<bool>(typeof(HopperHelper), "batchRunning")
                || ModReflect.GetStatic<bool>(typeof(HopperHelper), "transferring"))
                return InspectionLocale.Text("请等待载入、跨天结算或设施工作结束，并关闭结算界面",
                    "Wait for loading, overnight work or machine transfers to finish and close the reports");
#endif
            if (_outside || StoreUIManager.IsAnyTyping() || ui.isShootingMode
                || ui.blackscreen?.gameObject.activeSelf == true
                || store.isClientBeingArrested || store.isHandlingShootout
                || Transaction.IsOpen || PendingCallbacks.Count != 0
                || !ShopPhaseVisual.IsSettled(requireClosed: store.storeState == PlayerStore.StoreState.CLOSED)
                || !CheckpointShutterLock.SettledCount(store, settled: true).HasValue || ItemInteractionBusy()
                || StoreClientMono.Instance?.IsMoving() == true
                || GameFields.PhoneBusy(PhoneUIManager.Instance))
                return InspectionLocale.Text("请先结束当前操作并返回商店", "Finish the current operation and return to the shop first");
            var dialog = DialogUIManager.Instance;
            if (dialog == null || dialog.currentDialog != null || dialog.isConversationActiveFlag != 0
                || dialog.isWaitingForManualAdvance)
                return InspectionLocale.Text("请先结束对话", "Finish the conversation first");
            return null;
        }

        private static bool ItemInteractionBusy()
        {
            bool single = ItemMouseDragHandler.current != null && ItemMouseDragHandler.current.IsDraggingItem;
#if MONO
            var multi = ItemMultiSelectHandler.current;
            return CheckpointItemInteraction.IsBusy(single, multi != null && multi.IsGroupDragging,
                multi != null && multi.HasSelection, multi != null && Input.GetKey(multi.key));
#else
            return single;
#endif
        }

        internal static bool DeferDestroy(GameItemElement item)
        {
            if (!Enabled || Restoring || !RetainedItems.ContainsKey(Id(item))) return false;
            if (Deleted.ContainsKey(Id(item))) return true;
            // Equivalent to this build's Destroy business cleanup; retain only its two visual roots.
            Deleted.Add(Id(item), item);
            item.parentInventory?.Expel(item);
            item.examineWindow?.Hide();
            if (item.uniqueId != 0) Plugin.Store()?.contentWindowPositions?.Remove(item.uniqueId);
            if (item.fakeMiddle != null) item.fakeMiddle.gameObject.SetActive(false);
            if (item.handler != null) item.handler.gameObject.SetActive(false);
            return true;
        }

        internal static bool WasDeleted(IntPtr item) => Deleted.ContainsKey(item);

        internal static void NextCustomer(PlayerStore store, IntPtr previousClient)
        {
            if (!Enabled || Restoring || Rewind.Restoring || _faulted || store == null) return;
            var client = Ptr(store.currentClientInstance);
            if (client == IntPtr.Zero || client == previousClient) return;
            Observe();
            int removed = History.CommitBranch();
            if (ClosedNode?.Graph == null) ClosedNode = null;
            RebuildRetainedItems();
            if (removed > 0) EventLog.Write($"[Customer] BRANCH committed on next customer; removed={removed}");
        }

        private static void RestoreItemGeometry(Snapshot snapshot)
        {
            int grid = UISettings.current.gridSize;
            foreach (var item in snapshot.RenderedItems.Values)
            {
                if (item.IsDestroyed() || item.modifiedShape == null)
                    throw new InvalidOperationException("Checkpoint item view is unavailable: " + item.identifier);
                var shape = item.modifiedShape;
                var size = new Vector2(shape.width * grid, shape.height * grid);
                var origin = new Vector2(item.modifiedXOrigin * grid, item.modifiedYOrigin * grid);
                item.handler.rectTransform.anchoredPosition = Vector2.zero;
                item.middle.rectTransform.sizeDelta = size;
                item.rotator.rectTransform.sizeDelta = size;
                item.fakeMiddle.rectTransform.sizeDelta = size;
                item.fakeRotator.rectTransform.sizeDelta = size;
                // A forced native layout restores flip/pivot/rotation as well as position.
                GameFields.ResetItemLayout(item);
                item.UpdateRectTransform();
                // Keep the final anchor write after all UI callbacks and graph restores.
                var position = new Vector2(shape.minX * grid, -shape.minY * grid);
                item.middle.rectTransform.anchoredPosition = position;
                item.fakeMiddle.rectTransform.anchoredPosition = position;
                item.background.rectTransform.anchoredPosition = origin;
                item.fakeBackground.rectTransform.anchoredPosition = origin;
                if ((item.middle.rectTransform.anchoredPosition - position).sqrMagnitude > 0.25f
                    || (item.background.rectTransform.anchoredPosition - origin).sqrMagnitude > 0.25f)
                    throw new InvalidOperationException("Item view rejected restored geometry: " + item.identifier);
            }
            EventLog.Debug($"[QuickSL/Geom] synchronized {snapshot.RenderedItems.Count} item view(s) after final graph restore");
        }

        /// <summary>诊断：只记录异常的物品视图（丢失 / 无贴图 / 锚点与格子不符）。</summary>
        private static void LogItemGeometry(Snapshot snapshot, string phase)
        {
            if (!EventLog.Verbose || snapshot == null) return;
            int logged = 0;
            try
            {
                int gridSize = UISettings.current != null ? UISettings.current.gridSize : 16;
                foreach (var item in snapshot.RenderedItems.Values)
                {
                    if (logged >= 30) break;
                    try
                    {
                        if (item == null) continue;
                        var shape = item.modifiedShape;
                        var handler = item.handler?.rectTransform;
                        var middle = item.middle?.rectTransform;
                        var back = item.background?.rectTransform;
                        bool destroyed = item.IsDestroyed();
                        bool missing = handler == null || middle == null || back == null || item.handler?.gameObject == null;
                        bool noSprite = item.background == null || item.background.image == null
                            || item.background.image.sprite == null;
                        bool hidden = item.unitCount > 0 && handler != null && handler.gameObject.activeInHierarchy
                            && (item.background == null || item.background.image == null
                                || !item.background.gameObject.activeInHierarchy || !item.background.image.enabled
                                || item.background.image.color.a <= 0);
                        float expectedX = shape == null ? 0 : shape.minX * gridSize;
                        float expectedY = shape == null ? 0 : -shape.minY * gridSize;
                        bool misplaced = middle != null && shape != null
                            && (Math.Abs(middle.anchoredPosition.x - expectedX) > 0.5f
                                || Math.Abs(middle.anchoredPosition.y - expectedY) > 0.5f);
                        if (!destroyed && !missing && !noSprite && !misplaced && !hidden) continue;
                        string shapeText = shape == null ? "null"
                            : $"({shape.minX},{shape.minY} {shape.width}x{shape.height} rot={shape.orientation} flip={shape.flipped})";
                        int xo = item.modifiedXOrigin;
                        int yo = item.modifiedYOrigin;
                        string parent = handler != null && handler.parent != null ? handler.parent.name : "-";
                        string inv = item.parentInventory == null ? "null" : item.parentInventory.GetType().Name;
                        string flags = (destroyed ? "DESTROYED " : "") + (missing ? "MISSING " : "")
                            + (noSprite ? "NOSPRITE " : "")
                            + (hidden ? "HIDDEN " : "")
                            + (misplaced ? "MISPLACED(expect " + expectedX.ToString("0.#") + "/" + expectedY.ToString("0.#") + ") " : "");
                        EventLog.Write($"[QuickSL/Geom] {phase} {flags}id={item.identifier} shape={shapeText} origin=({xo},{yo}) " +
                            $"handler={Fmt(handler)} middle={Fmt(middle)} bg={Fmt(back)} parent={parent} inv={inv}");
                        logged++;
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static string Fmt(RectTransform rect)
            => rect == null ? "null" : $"{rect.anchoredPosition.x:0.#}/{rect.anchoredPosition.y:0.#} {rect.sizeDelta.x:0.#}x{rect.sizeDelta.y:0.#}";
        private static int CounterCount()
        {
            try
            {
                var entry = EmporiumEntry.Instance;
                if (entry == null) return -1;
                var list = entry.GetCountersItems();
                return list == null ? -1 : list.Count;
            }
            catch { return -1; }
        }
        private static void DestroyRenderer(GameItemElement item)
        {
            if (item.fakeMiddle != null) UnityEngine.Object.Destroy(item.fakeMiddle.gameObject);
            if (item.handler != null) UnityEngine.Object.Destroy(item.handler.gameObject);
        }

        private static void DiscardRenderer(GameItemElement item)
        {
            if (!RetainedItems.ContainsKey(Id(item))) { DestroyRenderer(item); return; }
            Deleted[Id(item)] = item;
            if (item.fakeMiddle != null) item.fakeMiddle.gameObject.SetActive(false);
            if (item.handler != null) item.handler.gameObject.SetActive(false);
        }

        internal static void Dismissed()
        {
            _active = null;
            _armed = false;
            Boundary.Invalidate();
            Status = "Waiting for a new customer";
        }

        internal static void Invalidate(string reason)
        {
            Clear();
            Boundary.Invalidate();
            Status = reason;
        }

        private static void Clear(string reason = "场景切换")
        {
            if (History.Items.Count > 0)
                EventLog.Write($"[Customer] CLEAR reason={reason} nodes={History.Items.Count} day={Boundary.Day}");
            _visualProbe = null;
#if MONO
            ToolboxBridge.Reset();
            _semanticShadowAttempted = false;
            _entityBoundaryAttempted = false;
            EntitySamples.Reset();
#endif
            Failures.Clear();
            LastCaptureError = null;
            _failureNoticeKey = null;
            _failureRevision++;
            _captureSince = 0;
            SettleLog.Reset();
            History.Clear();
            Abandoned.Clear();
            _morningAttemptDay = -1;
            if (ClosedNode != null)
            {
                ClosedNode.Dispose();
                ClosedNode.ExpiredReason = reason;
            }
            foreach (var item in Deleted.Values) DestroyRenderer(item);
            Deleted.Clear();
            RetainedItems.Clear();
            _active = null;
            _armed = false;
            _closeCapturePending = false;
            ReturnGate.CancelPending();
        }

        private static void ReleaseAllSnapshotViews()
        {
            var views = new Dictionary<IntPtr, GameItemElement>();
            foreach (var node in History.Items)
                foreach (var pair in node.RenderedItems)
                    if (!views.ContainsKey(pair.Key)) views.Add(pair.Key, pair.Value);
            if (ClosedNode != null)
                foreach (var pair in ClosedNode.RenderedItems)
                    if (!views.ContainsKey(pair.Key)) views.Add(pair.Key, pair.Value);
            foreach (var pair in RetainedItems)
                if (!views.ContainsKey(pair.Key)) views.Add(pair.Key, pair.Value);
            foreach (var pair in Deleted)
                if (!views.ContainsKey(pair.Key)) views.Add(pair.Key, pair.Value);

            foreach (var item in views.Values)
            {
                try { DestroyRenderer(item); }
                catch { }
            }
        }

        private static IEnumerable<Snapshot> LiveNodes()
        {
            foreach (var node in History.Items) yield return node;
        }

        private static void RebuildRetainedItems()
        {
            RetainedItems.Clear();
            foreach (var node in LiveNodes())
                foreach (var pair in node.RenderedItems) RetainedItems[pair.Key] = pair.Value;
            foreach (var id in Deleted.Keys.Where(id => !RetainedItems.ContainsKey(id)).ToArray())
            {
                DestroyRenderer(Deleted[id]);
                Deleted.Remove(id);
            }
        }

#if MONO
        internal static CallbackCancellation DialogueCancellationFor(System.Reflection.MethodInfo callback)
        {
            // Only ScheduleFlow adds its coroutine to activeCoroutines.
            // Delayed end actions and customer departure are not stopped by that list.
            if (!callback.Name.StartsWith("<ScheduleFlow>b__", StringComparison.Ordinal))
                return CallbackCancellation.None;
            for (var owner = callback.DeclaringType; owner != null; owner = owner.DeclaringType)
            {
                if (owner == typeof(DialogUIManager)) return CallbackCancellation.ShopDialogue;
                if (owner == typeof(DialoguePhoneUIManager)) return CallbackCancellation.PhoneDialogue;
            }
            return CallbackCancellation.None;
        }

        private static void ReleaseOverdueClosedCallbacks()
        {
            // This fallback is closed-shop only; cancellation hooks handle known stops in any phase.
            if (PendingCallbacks.Count == 0 || _outside || Time.timeScale <= 0) return;
            var store = Plugin.Store();
            if (store == null || store.storeState != PlayerStore.StoreState.CLOSED
                || store.playerLocation != PlayerStore.PlayerLocation.IN_STORE
                || store.isClientBeingArrested || store.isHandlingShootout
                || SaveManager.IsDecoding || CurrentConverterHelper.isNightCycle || EndOfDayUIManager.Instance?.IsOpen == true)
                return;
            // WaitAndDo yields WaitForSeconds. Unity can stop its coroutine without ever calling the action.
            var dialog = DialogUIManager.Instance;
            if (dialog == null || dialog.currentDialog != null || dialog.isConversationActiveFlag != 0
                || dialog.isWaitingForManualAdvance || StoreClientMono.Instance?.IsMoving() != false
                || GameFields.PhoneBusy(PhoneUIManager.Instance) || !ShopPhaseVisual.IsSettled(requireClosed: true)
                || !CheckpointShutterLock.SettledCount(store, settled: true).HasValue)
                return;
            string overdue = PendingCallbacks.RemoveOverdue(Time.timeAsDouble);
            if (overdue != null) EventLog.Write("[Customer] released overdue WaitAndDo records in settled closed shop: " + overdue);
        }
#endif

        internal static void GuardCallback(float duration, ref Il2CppSystem.Action action)
        {
            if (!Enabled || action == null || Plugin.Store() == null) return;
#if MONO
            // 只接管游戏自身排的延时回调。其他 mod 同样调用 MetaHelper.WaitAndDo，
            // 但它们的闭包目标类型在自己的程序集里；一并包进来会被下面的 epoch/场景检查丢掉，
            // 表现为“卷帘门今日事件”之类的 mod 在换场景或回溯后不再显示。
            var origin = action.Target;
            if (origin == null || origin.GetType().Assembly != typeof(GameItem).Assembly) return;
#endif
            long epoch = _epoch;
            int scene = SceneManager.GetActiveScene().handle;
#if MONO
            var callback = action.Method;
            long token = PendingCallbacks.Add(Time.timeAsDouble, duration, DialogueCancellationFor(callback),
                (callback.DeclaringType ?? origin.GetType()).FullName + "." + callback.Name);
#else
            var cancellation = CallbackCancellation.None;
            var target = action.Target;
            if (target != null)
                for (var c = IL2CPP.il2cpp_object_get_class(target.Pointer); c != IntPtr.Zero;
                    c = IL2CPP.il2cpp_class_get_declaring_type(c))
                    if (IL2CPP.il2cpp_class_get_name_(c) == "DialogUIManager")
                        cancellation = CallbackCancellation.ShopDialogue;
            long token = PendingCallbacks.Add(0, float.PositiveInfinity, cancellation, "native");
#endif
            var original = action;
#if MONO
            action = () =>
#else
            action = DelegateSupport.ConvertDelegate<Il2CppSystem.Action>((Action)(() =>
#endif
            {
                PendingCallbacks.Complete(token);
                if (epoch != _epoch || Restoring || SceneManager.GetActiveScene().handle != scene) return;
                original.Invoke();
                TryCapture();
#if MONO
            };
#else
            }));
#endif
        }

        internal static void DialogueCoroutinesStopped(CallbackCancellation cancellation)
        {
            int removed = PendingCallbacks.Cancel(cancellation);
            if (removed > 0) EventLog.Debug($"[Customer] cancelled {removed} tracked {cancellation} waits");
        }

        internal static void TraceBargain(string phase)
        {
            if (!EventLog.Verbose || !Enabled || _active?.Graph == null) return;
            try
            {
#if MONO
                var bargain = BargainUIManager.Instance;
                EventLog.Write("[Customer] BARGAIN " + phase + " " + string.Join(" ",
                    new[] { "discountOffered", "discountPercent", "markupOffered", "markupPercent",
                        "blackmailOffered", "buyingMarkupOffered", "buyingDiscountOffered", "threatenOffered" }
                    .Select(name => name + "=" + GameFields.Get<object>(bargain, name))));
#else
                var bargain = BargainUIManager.Instance;
                var dialog = DialogUIManager.Instance;
                var ui = StoreUIManager.Instance;
                var mono = StoreClientMono.Instance;
                string Buttons(Il2CppSystem.Collections.Generic.List<UnityEngine.UI.Button> buttons)
                {
                    int enabled = 0, effective = 0, count = 0;
                    if (buttons != null)
                        for (int i = 0; i < buttons.Count; i++)
                        {
                            var b = buttons[i];
                            if (b == null) continue;
                            count++;
                            if (b.interactable) enabled++;
                            if (b.IsInteractable()) effective++;
                        }
                    return $"{enabled}/{effective}/{count}";
                }
                EventLog.Write($"[Customer] BARGAIN {phase} tracked={bargain.trackedClient?.identifier} " +
                    $"discount={bargain.discountOffered}:{bargain.discountPercent} " +
                    $"markup={bargain.markupOffered}:{bargain.markupPercent} blackmail={bargain.blackmailOffered} " +
                    $"buyMarkup={bargain.buyingMarkupOffered}:{bargain.buyingMarkupPercent} " +
                    $"buyDiscount={bargain.buyingDiscountOffered}:{bargain.buyingDiscountPercent} " +
                    $"threaten={bargain.threatenOffered} dialog=0x{Ptr(dialog?.currentDialog).ToInt64():X} " +
                    $"conversation={dialog?.isConversationActiveFlag} moving={(mono != null && mono.IsMoving())} " +
                    $"tradeLocked={NegociationUIManager.IsTradeLocked()} opening={ui?.isAboutToStartMainDialog} " +
                    $"managerActive={bargain.isActiveAndEnabled} discountButtons={Buttons(bargain.discountButtons)} " +
                    $"markupButtons={Buttons(bargain.markupButtons)} " +
                    $"buyMarkupButtons={Buttons(bargain.buyingMarkupButtons)} " +
                    $"buyDiscountButtons={Buttons(bargain.buyingDiscountButtons)}");
#endif
            }
            catch (Exception e) { EventLog.Write("[Customer] BARGAIN diagnostics failed: " + e.Message); }
        }

#if MONO
        private static IntPtr Ptr(object obj) => Id(obj);
#else
        private static IntPtr Ptr(Il2CppObjectBase obj) => Id(obj);
#endif
        private static bool IsInventoryMember(GameItemElement item)
        {
            var children = item.parentInventory?.childItems;
            if (children == null) return false;
            for (int i = 0; i < children.Count; i++)
                if (Ptr(children[i]) == Id(item)) return true;
            return false;
        }
#if MONO
        private static bool Is<T>(IntPtr id) => ManagedObjects.Get(id) is T;
#else
        private static bool Is<T>(IntPtr id) => IL2CPP.il2cpp_class_is_assignable_from(
            Il2CppClassPointerStore<T>.NativeClassPtr, IL2CPP.il2cpp_object_get_class(id));
#endif

        private static void AddVisual(Snapshot snapshot, TreeNodeRender node, HashSet<IntPtr> ids)
        {
            if (node != null && ids.Add(Id(node)))
                snapshot.Visuals.Add(new VisualState(node));
        }

        internal sealed class CustomerVisual
        {
            private readonly StoreClientMono _mono = StoreClientMono.Instance;
            private readonly SpriteRenderer _image;
            private readonly Transform _parent;
            private readonly List<CustomerTransform> _transforms = new();
            private readonly Sprite _sprite;
            private readonly Color _color;
            private readonly MaterialPropertyBlock _properties = new();
            private readonly bool _enabled, _forceRenderingOff;
            private readonly bool _visibleAtCapture;
#if MONO
            private readonly CustomerPathState _mainPath, _rightPath;
#endif
            internal CustomerVisual(bool capturePaths = true)
            {
                if (_mono == null || _mono.image == null || _mono.transform.parent == null)
                    throw new InvalidOperationException("Customer view missing.");
                _image = _mono.image;
                _parent = _mono.transform.parent;
                var chain = new List<Transform>();
                var t = _image.transform;
                while (t != _mono.transform)
                {
                    if (t == null) throw new InvalidOperationException("Customer sprite is outside its view hierarchy.");
                    chain.Add(t);
                    t = t.parent;
                }
                chain.Add(_mono.transform);
                chain.Add(_parent);
                chain.Reverse();
                foreach (var transform in chain) _transforms.Add(new CustomerTransform(transform));
                _sprite = _image.sprite;
                _color = _image.color;
                _enabled = _image.enabled;
                _forceRenderingOff = _image.forceRenderingOff;
                _visibleAtCapture = _image.gameObject.activeInHierarchy && _enabled && !_forceRenderingOff && _color.a > 0;
                _image.GetPropertyBlock(_properties);
#if MONO
                if (capturePaths)
                {
                    _mainPath = new CustomerPathState(GameFields.Get<DG.Tweening.DOTweenPath>(_mono, "dOTweenPath"));
                    _rightPath = new CustomerPathState(_mono.pathRight);
                }
#endif
                Validate();
            }
            internal void Validate()
            {
                if (_mono == null || StoreClientMono.Instance != _mono || _image == null
                    || _mono.image != _image || _mono.transform.parent != _parent)
                    throw new InvalidOperationException("Customer view no longer exists.");
                foreach (var transform in _transforms) transform.Validate();
#if MONO
                _mainPath?.Validate();
                _rightPath?.Validate();
#endif
            }
            internal void Restore()
            {
                Validate();
#if MONO
                _mainPath?.Restore();
                _rightPath?.Restore();
#endif
                // OnEnable can seed IdleAnimator from the current transform: position before activation.
                RestoreTransforms();
                foreach (var transform in _transforms) transform.RestoreActive();
                RestoreTransforms();
                RestoreRenderer();
            }

            internal void RestoreRenderer()
            {
                // Reapply the captured renderer after native refresh/layout without replaying arrival.
                _image.sprite = _sprite;
                _image.color = _color;
                _image.enabled = _enabled;
                _image.forceRenderingOff = _forceRenderingOff;
                _image.SetPropertyBlock(_properties);
            }

            internal void ReportMissingPortrait(long id, string phase)
            {
                if (!_visibleAtCapture) return;
                try
                {
                    if (_image != null && _image.sprite != null && _image.enabled && !_image.forceRenderingOff
                        && _image.gameObject.activeInHierarchy && _image.color.a > 0) return;
                    string captured = ReferenceEquals(_sprite, null) ? "missing at capture" : _sprite == null ? "destroyed" : "present";
                    string current = _image == null ? "renderer destroyed"
                        : $"hasSprite={_image.sprite != null} enabled={_image.enabled} forceOff={_image.forceRenderingOff} "
                            + $"active={_image.gameObject.activeInHierarchy} alpha={_image.color.a:0.###}";
                    EventLog.Write($"[CustomerVisual] portrait mismatch {phase} id={id} capturedSprite={captured}; {current}");
                }
                catch { /* Diagnostics must not affect a completed restore. */ }
            }

            internal void RestoreTransforms()
            {
                foreach (var transform in _transforms) transform.RestoreTransform();
            }

            internal void Log(long id, string phase)
            {
                if (!EventLog.Verbose) return;
                try
                {
                    string paths = "";
#if MONO
                    paths = $" main=({_mainPath?.Describe()}) right=({_rightPath?.Describe()})";
#endif
                    var properties = new MaterialPropertyBlock();
                    _image.GetPropertyBlock(properties);
                    EventLog.Write($"[CustomerVisual] {phase} id={id} sprite={_image.sprite?.name ?? "null"} " +
                        $"targetSprite={_sprite?.name ?? "null"} enabled={_image.enabled}/{_enabled} " +
                        $"forceOff={_image.forceRenderingOff}/{_forceRenderingOff} " +
                        $"active={_image.gameObject.activeSelf} hierarchy={_image.gameObject.activeInHierarchy} " +
                        $"alpha={_image.color.a:0.###} rootLocal={_mono.transform.localPosition} " +
                        $"imageLocal={_image.transform.localPosition} world={_image.transform.position} " +
                        $"solidBlend={properties.GetFloat(Shader.PropertyToID("_SolidBlend")):0.###} " +
                        $"transforms=[{string.Join(";", _transforms.Select(t => t.Describe()))}]" + paths);
                }
                catch (Exception e) { EventLog.Write("[CustomerVisual] diagnostic failed: " + e.Message); }
            }

            private sealed class CustomerTransform
            {
                private readonly Transform _transform, _parent;
                private readonly Vector3 _position, _scale;
                private readonly Quaternion _rotation;
                private readonly bool _active;
                internal CustomerTransform(Transform transform)
                {
                    _transform = transform; _parent = transform.parent;
                    _position = transform.localPosition; _scale = transform.localScale;
                    _rotation = transform.localRotation; _active = transform.gameObject.activeSelf;
                }
                internal void Validate()
                {
                    if (_transform == null || _transform.parent != _parent)
                        throw new InvalidOperationException("Customer transform was destroyed or reparented.");
                }
                internal void RestoreTransform()
                {
                    _transform.localPosition = _position;
                    _transform.localRotation = _rotation;
                    _transform.localScale = _scale;
                }
                internal void RestoreActive() => _transform.gameObject.SetActive(_active);
                internal string Describe() => $"{_transform.name}:local={_transform.localPosition}/target={_position}," +
                    $"active={_transform.gameObject.activeSelf}/{_active},scale={_transform.localScale}/{_scale}";
            }
        }

        internal sealed class VisualState
        {
            internal readonly TreeNodeRender Node;
            private readonly Transform _parent;
            private readonly TreeNodeRender _nodeParent;
            private readonly Vector3 _anchoredPosition, _scale;
            private readonly Vector2 _anchorMin, _anchorMax, _pivot, _size;
            private readonly Quaternion _rotation;
            private readonly bool _active, _hasImage, _imageEnabled, _raycastTarget, _hadParent;
            private readonly Color _color;
            private readonly Sprite _sprite;
            private readonly string _description;
            internal VisualState(TreeNodeRender node)
            {
                Node = node;
                var t = node.rectTransform;
                _parent = t.parent; _anchoredPosition = t.anchoredPosition3D; _scale = t.localScale;
                _hadParent = !ReferenceEquals(_parent, null);
                _description = node.name + " parent=" + (_parent == null ? "<none>" : _parent.name);
                _nodeParent = node.parent;
                _rotation = t.localRotation; _active = node.gameObject.activeSelf;
                _anchorMin = t.anchorMin; _anchorMax = t.anchorMax;
                _pivot = t.pivot; _size = t.sizeDelta;
                _hasImage = node.image != null;
                if (_hasImage)
                {
                    _imageEnabled = node.image.enabled; _raycastTarget = node.image.raycastTarget;
                    _color = node.image.color; _sprite = node.image.sprite;
                }
            }
            internal void Validate()
            {
                // Detached native views legitimately have no parent; only a captured parent must survive.
                if (Node == null || _hadParent && _parent == null || Node.rectTransform == null
                    || (_hasImage && Node.image == null))
                    throw new InvalidOperationException("A checkpoint view or its parent was destroyed: " + _description
                        + "; nodeAlive=" + (Node != null) + ", parentAlive=" + (_parent != null)
                        + ", rectAlive=" + (Node != null && Node.rectTransform != null)
                        + ", imageAlive=" + (!_hasImage || Node != null && Node.image != null));
            }
            internal void Restore()
            {
                RestoreTransforms();
                if (_hasImage)
                {
                    Node.image.sprite = _sprite; Node.image.color = _color;
                    Node.image.enabled = _imageEnabled; Node.image.raycastTarget = _raycastTarget;
                }
                Node.gameObject.SetActive(_active);
            }

            /// <summary>
            /// 只恢复几何：父级、锚点、枢轴、尺寸、位置、缩放与旋转。用于在游戏做了一次
            /// 布局（UpdateRectTransform）之后，把快照中已旋转/翻转的朝向重新压回去。
            /// </summary>
            internal void RestoreTransforms()
            {
                Validate();
                var t = Node.rectTransform;
#if MONO
                AccessTools.PropertySetter(typeof(TreeNodeRender), "parent").Invoke(Node, new object[] { _nodeParent });
#else
                Node.parent = _nodeParent;
#endif
                t.SetParent(_parent, false);
                t.anchorMin = _anchorMin; t.anchorMax = _anchorMax;
                t.pivot = _pivot; t.sizeDelta = _size;
                t.anchoredPosition3D = _anchoredPosition;
                t.localScale = _scale; t.localRotation = _rotation;
            }
        }
    }

    internal static class UnityRandomState
    {
#if MONO
        internal struct State { internal UnityEngine.Random.State Value; }
        internal static void Capture(out State state) => state = new State { Value = UnityEngine.Random.state };
        internal static void Restore(State state) => UnityEngine.Random.state = state.Value;
#else
        [StructLayout(LayoutKind.Sequential)]
        internal struct State { internal int A, B, C, D; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void StateCall(ref State state);
        private static StateCall _get, _set;
        private static bool _verified;
        internal static void Capture(out State state)
        {
            if (_get == null)
            {
                var get = IL2CPP.il2cpp_resolve_icall("UnityEngine.Random::get_state_Injected");
                var set = IL2CPP.il2cpp_resolve_icall("UnityEngine.Random::set_state_Injected");
                if (get == IntPtr.Zero || set == IntPtr.Zero)
                    throw new InvalidOperationException("Unity Random state icalls unavailable.");
                _get = Marshal.GetDelegateForFunctionPointer<StateCall>(get);
                _set = Marshal.GetDelegateForFunctionPointer<StateCall>(set);
            }
            state = default;
            _get(ref state);
            if (!_verified)
            {
                try
                {
                    int first = UnityEngine.Random.Range(0, int.MaxValue);
                    Restore(state);
                    int repeated = UnityEngine.Random.Range(0, int.MaxValue);
                    if (first != repeated) throw new InvalidOperationException("Unity Random round-trip probe failed.");
                    _verified = true;
                }
                finally { Restore(state); }
            }
        }
        internal static void Restore(State state) { _set(ref state); }
#endif
    }

    [HarmonyPatch(typeof(StoreClientMono), nameof(StoreClientMono.OnArrived))]
    internal static class CustomerArrivalPatch
    {
        [HarmonyPostfix] private static void Postfix() => CustomerCheckpoint.Arrival();
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.GetNextClient))]
    internal static class CustomerNextBranchPatch
    {
        [HarmonyPrefix] private static void Prefix(PlayerStore __instance, out IntPtr __state)
            => __state = Id(__instance.currentClientInstance);
        [HarmonyPostfix] private static void Postfix(PlayerStore __instance, IntPtr __state)
            => CustomerCheckpoint.NextCustomer(__instance, __state);
    }

    [HarmonyPatch(typeof(MetaHelper), nameof(MetaHelper.WaitAndDo))]
    internal static class CustomerCallbackPatch
    {
        [HarmonyPrefix] private static void Prefix(float __0, ref Il2CppSystem.Action __1)
            => CustomerCheckpoint.GuardCallback(__0, ref __1);
    }

    [HarmonyPatch(typeof(PlayerStore), nameof(PlayerStore.DismissCurrentClient))]
    internal static class CustomerDismissPatch
    {
        [HarmonyPrefix] private static void Prefix()
        {
            if (!CustomerCheckpoint.Restoring) CustomerCheckpoint.Dismissed();
        }
    }

    [HarmonyPatch(typeof(StoreShutterButton), nameof(StoreShutterButton.EndAndClose))]
    internal static class CustomerEndDayPatch
    {
        [HarmonyPostfix] private static void Postfix() => CustomerCheckpoint.Closing();
    }

    [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.OnLeaveStore))]
    internal static class CustomerLeaveShopPatch
    {
        [HarmonyPrefix] private static void Prefix() => CustomerCheckpoint.Leaving();
    }

    [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.OnArriveStore))]
    internal static class CustomerReturnShopPatch
    {
        [HarmonyPostfix] private static void Postfix() => CustomerCheckpoint.Returned();
    }

    [HarmonyPatch(typeof(DialogUIManager), nameof(DialogUIManager.StopAllTrackedDialogueCoroutines))]
    internal static class CustomerStopDialoguePatch
    {
        [HarmonyPostfix] private static void Postfix()
            => CustomerCheckpoint.DialogueCoroutinesStopped(CallbackCancellation.ShopDialogue);
    }

#if MONO
    [HarmonyPatch(typeof(DialoguePhoneUIManager), nameof(DialoguePhoneUIManager.StopAllTrackedDialogueCoroutines))]
    internal static class CustomerStopPhoneDialoguePatch
    {
        [HarmonyPostfix] private static void Postfix()
            => CustomerCheckpoint.DialogueCoroutinesStopped(CallbackCancellation.PhoneDialogue);
    }
#endif

    [HarmonyPatch(typeof(DialogUIManager), "FinishConversationNow")]
    internal static class CustomerGreetingFinishedPatch
    {
        [HarmonyPostfix] private static void Postfix() => CustomerCheckpoint.TryCapture();
    }

    [HarmonyPatch(typeof(BargainUIManager), nameof(BargainUIManager.OpenUI))]
    internal static class CustomerBargainOpenedPatch
    {
        [HarmonyPostfix] private static void Postfix() => CustomerCheckpoint.TraceBargain("OPEN");
    }

    [HarmonyPatch(typeof(GameItemElement), nameof(GameItemElement.Destroy))]
    internal static class CustomerDestroyPatch
    {
        [HarmonyPrefix] private static bool Prefix(GameItemElement __instance)
            => !CustomerCheckpoint.DeferDestroy(__instance);
    }

    [HarmonyPatch(typeof(GameItemElement), nameof(GameItemElement.IsDestroyed))]
    internal static class CustomerIsDestroyedPatch
    {
        [HarmonyPrefix] private static bool Prefix(GameItemElement __instance, ref bool __result)
        {
            if (!CustomerCheckpoint.WasDeleted(Id(__instance))) return true;
            __result = true;
            return false;
        }
    }
}
