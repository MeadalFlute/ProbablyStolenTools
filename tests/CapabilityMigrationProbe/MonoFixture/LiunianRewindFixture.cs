using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;

public static partial class OfflineMonoFixture
{
    private static void CheckLiunianRewind(Assembly mod, Assembly game, Assembly unity)
    {
        string path = Environment.GetEnvironmentVariable("PSTOOLS_TEST_FORMAL_BREWING_DLL");
        if (string.IsNullOrEmpty(path)) return;
        var brewing = Assembly.LoadFrom(path);
        var liunian = brewing.GetType("BrewingExpansion.Formal.LiunianInventory", true);
        var backpack = brewing.GetType("BrewingExpansion.Formal.BackpackGrid", true);
        var grid = game.GetType("GameGridInventory", true);
        var item = game.GetType("GameItem", true);
        var shape = game.GetType("GridShapeBuilder", true);
        object Data(Type type) => FormatterServices.GetUninitializedObject(type);
        object Game(string name) => Data(game.GetType(name, true));
        void Set(object target, string name, object value)
        {
            var property = target.GetType().GetProperty(name, All);
            property.DeclaringType.GetProperty(name, All).SetValue(target, value);
        }
        void SetList(object target, string name, params object[] entries)
        {
            var field = target.GetType().GetField(name, All);
            var list = (IList)Activator.CreateInstance(field.FieldType);
            foreach (object entry in entries) list.Add(entry);
            field.SetValue(target, list);
        }
        object Shape(int x, int y, int w, int h, bool flipped = false, int rotation = 0)
        {
            var result = Activator.CreateInstance(shape, x, y, w, h, flipped, rotation);
            var bytes = (byte[])shape.GetField("data", All).GetValue(result);
            for (int i = 0; i < bytes.Length; i++) bytes[i] = 1;
            return result;
        }

        var cabinet = Game("GameItemElement");
        var window = Game("PixelWindow");
        var row = Game("MachineryPanelRow");
        var wine = Data(liunian);
        var modules = Data(liunian);
        var other = Data(backpack);
        var bottle = Game("GameItemElement");
        var insert = Game("GameItemElement");
        var newBottle = Game("GameItemElement");
        var bottleShape = Shape(3, 7, 1, 2, true, 1);
        var wineShape = Shape(0, 0, 20, 20);
        var dirty = liunian.GetField("dirty", All);
        var owner = liunian.GetField("owner", All);
        var boundStore = liunian.GetField("store", All);
        var storeAfterCapture = Game("PlayerStore");
        var items = grid.GetField("items", All);
        IList NewItems(params object[] entries)
        {
            var list = (IList)Activator.CreateInstance(items.FieldType);
            foreach (object entry in entries) list.Add(entry);
            return list;
        }
        var wineItems = NewItems(bottle);
        var moduleItems = NewItems(insert);
        var otherItems = NewItems();
        items.SetValue(wine, wineItems);
        items.SetValue(modules, moduleItems);
        items.SetValue(other, otherItems);
        object Panel(object inventory)
        {
            var panel = Game("MachineryPanel");
            var stack = Game("MachineryStack");
            var intake = Game("MachineryIntake");
            Set(intake, "content", inventory);
            SetList(stack, "children", intake);
            Set(panel, "content", stack);
            return panel;
        }
        Set(cabinet, "contentWindow", window);
        Set(window, "childElement", row);
        SetList(row, "panels", Panel(wine), Panel(modules), Panel(other));
        Set(wine, "inventoryShape", wineShape);
        Set(modules, "inventoryShape", Shape(0, 0, 6, 20));
        Set(bottle, "modifiedShape", bottleShape);
        Set(insert, "modifiedShape", Shape(1, 2, 2, 1));
        Set(newBottle, "modifiedShape", Shape(9, 1, 1, 1));
        Set(bottle, "parentInventory", wine);
        Set(insert, "parentInventory", modules);
        owner.SetValue(wine, cabinet);

        var accessType = mod.GetType("ProbablyStolenTools.ManagedStateAccess", true);
        var graphType = mod.GetType("ProbablyStolenTools.StateGraph", true);
        var identify = mod.GetType("ProbablyStolenTools.ManagedObjects", true).GetMethod("Id", All);
        IntPtr Id(object value) => (IntPtr)identify.Invoke(null, new[] { value });
        var access = accessType.GetConstructor(All, null,
            new[] { typeof(Type), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(bool) }, null)
            .Invoke(new object[] { unity.GetType("UnityEngine.Object"), "Assembly-CSharp", true, true, true, true });
        mod.GetType("ProbablyStolenTools.SemanticTagBlock", true).GetMethod("Enable", All).Invoke(null, new[] { access });
        mod.GetType("ProbablyStolenTools.SemanticEntityBlocks", true).GetMethod("Enable", All).Invoke(null, new[] { access });
        var root = Id(cabinet);
        accessType.GetMethod("AddRoot", All).Invoke(access, new object[] { root, Array.Empty<string>() });
        using var graph = (IDisposable)graphType.GetMethod("Capture", All)
            .Invoke(null, new object[] { access, new[] { root }, 10000, 100000, 32L * 1024 * 1024 });
        var captured = (IEnumerable<IntPtr>)graphType.GetProperty("Objects", All).GetValue(graph);
        if (!captured.Contains(Id(bottle)) || !captured.Contains(Id(insert)) || captured.Contains(Id(otherItems)))
            throw new Exception("Liunian contents were omitted from the rewind graph, or an unrelated Brewing subtype was traversed.");

        for (int pass = 0; pass < 3; pass++)
        {
            wineItems.Clear();
            wineItems.Add(newBottle);
            moduleItems.Add(bottle);
            Set(bottle, "parentInventory", modules);
            Set(bottleShape, "minX", 11);
            Set(bottleShape, "minY", 5);
            Set(bottleShape, "flipped", false);
            Set(bottleShape, "orientation", 0);
            ((byte[])shape.GetField("data", All).GetValue(bottleShape))[0] = 0;
            Set(wine, "inventoryShape", Shape(0, 0, 6, 6));
            dirty.SetValue(wine, true);
            owner.SetValue(wine, newBottle);
            boundStore.SetValue(wine, storeAfterCapture);
            graphType.GetMethod("Restore", All).Invoke(graph, null);
            if (!ReferenceEquals(items.GetValue(wine), wineItems) || wineItems.Count != 1
                || !ReferenceEquals(wineItems[0], bottle) || moduleItems.Count != 1
                || !ReferenceEquals(moduleItems[0], insert) || !ReferenceEquals(items.GetValue(modules), moduleItems)
                || !ReferenceEquals(item.GetProperty("parentInventory").GetValue(bottle), wine)
                || !ReferenceEquals(grid.GetProperty("inventoryShape").GetValue(wine), wineShape)
                || !ReferenceEquals(item.GetProperty("modifiedShape").GetValue(bottle), bottleShape)
                || (int)shape.GetProperty("minX").GetValue(bottleShape) != 3
                || (int)shape.GetProperty("minY").GetValue(bottleShape) != 7
                || (int)shape.GetProperty("orientation").GetValue(bottleShape) != 1
                || !(bool)shape.GetProperty("flipped").GetValue(bottleShape)
                || ((byte[])shape.GetField("data", All).GetValue(bottleShape))[0] != 1
                || !(bool)dirty.GetValue(wine) || !ReferenceEquals(owner.GetValue(wine), newBottle)
                || !ReferenceEquals(boundStore.GetValue(wine), storeAfterCapture))
                throw new Exception("Liunian rewind did not restore native membership/geometry, or changed private mod fields.");
        }
        Console.WriteLine("PASS actual Brewing Expansion Liunian: three restores of both nested native inventories, membership, owner links and rotated/flipped item occupancy; mod-private fields and unrelated BackpackGrid remain untouched.");
    }
}
