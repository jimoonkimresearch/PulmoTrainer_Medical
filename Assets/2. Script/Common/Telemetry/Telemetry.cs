using System;
using System.Collections.Generic;
using UnityEngine;

namespace PulmoTrainer.Telemetry
{
    // Main-thread, observation-only bridge. Do not run adapter code or create a session
    // from a game callback: only the project-wide opt-in can start recording.
    public static class Telemetry
    {
        private static TelemetrySession session;
        public static bool Enabled => session != null;
        private static bool keepLegacy = true;
        internal static bool KeepLegacyTextLogs => !Enabled || keepLegacy;
        private const string FailureKey = "Pulmo.LastRecordingFailure";
        internal static double Now => session?.Elapsed ?? 0d;
        internal static PressureTelemetrySource Pressure => session?.Pressure;
        internal static GazeTelemetrySource Gaze => session?.Gaze;

        private static class Names<T> where T : struct, Enum
        {
            internal static readonly Dictionary<T, string> Cache = new Dictionary<T, string>();
        }

        public static string State<T>(T value) where T : struct, Enum
        {
            var cache = Names<T>.Cache;
            if (!cache.TryGetValue(value, out string name)) cache[value] = name = value.ToString();
            return name;
        }

        internal static void Start(string root, float interval, double staleAfterSeconds = 1.0,
            bool keepLegacyTextLogs = true, Clinical.ParticipantRecord registration = null)
        {
            if (Enabled) return;
            keepLegacy = keepLegacyTextLogs;
            try
            {
                string previous = PlayerPrefs.GetString(FailureKey, "");
                if (previous.Length != 0) Debug.LogWarning("[PulmoTelemetry] Last recording failure: " + previous);
            }
            catch (Exception) { /* A preference failure must not prevent starting the CSV files. */ }
            try { session = new TelemetrySession(root, interval, staleAfterSeconds, registration); }
            catch (Exception e) { Fail(e); }
        }

        internal static void Tick()
        {
            try { session?.RecordFrame(); }
            catch (Exception e) { Fail(e); }
        }

        internal static void Pause(bool paused)
        {
            try { session?.Pause(paused); }
            catch (Exception e) { Fail(e); }
        }

        internal static void ExitScene(int handle)
        {
            try { session?.ExitScene(handle); }
            catch (Exception e) { Fail(e); }
        }

        internal static void Stop() => Shutdown("AppQuit");

        internal static void Shutdown(string reason)
        {
            var closing = session;
            session = null;
            try { closing?.Close(reason); }
            catch (Exception e) { ReportFailure(closing, e); }
        }

        private static void Fail(Exception error)
        {
            var failed = session;
            session = null;
            ReportFailure(failed, error);
        }

        private static void ReportFailure(TelemetrySession failed, Exception error)
        {
            TrainingTelemetryLogger.ReportFailure();
            failed?.Abort(error);
            string report = DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture)
                + " " + error.GetType().Name + " " + error.HResult;
            Debug.LogError("[PulmoTelemetry] Recording failed: " + report);
            try
            {
                PlayerPrefs.SetString(FailureKey, report);
                PlayerPrefs.Save();
            }
            catch (Exception) { /* The warning remains visible even when storage is unavailable. */ }
        }

        public static void Bind(ITrainingSource source)
        {
            try { session?.Bind(source); }
            catch (Exception e) { Fail(e); }
        }

        public static void PressureUsed(MonoBehaviour owner, float sensorData) => Pressure?.Read(owner, sensorData);

        public static void RegisterCandidate(MonoBehaviour owner, int minimumStage = 0)
        {
            try { session?.RegisterCandidate(owner, minimumStage); }
            catch (Exception e) { Fail(e); }
        }

        public static void Observe(ITrainingSource source)
        {
            try { session?.Observe(source); }
            catch (Exception e) { Fail(e); }
        }

        public static void BeginAttempt(ITrainingSource source)
        {
            try { session?.BeginAttempt(source); }
            catch (Exception e) { Fail(e); }
        }

        public static void EndAttempt(ITrainingSource source, string reason, float? result = null)
        {
            try { session?.EndAttempt(source, reason, result); }
            catch (Exception e) { Fail(e); }
        }

        public static void ScoreFinalized(ITrainingSource source, float score)
        {
            try { session?.Score(source, score); }
            catch (Exception e) { Fail(e); }
        }

        public static void StageClearTime(ITrainingSource source, float seconds)
        {
            try { session?.StageClearTime(source, seconds); }
            catch (Exception e) { Fail(e); }
        }

        internal static void CalibrationApplied(GameManager manager)
        {
            try { session?.CalibrationApplied(manager); }
            catch (Exception e) { Fail(e); }
        }

        internal static void CompleteTraining()
        {
            try { session?.CompleteTraining(); }
            catch (Exception e) { Fail(e); }
        }

        internal static void GazeEvent(string eventName, string targetId, string reason = null)
            => session?.GazeEvent(eventName, targetId, reason);
    }
}
