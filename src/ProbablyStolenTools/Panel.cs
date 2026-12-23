using System;
using System.Collections.Generic;
#if !MONO
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.Injection;
#endif
#if MONO
using TMPro;
#else
using Il2CppTMPro;
#endif
using UnityEngine;
using UnityEngine.UI;

namespace ProbablyStolenTools
{
    internal static class PanelNotice
    {
        internal static string Message;
        internal static float Until;
        internal static bool Warning;
        internal static void Show(string message, bool warning = false)
        {
            Message = message;
            Warning = warning;
            // 多行提示需要更长的阅读时间。
            int lines = 1;
            for (int i = 0; i < message.Length; i++) if (message[i] == '\n') lines++;
            Until = Time.unscaledTime + (warning ? 5f : 2.2f) + (lines - 1) * 1.1f + message.Length / 80f;
        }
    }

    public class CheckpointPanel : MonoBehaviour
    {
        private GameObject _canvasGo, _panelGo, _body, _toast, _settingsGo;
        private CustomUIManager _manager;
        private CustomUIWindow _window;
        private const string WindowId = "ProbablyStolenTools.checkpoints";
        private readonly List<Il2CppSystem.Object> _callbacks = new();
        private RectTransform _nativeHeader, _nativeContent, _settingsViewport, _settingsContent;
        private LayoutGroup _frameLayout;
        private Vector2 _lastWindowPosition;
        private float _retryAt;
        private RectTransform _settingsButton, _foldButton, _headerControls;
        private bool _settingsOpen;
        private bool _toolboxOpen, _toolboxMounted, _hadToolbox;
        private GameObject _tabs, _toolboxGo;
        private static bool _openToolboxRequested;
        internal static void OpenToolbox() { OpenOptions(); _openToolboxRequested = true; }
        private enum SettingGroup { Rewind, Diagnostics, Compatibility }
        private readonly List<(RectTransform Rect, Toggle Toggle, ConfigEntry<bool> Config, string Keywords, SettingGroup Group)> _settings = new();
        private GameObject _settingsSearchBar;
        private TMP_InputField _settingsSearch;
        private string _settingsQuery = "";
        private TextMeshProUGUI _actionsHeading, _diagnosticsHeading, _noSettings;
#if MONO
        private TextMeshProUGUI _compatibilityHeading, _signboardHelp;
#endif
        private static bool SearchFocused;
        private readonly List<(RectTransform Rect, TextMeshProUGUI Label, CustomUIElement Element,
            Plugin.HotkeyBinding Binding)> _keyRows = new();
        private TextMeshProUGUI _optionsHeading, _keysHeading, _storageUsage;
        private readonly CheckpointUsageText _storageText = new();
        private string _localeCode;
        private TMP_FontAsset _noticeDefaultFont;
        private RectTransform _resetKeys, _openLog;
        private readonly List<RectTransform> _saveActions = new();
        private ScrollRect _settingsScroll;
        private Plugin.HotkeyBinding _captureTarget;
        private int _captureStartedFrame;
        private static readonly KeyCode[] AllKeys = (KeyCode[])Enum.GetValues(typeof(KeyCode));

        /// <summary>正在等待玩家按新键：此时所有 mod 热键都必须让路。</summary>
        internal static bool CapturingKey { get; private set; }
        private static int _captureEndedFrame = -1;
        internal static bool SuppressHotkeys => CapturingKey || SearchFocused || Time.frameCount == _captureEndedFrame;
        private RectTransform _canvasRect, _panelRect, _viewport, _content;
        private RawImage _resize;
        private TextMeshProUGUI _title, _hint, _fold, _empty, _toastText;
        private CanvasGroup _toastAlpha;
        private ScrollRect _scroll;
        private readonly List<Row> _rows = new();
        private readonly List<TextMeshProUGUI> _text = new();
        private readonly NodeDoubleClick _click = new();
        private readonly List<TextMeshProUGUI> _columns = new();
        private PanelBounds _bounds;
        private bool _built, _visible = true, _folded, _dragging, _resizing;
        private static bool _openOptionsRequested;
        private bool _menuAccess;

        internal static void OpenOptions()
        {
            OverlayBootstrap.Ensure();
            _openOptionsRequested = true;
        }
        private Vector2 _pointerStart;
        private PanelBounds _gestureStart;
        private int _revision = -1, _fileCount = -1, _fileRevision = -1, _day = -1;
        private int _pickerRevision = -1;
        private bool _abandonedExpanded;
        private static readonly object AbandonedHeader = new();
        private long _activeId = -1;
        private long _closedId = -1;
        private bool _closedUsable;
        private float _screenW, _screenH;
        private int _shown;
        private const float BodyTop = 44f, RowH = 28f;

        private sealed class Row
        {
            internal GameObject Go;
            internal Graphic Bg;
            internal Color IdleColor;
            internal Button Button;
            internal CustomUIElement Element;
            internal TextMeshProUGUI Time, Label, Cash, State;
            internal object Node;
        }

#if !MONO
        public CheckpointPanel(IntPtr ptr) : base(ptr) { }
        public CheckpointPanel() : base(ClassInjector.DerivedConstructorPointer<CheckpointPanel>())
        { ClassInjector.DerivedConstructorBody(this); }
#endif

        private void Start()
        {
            try { BuildNotice(); }
            catch (Exception e) { Plugin.LogSource.LogWarning("[Panel] build failed: " + e); }
        }

#if MONO
        private void OnDestroy()
        {
            try { if (_built) EndGesture(); ReleaseWindow(); }
            finally
            {
                if (_canvasGo != null) UnityEngine.Object.Destroy(_canvasGo);
            }
        }
#endif

