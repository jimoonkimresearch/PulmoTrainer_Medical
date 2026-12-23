using System;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.SceneManagement;
using Context = PulmoTrainer.Telemetry.TelemetryFiles.Context;

namespace PulmoTrainer.Telemetry
{
    internal sealed class TelemetrySession : IDisposable
    {
        internal PressureTelemetrySource Pressure { get; }
        internal GazeTelemetrySource Gaze { get; } = new GazeTelemetrySource();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        internal double Elapsed => clock.Elapsed.TotalSeconds;

        private readonly TelemetryFiles files;
        private readonly float interval;
        private double nextFlush;
        private ITrainingSource source;
        private int? sceneHandle;
        private string sceneName;
        private bool entered;
        private int lastFrame = -1;
        private TrainingFrame current;
        private string phase, target, lastAvailable;
        private int nextAttempt;
        private int? attempt, previousAttempt;
        private string previousTarget;
        private double attemptStart;
        private int terminalFrame = -1;
        private Context terminal;
        private double terminalDuration;

        internal TelemetrySession(string root, float flushInterval, double staleAfterSeconds = 1.0)
        {
            Pressure = new PressureTelemetrySource(staleAfterSeconds);
            interval = flushInterval;
            nextFlush = interval;
            files = new TelemetryFiles(root);
            Emit("SessionStart");
        }

        private Context Snapshot() => new Context
        {
            Index = Time.frameCount, Scene = sceneName, Attempt = attempt, Target = target, Data = current,
            TrainingStart = files.Run.SessionStartUtc
        };

        private void Emit(string name, string reason = null, float? result = null, string previous = null)
            => files.Enqueue(Snapshot(), Elapsed, name, target, reason, result, previous);

        private Context FrameContext()
        {
            // Exit handlers may clear the set/food, gauge and phase before LateUpdate.
            // Attribute the last observation to the just-ended attempt, not the next one.
            return terminalFrame == Time.frameCount && !attempt.HasValue ? terminal : Snapshot();
        }

        internal void GazeEvent(string eventName, string id, string reason)
            => files.Enqueue(FrameContext(), Elapsed, eventName, id, reason, null, null);

        private void EnsureScene()
        {
            Scene scene = SceneManager.GetActiveScene();
            if (sceneHandle == scene.handle) return;
            if (sceneHandle.HasValue) ExitScene(sceneHandle.Value);
            sceneHandle = scene.handle;
            sceneName = scene.name;
            Pressure.SceneChanged();
        }

        private void EnterScene(in TrainingFrame data)
        {
            if (entered) return;
            entered = true;
            var c = Snapshot();
            c.Data = data;
            files.Enqueue(c, Elapsed, "SceneEnter", null, null, null, null);
        }

        internal void ExitScene(int handle)
        {
            if (sceneHandle != handle) return;
            EnterScene(current);
            var leaving = Snapshot();
            EndStage("SceneExit");
            files.Enqueue(leaving, Elapsed, "SceneExit", leaving.Target, null, null, null);
            entered = false;
            sceneHandle = null;
            sceneName = null;
            source = null;
            current = default;
            Gaze.ResetScene();
            // Unload can precede the next scene's LateUpdate within one Unity
            // frame. Keep that frame's events together until its timestamp exists.
            // Pause/Dispose still drain them even if no more frames are rendered.
            files.Flush(includePending: lastFrame == Time.frameCount);
        }

        internal void Bind(ITrainingSource owner)
        {
            EnsureScene();
            if (source != null && !ReferenceEquals(source, owner)) EndStage("SourceChanged");
            source = owner;
            Observe(owner);
        }

        internal void RegisterCandidate(MonoBehaviour owner, int minimumStage)
        {
            EnsureScene(); // Component.Start may precede its manager's Start.
            Gaze.RegisterCandidate(owner, minimumStage);
        }

