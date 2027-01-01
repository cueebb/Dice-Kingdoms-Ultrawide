using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace DiceKingdomsUltrawide
{
    public sealed class UltrawideController : MonoBehaviour
    {
        private const float BaseAspect = 16f / 9f;

        private readonly struct RectSnapshot
        {
            public readonly RectTransform? Rect;
            public readonly Vector2 AnchorMin;
            public readonly Vector2 AnchorMax;
            public readonly Vector2 OffsetMin;
            public readonly Vector2 OffsetMax;
            public readonly Vector2 AnchoredPosition;
            public readonly Vector2 Pivot;

            public RectSnapshot(RectTransform rect)
            {
                Rect = rect;
                AnchorMin = rect.anchorMin;
                AnchorMax = rect.anchorMax;
                OffsetMin = rect.offsetMin;
                OffsetMax = rect.offsetMax;
                AnchoredPosition = rect.anchoredPosition;
                Pivot = rect.pivot;
            }
        }

        private readonly Dictionary<int, float> _originalOrthoSizes = new();
        private readonly Dictionary<int, float> _originalFovs = new();
        private readonly Dictionary<int, RectSnapshot> _originalRects = new();
        private readonly HashSet<int> _patchedCanvases = new();
        private readonly HashSet<int> _loggedRects = new();

        private string[] _safeZoneKeywords = Array.Empty<string>();
        private string[] _fullBleedExclusions = Array.Empty<string>();
        private string[] _bottomLeftKeywords = Array.Empty<string>();

        private Action<Scene, LoadSceneMode>? _sceneLoadedHandler;
        private int _lastScreenWidth;
        private int _lastScreenHeight;
        private float _nextAuditTime;
        private bool _isActive = true;
        private KeyCode _toggleKey = KeyCode.None;
        private KeyCode _dumpUiKey = KeyCode.None;

        public UltrawideController(IntPtr ptr) : base(ptr) { }

        private void Start()
        {
            _isActive = Plugin.Instance.Enabled.Value;
            ParseHotkeys();
            ParseKeywordLists();

            if (Plugin.Instance.ForceNativeResolution.Value && _isActive)
            {
                ApplyTargetResolution();
            }

            ApplyAllFixes("Startup");

            _sceneLoadedHandler = OnSceneLoaded;
            SceneManager.sceneLoaded += _sceneLoadedHandler;
        }

        private void OnDestroy()
        {
            if (_sceneLoadedHandler != null)
            {
                SceneManager.sceneLoaded -= _sceneLoadedHandler;
                _sceneLoadedHandler = null;
            }
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (Plugin.Instance.DebugLogging.Value)
            {
                Plugin.LoggerInstance.LogInfo($"Scene loaded: {scene.name} ({mode}) — refreshing ultrawide layout.");
            }

            _patchedCanvases.Clear();
            PruneDestroyedRects();
            ApplyAllFixes($"Scene:{scene.name}");
        }

        private void Update()
        {
            if (_dumpUiKey != KeyCode.None && Input.GetKeyDown(_dumpUiKey))
            {
                DumpUiHierarchy();
            }

            if (_toggleKey != KeyCode.None && Input.GetKeyDown(_toggleKey))
            {
                _isActive = !_isActive;
                Plugin.Instance.Enabled.Value = _isActive;
                Plugin.LoggerInstance.LogInfo($"Ultrawide fix toggled {(_isActive ? "ON" : "OFF")}.");

                if (_isActive)
                {
                    if (Plugin.Instance.ForceNativeResolution.Value)
                    {
                        ApplyTargetResolution();
                    }
                    ParseKeywordLists();
                    ApplyAllFixes("HotkeyToggleOn");
                }
                else
                {
                    RestoreCameras();
                    RestoreUiRects();
                }
            }

            if (!_isActive)
                return;

            bool sizeChanged = Screen.width != _lastScreenWidth || Screen.height != _lastScreenHeight;
            if (sizeChanged || Time.unscaledTime >= _nextAuditTime)
            {
                _lastScreenWidth = Screen.width;
                _lastScreenHeight = Screen.height;
                _nextAuditTime = Time.unscaledTime + Mathf.Max(0.25f, Plugin.Instance.ReapplyIntervalSeconds.Value);
                ApplyAllFixes(sizeChanged ? "ResolutionChange" : "PeriodicAudit");
            }
        }

        private void ParseHotkeys()
        {
            _toggleKey = ParseKeyCode(Plugin.Instance.ToggleHotkey.Value, "ToggleHotkey");
            _dumpUiKey = ParseKeyCode(Plugin.Instance.DumpUiHotkey.Value, "DumpUiHotkey");
        }

        private static KeyCode ParseKeyCode(string raw, string settingName)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Equals("None", StringComparison.OrdinalIgnoreCase))
                return KeyCode.None;

            if (Enum.TryParse<KeyCode>(raw, ignoreCase: true, out var parsed))
                return parsed;

            Plugin.LoggerInstance.LogWarning($"Unrecognized {settingName} '{raw}'. Hotkey disabled.");
            return KeyCode.None;
        }

        private void ParseKeywordLists()
        {
            _safeZoneKeywords = SplitKeywords(Plugin.Instance.SafeZoneKeywords.Value);
            _fullBleedExclusions = SplitKeywords(Plugin.Instance.FullBleedExclusions.Value);
            _bottomLeftKeywords = SplitKeywords(Plugin.Instance.BottomLeftKeywords.Value);
        }

        private static string[] SplitKeywords(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return Array.Empty<string>();

            var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries);
            var list = new List<string>(parts.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                string trimmed = parts[i].Trim().ToLowerInvariant();
                if (trimmed.Length > 0)
                    list.Add(trimmed);
            }
            return list.ToArray();
        }

        private static bool MatchesAnyKeyword(string lowerName, string[] keywords)
        {
            for (int i = 0; i < keywords.Length; i++)
            {
                if (lowerName.Contains(keywords[i]))
                    return true;
            }
            return false;
        }

        internal static FullScreenMode ParseFullScreenMode()
        {
            string raw = Plugin.Instance.FullScreenModeSetting.Value;
            if (Enum.TryParse<FullScreenMode>(raw, ignoreCase: true, out var mode))
                return mode;
            return FullScreenMode.FullScreenWindow;
        }

        internal void ApplyTargetResolution()
        {
            int width = Mathf.Max(640, Plugin.Instance.TargetWidth.Value);
            int height = Mathf.Max(480, Plugin.Instance.TargetHeight.Value);
            FullScreenMode mode = ParseFullScreenMode();

            if (Screen.width == width && Screen.height == height && Screen.fullScreenMode == mode)
                return;

            ResolutionPatches.AllowDirectCall = true;
            try
            {
                Screen.SetResolution(width, height, mode);
                if (Plugin.Instance.DebugLogging.Value)
                {
                    Plugin.LoggerInstance.LogInfo($"Applied native resolution: {width}x{height} ({mode}).");
                }
            }
            finally
            {
                ResolutionPatches.AllowDirectCall = false;
            }
        }

        internal void ApplyAllFixes(string reason)
        {
            if (!_isActive)
                return;

            float aspect = Screen.height > 0 ? (float)Screen.width / Screen.height : BaseAspect;
            if (aspect <= 0.01f)
                return;

            ApplyCameraFixes(aspect);
            ApplyCanvasScalerFixes(aspect);

            if (Plugin.Instance.OverrideAspectRatioFitters.Value)
            {
                ApplyAspectRatioFitterFixes(aspect);
            }

            if (Plugin.Instance.DebugLogging.Value && reason != "PeriodicAudit")
            {
                Plugin.LoggerInstance.LogInfo(
                    $"Applied ultrawide fixes ({reason}) for {Screen.width}x{Screen.height} (aspect {aspect:F3})."
                );
            }
        }

        private void ApplyCameraFixes(float aspect)
        {
            var cameras = Camera.allCameras;
            if (cameras == null)
                return;

            string fovMode = Plugin.Instance.FovMode.Value;

            for (int i = 0; i < cameras.Length; i++)
            {
                var cam = cameras[i];
                if (cam == null)
                    continue;

                int id = cam.GetInstanceID();

                // Strip forced black-bar pillarboxing/letterboxing rects while sparing small minimap/RT cameras
                if (Plugin.Instance.RemoveCameraBlackBars.Value)
                {
                    Rect r = cam.rect;
                    bool looksClipped = r.width < 0.999f || r.height < 0.999f || r.x > 0.001f || r.y > 0.001f;
                    bool isPrimaryViewport = cam.targetTexture == null && r.width > 0.45f && r.height > 0.45f;
                    if (looksClipped && isPrimaryViewport)
                    {
                        cam.rect = new Rect(0f, 0f, 1f, 1f);
                        if (Plugin.Instance.DebugLogging.Value)
                        {
                            Plugin.LoggerInstance.LogInfo($"Expanded camera rect on '{cam.name}' from {r} to full viewport.");
                        }
                    }
                }

                if (cam.targetTexture != null || !cam.enabled)
                    continue;

                if (cam.orthographic)
                {
                    if (Plugin.Instance.AdjustOrthographicSize.Value && aspect > BaseAspect)
                    {
                        if (!_originalOrthoSizes.ContainsKey(id))
                            _originalOrthoSizes[id] = cam.orthographicSize;

                        cam.orthographicSize = _originalOrthoSizes[id];
                    }
                }
                else
                {
                    if (!_originalFovs.ContainsKey(id))
                        _originalFovs[id] = cam.fieldOfView;

                    float baseFov = Plugin.Instance.BaseVerticalFov.Value > 0f
                        ? Plugin.Instance.BaseVerticalFov.Value
                        : _originalFovs[id];

                    if (fovMode == "custom_multiplier")
                    {
                        float mult = Mathf.Clamp(Plugin.Instance.FovMultiplier.Value, 0.5f, 1.8f);
                        cam.fieldOfView = Mathf.Clamp(baseFov * mult, 20f, 125f);
                    }
                    else if (fovMode == "hor_plus")
                    {
                        // Holding vertical FOV steady on Unity perspective cameras yields Hor+ lateral expansion
                        cam.fieldOfView = Mathf.Clamp(baseFov, 20f, 125f);
                    }
                    else
                    {
                        cam.fieldOfView = _originalFovs[id];
                    }
                }
            }
        }

        private void ApplyCanvasScalerFixes(float aspect)
        {
            var scalers = UnityEngine.Object.FindObjectsOfType<CanvasScaler>(true);
            if (scalers == null)
                return;

            string modeSetting = Plugin.Instance.CanvasMatchMode.Value;
            Vector2 refRes = new Vector2(
                Plugin.Instance.ReferenceWidth.Value,
                Plugin.Instance.ReferenceHeight.Value
            );

            for (int i = 0; i < scalers.Length; i++)
            {
                var scaler = scalers[i];
                if (scaler == null || scaler.uiScaleMode != CanvasScaler.ScaleMode.ScaleWithScreenSize)
                    continue;

                ResolutionPatches.ApplyScalerSettings(scaler, modeSetting, refRes);

                int id = scaler.GetInstanceID();
                if (!_patchedCanvases.Contains(id))
                {
                    _patchedCanvases.Add(id);
                    if (Plugin.Instance.DebugLogging.Value)
                    {
                        Plugin.LoggerInstance.LogInfo(
                            $"Configured CanvasScaler on '{scaler.gameObject.name}' ({scaler.screenMatchMode}, match={scaler.matchWidthOrHeight:F2})."
                        );
                    }
                }

                var rootCanvas = scaler.GetComponent<Canvas>();
                if (rootCanvas != null && rootCanvas.isRootCanvas && aspect > BaseAspect + 0.01f)
                {
                    float safeRatio = Mathf.Clamp01(BaseAspect / aspect);
                    float margin = (1f - safeRatio) * 0.5f;
                    ApplyUiAnchorFixes(rootCanvas, margin);
                }
            }
        }

        private void ApplyUiAnchorFixes(Canvas canvas, float margin)
        {
            var rootRect = canvas.GetComponent<RectTransform>();
            if (rootRect == null)
                return;

            bool constrainRoots = Plugin.Instance.ConstrainHudTo16x9.Value;
            string bottomMode = (Plugin.Instance.BottomLeftFixMode.Value ?? "safezone_16x9").Trim().ToLowerInvariant();
            float offsetThreshold = Math.Max(0f, Plugin.Instance.BottomLeftOffsetThreshold.Value);

            if (!constrainRoots && bottomMode == "off")
                return;

            WalkUiTree(rootRect, depth: 0, maxDepth: 5, margin, constrainRoots, bottomMode, offsetThreshold);
        }

        private void WalkUiTree(
            RectTransform parent,
            int depth,
            int maxDepth,
            float margin,
            bool constrainRoots,
            string bottomMode,
            float offsetThreshold)
        {
            if (parent == null || depth >= maxDepth)
                return;

            int childCount = parent.childCount;
            for (int i = 0; i < childCount; i++)
            {
                var childTransform = parent.GetChild(i);
                if (childTransform == null)
                    continue;

                var child = childTransform.GetComponent<RectTransform>();
                if (child == null)
                    continue;

                string lowerName = child.name.ToLowerInvariant();
                if (MatchesAnyKeyword(lowerName, _fullBleedExclusions))
                    continue;

                var orig = GetOrSnapshotRect(child);

                // 1) Clamp full-stretch root HUD containers to centered 16:9 safe zone.
                // Stopping recursion here prevents double-shifting descendants inside the clamped container.
                bool isFullStretch = orig.AnchorMin.x <= 0.02f && orig.AnchorMax.x >= 0.98f;
                if (constrainRoots && depth == 0 && isFullStretch && MatchesAnyKeyword(lowerName, _safeZoneKeywords))
                {
                    child.anchorMin = new Vector2(margin, orig.AnchorMin.y);
                    child.anchorMax = new Vector2(1f - margin, orig.AnchorMax.y);
                    child.offsetMin = new Vector2(orig.OffsetMin.x, orig.OffsetMin.y);
                    child.offsetMax = new Vector2(orig.OffsetMax.x, orig.OffsetMax.y);
                    LogRectFixOnce(child, $"Clamped root HUD '{child.name}' to 16:9 safe zone (margin={margin:F3}).");
                    continue;
                }

                // 2) Fix bottom-left anchored menus (e.g. Level 1/2/3 building lists, keyhints/rotate prompts)
                // that stayed pinned to the left edge or offset relative to (0,0) on ultrawide displays.
                if (bottomMode != "off")
                {
                    bool parentHasLayout = parent.GetComponent<LayoutGroup>() != null;
                    bool isBottomLeftAnchor = orig.AnchorMin.x <= 0.05f && orig.AnchorMax.x <= 0.05f && orig.AnchorMax.y <= 0.40f;

                    if (!parentHasLayout && isBottomLeftAnchor)
                    {
                        bool nameMatches = MatchesAnyKeyword(lowerName, _bottomLeftKeywords);
                        bool offsetLooksCentered = orig.AnchoredPosition.x >= offsetThreshold;

                        if (nameMatches || offsetLooksCentered)
                        {
                            if (bottomMode == "force_center")
                            {
                                child.pivot = new Vector2(0.5f, orig.Pivot.y);
                                child.anchorMin = new Vector2(0.5f, orig.AnchorMin.y);
                                child.anchorMax = new Vector2(0.5f, orig.AnchorMax.y);
                                child.anchoredPosition = new Vector2(0f, orig.AnchoredPosition.y);
                                LogRectFixOnce(child, $"Centered bottom-left menu '{GetTransformPath(child)}' to bottom-center.");
                            }
                            else
                            {
                                // safezone_16x9: shift anchor horizontally by the 16:9 side margin while keeping
                                // original anchoredPosition.x intact so animations and sibling layouts still work.
                                child.anchorMin = new Vector2(orig.AnchorMin.x + margin, orig.AnchorMin.y);
                                child.anchorMax = new Vector2(orig.AnchorMax.x + margin, orig.AnchorMax.y);
                                LogRectFixOnce(child, $"Shifted bottom-left menu '{GetTransformPath(child)}' into 16:9 safe zone (+{margin:F3}).");
                            }
                            // Stop descending into this subtree so sibling items inside it don't get double-shifted
                            continue;
                        }
                    }
                }

                // Continue scanning nested panels inside unconstrained containers
                WalkUiTree(child, depth + 1, maxDepth, margin, constrainRoots, bottomMode, offsetThreshold);
            }
        }

        private RectSnapshot GetOrSnapshotRect(RectTransform rect)
        {
            int id = rect.GetInstanceID();
            if (!_originalRects.TryGetValue(id, out var snap))
            {
                snap = new RectSnapshot(rect);
                _originalRects[id] = snap;
            }
            return snap;
        }

        private void LogRectFixOnce(RectTransform rect, string message)
        {
            if (!Plugin.Instance.DebugLogging.Value)
                return;

            int id = rect.GetInstanceID();
            if (_loggedRects.Add(id))
            {
                Plugin.LoggerInstance.LogInfo(message);
            }
        }

        private void PruneDestroyedRects()
        {
            var deadIds = new List<int>();
            foreach (var kvp in _originalRects)
            {
                if (kvp.Value.Rect == null)
                    deadIds.Add(kvp.Key);
            }
            for (int i = 0; i < deadIds.Count; i++)
            {
                _originalRects.Remove(deadIds[i]);
                _loggedRects.Remove(deadIds[i]);
            }
        }

        private void RestoreUiRects()
        {
            foreach (var kvp in _originalRects)
            {
                var snap = kvp.Value;
                if (snap.Rect == null)
                    continue;

                snap.Rect.pivot = snap.Pivot;
                snap.Rect.anchorMin = snap.AnchorMin;
                snap.Rect.anchorMax = snap.AnchorMax;
                snap.Rect.offsetMin = snap.OffsetMin;
                snap.Rect.offsetMax = snap.OffsetMax;
                snap.Rect.anchoredPosition = snap.AnchoredPosition;
            }
            _loggedRects.Clear();
        }

        private static string GetTransformPath(Transform transform)
        {
            var parts = new List<string>();
            Transform? current = transform;
            while (current != null)
            {
                parts.Add(current.name);
                current = current.parent;
            }
            parts.Reverse();
            return string.Join("/", parts);
        }

        private void DumpUiHierarchy()
        {
            var scalers = UnityEngine.Object.FindObjectsOfType<CanvasScaler>(true);
            if (scalers == null || scalers.Length == 0)
            {
                Plugin.LoggerInstance.LogInfo("[UI Dump] No CanvasScaler objects found.");
                return;
            }

            Plugin.LoggerInstance.LogInfo($"[UI Dump] Scanning {scalers.Length} CanvasScaler(s) at {Screen.width}x{Screen.height}:");
            for (int i = 0; i < scalers.Length; i++)
            {
                var canvas = scalers[i]?.GetComponent<Canvas>();
                if (canvas == null || !canvas.isRootCanvas)
                    continue;

                var rootRect = canvas.GetComponent<RectTransform>();
                if (rootRect == null)
                    continue;

                Plugin.LoggerInstance.LogInfo($"  Canvas '{canvas.name}' size={rootRect.rect.size} active={canvas.gameObject.activeInHierarchy}");
                DumpRectChildren(rootRect, depth: 1, maxDepth: 4);
            }
        }

        private static void DumpRectChildren(RectTransform parent, int depth, int maxDepth)
        {
            if (depth > maxDepth)
                return;

            string indent = new string(' ', depth * 2);
            for (int i = 0; i < parent.childCount; i++)
            {
                var child = parent.GetChild(i)?.GetComponent<RectTransform>();
                if (child == null)
                    continue;

                // Log top-level containers and any bottom-anchored elements for easy keyword tuning
                bool interesting = depth <= 2 || child.anchorMax.y <= 0.40f;
                if (interesting)
                {
                    Plugin.LoggerInstance.LogInfo(
                        $"{indent}- {child.name} | active={child.gameObject.activeInHierarchy} | anchor=({child.anchorMin.x:F2},{child.anchorMin.y:F2})-({child.anchorMax.x:F2},{child.anchorMax.y:F2}) | pos={child.anchoredPosition} | size={child.sizeDelta}"
                    );
                }

                DumpRectChildren(child, depth + 1, maxDepth);
            }
        }

        private static void ApplyAspectRatioFitterFixes(float aspect)
        {
            var fitters = UnityEngine.Object.FindObjectsOfType<AspectRatioFitter>(true);
            if (fitters == null)
                return;

            for (int i = 0; i < fitters.Length; i++)
            {
                var fitter = fitters[i];
                if (fitter == null || !fitter.enabled)
                    continue;

                if (Mathf.Abs(fitter.aspectRatio - BaseAspect) < 0.05f)
                {
                    fitter.aspectRatio = aspect;
                }
            }
        }

        private void RestoreCameras()
        {
            var cameras = Camera.allCameras;
            if (cameras == null)
                return;

            for (int i = 0; i < cameras.Length; i++)
            {
                var cam = cameras[i];
                if (cam == null)
                    continue;

                int id = cam.GetInstanceID();
                if (_originalOrthoSizes.TryGetValue(id, out float origOrtho))
                    cam.orthographicSize = origOrtho;
                if (_originalFovs.TryGetValue(id, out float origFov))
                    cam.fieldOfView = origFov;
            }
        }
    }
}
