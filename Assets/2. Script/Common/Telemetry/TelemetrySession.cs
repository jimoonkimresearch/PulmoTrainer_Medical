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
        private readonly TrainingProgress progress = new TrainingProgress();
        private double phaseStart, trainingStart, pauseStart;
        private bool paused, closing;

        internal TelemetrySession(string root, float flushInterval, double staleAfterSeconds = 1.0,
            Clinical.ParticipantRecord registration = null)
        {
            Pressure = new PressureTelemetrySource(staleAfterSeconds);
            interval = flushInterval;
            nextFlush = interval;
            files = new TelemetryFiles(root, registration);
            try
            {
                Emit("SessionStart");
                files.Flush();
            }
            catch (Exception error) { Abort(error); throw; }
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
            double now = Elapsed;
            if (phase != null)
                files.Enqueue(Snapshot(), now, phase == "Inhale" ? "InhaleEnd" : "ExhaleEnd",
                    target, null, null, null, now - phaseStart);
            phase = next;
            phaseStart = now;
            if (phase != null)
                files.Enqueue(Snapshot(), now, phase == "Inhale" ? "InhaleStart" : "ExhaleStart",
                    target, null, null, null);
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
                if (files.Run.SessionStartUtc == null)
                {
                    files.Run.BeginTraining();
                    trainingStart = attemptStart;
                    files.Enqueue(Snapshot(), attemptStart, "TrainingStarted", target, "FirstAttempt", null, null);
                }
                files.Enqueue(Snapshot(), attemptStart, "AttemptStart", target, null, null, null);
                if (nextAttempt == 1) files.Flush();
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
            double now = Elapsed;
            terminalDuration = now - attemptStart;
            files.Enqueue(terminal, now, "AttemptEnd", target, reason, null, null, terminalDuration);
            if (!interrupted)
            {
                Emit("AttemptResult", reason, result);
                if (current.GameId == "BreathTest")
                    progress.MeasurementEnded(current.StageIndex, reason);
            }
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
            if (c.Attempt.HasValue && progress.StageScored(current.GameId, current.StageIndex))
            {
                files.Enqueue(c, Elapsed, "GameCompleted", target ?? previousTarget, "FinalStageScored", score, null);
                files.Flush();
            }
        }

        internal void StageClearTime(ITrainingSource owner, float seconds)
        {
            if (!ReferenceEquals(owner, source)) return;
            // The BreathTest finish handler is between its flag and its round
            // increment here. Use the last observed stage, not a transient index.
            var c = Snapshot();
            c.Attempt ??= previousAttempt;
            files.Enqueue(c, Elapsed, "StageClearTime", target ?? previousTarget, null, null, null,
                clearTime: seconds);
        }

        internal void CalibrationApplied(GameManager manager)
        {
            if (manager == null || manager != GameManager.instance) return;
            Pressure.CalibrationApplied(manager);
            progress.AppliedCalibration();
            var values = new Calibration.BreathCalibration(manager.maxIntake, manager.maxInhalePressure,
                manager.maxFvc, manager.maxExhalePressure, manager.maxFev1);
            files.Enqueue(Snapshot(), Elapsed, "CalibrationApplied", target, "BreathTest3", null, null,
                calibration: values);
            files.Flush();
        }

        internal void CompleteTraining()
        {
            if (files.Run.State != null) return;
            bool assigned = files.Run.Number.HasValue;
            bool confirmed = assigned && progress.IsVerified && !attempt.HasValue && GameManager.instance != null;
            Seal(confirmed ? "Completed" : "Unconfirmed",
                confirmed ? "TrainingCompleted" : "TrainingUnconfirmed",
                confirmed ? "VerifiedSequence" : assigned ? "IncompleteEvidence" : "Unassigned");
        }

        private void Seal(string state, string name, string reason)
        {
            double now = Elapsed;
            files.Enqueue(Snapshot(), now, name, target, reason, null, null,
                files.Run.SessionStartUtc == null ? (double?)null : now - trainingStart);
            files.Flush(durable: true);
            files.Run.Seal(state, reason);
        }

        internal void RecordFrame()
        {
            if (paused || lastFrame == Time.frameCount) return;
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
            if (this.paused == paused) return;
            this.paused = paused;
            double now = Elapsed;
            if (paused)
            {
                pauseStart = now;
                files.Enqueue(Snapshot(), now, "AppPaused", target, null, null, null);
            }
            else
            {
                Gaze.ResetContinuity();
                files.Enqueue(Snapshot(), now, "AppResumed", target, null, null, null, now - pauseStart);
            }
            files.Flush(durable: paused);
        }

        internal void Abort(Exception error)
        {
            files.Run.MarkFailure(error);
            if (closing) return;
            closing = true;
            try { files.Dispose(); } catch (Exception) { /* Preserve the initial failure. */ }
        }

        public void Dispose() => Close("AppQuit");

        internal void Close(string reason)
        {
            if (closing) return;
            closing = true;
            try
            {
                if (attempt.HasValue) CloseAttempt(reason, null, true);
                if (files.Run.State == null)
                {
                    bool started = files.Run.SessionStartUtc != null;
                    Seal(started ? "Interrupted" : "NotStarted",
                        started ? "TrainingInterrupted" : "TrainingNotStarted", reason);
                }
                if (sceneHandle.HasValue) ExitScene(sceneHandle.Value);
                Emit("SessionEnd", files.Run.State);
                files.Flush(durable: true);
            }
            finally { files.Dispose(); }
        }
    }
}
