using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.UI;

namespace DiceKingdomsUltrawide
{
    [HarmonyPatch]
    internal static class ResolutionPatches
    {
        internal static bool AllowDirectCall;

        private static readonly (int Width, int Height)[] UltrawidePresets =
        {
            (2560, 1080),
            (3440, 1440),
            (3840, 1600),
            (5120, 1440),
            (5120, 2160),
        };

        internal static void ApplyScalerSettings(CanvasScaler scaler, string modeSetting, Vector2 refRes)
        {
            if (scaler == null || scaler.uiScaleMode != CanvasScaler.ScaleMode.ScaleWithScreenSize)
                return;

            scaler.referenceResolution = refRes;

            switch (modeSetting)
            {
                case "expand":
                    scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
                    break;
                case "match_height":
                    scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                    scaler.matchWidthOrHeight = 1.0f;
                    break;
                case "match_width":
                    scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                    scaler.matchWidthOrHeight = 0.0f;
                    break;
                default:
                    scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                    scaler.matchWidthOrHeight = Mathf.Clamp01(Plugin.Instance.MatchWidthOrHeight.Value);
                    break;
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Screen), nameof(Screen.SetResolution), new[] { typeof(int), typeof(int), typeof(FullScreenMode) })]
        private static void SetResolutionModePrefix(ref int width, ref int height, ref FullScreenMode fullscreenMode)
        {
            if (AllowDirectCall || Plugin.Instance == null || !Plugin.Instance.Enabled.Value)
                return;

            if (!Plugin.Instance.ForceNativeResolution.Value)
                return;

            int targetW = Plugin.Instance.TargetWidth.Value;
            int targetH = Plugin.Instance.TargetHeight.Value;

            if (width != targetW || height != targetH)
            {
                if (Plugin.Instance.DebugLogging.Value)
                {
                    Plugin.LoggerInstance.LogInfo(
                        $"Intercepted Screen.SetResolution({width}x{height}, {fullscreenMode}) -> forcing {targetW}x{targetH}."
                    );
                }
                width = targetW;
                height = targetH;
                fullscreenMode = UltrawideController.ParseFullScreenMode();
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Screen), nameof(Screen.SetResolution), new[] { typeof(int), typeof(int), typeof(bool) })]
        private static void SetResolutionBoolPrefix(ref int width, ref int height, ref bool fullscreen)
        {
            if (AllowDirectCall || Plugin.Instance == null || !Plugin.Instance.Enabled.Value)
                return;

            if (!Plugin.Instance.ForceNativeResolution.Value)
                return;

            width = Plugin.Instance.TargetWidth.Value;
            height = Plugin.Instance.TargetHeight.Value;
            fullscreen = UltrawideController.ParseFullScreenMode() != FullScreenMode.Windowed;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Screen), nameof(Screen.resolutions), MethodType.Getter)]
        private static void ResolutionsGetterPostfix(ref Il2CppStructArray<Resolution> __result)
        {
            if (Plugin.Instance == null || !Plugin.Instance.Enabled.Value || !Plugin.Instance.InjectResolutionEntries.Value)
                return;

            try
            {
                var list = new List<Resolution>();
                var seen = new HashSet<long>();

                int currentRefresh = Math.Max(60, Screen.currentResolution.refreshRate);

                if (__result != null)
                {
                    for (int i = 0; i < __result.Length; i++)
                    {
                        var r = __result[i];
                        long key = ((long)r.width << 32) | (uint)r.height;
                        if (seen.Add(key))
                        {
                            list.Add(r);
                        }
                    }
                }

                TryAddResolution(list, seen, Plugin.Instance.TargetWidth.Value, Plugin.Instance.TargetHeight.Value, currentRefresh);

                int maxW = Math.Max(Display.main.systemWidth, Plugin.Instance.TargetWidth.Value);
                int maxH = Math.Max(Display.main.systemHeight, Plugin.Instance.TargetHeight.Value);

                foreach (var preset in UltrawidePresets)
                {
                    if (preset.Width <= maxW && preset.Height <= maxH)
                    {
                        TryAddResolution(list, seen, preset.Width, preset.Height, currentRefresh);
                    }
                }

                list.Sort((a, b) =>
                {
                    int cmp = a.width.CompareTo(b.width);
                    return cmp != 0 ? cmp : a.height.CompareTo(b.height);
                });

                var output = new Il2CppStructArray<Resolution>(list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    output[i] = list[i];
                }
                __result = output;
            }
            catch (Exception ex)
            {
                Plugin.LoggerInstance.LogDebug($"Screen.resolutions postfix skipped: {ex.Message}");
            }
        }

        private static void TryAddResolution(List<Resolution> list, HashSet<long> seen, int width, int height, int refresh)
        {
            long key = ((long)width << 32) | (uint)height;
            if (!seen.Add(key))
                return;

            var res = new Resolution
            {
                width = width,
                height = height,
                refreshRate = Plugin.Instance.UnlockRefreshRate.Value ? refresh : 60,
            };
            list.Add(res);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(CanvasScaler), "OnEnable")]
        private static void CanvasScalerOnEnablePostfix(CanvasScaler __instance)
        {
            if (Plugin.Instance == null || !Plugin.Instance.Enabled.Value || __instance == null)
                return;

            var refRes = new Vector2(
                Plugin.Instance.ReferenceWidth.Value,
                Plugin.Instance.ReferenceHeight.Value
            );
            ApplyScalerSettings(__instance, Plugin.Instance.CanvasMatchMode.Value, refRes);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Camera), nameof(Camera.rect), MethodType.Setter)]
        private static void CameraRectSetterPrefix(Camera __instance, ref Rect value)
        {
            if (Plugin.Instance == null || !Plugin.Instance.Enabled.Value || !Plugin.Instance.RemoveCameraBlackBars.Value)
                return;

            if (__instance == null || __instance.targetTexture != null)
                return;

            bool isFullishViewport = value.width > 0.45f && value.height > 0.45f;
            bool isClipped = value.width < 0.999f || value.height < 0.999f || value.x > 0.001f || value.y > 0.001f;

            if (isFullishViewport && isClipped)
            {
                value = new Rect(0f, 0f, 1f, 1f);
            }
        }
    }
}
