using System;
using System.Collections.Generic;
using System.IO;

namespace PulmoTrainer.Telemetry
{
    // Events capture their original context and instant immediately. At LateUpdate
    // they also get the matching frame timestamp, without backfilling any labels.
    internal sealed class TelemetryFiles : IDisposable
    {
        private const string Version = "2.0";
        private const string Common = "sessionId,schemaVersion,appVersion,frameIndex,elapsedTimeSec," +
            "sceneId,gameId,stageIndex,attemptId,gameState,activeTaskTargetId," +
            "participantCode,participantStatus,sessionNumber,sessionStartUtc,runStartUtc";
        private const string Frames = Common + ",frameCaptureElapsedSec,deltaTimeSec,attemptElapsedTimeSec,breathPhase,taskWindowActive," +
            "trainingStatus," + PressureTelemetrySource.Columns + "," + GazeTelemetrySource.Columns +
            ",currentProgress,currentScore,targetValue,respiratoryDifficultyMultiplier,attentionDifficultyParameter," +
            "rocketHeight,performanceRatio,finalGoalHeight,riseSpeed,activeCandleSetId,extinguishedCount," +
            "attemptedSetCount,DoseProgress,activeFoodTargetId,foodIntakeProgress,completedTargetCount," +
            "measurementPhase,measurementRound,inhaleSum,exhaleSum,fev1,inhalePeak,exhalePeak";
        private const string Events = Common + ",eventTimeSec,eventType,targetId,reason,result,previousGameState," +
            "measurementRound,inhaleSum,exhaleSum,fev1,inhalePeak,exhalePeak," +
            "durationSec,clearTimeSec,calibratedMaxInhalePressure,calibratedMaxExhalePressure," +
            "calibratedInhaleCapacity,calibratedExhaleCapacity,calibratedFev1";

        internal struct Context
        {
            internal int Index;
            internal string Scene;
            internal int? Attempt;
            internal string Target;
            internal string TrainingStart;
            internal TrainingFrame Data;
        }

        private struct Entry
        {
            internal Context Context;
            internal double Time;
            internal string Name, Target, Reason, Previous;
            internal float? Result;
            internal double? Duration;
            internal float? ClearTime;
            internal Calibration.BreathCalibration? Calibration;
        }

        internal ClinicalRun Run { get; }
        private readonly string version = UnityEngine.Application.version;
        private readonly CsvRow frames;
        private readonly CsvRow events;
        private readonly List<Entry> pending = new List<Entry>(16);
        private int lastFrame = -1;
        private double lastTime;
        private int anchorIndex = -1;
        private double anchorTime;

        internal TelemetryFiles(string root, Clinical.ParticipantRecord registration = null)
        {
            Run = new ClinicalRun(root, registration);
            string folder = Run.Folder;
            try
            {
                frames = new CsvRow(Path.Combine(folder, "frame_telemetry.csv"), Frames);
                events = new CsvRow(Path.Combine(folder, "events.csv"), Events);
            }
            catch (Exception error)
            {
                Run.MarkFailure(error);
                frames?.Dispose();
                throw;
            }
        }

        internal void Enqueue(in Context context, double now, string name, string target,
            string reason, float? result, string previous, double? duration = null,
            float? clearTime = null, Calibration.BreathCalibration? calibration = null)
        {
            pending.Add(new Entry { Context = context, Name = name, Time = now, Target = target,
                Reason = reason, Result = result, Previous = previous, Duration = duration,
                ClearTime = clearTime, Calibration = calibration });
        }

        private void CommonFields(CsvRow row, in Context c, double stamp)
        {
            row.Add(Run.Id);
            row.Add(Version);
            row.Add(version);
            row.Add(c.Index);
            row.Add(stamp);
            row.Add(c.Scene);
            row.Add(c.Data.GameId);
            row.Add(c.Data.StageIndex);
            row.Add(c.Attempt);
            row.Add(c.Data.GameState);
            row.Add(c.Target);
            row.Add(Run.Participant);
            row.Add(Run.Assignment);
            row.Add(Run.Number);
            row.Add(c.TrainingStart);
            row.Add(Run.RunStartUtc);
        }

