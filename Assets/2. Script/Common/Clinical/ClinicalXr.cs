using System;
using System.Collections;
using UnityEngine;
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
using Google.XR.Cardboard;
using UnityEngine.XR;
using UnityEngine.XR.Management;
#endif

namespace PulmoTrainer.Clinical
{
    // The launcher is the sole owner of manual XR startup and shutdown.
    internal sealed class ClinicalXr
    {
        internal bool Ready { get; private set; }
        internal static bool Landscape
        {
            get
            {
                if (Screen.width <= Screen.height) return false;
#if UNITY_EDITOR
                return true;
#else
                return Screen.orientation == ScreenOrientation.LandscapeLeft ||
                       Screen.orientation == ScreenOrientation.LandscapeRight;
#endif
            }
        }

        internal static void Portrait()
        {
#if UNITY_EDITOR
            ClinicalGameView.SetLandscape(false);
#else
            Screen.orientation = ScreenOrientation.Portrait;
#endif
        }

        internal static void AllowRotation()
        {
#if UNITY_EDITOR
            ClinicalGameView.SetLandscape(true);
#else
            Screen.autorotateToPortrait = true;
            Screen.autorotateToPortraitUpsideDown = false;
            Screen.autorotateToLandscapeLeft = true;
            Screen.autorotateToLandscapeRight = true;
            Screen.orientation = ScreenOrientation.AutoRotation;
#endif
        }

        internal IEnumerator StartAndCenter(float timeout)
        {
            Ready = false;
            if (!Landscape) yield break;
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
            ScreenOrientation orientation = Screen.orientation;
            Screen.orientation = orientation;
            yield return null;
            if (!Landscape || Screen.orientation != orientation) yield break;
            manager = XRGeneralSettings.Instance != null ? XRGeneralSettings.Instance.Manager : null;
            if (manager == null) yield break;
            double deadline = Time.realtimeSinceStartupAsDouble + timeout;
            if (!manager.isInitializationComplete)
            {
                var loader = manager.InitializeLoader();
                while (loader.MoveNext())
                {
                    if (Time.realtimeSinceStartupAsDouble > deadline) yield break;
                    yield return loader.Current;
                }
            }
            if (!manager.isInitializationComplete || !(manager.activeLoader is Google.XR.Cardboard.XRLoader))
                yield break;
            manager.StartSubsystems();
            var display = manager.activeLoader.GetLoadedSubsystem<XRDisplaySubsystem>();
            var input = manager.activeLoader.GetLoadedSubsystem<XRInputSubsystem>();
            int validFrames = 0;
            while (Time.realtimeSinceStartupAsDouble < deadline)
            {
                yield return null;
                if (!Landscape || Screen.orientation != orientation) yield break;
                if (!Application.isFocused || display == null || !display.running ||
                    input == null || !input.running)
                {
                    validFrames = 0;
                    continue;
                }
                Api.UpdateScreenParams();
                validFrames = HasCenterPose() ? validFrames + 1 : 0;
                if (validFrames < 3) continue;
                Api.Recenter();
                yield return null;
                Ready = Application.isFocused && Landscape && Screen.orientation == orientation &&
                    display.running && input.running && HasCenterPose();
                yield break;
            }
#elif UNITY_EDITOR
            // Exercise the menu and Windows simulation without a mobile XR loader.
            yield return null;
            Ready = Landscape;
#endif
        }

#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
        private XRManagerSettings manager;

        private static bool HasCenterPose()
        {
            // Cardboard advertises centerEyeRotation on the head device, but
            // not every plugin version publishes the optional isTracked flag.
            var device = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            if (!device.isValid || (device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) && !tracked))
                return false;
            if (!device.TryGetFeatureValue(CommonUsages.centerEyeRotation, out Quaternion q)) return false;
            float norm = Quaternion.Dot(q, q);
            return norm > 0.9f && norm < 1.1f;
        }
#endif

        internal void Stop()
        {
            Ready = false;
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
            var xr = manager;
            manager = null;
            if (xr == null || !xr.isInitializationComplete) return;
            // DeinitializeLoader stops the subsystems before unloading the plugin.
            try { xr.DeinitializeLoader(); }
            catch (Exception ex) { Debug.LogError("XR shutdown: " + ex.GetType().Name); }
#endif
        }
    }
}