        private void Update()
        {
            try
            {
                if (NightRunCompatibility.IsAway)
                {
                    if (CapturingKey) EndCapture(null);
                    if (_dragging || _resizing) EndGesture();
                    if (_panelGo != null && _panelGo.activeSelf) _panelGo.SetActive(false);
                    if (_toast != null && _toast.activeSelf) _toast.SetActive(false);
                    SearchFocused = false;
                    return;
                }
                SearchFocused = _settingsSearch != null && _settingsSearch.gameObject.activeInHierarchy && _settingsSearch.isFocused;
                bool inGame = IsInGame();
                ToolboxBridge.Refresh();
                Plugin.CheckPreviousDayMigration();
                if (_toolboxOpen && !ToolboxBridge.Available) { _toolboxOpen = false; _settingsOpen = true; }
                if (_built && _hadToolbox != ToolboxBridge.Available) ReleaseWindow();
                if (inGame) _menuAccess = false;
                if (CheckpointPicker.RevealPanel)
                {
                    CheckpointPicker.RevealPanel = false;
                    _visible = true;
                    _folded = false;
                    _settingsOpen = false;
                    _toolboxOpen = false;
                    if (_built) Layout();
                }
                bool capturingAtStart = CapturingKey;
                if (capturingAtStart) CaptureStep();
                if (!capturingAtStart && Plugin.Down(Plugin.CfgKeyPanel))
                {
                    if (inGame || _menuAccess && _visible) _visible = !_visible;
                    else
                    {
                        _openOptionsRequested = true;
                        _openToolboxRequested = ToolboxBridge.Available;
                    }
                }
                bool stale = _built && (_manager == null || _window == null || !_window.IsAlive
                    || Id(CustomUIManager.Instance) != Id(_manager) || _localeCode != InspectionLocale.Code);
                if (stale) ReleaseWindow();
                if (_openOptionsRequested)
                {
                    _openOptionsRequested = false;
                    _menuAccess = !inGame;
                    _visible = true;
                    _settingsOpen = true;
                    _toolboxOpen = _openToolboxRequested;
                    _openToolboxRequested = false;
                    _folded = false;
                    if (_built) Layout();
                }
                bool accessible = inGame || _menuAccess;
                if (!_built && accessible && CustomUIManager.Instance != null && Time.unscaledTime >= _retryAt)
                    Build();
                UpdateNotice(inGame);
                if (!_built) return;
                bool show = accessible && _visible;
                if (!show && CapturingKey) EndCapture(null);
                _panelGo.SetActive(show);
                SearchFocused = _settingsSearch != null && _settingsSearch.gameObject.activeInHierarchy && _settingsSearch.isFocused;
                if (_window.frame?.closeButton != null) _window.frame.closeButton.gameObject.SetActive(_menuAccess);
                if (show) HandleGeometry();
                if (_canvasRect.rect.width != _screenW || _canvasRect.rect.height != _screenH)
                {
                    EndGesture();
                    Layout();
                }
                if (!show && (_dragging || _resizing)) EndGesture();
                int day = CurrentDay();
                if (_revision != CustomerCheckpoint.Revision || _fileCount != Rewind.Points.Count
                    || _fileRevision != Rewind.PointRevision
                    || _day != day || _activeId != CustomerCheckpoint.ActiveId
                    || _closedId != (CustomerCheckpoint.ClosedNode?.Id ?? 0)
                    || _closedUsable != (CustomerCheckpoint.ClosedNode?.Graph != null)
                    || _pickerRevision != CheckpointPicker.Revision)
                    Refresh(day);
                string hint = (CustomerCheckpoint.CustomerCount > 0
                    ? InspectionLocale.Text($"顾客节点 {CustomerCheckpoint.CustomerCount}/20", $"Customer checkpoints {CustomerCheckpoint.CustomerCount}/20")
                        : ((int?)Plugin.Store()?.storeState == 1 ? InspectionLocale.Text("等待顾客节点", "Waiting for a checkpoint")
                            : (int?)Plugin.Store()?.storeState == 0 ? InspectionLocale.Text("已闭店", "Closed") : InspectionLocale.Text("尚未开业", "Not open")));
                if (!OptionalModCompatibility.MemoryCheckpointsAllowed || OptionalModCompatibility.HasMemoryConflict)
                    hint = OptionalModCompatibility.Status;
                if (CustomerCheckpoint.LastCaptureError != null)
                    hint = InspectionLocale.Text("最近节点建立失败，旧节点仍保留；请查看日志", "Latest capture failed; earlier nodes retained. See log.");
                if (CheckpointPicker.Active) hint = CheckpointPicker.Hint;
                if (_hint.text != hint) _hint.text = hint;
                if (_settingsOpen && !_toolboxOpen)
                {
                    string usage = _storageText.Get(Rewind.DiskUsage, Rewind.MaxDiskBytes, _localeCode);
                    if (_storageUsage.text != usage) _storageUsage.text = usage;
                    for (int index = 0; index < _settings.Count; index++)
                    {
                        var setting = _settings[index];
                        setting.Toggle.SetIsOnWithoutNotify(setting.Config.Value);
                        setting.Toggle.interactable = true;
                    }
                }
            }
            catch (Exception e)
            {
                ReleaseWindow();
                _retryAt = Time.unscaledTime + 2f;
                Plugin.LogSource.LogWarning("[Panel] update failed: " + e);
            }
        }

        // Native drag events run after Update. Observe the resulting world geometry before persisting.
        private void LateUpdate()
        {
            if (!_built || _panelGo == null || !_panelGo.activeInHierarchy || _resizing) return;
            try
            {
                ObserveWindowPosition();
                if (_dragging && !Input.GetMouseButton(0)) { Layout(); EndGesture(); }
            }
            catch (Exception e)
            {
                Plugin.LogSource?.LogWarning("[Panel] geometry failed: " + e.Message);
            }
        }

        private static bool IsInGame()
        {
            if (Plugin.CfgPreviewPanel.Value) return true;
            if (MainMenuUIController.Instance != null) return false;
            return Plugin.Store() != null;
        }

        private static int CurrentDay() => Plugin.Store() == null ? -1 : StoreStation.GetDayCounter();

