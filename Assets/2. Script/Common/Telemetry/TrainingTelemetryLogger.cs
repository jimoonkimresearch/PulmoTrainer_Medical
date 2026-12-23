using UnityEngine;
using UnityEngine.SceneManagement;

namespace PulmoTrainer.Telemetry
{
    // Later than the selector and game LateUpdates; includes coroutine state changes.
    [DefaultExecutionOrder(32000)]
    internal sealed class TrainingTelemetryLogger : MonoBehaviour
    {
        private static TrainingTelemetryLogger owner;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            owner = null;
            Telemetry.Stop();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Bootstrap()
        {
            if (owner != null) return;
            var settings = Resources.Load<TelemetrySettings>("TrainingTelemetrySettings");
            if (settings == null || !settings.RecordTelemetry) return;
            Telemetry.Start(Application.persistentDataPath, settings.FlushInterval, settings.PressureStaleAfterSeconds);
            if (!Telemetry.Enabled) return;

            var host = new GameObject(nameof(TrainingTelemetryLogger));
            DontDestroyOnLoad(host);
            owner = host.AddComponent<TrainingTelemetryLogger>();
            SceneManager.sceneUnloaded += OnSceneUnloaded;
        }

        private static void OnSceneUnloaded(Scene scene) => Telemetry.ExitScene(scene.handle);
        private void LateUpdate() { if (owner == this) Telemetry.Tick(); }
        private void OnApplicationPause(bool paused) { if (owner == this) Telemetry.Pause(paused); }
        private void OnApplicationQuit() => Shutdown();
        private void OnDestroy() => Shutdown();

        private void Shutdown()
        {
            if (owner != this) return;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            owner = null;
            Telemetry.Stop();
        }
    }
}
