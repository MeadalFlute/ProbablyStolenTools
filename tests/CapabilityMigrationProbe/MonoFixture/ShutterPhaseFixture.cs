using System;
using System.Reflection;
using System.Runtime.Serialization;

public static partial class OfflineMonoFixture
{
    private static void CheckShutterPhaseRewind(Assembly mod, Assembly game, Assembly unity)
    {
        var playerType = game.GetType("PlayerStore", true);
        var store = FormatterServices.GetUninitializedObject(playerType);
        var state = playerType.GetField("storeState", All);
        var shutterLock = playerType.GetField("lockShutterButtonFlag", All);
        var accessType = mod.GetType("ProbablyStolenTools.ManagedStateAccess", true);
        var graphType = mod.GetType("ProbablyStolenTools.StateGraph", true);
        var phaseLock = mod.GetType("ProbablyStolenTools.CheckpointShutterLock");
        var root = (IntPtr)mod.GetType("ProbablyStolenTools.ManagedObjects", true)
            .GetMethod("Id", All).Invoke(null, new[] { store });

        int Count() => (int)shutterLock.GetValue(store);
        int? SettledCount(bool settled) => (int?)phaseLock?.GetMethod("SettledCount", All)
            .Invoke(null, new object[] { store, settled });

        object Capture(string name, int count)
        {
            state.SetValue(store, Enum.Parse(state.FieldType, name));
            shutterLock.SetValue(store, count);
            var access = accessType.GetConstructor(All, null,
                new[] { typeof(Type), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(bool) }, null)
                .Invoke(new object[] { unity.GetType("UnityEngine.Object"), "Assembly-CSharp", true, true, true, false });
            accessType.GetMethod("AddRoot", All).Invoke(access, new object[] { root, Array.Empty<string>() });
            return graphType.GetMethod("Capture", All)
                .Invoke(null, new object[] { access, new[] { root }, 1000, 10000, 1048576L });
        }

        var open = Capture("OPEN", 0);
        var openLock = SettledCount(true);
        var closed = Capture("CLOSED", 1);
        var closedLock = SettledCount(true);

        void Restore(object graph, int? capturedLock, string expectedState, int liveCount, int expectedCount)
        {
            graphType.GetMethod("Restore", All).Invoke(graph, null);
            if (state.GetValue(store).ToString() != expectedState || Count() != liveCount)
                throw new Exception("The business graph must restore the shop phase without touching transient locks.");
            if (capturedLock.HasValue)
                phaseLock.GetMethod("Restore", All).Invoke(null, new object[] { store, capturedLock.Value });
            if (Count() != expectedCount)
                throw new Exception("Phase rewind left the shutter lock at " + Count() + " in " + expectedState
                    + "; expected " + expectedCount + ".");
        }

        Restore(open, openLock, "OPEN", 1, 0);
        Restore(closed, closedLock, "CLOSED", 0, 1);
        var loadedClosed = Capture("CLOSED", 0);
        var loadedClosedLock = SettledCount(true);
        var morning = Capture("MORNING", 0);
        var morningLock = SettledCount(true);
        Restore(loadedClosed, loadedClosedLock, "CLOSED", 0, 0);
        Restore(closed, closedLock, "CLOSED", 0, 1);
        Restore(morning, morningLock, "MORNING", 1, 0);

        state.SetValue(store, Enum.Parse(state.FieldType, "OPEN"));
        shutterLock.SetValue(store, 1);
        if (SettledCount(true).HasValue) throw new Exception("An active opening lock became restorable.");
        Restore(open, null, "OPEN", 1, 1);
        state.SetValue(store, Enum.Parse(state.FieldType, "CLOSED"));
        if (SettledCount(false).HasValue) throw new Exception("A mid-transition closing lock became restorable.");
        shutterLock.SetValue(store, 2);
        if (SettledCount(true).HasValue) throw new Exception("A stacked closing lock became restorable.");
        Console.WriteLine("PASS actual game Mono: shutter phase rewind restores stable locks and preserves transient locks.");
    }
}