        private void Build()
        {
            _localeCode = InspectionLocale.Code;
            _hadToolbox = ToolboxBridge.Available;
            _bounds = new PanelBounds(Plugin.CfgPanelX.Value, Plugin.CfgPanelY.Value,
                Plugin.CfgPanelWidth.Value, Plugin.CfgPanelHeight.Value);
            _folded = !_settingsOpen && Plugin.CfgPanelFolded.Value;
            var builder = NativeUi.Create(WindowId, InspectionLocale.Text("今日回溯", "Rewind"), _bounds.Width, _bounds.Height, true, out _window);
            if (builder == null) return;
            builder.OnClose(() => { _visible = false; _menuAccess = false; });
            _manager = CustomUIManager.Instance;
            _panelGo = _window.root;
            _panelRect = _window.Rect;
            _canvasRect = _manager.GetLayerRoot("overlay");
            _nativeContent = _window.ContentRoot;
            // The native frame owns its header and padding; only the content area is positioned manually.
            DisableLayout(_nativeContent);
            _title = _window.frame.titleText;
            _nativeHeader = _title.rectTransform.parent.Cast<RectTransform>();
            _frameLayout = _panelRect.GetComponent<LayoutGroup>();
            try { if (_title != null) _title.color = new Color(0.55f, 0.85f, 1.0f); } catch { }
            _headerControls = NewObject("commands", _panelRect).GetComponent<RectTransform>();
            ManualRect(_headerControls);
            var fold = NativeButton(_headerControls, InspectionLocale.Text("收起", "Fold"), () =>
            {
                EndCapture(null);
                ObserveWindowPosition();
                _folded = !_folded; _settingsOpen = false; _click.Reset(); Layout(); Persist();
            });
            _foldButton = fold.Rect;
            _fold = fold.text;
            var settingsButton = NativeButton(_headerControls, InspectionLocale.Text("设置", "Options"), () =>
            {
                EndCapture(null);
                ObserveWindowPosition();
                _settingsOpen = _toolboxOpen || !_settingsOpen;
                _toolboxOpen = false;
                _folded = false;
                _click.Reset();
                Layout();
                Persist();
            });
            _settingsButton = settingsButton.Rect;
            if (_hadToolbox)
            {
                _tabs = NewObject("quicksl-toolbox-tabs", _nativeContent);
                var rewindTab = NativeButton(_tabs.GetComponent<RectTransform>(), InspectionLocale.Text("回溯", "Rewind"),
                    () => { EndCapture(null); _settingsOpen = false; _toolboxOpen = false; Layout(); });
                var quickTab = NativeButton(_tabs.GetComponent<RectTransform>(), InspectionLocale.Text("QuickSL设置", "QuickSL options"),
                    () => { EndCapture(null); _settingsOpen = true; _toolboxOpen = false; Layout(); });
                var toolboxTab = NativeButton(_tabs.GetComponent<RectTransform>(), InspectionLocale.Text("Shift工具箱", "Shift Toolbox"),
                    () => { EndCapture(null); _settingsOpen = true; _toolboxOpen = true; Layout(); });
                _toolboxGo = NewObject("toolbox-host", _nativeContent);
            }
            _body = NewObject("body", _nativeContent);
            _hint = Text("status", _body.transform, 12, new Color(0.45f, 0.72f, 0.90f));
            _hint.enableAutoSizing = true;
            _hint.fontSizeMin = 8;
            _hint.fontSizeMax = 12;
            _hint.enableWordWrapping = false;
            foreach (string label in new[] { InspectionLocale.Text("日期", "Day"), InspectionLocale.Text("节点", "Checkpoint"),
                InspectionLocale.Text("现金", "Cash"), InspectionLocale.Text("状态", "State") })
            {
                var text = Text("column", _body.transform, 12, new Color(0.42f, 0.62f, 0.82f));
                text.text = label;
                _columns.Add(text);
            }
            var viewportGo = NewObject("viewport", _body.transform);
            _viewport = viewportGo.GetComponent<RectTransform>();
            var hit = Raw("scrollHit", viewportGo.transform, Color.clear, true);
            Stretch(hit.rectTransform);
            viewportGo.AddComponent<RectMask2D>();
            var contentGo = NewObject("content", viewportGo.transform);
            _content = contentGo.GetComponent<RectTransform>();
            Place(_content, 0, 0, 0, 0);
            _scroll = viewportGo.AddComponent<ScrollRect>();
            _scroll.viewport = _viewport;
            _scroll.content = _content;
            _scroll.horizontal = false;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.scrollSensitivity = RowH;
            _scroll.inertia = false;
            for (int i = 0; i < 48; i++) _rows.Add(NewRow(i));
            _empty = Text("empty", viewportGo.transform, 13, new Color(0.55f, 0.70f, 0.85f));
            _empty.text = InspectionLocale.Text("暂无节点", "No checkpoints");
            _settingsGo = NewObject("settings", _nativeContent);
            _settingsViewport = _settingsGo.GetComponent<RectTransform>();
            var settingsHit = Raw("scrollHit", _settingsViewport, Color.clear, true);
            Stretch(settingsHit.rectTransform);
            _settingsGo.AddComponent<RectMask2D>();
            _settingsContent = NewObject("content", _settingsViewport).GetComponent<RectTransform>();
            _settingsScroll = _settingsGo.AddComponent<ScrollRect>();
            _settingsScroll.viewport = _settingsViewport;
            _settingsScroll.content = _settingsContent;
            _settingsScroll.horizontal = false;
            _settingsScroll.inertia = false;
            _settingsScroll.movementType = ScrollRect.MovementType.Clamped;
            _settingsScroll.scrollSensitivity = RowH;
            _optionsHeading = Text("options-heading", _settingsContent, 13, new Color(0.55f, 0.85f, 1f));
            _optionsHeading.text = InspectionLocale.Text("回溯与节点", "Rewind & Checkpoints");
            NewSetting("禁用内存节点", "Disable memory checkpoints", Plugin.CfgDisableMemoryCheckpoints);
            NewSetting("自动建立节点", "Automatic checkpoints", Plugin.CfgAutoCheckpoints);
            NewSetting("保留上一天节点", "Keep previous day checkpoints", Plugin.CfgKeepPreviousDay);
            NewSetting("整日回退使用内存", "Use memory for whole-day rewind", Plugin.CfgWholeDayMemory);
            NewSetting("整日回退需确认", "Confirm whole-day rewind", Plugin.CfgConfirmWholeDay);
            NewSetting("详细诊断日志", "Verbose diagnostics", Plugin.CfgVerboseLog, SettingGroup.Diagnostics);
#if MONO
            _compatibilityHeading = Text("compatibility-heading", _settingsContent, 13, new Color(.55f, .85f, 1f));
            _compatibilityHeading.text = InspectionLocale.Text("兼容性", "Compatibility");
            NewSetting("禁用灯牌兼容补丁", "Disable signboard compatibility patch",
                Plugin.CfgDisableSignboardCompatibility, SettingGroup.Compatibility);
            _signboardHelp = Text("signboard-compatibility-help", _settingsContent, 12, new Color(.65f, .75f, .8f));
            _signboardHelp.enableWordWrapping = true;
            _signboardHelp.text = InspectionLocale.Text(
                "此补丁为旧版「更合理的灯牌」制作，更新后仍会尝试兼容。若遇到异常，请手动禁用，之后使用新建的节点或原版存档。",
                "This patch was made for older versions of Proper Signboards and still tries to work after updates. If you run into a bug, disable it here and use a new checkpoint or a native save.");
#endif
            _actionsHeading = Text("actions-heading", _settingsContent, 13, new Color(.55f, .85f, 1f));
            _actionsHeading.text = InspectionLocale.Text("存档操作", "Save Actions");
            _diagnosticsHeading = Text("diagnostics-heading", _settingsContent, 13, new Color(.55f, .85f, 1f));
            _diagnosticsHeading.text = InspectionLocale.Text("诊断与存储", "Diagnostics & Storage");
            _noSettings = Text("no-settings", _settingsContent, 13, new Color(.82f, .86f, .9f));
            _noSettings.text = InspectionLocale.Text("没有匹配的设置", "No matching settings");
            BuildSettingsSearch();
            _saveActions.Add(NativeButton(_settingsContent, InspectionLocale.Text("快速重载存档", "Quick reload save"),
                GameSaveActions.RequestReload).Rect);
            _saveActions.Add(NativeButton(_settingsContent, InspectionLocale.Text("重掷随机数", "Reroll random"),
                GameSaveActions.Reroll).Rect);
            _keysHeading = Text("keys-heading", _settingsContent, 13, new Color(0.55f, 0.85f, 1f));
            _keysHeading.text = InspectionLocale.Text("快捷键", "Hotkeys");
            _keyRows.Clear();
            foreach (var binding in Plugin.Hotkeys) NewHotkeyRow(binding);
            var resetKeys = NativeButton(_settingsContent, InspectionLocale.Text("恢复默认快捷键", "Reset hotkeys"),
                () => { EndCapture(null); Plugin.ResetHotkeys(); RefreshKeyLabels(); });
            resetKeys.root.name = "hotkey-reset";
            _resetKeys = resetKeys.Rect;
            var openLog = NativeButton(_settingsContent, InspectionLocale.Text("查看日志", "Open log"), Plugin.OpenLog);
            openLog.root.name = "open-log";
            _openLog = openLog.Rect;
            _storageUsage = Text("checkpoint-storage", _settingsContent, 12, new Color(0.65f, 0.75f, 0.80f));
            _storageUsage.enableWordWrapping = true;
            _resize = Raw("resize", _panelGo.transform, new Color(1, 1, 1, 0.04f), true);
            var grip = Text("grip", _resize.transform, 16, new Color(0.6f, 0.68f, 0.7f), TextAlignmentOptions.Center);
            grip.text = "\u25E2";
            Place(grip.rectTransform, 0, 0, 20, 20);
            // Keep header commands above the scrolling body and settings in draw/hit order.
            _resize.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            _headerControls.SetAsLastSibling();
            builder.Show();
            _built = true;
            Refresh(CurrentDay());
            try
            {
                var parts = new List<string>();
                foreach (var row in _keyRows)
                    if (row.Element != null)
                        parts.Add(row.Binding.Id + "@" + row.Element.Rect.anchoredPosition.y.ToString("0"));
                Plugin.LogSource.LogInfo($"[Panel] checkpoint panel built (v7). settings h={_settingsContent.sizeDelta.y:0} " +
                                          $"keyRows={_keyRows.Count} [{string.Join(", ", parts)}]");
            }
            catch { }
            Plugin.LogSource.LogInfo("[Panel] checkpoint panel built with native CustomUIManager (v7).");
        }

