using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

public static partial class OfflineMonoFixture
{
    public static void RunSignboardProbe(string path)
    {
        var mod = Assembly.LoadFrom(path);
        var game = Assembly.Load("Assembly-CSharp");
        CheckSignboardCompatibility(mod, game);
    }

    private static void CheckSignboardCompatibility(Assembly mod, Assembly game)
    {
        var bridge = mod.GetType("ProbablyStolenTools.SignboardCompatibility", true);
        void CheckInactive(bool checkNoticeTick = true)
        {
            // CaptureReady, unlike Root, directly references Api fields and triggered Mono's eager initializer.
            if (!(bool)bridge.GetMethod("CaptureReady", All).Invoke(null, new object[] { null })
                || !(bool)mod.GetType("ProbablyStolenTools.CustomerCheckpoint", true)
                    .GetMethod("OptionalCaptureReady", All).Invoke(null, new object[] { null })
                || bridge.GetMethod("Root", All).Invoke(null, null) != null
                || bridge.GetMethod("Capture", All).Invoke(null, new object[] { null }) != null)
                throw new Exception("Inactive signboard mod must leave capture readiness and vanilla roots unchanged.");
            if (checkNoticeTick) bridge.GetMethod("Tick", All).Invoke(null, null);
        }
        CheckInactive();
        var mods = (IList)game.GetType("ModLoader").GetField("mods", All).GetValue(null);
        var optional = mod.GetType("ProbablyStolenTools.OptionalModCompatibility", true);
        var cachedMods = optional.GetField("_mods", All);
        object oldCache = cachedMods.GetValue(null);
        var fake = Activator.CreateInstance(game.GetType("LoadedMod"));
        var enabled = fake.GetType().GetField("IsEnabled", All);
        var loadedAssembly = fake.GetType().GetField("Assembly", All);
        var manifest = Activator.CreateInstance(game.GetType("ModManifest"));
        manifest.GetType().GetField("ID", All).SetValue(manifest, "PawnshopBillboards");
        fake.GetType().GetField("Manifest", All).SetValue(fake, manifest);
        enabled.SetValue(fake, false);
        mods.Add(fake);
        cachedMods.SetValue(null, null);
        try { CheckInactive(); }
        finally { mods.Remove(fake); cachedMods.SetValue(null, oldCache); }
        var api = bridge.GetNestedType("Api", All);
        var probed = api.GetField("_assembly", All);
        if (probed.GetValue(null) != null)
            throw new Exception("Absent/disabled signboards must never resolve optional types.");
        string path = Environment.GetEnvironmentVariable("PSTOOLS_TEST_SIGNBOARDS_DLL");
        if (string.IsNullOrEmpty(path))
        {
            // Probe missing types too: a bad optional API must be unsupported, never a poisoned type initializer.
            for (int i = 0; i < 2; i++)
                if ((bool)api.GetMethod("Prepare", All).Invoke(null, new object[] { game }))
                    throw new Exception("Absent signboard API cannot be supported.");
            CheckInactive();
            Console.WriteLine("PASS absent/disabled signboards: direct readiness, capture gate, root, capture, tick; no eager probe; repeated missing-API probe is safe.");
            return;
        }
        var external = Assembly.LoadFrom(path);
        var manager = external.GetType("PawnshopBillboards.BillboardManager", true);
        var storage = external.GetType("PawnshopBillboards.HangingStorage", true);
        var placement = external.GetType("PawnshopBillboards.Placement", true);
        object Data(string name) => System.Runtime.Serialization.FormatterServices.GetUninitializedObject(game.GetType(name, true));
        enabled.SetValue(fake, true);
        loadedAssembly.SetValue(fake, external);
        var saved = new Dictionary<FieldInfo, object>();
        void Set(Type type, string name, object value)
        {
            var field = type.GetField(name, All);
            saved[field] = field.GetValue(null);
            field.SetValue(null, value);
        }
        mods.Add(fake);
        cachedMods.SetValue(null, null);
        var disable = mod.GetType("ProbablyStolenTools.Plugin", true).GetField("CfgDisableSignboardCompatibility", All);
        var previousConfig = disable.GetValue(null);
        var off = Activator.CreateInstance(disable.FieldType, All, null,
            new object[] { true, null, "Compatibility.DisableSignboardPatch" }, null);
        void ValidateCheckpoint(object snapshot) => bridge.GetMethod("ValidateCheckpoint", All).Invoke(null, new[] { snapshot });
        void CheckRejected(object snapshot)
        {
            try { ValidateCheckpoint(snapshot); }
            catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException) { return; }
            throw new Exception("Incompatible signboard checkpoint must be rejected before restore.");
        }
        try
        {
            disable.SetValue(null, off);
            CheckInactive();
            if (probed.GetValue(null) != null) throw new Exception("The manual switch must prevent an initial probe.");
            ValidateCheckpoint(null);
            disable.SetValue(null, null);
            var owner = Data("PlayerStore");
            game.GetType("PlayerStore").GetField("runID", All).SetValue(owner, "signboard-fixture");
            var grid = Data("GameGridInventory");
            Set(storage, "Inventory", grid);
            Set(manager, "owner", owner);
            Set(manager, "run", "signboard-fixture");
            Set(manager, "busy", false);
            Set(manager, "fault", false);
            Set(manager, "initialized", true);
            Set(manager, "dragged", null);
            Set(manager, "heightOffset", -42);
            Set(manager, "expanded", true);
            Set(manager, "snapshotDirty", false);
            Set(manager, "refreshAt", 0f);
            var records = (IDictionary)manager.GetField("records", All).GetValue(null);
            var unavailable = (IDictionary)manager.GetField("unavailable", All).GetValue(null);
            var unresolved = (IDictionary)manager.GetField("unresolved", All).GetValue(null);
            if (records.Count != 0 || unavailable.Count != 0 || unresolved.Count != 0)
                throw new Exception("Isolated signboard fixture unexpectedly has live records.");
            var record = Activator.CreateInstance(placement);
            placement.GetField("uid").SetValue(record, 101);
            placement.GetField("id").SetValue(record, "sign_water");
            placement.GetField("x").SetValue(record, 3);
            placement.GetField("brightness").SetValue(record, 2);
            records.Add(101, record);
            unavailable.Add(202, null);
            var snapshot = bridge.GetMethod("Capture", All).Invoke(null, new[] { owner });
            bool CaptureReady() => (bool)bridge.GetMethod("CaptureReady", All).Invoke(null, new[] { owner });
            if (!CaptureReady()) throw new Exception("Ready signboard fixture must allow capture.");
            if (!ReferenceEquals(bridge.GetMethod("Root", All).Invoke(null, null), grid))
                throw new Exception("Detached signboard inventory was not supplied as a root.");
            for (int pass = 0; pass < 3; pass++)
            {
                records.Clear();
                records.Add(303, Activator.CreateInstance(placement));
                unavailable.Clear();
                unresolved[404] = null;
                placement.GetField("x").SetValue(record, 17);
                placement.GetField("brightness").SetValue(record, 0);
                bridge.GetMethod("Validate", All).Invoke(snapshot, null);
                bridge.GetMethod("RestoreRecords", All).Invoke(snapshot, null);
                if (records.Count != 1 || !ReferenceEquals(records[101], record)
                    || (int)placement.GetField("x").GetValue(record) != 3
                    || (int)placement.GetField("brightness").GetValue(record) != 2
                    || unavailable.Count != 1 || !unavailable.Contains(202) || unresolved.Count != 0)
                    throw new Exception("Signboard membership/placement/brightness roundtrip failed.");
            }
            foreach (string field in new[] { "busy", "fault" })
            {
                manager.GetField(field, All).SetValue(null, true);
                if (CaptureReady()) throw new Exception("Busy/faulted signboards must defer capture without consuming its boundary.");
                bool rejected = false;
                try { bridge.GetMethod("Validate", All).Invoke(snapshot, null); }
                catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException) { rejected = true; }
                manager.GetField(field, All).SetValue(null, false);
                if (!rejected) throw new Exception("Signboard preflight failed to reject " + field);
            }
            manager.GetField("initialized", All).SetValue(null, false);
            if (CaptureReady()) throw new Exception("Uninitialized signboards must defer capture.");
            manager.GetField("initialized", All).SetValue(null, true);
            storage.GetField("Inventory", All).SetValue(null, null);
            if (CaptureReady()) throw new Exception("Missing hanging inventory must defer capture.");
            storage.GetField("Inventory", All).SetValue(null, grid);
            if (!CaptureReady()) throw new Exception("Capture must resume after signboard initialization.");
            var verified = (Guid[])bridge.GetField("VerifiedBuilds", All).GetValue(null);
            var mvid = external.ManifestModule.ModuleVersionId;
            int verifiedIndex = Array.IndexOf(verified, mvid);
            bool IsVerified() => (bool)bridge.GetMethod("IsVerified", All).Invoke(null, new[] { external });
            try
            {
                if (verifiedIndex >= 0)
                {
                    if (!IsVerified()) throw new Exception("A reviewed build should omit the advisory.");
                    verified[verifiedIndex] = Guid.Empty;
                }
                if (IsVerified() || !CaptureReady() || !ReferenceEquals(bridge.GetMethod("Root", All).Invoke(null, null), grid)
                    || bridge.GetMethod("Capture", All).Invoke(null, new[] { owner }) == null)
                    throw new Exception("An unverified build with a matching contract must keep the adapter.");
                ValidateCheckpoint(snapshot);
            }
            finally { if (verifiedIndex >= 0) verified[verifiedIndex] = mvid; }
            CheckRejected(null);
            disable.SetValue(null, off);
            CheckInactive();
            ValidateCheckpoint(null);
            CheckRejected(snapshot);
            disable.SetValue(null, null);
            ValidateCheckpoint(snapshot);
            CheckRejected(null);
            loadedAssembly.SetValue(fake, game);
            CheckInactive(checkNoticeTick: false); // The visible warning needs Unity's clock and UI.
            ValidateCheckpoint(null);
            CheckRejected(snapshot);
            loadedAssembly.SetValue(fake, external);
            ValidateCheckpoint(snapshot);
            var wires = external.GetType("PawnshopBillboards.ItemWires");
            if (wires != null) CheckSignboardWires(mod, game, grid, wires);
            enabled.SetValue(fake, false);
            CheckRejected(snapshot);
            records.Clear(); unavailable.Clear(); unresolved.Clear();
            Console.WriteLine("PASS actual Proper Signboards " + mvid + ": detached inventory and three metadata cycles, advisory-only unknown build, disabled/missing contract bypasses probe or skips adapter, restore preflight rejects mismatched checkpoints. No Unity UI or save serialization invoked.");
        }
        finally
        {
            disable.SetValue(null, previousConfig);
            foreach (var pair in saved) pair.Key.SetValue(null, pair.Value);
            mods.Remove(fake);
            cachedMods.SetValue(null, oldCache);
        }
    }

    private static void CheckSignboardWires(Assembly mod, Assembly game, object grid, Type wires)
    {
        object Data(Type type) => System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
        var itemType = game.GetType("GameItem", true);
        var tagType = game.GetType("TagState", true);
        var tagSystemType = game.GetType("TagSystem", true);
        var item = Data(game.GetType("GameItemElement", true));
        var system = Data(tagSystemType);
        var dict = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(typeof(string), tagType));
        tagSystemType.GetField("<dict>k__BackingField", All).SetValue(system, dict);
        itemType.GetProperty("state", All).SetValue(item, system);
        itemType.GetProperty("modifiedState", All).SetValue(item, system);
        var inventoryItems = grid.GetType().GetField("items", All);
        var items = (IList)Activator.CreateInstance(inventoryItems.FieldType);
        items.Add(item);
        inventoryItems.SetValue(grid, items);

        var getMode = wires.GetMethod("GetMode", All);
        var setMode = wires.GetMethod("SetMode", All);
        var modeType = getMode.ReturnType;
        void SetMode(string mode) => setMode.Invoke(null, new[] { item, Enum.Parse(modeType, mode) });
        string GetMode() => getMode.Invoke(null, new[] { item }).ToString();
        SetMode("Hide");
        const string key = "billboards.item.wires.v1";
        var initial = dict[key];

        var accessType = mod.GetType("ProbablyStolenTools.ManagedStateAccess", true);
        var graphType = mod.GetType("ProbablyStolenTools.StateGraph", true);
        var access = accessType.GetConstructor(All, null,
            new[] { typeof(Type), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(bool) }, null)
            .Invoke(new object[] { Assembly.Load("UnityEngine.CoreModule").GetType("UnityEngine.Object"),
                "Assembly-CSharp", true, true, true, true });
        mod.GetType("ProbablyStolenTools.SemanticTagBlock", true).GetMethod("Enable", All).Invoke(null, new[] { access });
        mod.GetType("ProbablyStolenTools.SemanticEntityBlocks", true).GetMethod("Enable", All).Invoke(null, new[] { access });
        var root = (IntPtr)mod.GetType("ProbablyStolenTools.ManagedObjects", true).GetMethod("Id", All)
            .Invoke(null, new[] { grid });
        accessType.GetMethod("AddRoot", All).Invoke(access, new object[] { root, Array.Empty<string>() });
        var graph = graphType.GetMethod("Capture", All).Invoke(null,
            new object[] { access, new[] { root }, 50000, 1000000, 64L * 1024 * 1024 });
        try
        {
            foreach (string mode in new[] { "Show", "FollowGlobal" })
            {
                SetMode(mode);
                if (GetMode() != mode) throw new Exception("Failed to mutate real signboard wire mode to " + mode);
                graphType.GetMethod("Restore", All).Invoke(graph, null);
                if (GetMode() != "Hide" || !ReferenceEquals(dict[key], initial))
                    throw new Exception("Hanging inventory rewind lost wire mode or tag identity.");
            }
        }
        finally { ((IDisposable)graph).Dispose(); }
        Console.WriteLine("PASS actual signboard wire modes: hanging inventory graph restores Hide after Show and FollowGlobal, retaining the original TagState.");
    }
}
