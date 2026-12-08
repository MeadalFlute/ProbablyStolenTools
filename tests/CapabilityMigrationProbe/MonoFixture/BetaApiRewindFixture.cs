using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;

public static partial class OfflineMonoFixture
{
    private static void CheckBetaApiRewind(Assembly mod, Assembly game, Assembly unity)
    {
        // Only the known 0.46D profile predates these APIs. Missing members on beta must fail.
        if (game.ManifestModule.ModuleVersionId == new Guid("911508a6-e0eb-4cc0-91e8-e14b16ea28d7"))
        {
            Console.WriteLine("SKIP beta parked stash and gun placement graph on 0.46D");
            return;
        }

        Type Game(string name) => game.GetType(name, true);
        Type Mod(string name) => mod.GetType("ProbablyStolenTools." + name, true);
        object Data(string name) => FormatterServices.GetUninitializedObject(Game(name));
        PropertyInfo Property(object target, string name)
        {
            var property = target.GetType().GetProperty(name, All)
                ?? throw new MissingMemberException(target.GetType().FullName, name);
            return property.DeclaringType.GetProperty(name, All);
        }
        void Set(object target, string name, object value) => Property(target, name).SetValue(target, value);
        object Get(object target, string name) => Property(target, name).GetValue(target);

        var emporium = Data("EmporiumEntry");
        const string backingName = "<stashHolderElement>k__BackingField";
        var backing = emporium.GetType().GetField(backingName, All)
            ?? throw new MissingFieldException(emporium.GetType().FullName, backingName);
        var fields = (FieldInfo[])Mod("SnapshotStaticLayouts").GetMethod("Fields", All)
            .Invoke(null, new object[] { emporium.GetType() });
        if (!fields.Any(field => field.Name == backingName && field.FieldType == backing.FieldType))
            throw new Exception("The loaded Mono snapshot table omits the parked stash holder.");
        Console.WriteLine("PASS beta Mono static layout: EmporiumEntry includes the parked stash backing field");

        var store = Data("PlayerStore");
        var found = Game("PlayerStore").GetField("dumpingGroundStashFound", All);
        found.SetValue(store, true);
        var holder = Data("GameGridInventory");
        Set(emporium, "stashHolderElement", holder);
        var stash = Data("GameItemElement");
        var gun = Data("GameItemElement");
        var attachment = Data("GameItemElement");
        var inventories = new[] { holder, Data("GameGridInventory"), Data("GameSlotInventory") };
        var contents = new[] { stash, gun, attachment };
        var items = Game("GameGridInventory").GetField("items", All);
        var currentItem = Game("GameSlotInventory").GetField("currentItem", All);
        var lists = new IList[inventories.Length - 1];
        for (int i = 0; i < contents.Length; i++)
        {
            Set(contents[i], "parentInventory", inventories[i]);
            if (i == lists.Length) break;
            lists[i] = (IList)Activator.CreateInstance(items.FieldType);
            lists[i].Add(contents[i]);
            items.SetValue(inventories[i], lists[i]);
            var window = Data("PixelWindow");
            Set(contents[i], "contentWindow", window);
            Set(window, "childElement", inventories[i + 1]);
        }
        currentItem.SetValue(inventories[2], attachment);
        Set(attachment, "unitCount", 1);
        var shape = Activator.CreateInstance(Game("GridShapeBuilder"), 3, 2, 1, 2, false, 1);
        Set(attachment, "modifiedShape", shape);

        // Build the game's own wrappers without calling their gameplay delegates.
        var placement = Game("GunModPlacements");
        placement.GetMethod("BindFully", All).Invoke(null, new[] { attachment });
        var hooks = new[] { "parentItemSpriteModifierForItemFunc", "parentItemShapeModifierForItemFunc",
            "mayInventoryAddItemFunc" }.Select(name => Property(attachment, name)).ToArray();
        Type Owner(Type type)
        {
            while (type?.DeclaringType != null) type = type.DeclaringType;
            return type;
        }
        var capturedHooks = hooks.Select(property => (Delegate)property.GetValue(attachment)).ToArray();
        if (capturedHooks.Any(hook => Owner(hook?.Target?.GetType()) != placement))
            throw new Exception("Expected native wrapper targets owned by GunModPlacements.");

        var accessType = Mod("ManagedStateAccess");
        var graphType = Mod("StateGraph");
        var identify = Mod("ManagedObjects").GetMethod("Id", All);
        IntPtr Id(object value) => (IntPtr)identify.Invoke(null, new[] { value });
        var access = accessType.GetConstructor(All, null,
            new[] { typeof(Type), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(bool) }, null)
            .Invoke(new object[] { unity.GetType("UnityEngine.Object"), "Assembly-CSharp", true, true, true, true });
        Mod("SemanticTagBlock").GetMethod("Enable", All).Invoke(null, new[] { access });
        Mod("SemanticEntityBlocks").GetMethod("Enable", All).Invoke(null, new[] { access });
        var roots = new[] { Id(store), Id(emporium) };
        var addRoot = accessType.GetMethod("AddRoot", All);
        addRoot.Invoke(access, new object[] { roots[0], new[] { found.Name } });
        addRoot.Invoke(access, new object[] { roots[1], Array.Empty<string>() });
        using var graph = (IDisposable)graphType.GetMethod("Capture", All)
            .Invoke(null, new object[] { access, roots, 10000, 100000, 32L * 1024 * 1024 });
        var ids = new HashSet<IntPtr>((IEnumerable<IntPtr>)graphType.GetProperty("Objects", All).GetValue(graph));
        if (!contents.Concat(inventories).All(value => ids.Contains(Id(value))))
            throw new Exception("An inventory or item was missed through the parked stash graph.");
        var describe = accessType.GetMethod("Describe", All);
        foreach (var hook in capturedHooks)
        {
            var target = Id(hook.Target);
            if (!ids.Contains(target) || ((ICollection)describe.Invoke(access, new object[] { target })).Count != 0)
                throw new Exception("Protected native hook target was not retained with zero snapshot slots.");
        }

        found.SetValue(store, false);
        Set(emporium, "stashHolderElement", null);
        foreach (var list in lists) list.Clear();
        currentItem.SetValue(inventories[2], null);
        foreach (var item in contents) Set(item, "parentInventory", null);
        Set(attachment, "unitCount", 9);
        Set(shape, "minX", 12);
        foreach (var hook in hooks) hook.SetValue(attachment, null);
        graphType.GetMethod("Restore", All).Invoke(graph, null);

        if (!(bool)found.GetValue(store) || !ReferenceEquals(backing.GetValue(emporium), holder)
            || (int)Get(attachment, "unitCount") != 1 || !ReferenceEquals(Get(attachment, "modifiedShape"), shape)
            || (int)Get(shape, "minX") != 3 || !ReferenceEquals(currentItem.GetValue(inventories[2]), attachment)
            || !contents.Select((item, i) => ReferenceEquals(Get(item, "parentInventory"), inventories[i])).All(match => match)
            || !lists.Select((list, i) => ReferenceEquals(items.GetValue(inventories[i]), list)
                && list.Count == 1 && ReferenceEquals(list[0], contents[i])).All(match => match)
            || !hooks.Select((hook, i) => ReferenceEquals(hook.GetValue(attachment), capturedHooks[i])).All(match => match))
            throw new Exception("Snapshot failed to restore parked stash contents, attachment state, or native hook identities.");
        Console.WriteLine("PASS beta Mono graph: parked stash, attachment state and original delegates restored; protected targets kept with zero slots");
    }
}