        private void BuildNotice()
        {
            if (_canvasGo != null) return;
            _canvasGo = new GameObject("PSTools_Notice");
            UnityEngine.Object.DontDestroyOnLoad(_canvasGo);
            var canvas = _canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;
            var scaler = _canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            _toast = NewObject("notice", _canvasGo.transform);
            var toastRect = _toast.GetComponent<RectTransform>();
            toastRect.anchorMin = toastRect.anchorMax = new Vector2(0.5f, 1);
            toastRect.pivot = new Vector2(0.5f, 1);
            toastRect.anchoredPosition = new Vector2(0, -30);
            toastRect.sizeDelta = new Vector2(420, 30);
            var toastBg = Raw("noticeBg", _toast.transform, new Color(0.035f, 0.05f, 0.045f, 0.72f));
            Stretch(toastBg.rectTransform);
            _toastText = NewObject("noticeText", _toast.transform).AddComponent<TextMeshProUGUI>();
            _toastText.fontSize = 14;
            _toastText.richText = false;
            _toastText.enableWordWrapping = true;
            _toastText.alignment = TextAlignmentOptions.Center;
            _toastText.raycastTarget = false;
            _noticeDefaultFont = _toastText.font;
            Stretch(_toastText.rectTransform);
            _toastAlpha = _toast.AddComponent<CanvasGroup>();
            _toastAlpha.interactable = false;
            _toastAlpha.blocksRaycasts = false;
            _toast.SetActive(false);
        }

        private void UpdateNotice(bool inGame)
        {
            if (_toast == null) BuildNotice();
            bool notice = inGame && Time.unscaledTime < PanelNotice.Until;
            _toast.SetActive(notice);
            if (!notice) return;
            _toastText.text = PanelNotice.Message;
            var font = LocalePolicy.IsLanguage(InspectionLocale.Code, "zh")
                ? FontLoader.Instance?.simplifiedChineseFont : _noticeDefaultFont;
            if (font != null) { _toastText.font = font; _toastText.fontSharedMaterial = font.material; }
            var noticeRect = _toast.GetComponent<RectTransform>();
            noticeRect.sizeDelta = new Vector2(760, Mathf.Max(30,
                16 + _toastText.GetPreferredValues(PanelNotice.Message, 760, 0).y));
            _toastText.color = PanelNotice.Warning ? new Color(1, 0.8f, 0.65f) : new Color(0.78f, 0.94f, 0.86f);
            _toastAlpha.alpha = Mathf.Clamp01((PanelNotice.Until - Time.unscaledTime) / 0.55f);
        }

#if !MONO
        [HideFromIl2Cpp]
#endif
        private void NewSetting(string zh, string en, ConfigEntry<bool> config, SettingGroup group = SettingGroup.Rewind)
        {
            Il2CppSystem.Action<bool> callback = new Action<bool>(value =>
            {
                config.Value = value;
                Plugin.Instance.Config.Save();
            });
            _callbacks.Add(callback);
            var builder = new CustomUIBuilder(_manager, _window, _settingsContent);
            builder.AddToggle(InspectionLocale.Text(zh, en), config.Value, callback, null);
            var element = builder.Last;
            ManualRect(element.Rect);
            if (element.text != null) { element.text.fontSize = 13; element.text.enableWordWrapping = true; }
            string keywords = zh + " " + en;
#if MONO
            keywords += " " + config.Key;
#endif
            _settings.Add((element.Rect, element.toggle, config, keywords, group));
        }

        private void BuildSettingsSearch()
        {
            _settingsSearchBar = NewObject("settings-search", _nativeContent);
            var root = Instantiate(_manager.inputFieldPrefab, _settingsSearchBar.transform, false);
            var element = CustomUIElement.Bind(root, null);
            ManualRect(element.Rect);
            _settingsSearch = element.input;
            if (_settingsSearch == null) throw new InvalidOperationException("Native search input prefab is unavailable.");
            if (_settingsSearch.placeholder is TMP_Text placeholder) placeholder.text = InspectionLocale.Text("搜索设置…", "Search settings…");
            _settingsSearch.text = _settingsQuery;
            _settingsSearch.characterLimit = 256;
            var font = LocalePolicy.IsLanguage(InspectionLocale.Code, "zh") ? FontLoader.Instance?.simplifiedChineseFont : null;
            if (font != null)
            {
                _settingsSearch.textComponent.font = font;
                if (_settingsSearch.placeholder is TMP_Text text) text.font = font;
            }
            _settingsSearch.onValueChanged.AddListener(value =>
            {
                _settingsQuery = value;
                _settingsContent.anchoredPosition = Vector2.zero;
                if (_built) Layout();
            });
            var clear = NativeButton(_settingsSearchBar.GetComponent<RectTransform>(), "X", () => _settingsSearch.text = "");
            clear.SetTooltip(InspectionLocale.Text("清除搜索", "Clear search"));
        }

