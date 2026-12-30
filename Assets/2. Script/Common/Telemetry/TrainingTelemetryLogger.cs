using UnityEngine;
using UnityEngine.SceneManagement;
using System.IO;
using PulmoTrainer.Clinical;

namespace PulmoTrainer.Telemetry
{
    // Later than the selector and game LateUpdates; includes coroutine state changes.
    [DefaultExecutionOrder(32000)]
    internal sealed class TrainingTelemetryLogger : MonoBehaviour
    {
        private static TrainingTelemetryLogger owner;
        internal static string LegacyDirectory { get; private set; }
        internal static bool RecordingFailed { get; private set; }
        internal static void ReportFailure() => RecordingFailed = true;
        private static GameObject host;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            owner = null;
            host = null;
            LegacyDirectory = null;
            RecordingFailed = false;
            Telemetry.Shutdown("RuntimeReset");
        }

#if UNITY_EDITOR
        // Keep direct Play on a game scene useful without starting a session on the menu.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void DirectPlay()
        {
            if (SceneManager.GetActiveScene().name != "ClinicalMenu")
                BeginTraining(Application.persistentDataPath, null);
        }
#endif

        internal static void BeginTraining(string root, ParticipantRecord registration)
        {
            if (host != null) return;
            RecordingFailed = false;
            LegacyDirectory = Path.Combine(root, "Log");
            var settings = Resources.Load<TelemetrySettings>("TrainingTelemetrySettings");
            if (settings != null && !settings.RecordTelemetry) return;
            if (settings != null)
                Telemetry.Start(root, settings.FlushInterval, settings.PressureStaleAfterSeconds,
                    settings.KeepLegacyTextLogs, registration);
            else Debug.LogError("[PulmoTelemetry] Missing TrainingTelemetrySettings.");

            host = new GameObject(nameof(TrainingTelemetryLogger));
            DontDestroyOnLoad(host);
            owner = host.AddComponent<TrainingTelemetryLogger>();
            SceneManager.sceneUnloaded += OnSceneUnloaded;
        }

        internal static void EndTraining()
        {
            if (owner != null) owner.Shutdown("ReturnToMenu");
            if (host != null) Destroy(host);
            host = null;
            LegacyDirectory = null;
        }

        private static void OnSceneUnloaded(Scene scene) => Telemetry.ExitScene(scene.handle);
        private void LateUpdate()
        {
            if (owner != this) return;
            Telemetry.Tick();
            if (!Telemetry.Enabled)
            {
                // Do not run OnGUI in normal training or when recording is off.
                RecordingFailed = true;
                gameObject.AddComponent<RecordingFailureNotice>();
                Shutdown("RecordingFailure");
            }
        }
        private void OnApplicationPause(bool paused) { if (owner == this) Telemetry.Pause(paused); }
        private void OnApplicationQuit() => Shutdown("AppQuit");
        private void OnDestroy() => Shutdown("RecorderStopped");

        private void Shutdown(string reason)
        {
            if (owner != this) return;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            owner = null;
            Telemetry.Shutdown(reason);
        }
    }
}
