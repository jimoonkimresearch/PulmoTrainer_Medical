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
            "calibratedExhaleCapacity,calibratedFev1";

        private readonly struct Sample
        {
            internal readonly string Source;
            internal readonly float Value;
            internal readonly long Sequence;
            internal readonly double Received;

            internal Sample(string source, float value, long sequence)
            {
                Source = source;
                Value = value;
                Sequence = sequence;
                Received = Telemetry.Now;
            }
        }

        private struct Delivery
        {
            internal GameObject Receiver;
            internal int Scene;
            internal Sample Sample;
            internal double Dispatched;
            internal string Missing;
        }

        private GameManager calibratedOwner;
        private long sequence;
        private Sample notification;
        private Delivery delivered;
        private Delivery observed;
        private int readFrame = -1;
        private double readTime;

        // Called only after the existing channel, length and finite-float checks.
        // This is the managed callback time, not an unobservable radio/firmware clock.
        internal void BleReceived(float pressure)
        {
            notification = new Sample("BLE", pressure, ++sequence);
        }

        internal void BleDelivered(GameObject receiver, float pressure, bool hasPacket)
        {
            // The legacy coroutine also sends a placeholder zero before any valid
            // notification and while disconnected. It is not a neutral measurement.
            string missing = !hasPacket ? "NoValidPacket" :
                notification.Sequence == 0 || notification.Value != pressure ? "PacketMismatch" : null;
            Deliver(receiver, notification, missing);
        }

        internal void Simulated(GameObject receiver, float pressure)
        {
            bool invalid = float.IsNaN(pressure) || float.IsInfinity(pressure);
            Deliver(receiver, invalid ? default : new Sample("EditorSimulation", pressure, ++sequence),
                invalid ? "InvalidSimulation" : null);
        }

        private void Deliver(GameObject receiver, Sample sample, string missing)
        {
            if (receiver == null) return;
            delivered = new Delivery
            {
                Receiver = receiver,
                Scene = receiver.scene.handle,
                Sample = sample,
                Dispatched = Telemetry.Now,
                Missing = missing
            };
        }

        internal void Read(MonoBehaviour owner, float sensorData)
        {
            readFrame = Time.frameCount;
            readTime = Telemetry.Now;
            observed = owner != null && owner.gameObject == delivered.Receiver ? delivered : default;
            if (observed.Receiver != null && observed.Missing == null && observed.Sample.Value != sensorData)
                observed.Missing = "ReceiverMismatch";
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
            string missing = current.Receiver == null ? "NoDelivery" : current.Missing;
            bool valid = missing == null;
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

            row.Add(valid ? sample.Source : "None");
            row.Add(valid ? sample.Value : (float?)null);
            row.Add(normalized);
            row.Add(valid);
            row.Add(missing ?? (read ? "Observed" : "DeliveredOnly"));
            row.Add(valid ? sample.Sequence : (long?)null);
            row.Add(valid ? sample.Received : (double?)null);
            row.Add(valid ? current.Dispatched : (double?)null);
            row.Add(valid && read ? readTime : (double?)null);
            row.Add(valid ? elapsed - sample.Received : (double?)null);
            row.Add(!configured ? "Unavailable" : personal ? "BreathTest3" : "Configured");
            row.Add(configured ? manager.maxInhalePressure : (float?)null);
            row.Add(configured ? manager.maxExhalePressure : (float?)null);
            row.Add(configured ? manager.maxIntake : (float?)null);
            row.Add(configured ? manager.maxFvc : (float?)null);
            row.Add(configured ? manager.maxFev1 : (float?)null);
        }
    }
}