        private void LayoutSettings(float width, float viewportHeight)
        {
            var columns = new PanelSettingsLayout(width, 0, 0);
            bool Match(params string[] text) => SettingsSearch.Matches(_settingsQuery, text);
            var options = _settings.FindAll(s => s.Group == SettingGroup.Rewind
                && Match(s.Keywords, "回溯 节点 Rewind Checkpoints"));
            var keys = _keyRows.FindAll(k => Match(k.Binding.Label, HotkeyEnglish(k.Binding), k.Binding.Id, "快捷键 Hotkeys"));
            string[] actionKeys = { "快速重载存档 Quick reload save", "重掷随机数 Reroll random" };
            bool anyActions = false;
            for (int i = 0; i < _saveActions.Count; i++) anyActions |= Match(actionKeys[i], "存档操作 Save Actions");
            bool reset = Match("恢复默认快捷键 Reset hotkeys"), log = Match("查看日志 Open log", "诊断 Diagnostics");
            bool storage = Match("磁盘占用 检查点存储 Disk usage Checkpoint storage", "诊断 Diagnostics");
            var diagnostics = _settings.FindAll(s => s.Group == SettingGroup.Diagnostics && Match(s.Keywords, "诊断 Diagnostics"));
            foreach (var setting in _settings) setting.Rect.gameObject.SetActive(false);
            float y = 4;
            int count = 0;
            void Row(RectTransform rect, bool visible, float height = 34)
            {
                rect.gameObject.SetActive(visible);
                if (!visible) return;
                Place(rect, 4, -y, columns.RowWidth, height - 2); y += height; count++;
            }
            void Section(TextMeshProUGUI heading, bool visible)
            {
                if (visible && y > 4) y += 10;
                Row(heading.rectTransform, visible, 28);
            }
            Section(_optionsHeading, options.Count > 0);
            foreach (var setting in options) Row(setting.Rect, true);
            Section(_actionsHeading, anyActions);
            for (int i = 0; i < _saveActions.Count; i++) Row(_saveActions[i], Match(actionKeys[i], "存档操作 Save Actions"));
            Section(_keysHeading, keys.Count > 0 || reset);
            foreach (var key in _keyRows) key.Rect.gameObject.SetActive(false);
            foreach (var key in keys)
            {
                Row(key.Rect, true);
                Place(key.Label.rectTransform, 0, 0, columns.LabelWidth, 32);
                Place(key.Element.Rect, columns.KeyX - 4, 0, columns.KeyWidth, 32);
            }
            Row(_resetKeys, reset);
            Section(_diagnosticsHeading, diagnostics.Count > 0 || log || storage);
            foreach (var setting in diagnostics) Row(setting.Rect, true);
            Row(_openLog, log);
            Row(_storageUsage.rectTransform, storage, 68);
#if MONO
            var compatibility = _settings.FindAll(s => s.Group == SettingGroup.Compatibility
                && Match(s.Keywords, "兼容性 更合理的灯牌 Proper Signboards Compatibility"));
            Section(_compatibilityHeading, compatibility.Count > 0);
            foreach (var setting in compatibility) Row(setting.Rect, true);
            Row(_signboardHelp.rectTransform, compatibility.Count > 0, compatibility.Count == 0 ? 0
                : _signboardHelp.GetPreferredValues(_signboardHelp.text, columns.RowWidth, 0).y + 6);
#endif
            Row(_noSettings.rectTransform, count == 0);
            float height = y + 4;
            float offset = Math.Max(0, Math.Min(_settingsContent.anchoredPosition.y, Math.Max(0, height - viewportHeight)));
            Place(_settingsContent, 0, offset, width, height);
        }

        // ---------------- 快捷键改键 ----------------

        private string HotkeyText(Plugin.HotkeyBinding binding)
            => _captureTarget == binding ? InspectionLocale.Text("请按键…", "Press a key…")
                : binding.Config.Value == KeyCode.None ? InspectionLocale.Text("已停用", "Disabled")
                : binding.Id == "details" && (binding.Config.Value == KeyCode.LeftShift || binding.Config.Value == KeyCode.RightShift)
                    ? "Shift" : Plugin.KeyName(binding.Config.Value);

        private static string HotkeyLabel(Plugin.HotkeyBinding binding)
            => InspectionLocale.Text(binding.Label, HotkeyEnglish(binding));
        private static string HotkeyEnglish(Plugin.HotkeyBinding binding)
            => binding.Id == "prev" ? "Select previous checkpoint"
                : binding.Id == "day" ? "Start of this day" : binding.Id == "prevday" ? "Previous day"
                : binding.Id == "panel" ? "Show / hide panel" : binding.Id == "manual" ? "Manual checkpoint"
                : binding.Id == "newer" ? "Select newer checkpoint" : binding.Id == "newerAlt" ? "Select newer (alternate)"
                : binding.Id == "older" ? "Select older checkpoint" : binding.Id == "olderAlt" ? "Select older (alternate)"
                : binding.Id == "confirmNode" ? "Confirm checkpoint rewind"
                : binding.Id == "details" ? "Show item details (hold)"
                : binding.Id == "reload" ? "Quick reload save" : binding.Id == "reroll" ? "Reroll random" : binding.Label;

#if !MONO
        [HideFromIl2Cpp]
#endif
        private void NewHotkeyRow(Plugin.HotkeyBinding binding)
        {
            var row = NewObject("hotkey-row-" + binding.Id, _settingsContent).GetComponent<RectTransform>();
            ManualRect(row);
            var label = Text("action", row, 13, new Color(0.82f, 0.86f, 0.90f));
            label.text = HotkeyLabel(binding);
            var element = NativeButton(row, HotkeyText(binding), () => BeginCapture(binding));
            element.root.name = "hotkey-" + binding.Id;
            element.SetTooltip(InspectionLocale.Text(
                "Esc 取消；Backspace 恢复默认；Delete 停用。",
                "Esc: cancel; Backspace: default; Delete: disable."));
            _keyRows.Add((row, label, element, binding));
        }

        private void BeginCapture(Plugin.HotkeyBinding binding)
        {
            if (binding == null) return;
            CheckpointPicker.Cancel();
            _captureTarget = binding;
            CapturingKey = true;
            _captureStartedFrame = Time.frameCount;
            RefreshKeyLabels();
        }

        private void CaptureStep()
        {
            try
            {
                if (_captureTarget == null || !_built || !_settingsOpen || _panelGo == null
                    || !_panelGo.activeInHierarchy || !(IsInGame() || _menuAccess)) { EndCapture(null); return; }
                if (Time.frameCount <= _captureStartedFrame) return;
                if (Input.GetKeyDown(KeyCode.Escape)) { EndCapture(null); return; }
                if (Input.GetKeyDown(KeyCode.Backspace))
                {
                    EndCapture(_captureTarget != null ? _captureTarget.Default : (KeyCode?)null);
                    return;
                }
                if (Input.GetKeyDown(KeyCode.Delete)) { EndCapture(KeyCode.None); return; }
                for (int i = 0; i < AllKeys.Length; i++)
                {
                    var key = AllKeys[i];
                    if (key == KeyCode.None || IsMouseKey(key)
                        && key != KeyCode.Mouse2 && key != KeyCode.Mouse3 && key != KeyCode.Mouse4) continue;
                    if (Input.GetKeyDown(key)) { EndCapture(key); return; }
                }
            }
            catch (Exception e)
            {
                Plugin.LogSource?.LogWarning("[Keys] capture failed: " + e.Message);
                EndCapture(null);
            }
        }

