namespace PulmoTrainer.Telemetry
{
    // Evidence about the existing game flow. No progress or scores are sent
    // back to the games. Keep this across all three Rocket scenes.
    internal sealed class TrainingProgress
    {
        private int measurements;
        private int rocket, candle, inhaler;
        private bool calibrated;
        internal bool IsVerified => calibrated && measurements == 3 &&
            rocket == 5 && candle == 5 && inhaler == 5;

        internal void MeasurementEnded(int? round, string reason)
        {
            if (round == measurements + 1 && measurements < 3 &&
                (reason == "NeutralHold" || reason == "MeasurementTimeout" || reason == "FlightLimit"))
                ++measurements;
        }

        internal void AppliedCalibration() => calibrated = measurements == 3;

        internal bool StageScored(string game, int? stage)
        {
            switch (game)
            {
                case "Rocket": return Advance(ref rocket, stage);
                case "Candle": return Advance(ref candle, stage);
                case "Inhaler": return Advance(ref inhaler, stage);
                default: return false;
            }
        }

        private static bool Advance(ref int previous, int? stage)
        {
            if (stage != previous + 1 || previous >= 5) return false;
            return ++previous == 5;
        }
    }
}
