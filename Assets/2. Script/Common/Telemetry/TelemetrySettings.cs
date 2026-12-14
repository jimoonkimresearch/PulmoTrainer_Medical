using UnityEngine;

namespace PulmoTrainer.Telemetry
{
    // One project-wide opt-in, read once before the first scene (including direct Play).
    public sealed class TelemetrySettings : ScriptableObject
    {
        [SerializeField, Tooltip("Enable separate head-gaze and breath telemetry for the next session.")]
        private bool recordTelemetry = false;
        [SerializeField, Min(0.25f)] private float flushIntervalSeconds = 2f;

        internal bool RecordTelemetry => recordTelemetry;
        internal float FlushInterval => Mathf.Clamp(flushIntervalSeconds, 0.25f, 60f);
    }
}
