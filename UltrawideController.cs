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

        private readonly Dictionary<int, float> _originalOrthoSizes = new();
        private readonly Dictionary<int, float> _originalFovs = new();
        private readonly HashSet<int> _patchedCanvases = new();

        private Action<Scene, LoadSceneMode>? _sceneLoadedHandler;
        private int _lastScreenWidth;
        private int _lastScreenHeight;
        private float _nextAuditTime;
        private bool _isActive = true;
        private KeyCode _toggleKey = KeyCode.None;

        public UltrawideController(IntPtr ptr) : base(ptr) { }

        private void Start()
        {
            _isActive = Plugin.Instance.Enabled.Value;
            ParseHotkey();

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
            ApplyAllFixes($"Scene:{scene.name}");
        }

        private void Update()
        {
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
                    ApplyAllFixes("HotkeyToggleOn");
                }
                else
                {
                    RestoreCameras();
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

        private void ParseHotkey()
        {
            string raw = Plugin.Instance.ToggleHotkey.Value;
            if (string.IsNullOrWhiteSpace(raw) || raw.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                _toggleKey = KeyCode.None;
                return;
            }

            if (Enum.TryParse<KeyCode>(raw, ignoreCase: true, out var parsed))
            {
                _toggleKey = parsed;
            }
            else
            {
                _toggleKey = KeyCode.None;
                Plugin.LoggerInstance.LogWarning($"Unrecognized ToggleHotkey '{raw}'. Hotkey disabled.");
            }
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
            var scalers = UnityEngine.Object.FindObjectsOfType<CanvasScaler>(includeInactive: true);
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

                if (Plugin.Instance.ConstrainHudTo16x9.Value && aspect > BaseAspect + 0.01f)
                {
                    ConstrainSafeZone(scaler.GetComponent<Canvas>(), aspect);
                }
            }
        }

        private static void ConstrainSafeZone(Canvas? canvas, float aspect)
        {
            if (canvas == null || !canvas.isRootCanvas)
                return;

            var rect = canvas.GetComponent<RectTransform>();
            if (rect == null)
                return;

            float safeRatio = Mathf.Clamp01(BaseAspect / aspect);
            float margin = (1f - safeRatio) * 0.5f;

            for (int i = 0; i < rect.childCount; i++)
            {
                var child = rect.GetChild(i) as RectTransform;
                if (child == null)
                    continue;

                string lowerName = child.name.ToLowerInvariant();
                if (lowerName.Contains("background") || lowerName.Contains("backdrop") || lowerName.Contains("fade") || lowerName.Contains("blocker"))
                    continue;

                bool isFullStretch = child.anchorMin.x <= 0.01f && child.anchorMax.x >= 0.99f;
                if (!isFullStretch)
                    continue;

                if (lowerName.Contains("hud") || lowerName.Contains("safezone") || lowerName.Contains("topbar") || lowerName.Contains("bottombar"))
                {
                    child.anchorMin = new Vector2(margin, child.anchorMin.y);
                    child.anchorMax = new Vector2(1f - margin, child.anchorMax.y);
                    child.offsetMin = new Vector2(0f, child.offsetMin.y);
                    child.offsetMax = new Vector2(0f, child.offsetMax.y);
                }
            }
        }

        private static void ApplyAspectRatioFitterFixes(float aspect)
        {
            var fitters = UnityEngine.Object.FindObjectsOfType<AspectRatioFitter>(includeInactive: true);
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