        private void EndCapture(KeyCode? key)
        {
            var binding = _captureTarget;
            _captureTarget = null;
            CapturingKey = false;
            if (binding != null) _captureEndedFrame = Time.frameCount;
            if (binding != null && key.HasValue)
            {
                if (key.Value == KeyCode.None && binding.Id == "panel")
                {
                    // 面板键不能清空：没有它就没有任何入口再打开设置。
                    PanelNotice.Show(InspectionLocale.Text(
                        "面板快捷键不能设为空，否则无法再打开设置",
                        "The panel hotkey cannot be disabled - it is the only way back into settings"));
                }
                else
                {
                    if (key.Value != binding.Config.Value) Plugin.SetHotkey(binding.Config, key.Value);
                    PanelNotice.Show(InspectionLocale.Text(
                        key.Value == KeyCode.None
                            ? $"{binding.Label} 已停用"
                            : $"{binding.Label} 已改为 {Plugin.KeyName(key.Value)}",
                        key.Value == KeyCode.None
                            ? $"{HotkeyLabel(binding)} disabled"
                            : $"{HotkeyLabel(binding)} is now {Plugin.KeyName(key.Value)}"));
                }
            }
            RefreshKeyLabels();
        }

        private void RefreshKeyLabels()
        {
            for (int i = 0; i < _keyRows.Count; i++)
            {
                var row = _keyRows[i];
                if (row.Element != null && row.Element.text != null)
                    row.Element.SetText(HotkeyText(row.Binding));
            }
        }

        private static bool IsMouseKey(KeyCode key)
            => key >= KeyCode.Mouse0 && key <= KeyCode.Mouse6;

#if !MONO
        [HideFromIl2Cpp]
#endif
        private Row NewRow(int index)
        {
            var row = new Row();
            var element = NativeButton(_content, "", () => ClickRow(row));
            row.Element = element;
            row.Go = element.root;
            row.Button = element.button;
            row.Bg = row.Button.targetGraphic;
            row.IdleColor = row.Bg.color;
            if (element.text != null) element.text.enabled = false;
            DisableLayout(element.Rect);
            row.Time = Text("time", row.Go.transform, 13, new Color(0.52f, 0.82f, 0.96f));
            row.Time.enableAutoSizing = true;
            row.Time.fontSizeMin = 9;
            row.Time.fontSizeMax = 13;
            row.Time.enableWordWrapping = false;
            row.Label = Text("label", row.Go.transform, 13, new Color(0.82f, 0.72f, 1.0f));
            row.Cash = Text("cash", row.Go.transform, 13, new Color(0.45f, 0.92f, 0.68f), TextAlignmentOptions.Right);
            row.State = Text("state", row.Go.transform, 12, new Color(1.0f, 0.62f, 0.50f), TextAlignmentOptions.Right);
            return row;
        }

#if !MONO
        [HideFromIl2Cpp]
#endif
        private void ClickRow(Row row)
        {
            if (_dragging || _resizing || row.Node == null) return;
            if (ReferenceEquals(row.Node, AbandonedHeader))
            {
                _abandonedExpanded = !_abandonedExpanded;
                Refresh(CurrentDay());
                return;
            }
            if (!_click.Click(row.Node, Time.unscaledTime)) return;
            CheckpointPicker.Restore(row.Node);
        }

        private void Refresh(int day)
        {
            bool pickerChanged = _pickerRevision != CheckpointPicker.Revision;
            _pickerRevision = CheckpointPicker.Revision;
            _revision = CustomerCheckpoint.Revision;
            _fileCount = Rewind.Points.Count;
            _fileRevision = Rewind.PointRevision;
            _activeId = CustomerCheckpoint.ActiveId;
            _closedId = CustomerCheckpoint.ClosedNode?.Id ?? 0;
            _closedUsable = CustomerCheckpoint.ClosedNode?.Graph != null;
            _day = day;
            _click.Reset();
            _shown = 0;
            int needed = CustomerCheckpoint.Nodes.Count + CustomerCheckpoint.Failures.Count + 3
                + (_abandonedExpanded ? CustomerCheckpoint.Abandoned.Count : 0);
            while (_rows.Count < Math.Min(132, needed)) _rows.Add(NewRow(_rows.Count));
            var closed = CustomerCheckpoint.ClosedNode;
            if (closed != null && closed.Day == day && closed.Graph == null)
                Bind(_rows[_shown++], closed, closed.Day, InspectionLocale.Text("闭店", "Closed"), closed.Cash,
                    closed.Graph == null ? closed.ExpiredReason : closed.Id == _activeId ? InspectionLocale.Text("当前", "Current")
                        : CustomerCheckpoint.IsFuture(closed) ? InspectionLocale.Text("后续", "Later") : "", closed.Graph != null);
            foreach (var entry in CheckpointPicker.Timeline())
            {
                if (_shown >= _rows.Count) continue;
                var row = _rows[_shown++];
                Bind(row, entry.Node, entry.Day, entry.Label, entry.Cash, entry.State, true);
                if (ReferenceEquals(entry.Node, CheckpointPicker.Selected))
                {
                    row.Bg.color = new Color(0.24f, 0.52f, 0.40f, row.IdleColor.a);
                    row.State.text = InspectionLocale.Text("选中", "Selected");
                }
            }
            var abandoned = CustomerCheckpoint.Abandoned;
            if (abandoned.Count > 0 && _shown < _rows.Count)
            {
                var header = _rows[_shown++];
                Bind(header, AbandonedHeader, day,
                    (_abandonedExpanded ? "v " : "> ") + InspectionLocale.Text($"丢弃节点（{abandoned.Count}）",
                        $"Discarded checkpoints ({abandoned.Count})"), 0, "", true);
                header.Time.text = header.Cash.text = "";
                if (_abandonedExpanded)
                    for (int i = abandoned.Count - 1; i >= 0 && _shown < _rows.Count; i--)
                    {
                        var node = abandoned[i];
                        Bind(_rows[_shown++], null, node.Day, node.Label, node.Cash, InspectionLocale.Text("丢弃", "Discarded"), false);
                    }
            }
            // 建立失败的节点也列出来：名字可见、状态为“损坏”，悬停显示失败原因。
            var failures = CustomerCheckpoint.Failures;
            for (int i = 0; i < failures.Count && _shown < _rows.Count; i++)
            {
                var failure = failures[i];
                var row = _rows[_shown++];
                Bind(row, null, failure.Day, failure.Label, 0, InspectionLocale.Text("失败", "Failed"), false);
                row.Cash.text = "—";
                row.Bg.color = new Color(0.42f, 0.14f, 0.16f, row.IdleColor.a);
                try { row.Element?.SetTooltip(failure.Reason); } catch { }
            }
            for (int i = _shown; i < _rows.Count; i++)
            {
                _rows[i].Node = null;
                _rows[i].Go.SetActive(false);
                try { _rows[i].Element?.SetTooltip(null); } catch { }
            }
            _title.text = day < 0 ? InspectionLocale.Text("回溯", "Rewind") : InspectionLocale.Text($"回溯 · 第 {day} 天", $"Rewind - Day {day}");
            _empty.gameObject.SetActive(_shown == 0);
            Layout();
            if (pickerChanged && CheckpointPicker.Active)
            {
                int selectedRow = _rows.FindIndex(row => ReferenceEquals(row.Node, CheckpointPicker.Selected));
                if (selectedRow >= 0)
                {
                    float visible = _viewport.rect.height;
                    float offset = Math.Max(0, Math.Min(_shown * RowH - visible,
                        selectedRow * RowH - (visible - RowH) / 2));
                    _scroll.StopMovement();
                    _content.anchoredPosition = new Vector2(_content.anchoredPosition.x, offset);
                }
            }
        }

#if !MONO
        [HideFromIl2Cpp]
#endif
        private void Bind(Row row, object node, int day, string label, int cash, string state, bool usable)
        {
            row.Node = node;
            row.Go.SetActive(true);
            row.Time.text = InspectionLocale.Text($"第 {day} 天", $"Day {day}");
            row.Label.text = label;
            row.Cash.text = cash.ToString();
            row.State.text = state;
            row.Bg.color = state == InspectionLocale.Text("当前", "Current") ? new Color(0.28f, 0.45f, 0.85f, row.IdleColor.a) : row.IdleColor;
            row.Button.interactable = usable;
            try { row.Element?.SetTooltip(null); } catch { }
        }

