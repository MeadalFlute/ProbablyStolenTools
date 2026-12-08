using System;

namespace ProbablyStolenTools
{
    internal enum ShutterBoundary { Ready, InMotion, TemporaryLock, AbnormalLock }

    internal static class CheckpointShutterLock
    {
        internal static ShutterBoundary Boundary(PlayerStore store, bool atEndpoint)
        {
            int count = store.lockShutterButtonFlag;
            if (count < 0 || (atEndpoint && store.storeState == PlayerStore.StoreState.CLOSED && count > 1))
                return ShutterBoundary.AbnormalLock;
            if (!atEndpoint) return ShutterBoundary.InMotion;
            return IsPhaseCount(store.storeState, count) ? ShutterBoundary.Ready : ShutterBoundary.TemporaryLock;
        }

        internal static int? SettledCount(PlayerStore store, bool settled)
            => Boundary(store, settled) == ShutterBoundary.Ready ? store.lockShutterButtonFlag : (int?)null;

        // A native close contributes one lock that lasts until morning. A closed
        // save loaded from disk can have zero because the field is not serialized.
        private static bool IsPhaseCount(PlayerStore.StoreState state, int count)
            => IsRewindPhase(state) && (count == 0 || state == PlayerStore.StoreState.CLOSED && count == 1);

        internal static bool IsRewindPhase(PlayerStore.StoreState state) => state is
            PlayerStore.StoreState.CLOSED or PlayerStore.StoreState.OPEN or PlayerStore.StoreState.MORNING;

        internal static void Restore(PlayerStore store, int count)
        {
            if (!IsPhaseCount(store.storeState, count))
                throw new InvalidOperationException("Checkpoint shutter lock does not match the restored shop phase.");
            store.lockShutterButtonFlag = count;
        }
    }
}
