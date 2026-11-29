using System;

namespace ProbablyStolenTools
{
    internal static class CheckpointShutterLock
    {
        internal static int? SettledCount(PlayerStore store, bool settled)
        {
            if (!settled) return null;
            int count = store.lockShutterButtonFlag;
            return IsPhaseCount(store.storeState, count) ? count : (int?)null;
        }

        // A native close contributes one lock that lasts until morning. A closed
        // save loaded from disk can have zero because the field is not serialized.
        private static bool IsPhaseCount(PlayerStore.StoreState state, int count) => state switch
        {
            PlayerStore.StoreState.CLOSED => count == 0 || count == 1,
            PlayerStore.StoreState.OPEN or PlayerStore.StoreState.MORNING => count == 0,
            _ => false,
        };

        internal static void Restore(PlayerStore store, int count)
        {
            if (!IsPhaseCount(store.storeState, count))
                throw new InvalidOperationException("Checkpoint shutter lock does not match the restored shop phase.");
            store.lockShutterButtonFlag = count;
        }
    }
}