        private void Layout()
        {
            _screenW = Math.Max(1, _canvasRect.rect.width);
            _screenH = Math.Max(1, _canvasRect.rect.height);
            // Inactive content contributes neither flexible height nor spacing to the native frame.
            _nativeContent.gameObject.SetActive(!_folded);
            LayoutRebuilder.ForceRebuildLayoutImmediate(_panelRect);
            float foldedHeight = PanelHeader.CompactHeight(LayoutUtility.GetPreferredHeight(_nativeHeader),
                _frameLayout != null ? _frameLayout.padding.vertical : 16);
            _bounds = _bounds.Constrain(_screenW, _screenH, _folded ? foldedHeight : null);
            float h = _folded ? Math.Min(foldedHeight, _screenH) : _bounds.Height;
            NativeUi.FixedSize(_window, _bounds.Width, h);
            NativeUi.Place(_window, _canvasRect, _bounds);
            RememberWindowPosition();
            _fold.text = _folded ? InspectionLocale.Text("展开", "Open") : InspectionLocale.Text("收起", "Fold");
            _resize.gameObject.SetActive(!_folded);
            PlaceHeaderButtons();
            // Keep the last expanded geometry and scroll positions while the body is hidden.
            if (_folded) return;
            float w = Math.Max(1, _nativeContent.rect.width);
            float contentH = Math.Max(1, _nativeContent.rect.height);
            Place(_body.GetComponent<RectTransform>(), 0, 0, w, contentH);
            float tabHeight = _tabs != null ? 32 : 0;
            if (_tabs != null)
            {
                Place(_tabs.GetComponent<RectTransform>(), 0, 0, w, 30);
                for (int i = 0; i < _tabs.transform.childCount; i++)
                    Place(_tabs.transform.GetChild(i).GetComponent<RectTransform>(), i * w / 3, 0, w / 3 - 4, 28);
            }
            contentH = Math.Max(1, contentH - tabHeight);
            Place(_body.GetComponent<RectTransform>(), 0, -tabHeight, w, contentH);
            _body.SetActive(!_settingsOpen && !_toolboxOpen);
            _settingsGo.SetActive(_settingsOpen && !_toolboxOpen);
            if (_toolboxGo != null)
            {
                Place(_toolboxGo.GetComponent<RectTransform>(), 0, -tabHeight, w, contentH);
                _toolboxGo.SetActive(_toolboxOpen);
                if (_toolboxOpen && !_toolboxMounted) _toolboxMounted = ToolboxBridge.Mount(_window, _toolboxGo.GetComponent<RectTransform>());
            }
            bool settingsVisible = _settingsOpen && !_toolboxOpen;
            _settingsSearchBar.SetActive(settingsVisible);
            Place(_settingsSearchBar.GetComponent<RectTransform>(), 0, -tabHeight, w, 38);
            Place(_settingsSearchBar.transform.GetChild(0).GetComponent<RectTransform>(), 4, -2, Math.Max(1, w - 48), 34);
            Place(_settingsSearchBar.transform.GetChild(1).GetComponent<RectTransform>(), w - 40, -2, 34, 34);
            float settingsHeight = Math.Max(1, contentH - 42);
            Place(_settingsViewport, 0, -tabHeight - 42, w, settingsHeight);
            LayoutSettings(w, settingsHeight);
            Place(_hint.rectTransform, 4, -2, Math.Max(1, w - 16), 20);
            float labelW = w - 76 - 72 - 54 - 32;
            float[] xs = { 12, 88, 88 + labelW, w - 66 };
            float[] ws = { 76, labelW, 72, 54 };
            for (int i = 0; i < 4; i++) Place(_columns[i].rectTransform, xs[i], -24, ws[i], 18);
            _columns[2].alignment = _columns[3].alignment = TextAlignmentOptions.Right;
            Place(_viewport, 0, -BodyTop, w, Math.Max(1, contentH - BodyTop - 12));
            _content.sizeDelta = new Vector2(w, _shown * RowH);
            for (int i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                Place(row.Go.GetComponent<RectTransform>(), 0, -i * RowH, w, RowH);
                var texts = new[] { row.Time, row.Label, row.Cash, row.State };
                for (int c = 0; c < 4; c++) Place(texts[c].rectTransform, xs[c], 0, ws[c], RowH);
            }
            Place(_empty.rectTransform, 12, -6, w - 24, 24);
            Place(_resize.rectTransform, _panelRect.rect.width - 24, -_panelRect.rect.height + 24, 20, 20);
        }

        // The native layout owns the title; our ignored sibling owns only its two buttons.
        private void PlaceHeaderButtons()
        {
            var title = NativeUi.Bounds(_title.rectTransform, _panelRect);
            var commands = PanelHeader.Commands(_panelRect.rect.width, title.Y + title.Height / 2);
            Place(_headerControls, commands);
            Place(_settingsButton, 0, 0, PanelHeader.ButtonWidth, PanelHeader.ButtonHeight);
            Place(_foldButton, PanelHeader.ButtonWidth + PanelHeader.Gap, 0,
                PanelHeader.ButtonWidth, PanelHeader.ButtonHeight);
            var margin = _title.margin;
            margin.z = Math.Max(0, title.X + title.Width - commands.X + PanelHeader.Gap);
            _title.margin = margin;
            _title.enableWordWrapping = false;
            _title.overflowMode = TextOverflowModes.Ellipsis;
        }

