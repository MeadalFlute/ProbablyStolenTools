#if MONO
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace ProbablyStolenTools
{
    // Bind only the fields and methods used by the adapter, without referencing the optional DLL.
    internal sealed class SignboardCompatibility
    {
        private const string ModId = "PawnshopBillboards";
        // Verified builds skip the advisory. Other builds can still use the same contract.
        private static readonly Guid[] VerifiedBuilds =
        {
            new("6a02d0ff-61d7-49db-9895-fe09c04b5741"), // 1.0.48
            new("28cc8158-ece9-42e5-bbcb-29a4eb8fa7d2")  // 1.0.54
        };
        private static Assembly _noticeAssembly;
        private static bool _noticeShown;
        private static readonly HashSet<string> CaptureWaits = new();
        private static float _noticeRetryAt;
        private static class Api
        {
            internal static FieldInfo Inventory, Owner, Run, Busy, Fault, Initialized, Dirty, Height, Expanded, RefreshAt, Dragged;
            internal static FieldInfo[] Maps = Array.Empty<FieldInfo>(), Placement = Array.Empty<FieldInfo>();
            internal static MethodInfo ClearViews, Commit;
            private static Assembly _assembly;
            private static bool _usable;

            // Resolve lazily within the active mod's assembly. A different binary gets a fresh probe.
            internal static bool Prepare(Assembly assembly)
            {
                if (assembly == null) return false;
                if (ReferenceEquals(_assembly, assembly)) return _usable;
                _assembly = assembly;
                _usable = false;
                try
                {
                    var storage = assembly.GetType("PawnshopBillboards.HangingStorage");
                    var manager = assembly.GetType("PawnshopBillboards.BillboardManager");
                    var placement = assembly.GetType("PawnshopBillboards.Placement");
                    var stored = assembly.GetType("PawnshopBillboards.StoredBillboard");
                    if (storage == null || manager == null || placement == null || stored == null)
                        throw new InvalidOperationException("Required signboard types are missing.");

                    // The loader permits literal member lookups. Check that every result came from this active DLL.
                    Inventory = Field(AccessTools.Field("PawnshopBillboards.HangingStorage:Inventory"), storage, typeof(GameGridInventory));
                    Owner = Field(AccessTools.Field("PawnshopBillboards.BillboardManager:owner"), manager, typeof(PlayerStore));
                    Run = Field(AccessTools.Field("PawnshopBillboards.BillboardManager:run"), manager, typeof(string));
                    Busy = Field(AccessTools.Field("PawnshopBillboards.BillboardManager:busy"), manager, typeof(bool));
                    Fault = Field(AccessTools.Field("PawnshopBillboards.BillboardManager:fault"), manager, typeof(bool));
                    Initialized = Field(AccessTools.Field("PawnshopBillboards.BillboardManager:initialized"), manager, typeof(bool));
                    Dirty = Field(AccessTools.Field("PawnshopBillboards.BillboardManager:snapshotDirty"), manager, typeof(bool), writable: true);
                    Height = Field(AccessTools.Field("PawnshopBillboards.BillboardManager:heightOffset"), manager, typeof(int), writable: true);
                    Expanded = Field(AccessTools.Field("PawnshopBillboards.BillboardManager:expanded"), manager, typeof(bool), writable: true);
                    RefreshAt = Field(AccessTools.Field("PawnshopBillboards.BillboardManager:refreshAt"), manager, typeof(float), writable: true);
                    Dragged = Field(AccessTools.Field("PawnshopBillboards.BillboardManager:dragged"), manager, typeof(GameItemElement));
                    Maps = new[] {
                        Map(AccessTools.Field("PawnshopBillboards.BillboardManager:records"), manager, placement),
                        Map(AccessTools.Field("PawnshopBillboards.BillboardManager:unavailable"), manager, stored),
                        Map(AccessTools.Field("PawnshopBillboards.BillboardManager:unresolved"), manager, stored) };
                    FieldInfo Record(FieldInfo field, Type type) => Field(field, placement, type, isStatic: false, writable: true);
                    Placement = new[] {
                        Record(AccessTools.Field("PawnshopBillboards.Placement:uid"), typeof(int)),
                        Record(AccessTools.Field("PawnshopBillboards.Placement:region"), typeof(int)),
                        Record(AccessTools.Field("PawnshopBillboards.Placement:x"), typeof(int)),
                        Record(AccessTools.Field("PawnshopBillboards.Placement:y"), typeof(int)),
                        Record(AccessTools.Field("PawnshopBillboards.Placement:width"), typeof(int)),
                        Record(AccessTools.Field("PawnshopBillboards.Placement:height"), typeof(int)),
                        Record(AccessTools.Field("PawnshopBillboards.Placement:orientation"), typeof(int)),
                        Record(AccessTools.Field("PawnshopBillboards.Placement:flipped"), typeof(bool)),
                        Record(AccessTools.Field("PawnshopBillboards.Placement:id"), typeof(string)),
                        Record(AccessTools.Field("PawnshopBillboards.Placement:brightness"), typeof(int)),
                        Record(AccessTools.Field("PawnshopBillboards.Placement:lastBrightness"), typeof(int)) };
                    ClearViews = Method(AccessTools.Method("PawnshopBillboards.BillboardManager:SceneUnloaded", Type.EmptyTypes), manager);
                    Commit = Method(AccessTools.Method("PawnshopBillboards.BillboardManager:Commit", Type.EmptyTypes), manager);
                    _usable = true;
                }
                catch (Exception e)
                {
                    Inventory = Owner = Run = Busy = Fault = Initialized = Dirty = Height = Expanded = RefreshAt = Dragged = null;
                    Maps = Array.Empty<FieldInfo>(); Placement = Array.Empty<FieldInfo>();
                    ClearViews = Commit = null;
                    EventLog.Write("[Compatibility] Proper Signboards probe failed ("
                        + e.GetType().Name + ": " + e.Message + "); continuing without the signboard adapter.");
                }
                return _usable;
            }

            private static FieldInfo Field(FieldInfo field, Type owner, Type type, bool isStatic = true, bool writable = false)
            {
                if (field == null || field.DeclaringType != owner || field.IsStatic != isStatic || field.IsLiteral
                    || field.FieldType != type || (writable && field.IsInitOnly))
                    throw new InvalidOperationException("Signboard field changed: " + owner.Name + "." + (field?.Name ?? "(missing)"));
                return field;
            }
            private static FieldInfo Map(FieldInfo field, Type owner, Type value)
            {
                var type = field?.FieldType;
                if (field == null || field.DeclaringType != owner || !field.IsStatic
                    || !type.IsGenericType || type.GetGenericTypeDefinition() != typeof(Dictionary<,>))
                    throw new InvalidOperationException("Signboard map changed: " + (field?.Name ?? "(missing)"));
                var args = type.GetGenericArguments();
                if (args[0] != typeof(int) || args[1] != value)
                    throw new InvalidOperationException("Signboard map entries changed: " + field.Name);
                return field;
            }
            private static MethodInfo Method(MethodInfo method, Type owner)
            {
                if (method == null || method.DeclaringType != owner || !method.IsStatic || method.IsGenericMethod
                    || method.ReturnType != typeof(void) || method.GetParameters().Length != 0)
                    throw new InvalidOperationException("Signboard method changed: " + (method?.Name ?? "(missing)"));
                return method;
            }
        }
        private readonly GameGridInventory _inventory;
        private readonly PlayerStore _owner;
        private readonly string _run;
        private readonly object _height, _expanded;
        private readonly IDictionary[] _maps = new IDictionary[3];
        private readonly List<DictionaryEntry>[] _entries = new List<DictionaryEntry>[3];
        private readonly List<(object Record, object[] Values)> _placements = new();

        private static Assembly ActiveAssembly => Plugin.CfgDisableSignboardCompatibility?.Value == true
            ? null : OptionalModCompatibility.FindRunning(ModId)?.Assembly;

        internal static GameGridInventory Root()
        {
            if (!Api.Prepare(ActiveAssembly)) return null;
            return (GameGridInventory)Api.Inventory.GetValue(null)
                ?? throw new InvalidOperationException("Proper Signboards hanging inventory is not initialized; retry after entering the shop.");
        }

        private static bool IsVerified(Assembly assembly)
            => Array.IndexOf(VerifiedBuilds, assembly.ManifestModule.ModuleVersionId) >= 0;

        internal static void Tick()
        {
            var assembly = ActiveAssembly;
            if (assembly == null) return;
            if (!ReferenceEquals(_noticeAssembly, assembly))
            {
                _noticeAssembly = assembly;
                _noticeShown = false;
                _noticeRetryAt = 0;
            }
            if (_noticeShown) return;
            bool usable = Api.Prepare(assembly);
            if (usable && IsVerified(assembly)) return;
            float now = UnityEngine.Time.unscaledTime;
            if (Plugin.Store() == null || now < _noticeRetryAt) return;
            _noticeRetryAt = now + 1f;
            _noticeShown = CompatibilityNotice.Show(usable ? InspectionLocale.Text(
                "灯牌兼容补丁为旧版「更合理的灯牌」制作，当前版本仍会尝试兼容。\n若遇到异常，请在 QuickSL 设置 → 兼容性中手动禁用补丁。",
                "The Proper Signboards patch was made for older versions and still tries to work with this version.\nIf you run into a bug, disable it manually in QuickSL Settings → Compatibility.")
                : InspectionLocale.Text(
                    "「更合理的灯牌」当前版本缺少此补丁所需的数据或接口，无法应用灯牌兼容补丁。\n普通节点和原版存档仍可用。",
                    "This build of Proper Signboards does not provide the data or interfaces required by the patch.\nRegular checkpoints and native saves still work."));
        }

        internal static SignboardCompatibility Capture(PlayerStore store)
        {
            var inventory = Root();
            return inventory == null ? null : new SignboardCompatibility(store, inventory);
        }

        internal static bool CaptureReady(PlayerStore store)
        {
            if (!Api.Prepare(ActiveAssembly)) return true;
            string reason;
            try
            {
                if (Api.Inventory.GetValue(null) == null || !(bool)Api.Initialized.GetValue(null)) reason = "not initialized";
                else if (!ReferenceEquals(Api.Owner.GetValue(null), store) || (string)Api.Run.GetValue(null) != store?.runID) reason = "owner/run mismatch";
                else if ((bool)Api.Fault.GetValue(null)) reason = "faulted";
                else if ((bool)Api.Busy.GetValue(null) || Api.Dragged.GetValue(null) != null) reason = "busy/dragging";
                else return true;
            }
            catch (Exception e) { reason = e.GetType().Name + ": " + e.Message; }
            if (CaptureWaits.Add(reason)) EventLog.Write("[Compatibility] checkpoint capture deferred until Proper Signboards is stable: " + reason);
            return false;
        }

        private SignboardCompatibility(PlayerStore store, GameGridInventory inventory)
        {
            _inventory = inventory;
            _owner = store;
            _run = store.runID;
            Validate();
            _height = Api.Height.GetValue(null);
            _expanded = Api.Expanded.GetValue(null);
            for (int i = 0; i < Api.Maps.Length; i++)
            {
                var map = Api.Maps[i].GetValue(null) as IDictionary;
                if (map == null || map.Count > 360) throw new InvalidOperationException("Proper Signboards record budget exceeded (360 per map).");
                _maps[i] = map;
                var entries = _entries[i] = new List<DictionaryEntry>(map.Count);
                foreach (DictionaryEntry entry in map)
                {
                    entries.Add(entry);
                    if (i != 0) continue;
                    var values = new object[Api.Placement.Length];
                    for (int j = 0; j < values.Length; j++) values[j] = Api.Placement[j].GetValue(entry.Value);
                    _placements.Add((entry.Value, values));
                }
            }
        }

        internal static void ValidateCheckpoint(SignboardCompatibility captured)
        {
            if (captured != null) captured.Validate();
            else if (Api.Prepare(ActiveAssembly))
                throw new InvalidOperationException(InspectionLocale.Text(
                    "此节点未包含灯牌兼容数据，请新建节点。",
                    "This checkpoint was captured without the signboard patch. Create a new checkpoint first."));
        }

        internal void Validate()
        {
            if (!Api.Prepare(ActiveAssembly))
                throw new InvalidOperationException(InspectionLocale.Text(
                    "此节点需要灯牌兼容补丁，但补丁当前未生效。请使用新建的节点或原版存档。",
                    "This checkpoint requires the signboard patch, which is currently inactive. Use a new checkpoint or a native save."));
            if (!ReferenceEquals(Api.Owner.GetValue(null), _owner)
                || !ReferenceEquals(Api.Inventory.GetValue(null), _inventory) || (string)Api.Run.GetValue(null) != _run
                || !(bool)Api.Initialized.GetValue(null) || (bool)Api.Busy.GetValue(null) || (bool)Api.Fault.GetValue(null)
                || Api.Dragged.GetValue(null) != null)
                throw new InvalidOperationException("Proper Signboards owner/inventory changed, is busy or faulted; reload before rewinding.");
            for (int i = 0; i < _maps.Length; i++)
                if (_maps[i] != null && !ReferenceEquals(Api.Maps[i].GetValue(null), _maps[i]))
                    throw new InvalidOperationException("Proper Signboards record identity changed; checkpoint cannot be restored.");
        }

        internal void RestoreMetadata()
        {
            Api.ClearViews.Invoke(null, null);
            RestoreRecords();
        }

        internal void RestoreRecords()
        {
            foreach (var record in _placements)
                for (int j = 0; j < Api.Placement.Length; j++) Api.Placement[j].SetValue(record.Record, record.Values[j]);
            for (int i = 0; i < _maps.Length; i++)
            {
                _maps[i].Clear();
                foreach (var entry in _entries[i]) _maps[i].Add(entry.Key, entry.Value);
            }
            Api.Height.SetValue(null, _height);
            Api.Expanded.SetValue(null, _expanded);
            Api.RefreshAt.SetValue(null, 0f);
            Api.Dirty.SetValue(null, true);
        }

        // Rebuild native save caches from restored originals, not stale serialized node references.
        internal void RefreshSaveCache()
        {
            const string key = "billboards.item.lighting.v1";
            var lighting = new List<(GameItem Item, TagState State, bool Present)>();
            foreach (var item in _inventory.childItems)
            {
                if (item?.state?.dict == null) continue;
                bool present = item.state.dict.TryGetValue(key, out var state);
                lighting.Add((item, state, present));
            }
            try { Api.Commit.Invoke(null, null); }
            catch (Exception e)
            {
                throw new InvalidOperationException("Native checkpoint graph was written, but Proper Signboards save-cache refresh failed. Reload before continuing; this is not a clean restore failure.", e);
            }
            finally
            {
                // Commit serializes fresh lighting but must not replace retained native TagState identities.
                foreach (var entry in lighting)
                    if (entry.Present) entry.Item.state.dict[key] = entry.State;
                    else entry.Item.state.dict.Remove(key);
            }
        }
    }
}
#endif
