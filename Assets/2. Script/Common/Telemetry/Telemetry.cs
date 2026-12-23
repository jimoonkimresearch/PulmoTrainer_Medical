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

        internal static void Start(string root, float interval, double staleAfterSeconds = 1.0)
        {
            if (Enabled) return;
            try { session = new TelemetrySession(root, interval, staleAfterSeconds); }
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

        internal static void Stop()
        {
            var closing = session;
            session = null;
            try { closing?.Dispose(); }
            catch (Exception e) { Debug.LogWarning("Telemetry close: " + e.Message); }
        }

        private static void Fail(Exception error)
        {
            Stop();
            Debug.LogWarning("Training telemetry disabled for this session: " + error.Message);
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