        private static void Measurement(CsvRow row, in TrainingFrame f)
        {
            row.Add(f.MeasurementRound);
            row.Add(f.InhaleSum);
            row.Add(f.ExhaleSum);
            row.Add(f.Fev1);
            row.Add(f.InhalePeak);
            row.Add(f.ExhalePeak);
        }

        internal void Frame(in Context c, double elapsed, double? attemptTime,
            PressureTelemetrySource pressure, GazeTelemetrySource gaze)
        {
            var f = c.Data;
            // A pause/critical transition can force a flush prior to LateUpdate.
            // Preserve the same join timestamp and keep the actual capture time too.
            double stamp = Anchor(c.Index, elapsed);
            CommonFields(frames, c, stamp);
            frames.Add(elapsed);
            frames.Add(lastFrame < 0 ? (double?)null : stamp - lastTime);
            frames.Add(attemptTime);
            frames.Add(f.BreathPhase);
            frames.Add(f.GameId == null ? (bool?)null : f.AttentionActive);
            frames.Add(f.GameId == null ? "NoSource" : c.Attempt.HasValue ? "Attempt" : "OutsideAttempt");
            pressure.Write(frames, elapsed);
            gaze.Write(frames, f, elapsed);
            frames.Add(f.CurrentProgress);
            frames.Add(f.CurrentScore);
            frames.Add(f.TargetValue);
            frames.Add(f.RespiratoryDifficulty);
            frames.Add(f.AttentionDifficulty);
            frames.Add(f.RocketHeight);
            frames.Add(f.PerformanceRatio);
            frames.Add(f.FinalGoalHeight);
            frames.Add(f.RiseSpeed);
            frames.Add(f.GameId == "Candle" ? c.Target : null);
            frames.Add(f.ExtinguishedCount);
            frames.Add(f.AttemptedSetCount);
            frames.Add(f.DoseProgress);
            frames.Add(f.GameId == "Inhaler" ? c.Target : null);
            frames.Add(f.FoodIntakeProgress);
            frames.Add(f.CompletedTargetCount);
            frames.Add(f.MeasurementPhase);
            Measurement(frames, f);
            frames.End();
            lastFrame = c.Index;
            lastTime = stamp;
            Drain();
        }

        private double Anchor(int index, double now)
        {
            if (index == lastFrame) return lastTime;
            if (index != anchorIndex)
            {
                anchorIndex = index;
                anchorTime = now;
            }
            return anchorTime;
        }

        private void Drain()
        {
            foreach (Entry e in pending)
            {
                // A lifecycle callback may fire without a rendered frame. Never
                // invent a camera sample or attach it to a different frame.
                CommonFields(events, e.Context, Anchor(e.Context.Index, e.Time));
                events.Add(e.Time);
                events.Add(e.Name);
                events.Add(e.Target);
                events.Add(e.Reason);
                events.Add(e.Result);
                events.Add(e.Previous);
                Measurement(events, e.Context.Data);
                events.Add(e.Duration);
                events.Add(e.ClearTime);
                events.Add(e.Calibration?.InhalePressure);
                events.Add(e.Calibration?.ExhalePressure);
                events.Add(e.Calibration?.InhaleCapacity);
                events.Add(e.Calibration?.ExhaleCapacity);
                events.Add(e.Calibration?.Fev1);
                events.End();
            }
            pending.Clear();
        }

        internal void Flush(bool includePending = true, bool durable = false)
        {
            if (includePending) Drain();
            frames.Flush(durable);
            events.Flush(durable);
        }

        public void Dispose()
        {
            // Successful shutdown explicitly flushed. Do not replay a partially
            // written event batch after a failed write.
            pending.Clear();
            try { frames.Dispose(); } finally { events.Dispose(); }
        }
    }
}
