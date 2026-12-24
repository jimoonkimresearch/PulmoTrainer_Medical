using UnityEngine;
using UnityEngine.SceneManagement;

namespace PulmoTrainer.Telemetry
{
    // A notification, a delivery and the state coroutine's sensorData read can all
    // occur on different ticks. Never replace a frame's observation with a later packet.
    internal sealed class PressureTelemetrySource
    {
        internal const string Columns =
            "inputSource,rawPressure,normalizedPressure,pressureSampleValid,pressureSampleStatus," +
            "pressureSampleSequence,pressureSampleElapsedSec,pressureDispatchElapsedSec," +
            "pressureReadElapsedSec,pressureSampleAgeSec,calibrationSource," +
            "calibratedMaxInhalePressure,calibratedMaxExhalePressure,calibratedInhaleCapacity," +
            "calibratedExhaleCapacity,calibratedFev1," +
            "pressureUnit,pressureSampleReused,pressureSampleStale,pressureStaleAfterSec,pressureRejectedPacketCount";

        private readonly struct Sample
        {
            internal readonly float Value;
            internal readonly long Sequence;
            internal readonly double Received;

            internal Sample(float value, long sequence)
            {
                Value = value;
                Sequence = sequence;
                Received = Telemetry.Now;
            }
        }

        private struct Delivery
        {
            internal GameObject Receiver;
            internal int Scene;
            internal string Source;
            internal Sample Sample;
            internal double Dispatched;
            internal string Issue;
        }

        private readonly double staleAfterSeconds;
        private GameManager calibratedOwner;
        private long sequence, lastLoggedSequence, rejectedPackets;
        private string bleIssue;
        private Sample notification;
        private Delivery delivered;
        private Delivery observed;
        private int readFrame = -1;
        private double readTime;

        internal PressureTelemetrySource(double staleAfterSeconds = 1.0)
        {
            this.staleAfterSeconds = staleAfterSeconds;
        }

        internal void BleLinkChanged(bool connected)
        {
            // A read can run before the next dispatch. Retire the old link's sample
            // immediately, without changing a read already captured this frame.
            notification = default;
            bleIssue = connected ? "NoValidPacket" : "Disconnected";
            if (delivered.Source != "BLE") return;
            delivered.Sample = default;
            delivered.Issue = bleIssue;
        }

        internal void BleRejected(string reason)
        {
            // The game keeps the last finite value. A rejection is not a new sample
            // and must not reset that value's age, even if followed by another zero.
            ++rejectedPackets;
            bleIssue = reason;
            if (delivered.Source == "BLE" && delivered.Issue != "PacketMismatch")
                delivered.Issue = reason;
        }

        // Called only after the existing channel, length and finite-float checks.
        // This is the managed callback time, not an unobservable radio/firmware clock.
        internal void BleReceived(float pressure)
        {
            notification = new Sample(pressure, ++sequence);
            bleIssue = null;
        }

        internal void BleDelivered(GameObject receiver, float pressure, bool hasPacket)
        {
            // The legacy coroutine also sends a placeholder zero before any valid
            // notification and while disconnected. It is not a neutral measurement.
            bool matched = hasPacket && notification.Sequence != 0 && notification.Value == pressure;
            string issue = !hasPacket ? bleIssue ?? "NoValidPacket" : matched ? bleIssue : "PacketMismatch";
            Deliver(receiver, "BLE", matched ? notification : default, issue);
        }

        internal void Simulated(GameObject receiver, float pressure)
        {
            bool invalid = float.IsNaN(pressure) || float.IsInfinity(pressure);
            Deliver(receiver, "EditorSimulation", invalid ? default : new Sample(pressure, ++sequence),
                invalid ? "InvalidSimulation" : null);
        }

        private void Deliver(GameObject receiver, string source, Sample sample, string issue)
        {
            if (receiver == null) return;
            delivered = new Delivery
            {
                Receiver = receiver,
                Scene = receiver.scene.handle,
                Source = source,
                Sample = sample,
                Dispatched = Telemetry.Now,
                Issue = issue
            };
        }

        internal void Read(MonoBehaviour owner, float sensorData)
        {
            readFrame = Time.frameCount;
            readTime = Telemetry.Now;
            observed = owner != null && owner.gameObject == delivered.Receiver ? delivered : default;
            if (observed.Sample.Sequence != 0 && observed.Sample.Value != sensorData)
            {
                observed.Sample = default;
                observed.Issue = "ReceiverMismatch";
            }
        }

        internal void SceneChanged()
        {
            // Input binding can precede scene notification. Keep only deliveries
            // already made to the new scene. The persistent BLE stream keeps its sequence.
            int scene = SceneManager.GetActiveScene().handle;
            if (delivered.Scene != scene) delivered = default;
            if (observed.Scene != scene)
            {
                observed = default;
                readFrame = -1;
            }
        }

        internal void CalibrationApplied(GameManager owner) => calibratedOwner = owner;

        internal void Write(CsvRow row, double elapsed)
        {
            bool read = readFrame == Time.frameCount;
            Delivery current = read ? observed : delivered;
            Sample sample = current.Sample;
            bool hasDelivery = current.Receiver != null;
            bool hasSample = hasDelivery && sample.Sequence != 0;
            double? age = hasSample ? elapsed - sample.Received : (double?)null;
            bool stale = age > staleAfterSeconds;
            string issue = !hasDelivery ? "NoDelivery" : current.Issue ?? (stale ? "Stale" : null);
            bool valid = hasSample && issue == null;
            GameManager manager = GameManager.instance;
            bool configured = manager != null;
            bool personal = configured && manager == calibratedOwner;

            // Do not silently normalize against a prefab default. Keep the original
            // polarity and allow values outside [-1,1] for retrospective analysis.
            float? normalized = null;
            if (valid && personal)
            {
                float magnitude = sample.Value < 0f ? -manager.maxInhalePressure : manager.maxExhalePressure;
                if (magnitude > 0f && !float.IsInfinity(magnitude)) normalized = sample.Value / magnitude;
            }

            row.Add(hasSample ? current.Source : "None");
            row.Add(hasSample ? sample.Value : (float?)null);
            row.Add(normalized);
            row.Add(valid);
            row.Add(issue ?? (read ? "Observed" : "DeliveredOnly"));
            row.Add(hasSample ? sample.Sequence : (long?)null);
            row.Add(hasSample ? sample.Received : (double?)null);
            row.Add(hasDelivery ? current.Dispatched : (double?)null);
            row.Add(read ? readTime : (double?)null);
            row.Add(age);
            row.Add(!configured ? "Unavailable" : personal ? "BreathTest3" : "Configured");
            row.Add(configured ? manager.maxInhalePressure : (float?)null);
            row.Add(configured ? manager.maxExhalePressure : (float?)null);
            row.Add(configured ? manager.maxIntake : (float?)null);
            row.Add(configured ? manager.maxFvc : (float?)null);
            row.Add(configured ? manager.maxFev1 : (float?)null);
            // Pa is the clinical data specification, not a conversion or a unit
            // inferred from the BLE float. The editor generates synthetic values.
            row.Add(!hasSample ? null : current.Source == "BLE" ? "Pa" : "SimulationUnit");
            row.Add(hasSample ? sample.Sequence == lastLoggedSequence : (bool?)null);
            row.Add(hasSample ? stale : (bool?)null);
            row.Add(staleAfterSeconds);
            row.Add(rejectedPackets);
            if (hasSample) lastLoggedSequence = sample.Sequence;
        }
    }
}
