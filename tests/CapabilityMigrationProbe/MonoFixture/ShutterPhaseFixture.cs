using System;
using System.Collections.Generic;
using System.Linq;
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
        bool IsRewindPhase(object value) => (bool)phaseLock.GetMethod("IsRewindPhase", All).Invoke(null, new[] { value });
        var cash = playerType.GetField("playerCash", All);

        object Capture(string name, int count, int capturedCash)
        {
            state.SetValue(store, Enum.Parse(state.FieldType, name));
            shutterLock.SetValue(store, count);
            cash.SetValue(store, capturedCash);
            var access = accessType.GetConstructor(All, null,
                new[] { typeof(Type), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(bool) }, null)
                .Invoke(new object[] { unity.GetType("UnityEngine.Object"), "Assembly-CSharp", true, true, true, false });
            accessType.GetMethod("AddRoot", All).Invoke(access, new object[] { root, Array.Empty<string>() });
            return graphType.GetMethod("Capture", All)
                .Invoke(null, new object[] { access, new[] { root }, 1000, 10000, 1048576L });
        }

        using var open = (IDisposable)Capture("OPEN", 0, 130);
        var openLock = SettledCount(true);
        using var closed = (IDisposable)Capture("CLOSED", 1, 150);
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
        using var loadedClosed = (IDisposable)Capture("CLOSED", 0, 160);
        var loadedClosedLock = SettledCount(true);
        using var morning = (IDisposable)Capture("MORNING", 0, 100);
        var morningLock = SettledCount(true);
        Restore(loadedClosed, loadedClosedLock, "CLOSED", 0, 0);
        Restore(closed, closedLock, "CLOSED", 0, 1);
        Restore(morning, morningLock, "MORNING", 1, 0);

        if (game.GetType("AutosaveHelper")?.GetMethod("BeginManualSave", All) != null)
        {
            FieldInfo Field(string name) => playerType.GetField(name, All)
                ?? throw new MissingFieldException(playerType.FullName, name);
            var poster = Field("storePosterId");
            var decoration = Field("storeDecorationActive");
            var decorations = new List<string> { "door=old" };
            poster.SetValue(store, "poster_old");
            decoration.SetValue(store, decorations);
            using var beforeSave = (IDisposable)Capture("MORNING", 0, 100);
            poster.SetValue(store, "poster_new");
            decorations[0] = "door=new";
            var nativeSaveValues = new (string Field, object Value)[]
            {
                ("autosaveInProgress", true), ("loadingSave", true),
                ("loadedEarlierDay", true), ("lastSaveWritten", true), ("savedByAutosave", true),
                ("frontInvJSON", "new front serialization"),
                ("storePosterItemInvJSON", "new poster serialization"),
            };
            foreach (var (name, value) in nativeSaveValues) Field(name).SetValue(store, value);
            graphType.GetMethod("Restore", All).Invoke(beforeSave, null);
            if (!Equals(poster.GetValue(store), "poster_old")
                || !ReferenceEquals(decoration.GetValue(store), decorations)
                || !decorations.SequenceEqual(new[] { "door=old" }))
                throw new Exception("The rewind did not restore the poster and decoration model.");
            foreach (var (name, value) in nativeSaveValues)
                if (!Equals(Field(name).GetValue(store), value))
                    throw new Exception("The rewind overwrote native save state: " + name);
            Console.WriteLine("PASS actual game Mono: poster and decoration data rewind, native save flags and caches stay live.");
        }

        // The retained targets are applied directly from MORNING, with no native opening callback.
        foreach (var later in new[] { (open, openLock, "OPEN", 0, 130), (closed, closedLock, "CLOSED", 1, 150) })
        {
            if (!IsRewindPhase(state.GetValue(store)) || !IsRewindPhase(Enum.Parse(state.FieldType, later.Item3))
                || SettledCount(true) != 0)
                throw new Exception("The restore gate refused a stable morning and a retained later shop phase.");
            Restore(later.Item1, later.Item2, later.Item3, 0, later.Item4);
            if ((int)cash.GetValue(store) != later.Item5)
                throw new Exception("Direct forward rewind did not restore the target business state.");
            Restore(morning, morningLock, "MORNING", later.Item4, 0);
        }
        shutterLock.SetValue(store, 1);
        if (SettledCount(true).HasValue) throw new Exception("A morning shutter animation lock became restorable.");
        foreach (object phase in Enum.GetValues(state.FieldType))
        {
            string name = phase.ToString();
            if (IsRewindPhase(phase) != (name == "OPEN" || name == "CLOSED" || name == "MORNING"))
                throw new Exception("Unexpected rewind eligibility for " + phase);
        }
        if (IsRewindPhase(Enum.ToObject(state.FieldType, -1)))
            throw new Exception("Unknown shop phase became restorable.");

        state.SetValue(store, Enum.Parse(state.FieldType, "OPEN"));
        shutterLock.SetValue(store, 1);
        if (SettledCount(true).HasValue) throw new Exception("An active opening lock became restorable.");
        Restore(open, null, "OPEN", 1, 1);
        state.SetValue(store, Enum.Parse(state.FieldType, "CLOSED"));
        if (SettledCount(false).HasValue) throw new Exception("A mid-transition closing lock became restorable.");
        shutterLock.SetValue(store, 2);
        if (SettledCount(true).HasValue) throw new Exception("A stacked closing lock became restorable.");
        Console.WriteLine("PASS actual game Mono: retained OPEN and CLOSED restore directly from MORNING, with business state and stable shutter locks; transient locks and unknown phases remain excluded.");

        // F9 and closed / cross-phase F6 share the production endpoint and boundary checks.
        var endpoint = mod.GetType("ProbablyStolenTools.ShopPhaseVisual", true).GetMethod("AtEndpoint", All);
        var boundary = phaseLock.GetMethod("Boundary", All);
        void CheckBoundary(string phase, int count, bool closedFlag, float door, float barrier, string expected)
        {
            state.SetValue(store, Enum.Parse(state.FieldType, phase));
            shutterLock.SetValue(store, count);
            bool settled = (bool)endpoint.Invoke(null, new object[] { phase == "CLOSED", closedFlag, door, barrier });
            string actual = boundary.Invoke(null, new object[] { store, settled }).ToString();
            if (actual != expected || (SettledCount(settled) != (expected == "Ready" ? (int?)count : null))
                || Count() != count)
                throw new Exception($"Unexpected shutter boundary for {phase}, lock {count}: {actual}, expected {expected}.");
        }
        CheckBoundary("CLOSED", 0, true, 0f, 0f, "Ready"); // Loaded closed save
        CheckBoundary("CLOSED", 1, true, 0f, 0f, "Ready"); // Native close lock
        CheckBoundary("CLOSED", 1, false, 0f, 0f, "InMotion"); // At the wrong endpoint
        CheckBoundary("CLOSED", 1, true, 0.01f, 0f, "InMotion"); // Door in motion
        CheckBoundary("CLOSED", 1, true, 0f, 0.01f, "InMotion"); // Barrier in motion
        CheckBoundary("CLOSED", 2, true, 0f, 0.01f, "InMotion"); // Close still finishing
        CheckBoundary("CLOSED", 2, true, 0f, 0f, "AbnormalLock");
        CheckBoundary("CLOSED", -1, true, 0f, 0f, "AbnormalLock");
        CheckBoundary("MORNING", 0, true, 0f, 0f, "Ready");
        CheckBoundary("OPEN", 1, false, 0f, 0f, "TemporaryLock");
        Console.WriteLine("PASS actual game Mono shutter boundary: stable closed locks 0/1, mismatched endpoints, moving door/barrier and abnormal counts remain distinct; no lock mutation.");
    }
}
