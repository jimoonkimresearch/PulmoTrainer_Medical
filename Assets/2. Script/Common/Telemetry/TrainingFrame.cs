using UnityEngine;

namespace PulmoTrainer.Telemetry
{
    // Implemented by game assemblies. A fresh value is populated on each observation;
    // null means unavailable/inapplicable, never a synthetic zero.
    public interface ITrainingSource
    {
        void Capture(ref TrainingFrame frame);
    }

    public struct TrainingFrame
    {
        internal string GameId { get; private set; }
        internal int? StageIndex { get; private set; }
        internal string GameState { get; private set; }
        internal string BreathPhase { get; private set; }
        internal bool AttentionActive { get; private set; }
        internal GameObject ActiveTarget { get; private set; }
        internal float? CurrentProgress { get; private set; }
        internal float? CurrentScore { get; private set; }
        internal float? TargetValue { get; private set; }
        internal float? RespiratoryDifficulty { get; private set; }
        internal float? AttentionDifficulty { get; private set; }
        internal float? RocketHeight { get; private set; }
        internal float? PerformanceRatio { get; private set; }
        internal float? FinalGoalHeight { get; private set; }
        internal float? RiseSpeed { get; private set; }
        internal int? ExtinguishedCount { get; private set; }
        internal int? AttemptedSetCount { get; private set; }
        internal float? DoseProgress { get; private set; }
        internal float? FoodIntakeProgress { get; private set; }
        internal int? CompletedTargetCount { get; private set; }
        internal string MeasurementPhase { get; private set; }
        internal int? MeasurementRound { get; private set; }
        internal float? InhaleSum { get; private set; }
        internal float? ExhaleSum { get; private set; }
        internal float? Fev1 { get; private set; }
        internal float? InhalePeak { get; private set; }
        internal float? ExhalePeak { get; private set; }

        public void Context(string gameId, int? stageIndex, string gameState, string breathPhase,
            bool attentionActive, GameObject activeTarget = null)
        {
            GameId = gameId;
            StageIndex = stageIndex;
            GameState = gameState;
            BreathPhase = breathPhase;
            AttentionActive = attentionActive;
            ActiveTarget = activeTarget;
        }

        public void Progress(float? currentProgress = null, float? currentScore = null,
            float? targetValue = null, float? respiratoryDifficultyMultiplier = null,
            float? attentionDifficultyParameter = null)
        {
            CurrentProgress = currentProgress;
            CurrentScore = currentScore;
            TargetValue = targetValue;
            RespiratoryDifficulty = respiratoryDifficultyMultiplier;
            AttentionDifficulty = attentionDifficultyParameter;
        }

        public void Measurement(string measurementPhase, int? measurementRound, float? inhaleSum = null,
            float? exhaleSum = null, float? fev1 = null, float? inhalePeak = null, float? exhalePeak = null)
        {
            MeasurementPhase = measurementPhase;
            MeasurementRound = measurementRound;
            InhaleSum = inhaleSum;
            ExhaleSum = exhaleSum;
            Fev1 = fev1;
            InhalePeak = inhalePeak;
            ExhalePeak = exhalePeak;
        }

        public void Rocket(float? rocketHeight, float? performanceRatio, float? finalGoalHeight, float? riseSpeed)
        {
            RocketHeight = rocketHeight;
            PerformanceRatio = performanceRatio;
            FinalGoalHeight = finalGoalHeight;
            RiseSpeed = riseSpeed;
        }

        public void Candle(int? extinguishedCount, int? attemptedSetCount, float? doseProgress)
        {
            ExtinguishedCount = extinguishedCount;
            AttemptedSetCount = attemptedSetCount;
            DoseProgress = doseProgress;
        }

        public void Food(float? foodIntakeProgress, int? completedTargetCount)
        {
            FoodIntakeProgress = foodIntakeProgress;
            CompletedTargetCount = completedTargetCount;
        }
    }
}
