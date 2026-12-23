using UnityEngine;

namespace PulmoTrainer.Telemetry
{
    // One switch for the whole clinical build, including direct Play.
    public sealed class TelemetrySettings : ScriptableObject
    {
        [SerializeField, Tooltip("Enable separate head-gaze and breath telemetry for the next session.")]
        private bool recordTelemetry = true;
        [SerializeField, Min(0.25f)] private float flushIntervalSeconds = 2f;
        [SerializeField, Min(0.01f), Tooltip("Quality flag only. Never changes the pressure used by gameplay.")]
        private float pressureStaleAfterSeconds = 1f;

        internal bool RecordTelemetry => recordTelemetry;
        internal float FlushInterval => Mathf.Clamp(flushIntervalSeconds, 0.25f, 60f);
        internal float PressureStaleAfterSeconds => Mathf.Max(0.01f, pressureStaleAfterSeconds);
    }
}