        private void EndStage(string reason)
        {
            if (attempt.HasValue) CloseAttempt(reason, null, true);
            if (current.StageIndex.HasValue) Emit("StageEnd", reason);
            terminalFrame = -1;
            previousAttempt = null;
            previousTarget = target = lastAvailable = null;
            current = default;
            Gaze.ResetAttempt(true);
        }

        private void SetPhase(string next)
        {
            if (phase == next) return;
            if (phase != null) Emit(phase == "Inhale" ? "InhaleEnd" : "ExhaleEnd");
            phase = next;
            if (phase != null) Emit(phase == "Inhale" ? "InhaleStart" : "ExhaleStart");
        }

        internal void Observe(ITrainingSource owner, bool begin = false)
        {
            if (owner == null || !ReferenceEquals(owner, source)) return;
            TrainingFrame data = default;
            owner.Capture(ref data);
            EnterScene(data);
            bool stageChanged = current.StageIndex != data.StageIndex;
            if (stageChanged) EndStage("StageTransition");
            string previous = current.GameState;
            current = data;
            target = Gaze.Id(data.ActiveTarget);

            if (stageChanged && data.StageIndex.HasValue) Emit("StageStart");
            if (begin && !attempt.HasValue)
            {
                attempt = ++nextAttempt;
                attemptStart = Elapsed;
                terminalFrame = -1;
                Gaze.ResetAttempt();
                Emit("AttemptStart");
            }
            if (data.GameState != previous) Emit("GameStateChanged", previous: previous);
            string available = data.ActiveTarget != null && data.ActiveTarget.activeInHierarchy ? target : null;
            if (available != null && lastAvailable != available) Emit("TargetAvailable", "Task");
            lastAvailable = available;
            SetPhase(attempt.HasValue ? data.BreathPhase : null);
        }

        internal void BeginAttempt(ITrainingSource owner) => Observe(owner, true);

        internal void EndAttempt(ITrainingSource owner, string reason, float? result)
        {
            if (!ReferenceEquals(source, owner) || !attempt.HasValue) return;
            Observe(owner);
            if (attempt.HasValue) CloseAttempt(reason, result, false);
        }

        private void CloseAttempt(string reason, float? result, bool interrupted)
        {
            SetPhase(null);
            if (reason == "GazeLost")
            {
                Gaze.OnGazeLost();
                Emit("GazeLost");
            }
            terminalFrame = Time.frameCount;
            terminal = Snapshot();
            terminalDuration = Elapsed - attemptStart;
            Emit("AttemptEnd", reason);
            if (!interrupted) Emit("AttemptResult", reason, result);
            previousAttempt = attempt;
            previousTarget = target;
            attempt = null;
        }

        internal void Score(ITrainingSource owner, float score)
        {
            if (!ReferenceEquals(owner, source)) return;
            Observe(owner);
            var c = Snapshot();
            c.Attempt ??= previousAttempt;
            files.Enqueue(c, Elapsed, "ScoreFinalized", target ?? previousTarget, null, score, null);
        }

        internal void RecordFrame()
        {
            if (lastFrame == Time.frameCount) return;
            EnsureScene();
            lastFrame = Time.frameCount;
            if (source is MonoBehaviour behaviour && behaviour == null)
            {
                EndStage("SourceDestroyed");
                source = null;
            }
            Observe(source);
            EnterScene(current);
            var c = FrameContext();
            double now = Elapsed;
            double? duration = attempt.HasValue ? now - attemptStart :
                c.Attempt.HasValue ? terminalDuration : (double?)null;
            files.Frame(c, now, duration, Pressure, Gaze);
            if (now >= nextFlush)
            {
                files.Flush();
                nextFlush = now + interval;
            }
        }

        internal void Pause(bool paused)
        {
            if (paused) files.Flush();
            else Gaze.ResetContinuity();
        }

        public void Dispose()
        {
            try
            {
                if (sceneHandle.HasValue) ExitScene(sceneHandle.Value);
                Emit("SessionEnd");
            }
            finally { files.Dispose(); }
        }
    }
}
