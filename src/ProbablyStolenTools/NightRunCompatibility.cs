#if MONO
using System;
using System.Runtime.CompilerServices;
#endif

namespace ProbablyStolenTools
{
    // Shared with other panels as source; uses the game's public location API and the host's EventLog.
    internal static class NightRunCompatibility
    {
#if MONO
        private static bool _apiBroken;
#endif

        internal static bool IsAway
        {
            get
            {
#if MONO
                if (_apiBroken) return false;
                try
                {
                    return ReadLocationId() == "nightrun.run";
                }
                catch (Exception e)
                {
                    _apiBroken = true;
                    try
                    {
                        EventLog.Write("[Compatibility] The Long Night location API failed; night-run hiding is disabled for this session ("
                            + e.GetType().Name + ": " + e.Message + ").");
                    }
                    catch { /* Logging must not break the panel or hotkeys either. */ }
                    return false;
                }
#else
                return false;
#endif
            }
        }

#if MONO
        // Keep resolution of the optional game method inside the guarded call, even if its token cannot be resolved.
        // The location stays current through the result screen and the return confirmation.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ReadLocationId() => ModHelper.GetCurrentAfterhourLocationId();
#endif
    }
}