        private void RememberWindowPosition()
        {
            var bounds = NativeUi.Bounds(_panelRect, _canvasRect);
            _lastWindowPosition = new Vector2(bounds.X, bounds.Y);
        }

        private void ObserveWindowPosition()
        {
            if (!_built || _resizing || _panelRect == null || _canvasRect == null) return;
            var bounds = NativeUi.Bounds(_panelRect, _canvasRect);
            var position = new Vector2(bounds.X, bounds.Y);
            if ((position - _lastWindowPosition).sqrMagnitude < 0.01f) return;
            _bounds = _bounds with { X = bounds.X, Y = bounds.Y };
            _lastWindowPosition = position;
            _dragging = true;
            _click.Reset();
        }

        private void HandleGeometry()
        {
            Vector2 point;
            var canvas = _canvasRect.GetComponentInParent<Canvas>();
            var camera = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(_canvasRect, Input.mousePosition, camera, out point)) return;
            var rect = _canvasRect.rect;
            point = new Vector2(point.x - rect.xMin, rect.yMax - point.y);
            if (Input.GetMouseButtonDown(0))
            {
                float x = point.x - _bounds.X, y = point.y - _bounds.Y;
                _resizing = !_folded && x >= _bounds.Width - 24 && x <= _bounds.Width
                    && y >= _bounds.Height - 24 && y <= _bounds.Height && NativeUi.Topmost(_resize.rectTransform);
                if (_resizing) { _pointerStart = point; _gestureStart = _bounds; _click.Reset(); }
            }
            ObserveWindowPosition();
            if (_resizing)
            {
                var delta = point - _pointerStart;
                _bounds = _gestureStart with { Width = _gestureStart.Width + delta.x, Height = _gestureStart.Height + delta.y };
                Layout();
            }
            if (_resizing && !Input.GetMouseButton(0)) { Layout(); EndGesture(); }
        }

        private void EndGesture() { _dragging = _resizing = false; Persist(); }

        private void Persist()
        {
            bool auto = Plugin.Instance.Config.SaveOnConfigSet;
            try
            {
                Plugin.Instance.Config.SaveOnConfigSet = false;
                Plugin.CfgPanelX.Value = _bounds.X;
                Plugin.CfgPanelY.Value = _bounds.Y;
                Plugin.CfgPanelWidth.Value = _bounds.Width;
                Plugin.CfgPanelHeight.Value = _bounds.Height;
                Plugin.CfgPanelFolded.Value = _folded;
                Plugin.Instance.Config.Save();
            }
            finally { Plugin.Instance.Config.SaveOnConfigSet = auto; }
        }

        private void ReleaseWindow()
        {
            ToolboxBridge.Unmount();
            _toolboxMounted = false;
            _tabs = null;
            _toolboxGo = null;
            EndCapture(null);
            _built = false;
            _click.Reset();
            _dragging = _resizing = false;
            try
            {
                if (_manager != null && _window != null && _window.IsAlive) _manager.CloseWindow(WindowId);
            }
            catch { }
            _window = null;
            _manager = null;
            _panelGo = null;
            _rows.Clear();
            _text.Clear();
            _columns.Clear();
            _settings.Clear();
            _saveActions.Clear();
            _keyRows.Clear();
            _callbacks.Clear();
            _settingsOpen = false;
            _settingsScroll = null;
            _settingsSearch = null; _settingsSearchBar = null; SearchFocused = false;
        }

        private static void DisableLayout(RectTransform rect)
        {
            var group = rect.GetComponent<LayoutGroup>();
            if (group != null) group.enabled = false;
            var fitter = rect.GetComponent<ContentSizeFitter>();
            if (fitter != null) fitter.enabled = false;
        }

        private static void ManualRect(RectTransform rect)
        {
            // Own the outer rectangle without disabling the prefab's layout of its children.
            var fitter = rect.GetComponent<ContentSizeFitter>();
            if (fitter != null) fitter.enabled = false;
            var element = rect.GetComponent<LayoutElement>() ?? rect.gameObject.AddComponent<LayoutElement>();
            element.ignoreLayout = true;
        }

#if !MONO
        [HideFromIl2Cpp]
#endif
        private CustomUIElement NativeButton(RectTransform parent, string label, Action action)
        {
            Il2CppSystem.Action callback = action;
            _callbacks.Add(callback);
            var builder = new CustomUIBuilder(_manager, _window, parent);
            builder.AddButton(label, callback, null);
            var element = builder.Last;
            ManualRect(element.Rect);
            if (element.text != null)
            {
                element.text.enableAutoSizing = true;
                element.text.fontSizeMin = 10;
                element.text.fontSizeMax = 13;
                element.text.enableWordWrapping = false;
                element.text.overflowMode = TextOverflowModes.Ellipsis;
            }
            return element;
        }

        private static GameObject NewObject(string name, Transform parent)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<RectTransform>();
            return go;
        }

        private static void Place(RectTransform rt, float x, float y, float w, float h)
        {
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0, 1);
            rt.anchoredPosition = new Vector2(x, y);
            rt.sizeDelta = new Vector2(w, h);
        }

        private static void Place(RectTransform rt, PanelBounds bounds)
            => Place(rt, bounds.X, -bounds.Y, bounds.Width, bounds.Height);

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }

        private static RawImage Raw(string name, Transform parent, Color color, bool raycast = false)
        {
            var image = NewObject(name, parent).AddComponent<RawImage>();
            image.texture = Texture2D.whiteTexture;
            image.color = color; image.raycastTarget = raycast;
            return image;
        }

        private TextMeshProUGUI Text(string name, Transform parent, float size, Color color,
            TextAlignmentOptions alignment = TextAlignmentOptions.Left)
        {
            var builder = new CustomUIBuilder(_manager, _window, parent.Cast<RectTransform>());
            builder.AddLabel("", null);
            var element = builder.Last;
            var text = element.text;
            // Label prefabs may wrap TMP; retain the native typography without their automatic layout.
            if (text.gameObject != element.root)
            {
                text.transform.SetParent(parent, false);
                UnityEngine.Object.Destroy(element.root);
            }
            DisableLayout(text.rectTransform);
            text.gameObject.name = name;
            text.enableAutoSizing = false;
            text.fontSize = size; text.color = color; text.alignment = alignment;
            // 黑色描边，提升在杂乱背景上的可读性
            try
            {
                var baseMat = text.fontSharedMaterial;
                if (baseMat != null)
                {
                    var mat = new Material(baseMat);
                    mat.EnableKeyword("OUTLINE_ON");
                    mat.SetFloat("_OutlineWidth", 0.28f);
                    mat.SetColor("_OutlineColor", Color.black);
                    text.fontMaterial = mat;
                }
                text.fontStyle = Il2CppTMPro.FontStyles.Bold;
            }
            catch { }
            text.raycastTarget = false;
            text.enableWordWrapping = false;
            text.overflowMode = TextOverflowModes.Ellipsis;
            _text.Add(text);
            return text;
        }
    }
}
