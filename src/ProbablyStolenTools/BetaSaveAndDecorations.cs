using System;
using UnityEngine;

namespace ProbablyStolenTools
{
    internal static class BetaSaveAndDecorations
    {
        internal const string SaveAction = "save_game";
        internal static bool Available { get; private set; }
#if MONO
        private static readonly Version FirstNativeSaveVersion = new Version(1, 0, 2);
        private static bool _checkSaveAction;
        private static Func<bool> _saving;
        private static Action _refreshDecorations;
        private static bool _saveKeyReadFailed;
        private static bool _skipPosterRefresh;
#endif

        internal static void Initialize(string version)
        {
#if MONO
            Available = version == "1.0.2.2";
            _checkSaveAction = Version.TryParse(version, out var game) && game >= FirstNativeSaveVersion;
            _skipPosterRefresh = false;
            // Use the official scoped API for optional newer APIs so we can
            // compile from the current public Steam branch as well as Beta.
            _saving = Available ? Bind(
                () => ModReflect.StaticMethod<Func<bool>>("AutosaveHelper", "get_IsSaveUnderWay"), "save status") : null;
            _refreshDecorations = Available ? Bind(
                () => ModReflect.StaticMethod<Action>("StoreDecorationHelper", "RefreshScene"), "decoration refresh") : null;
#endif
        }

        internal static bool TryGetSaveKey(out KeyCode key)
        {
            key = KeyCode.None;
#if MONO
            if (!_checkSaveAction) return true;
            if (_saveKeyReadFailed) return false;
            try
            {
                // Reserve the actual key on newer builds that still expose the
                // save action, even if the optional rewind integrations are disabled.
                key = KeyBindHelper.Get(SaveAction);
            }
            catch (Exception e)
            {
                // Native EnsureLoaded sets its loaded flag before reading settings.
                // A retry could return a default from partially loaded bindings.
                _saveKeyReadFailed = true;
                Warn("save key (QuickSL hotkeys paused for this session)", e);
                return false;
            }
#endif
            return true;
        }

        internal static bool Saving =>
#if MONO
            _saving?.Invoke() == true;
#else
            false;
#endif

        internal static void RefreshViews()
        {
#if MONO
            if (!Available) return;
            try { _refreshDecorations?.Invoke(); }
            catch (Exception e) { _refreshDecorations = null; Warn("decoration refresh", e); }
            if (_skipPosterRefresh) return;
            try
            {
                var poster = StorePoster.Instance;
                if (poster != null) ModReflect.Call(poster, "RefreshSprite");
            }
            catch (Exception e) { _skipPosterRefresh = true; Warn("poster refresh", e); }
#endif
        }

#if MONO
        private static T Bind<T>(Func<T> bind, string feature) where T : class
        {
            try { return bind(); }
            catch (Exception e) { Warn(feature, e); return null; }
        }

        private static void Warn(string feature, Exception e)
            => Plugin.LogSource?.LogWarning($"[Native save] {feature} unavailable: {e.Message}");
#endif
    }
}
