using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace PulmoTrainer.Telemetry
{
    // Observes the actual selector or the legacy trigger. No physics queries and
    // no inference of eye position or visual attention from a missing selection.
    public sealed class GazeTelemetrySource
    {
        internal const string Columns =
            "cameraAvailable,cameraPositionX,cameraPositionY,cameraPositionZ," +
            "cameraRotationX,cameraRotationY,cameraRotationZ,cameraRotationW," +
            "cameraLocalRotationX,cameraLocalRotationY,cameraLocalRotationZ,cameraLocalRotationW," +
            "gazeDirectionX,gazeDirectionY,gazeDirectionZ,gazeYawDeltaDeg,gazePitchDeltaDeg," +
            "gazeYawVelocityDegPerSec,gazePitchVelocityDegPerSec,gazeAngularSpeedDegPerSec,gazeAngularAccelerationDegPerSec2," +
            "selectionMethod,gazeTrackingAvailable,hasRayHit,hitObjectId,hitPointX,hitPointY,hitPointZ,hitDistance," +
            "selectedTargetId,isLookingAtTaskTarget,referenceTargetId,referenceKind,targetAvailable," +
            "targetPositionX,targetPositionY,targetPositionZ,targetDistance,targetDistanceChange,angleToTargetDeg," +
            "angleToTargetChangeDeg,angularErrorVelocityDegPerSec,targetYawErrorDeg,targetPitchErrorDeg," +
            "targetViewportX,targetViewportY,targetInFrontOfCamera,attentionActive," +
            "currentTargetDwellSec,offTargetDurationSec,cumulativeOnTargetSec,cumulativeOffTargetSec," +
            "gazeExitCount,gazeReentryCount,targetSwitchCount";

        private readonly Dictionary<GameObject, string> ids = new Dictionary<GameObject, string>();
        private readonly List<Candidate> candidates = new List<Candidate>();
        private readonly StringBuilder path = new StringBuilder();
        private readonly AttentionHistory attention = new AttentionHistory();
        private Camera camera;
        private int sampleFrame = -1;
        private string method;
        private RaycastHit? hit;
        private GameObject selection;
        private bool castExit, lost;
        private double? poseTime, speedTime, speed;
        private Vector3 lastDirection;
        private GameObject lastReference;
        private float? lastDistance, lastAngle;

        internal GazeTelemetrySource() { }

        // The manager's exit callback also runs when tracking is disabled or
        // blocked. A genuine cast exit is marked only during that callback.
        public static string ExitReason(GameObject activeTarget) =>
            Telemetry.Gaze?.castExit != true ? "SelectionUnavailable" :
            activeTarget == null || !activeTarget.activeInHierarchy ? "TargetUnavailable" : "GazeLost";

        internal void SetCastExit(bool value) => castExit = value;
        internal void OnGazeLost() => lost = true;

        internal void ObserveCast(Camera source, bool sphere, RaycastHit? nearest, GameObject selected)
        {
            if (camera != source) poseTime = null;
            camera = source;
            Record(sphere ? "SphereCast" : "Ray", nearest, selected);
        }

        public static void ReportTrigger(GameObject selected) => Telemetry.Gaze?.Record("Trigger", null, selected);

        private void Record(string mode, RaycastHit? nearest, GameObject selected)
        {
            sampleFrame = Time.frameCount;
            method = mode;
            hit = nearest;
            selection = selected;
        }

        private sealed class Candidate
        {
            internal readonly MonoBehaviour Owner;
            private readonly int minimumStage;
            private readonly Collider[] colliders;
            internal bool Announced;

            internal Candidate(MonoBehaviour owner, int stage)
            {
                Owner = owner;
                minimumStage = stage;
                colliders = owner.gameObject.GetComponentsInChildren<Collider>(true);
            }

            internal bool Available(int? stage)
            {
                if (Owner == null || !Owner.isActiveAndEnabled ||
                    stage.GetValueOrDefault() < minimumStage) return false;
                foreach (Collider c in colliders)
                    if (c != null && c.enabled && c.gameObject.activeInHierarchy) return true;
                return false;
            }
        }

        internal void RegisterCandidate(MonoBehaviour owner, int minimumStage = 0)
        {
            if (owner == null) return;
            foreach (Candidate c in candidates)
                if (c.Owner == owner) return;
            candidates.Add(new Candidate(owner, minimumStage));
        }

        // Search reference only: nearest angular direction in the front hemisphere.
        // Actual selection (and occlusion) still belongs exclusively to the game.
        private GameObject Search(int? stage, bool searching, Transform pose)
        {
            GameObject nearest = null;
            float bestCosine = 0f;
            Vector3 origin = pose != null ? pose.position : default;
            Vector3 forward = pose != null ? pose.forward : default;
            foreach (Candidate c in candidates)
            {
                if (!searching || !c.Available(stage))
                {
                    c.Announced = false;
                    continue;
                }
                if (!c.Announced)
                {
                    Telemetry.GazeEvent("TargetAvailable", Id(c.Owner.gameObject), "Candidate");
                    c.Announced = true;
                }
                if (pose == null) continue;
                Vector3 offset = c.Owner.transform.position - origin;
                float dot = Vector3.Dot(forward, offset);
                if (dot <= 0f) continue;
                float cosine = dot / offset.magnitude;
                if (cosine <= bestCosine) continue;
                bestCosine = cosine;
                nearest = c.Owner.gameObject;
            }
            return nearest;
        }

        internal void ResetScene()
        {
            ids.Clear();
            candidates.Clear();
            sampleFrame = -1;
            camera = null;
            selection = null;
            hit = null;
            castExit = false;
            ResetAttempt(true);
        }

        internal void ResetAttempt(bool discontinuity = false)
        {
            lost = false;
            lastReference = null;
            attention.Reset(discontinuity);
            if (discontinuity)
            {
                poseTime = null;
                foreach (Candidate c in candidates) c.Announced = false;
            }
        }

        internal void ResetContinuity()
        {
            sampleFrame = -1;
            poseTime = null;
            lastReference = null;
            lost = false;
            attention.BreakContinuity(null);
        }

        // IDs are scoped by scene. Root indices shift when managers move to
        // DontDestroyOnLoad; use a deterministic root key and child ordinals.
        // Only authored INTERACTABLE assets get a readable label, never UI text.
        internal string Id(GameObject obj)
        {
            if (obj == null) return null;
            if (ids.TryGetValue(obj, out string existing)) return existing;
            path.Clear();
            string tag = obj.tag;
            path.Append(tag == "INTERACTABLE" ? obj.name : tag).Append('@');
            AppendPath(obj.transform);
            string id = path.ToString();
            ids.Add(obj, id);
            return id;
        }

        private void AppendPath(Transform node)
        {
            Transform parent = node.parent;
            if (parent != null)
            {
                AppendPath(parent);
                path.Append('/').Append(node.GetSiblingIndex().ToString(CultureInfo.InvariantCulture));
                return;
            }
            uint key = 2166136261;
            foreach (char c in node.gameObject.name) key = unchecked((key ^ c) * 16777619);
            path.Append(key.ToString("x8", CultureInfo.InvariantCulture));
        }

        internal void Write(CsvRow row, in TrainingFrame frame, double elapsedTimeSec)
        {
            if (camera == null || !camera.isActiveAndEnabled)
            {
                camera = Camera.main;
                poseTime = null;
            }
            Transform pose = camera != null && camera.isActiveAndEnabled ? camera.transform : null;
            double? dt = pose != null && poseTime < elapsedTimeSec ? elapsedTimeSec - poseTime : null;
            WritePose(row, pose, elapsedTimeSec, dt);

            bool tracked = sampleFrame == Time.frameCount;
            bool cast = tracked && method != "Trigger";
            RaycastHit? nearest = cast ? hit : null;
            GameObject selected = tracked ? selection : null;
            string selectedId = Id(selected);
            row.Add(tracked ? method : "Unavailable");
            row.Add(tracked);
            row.Add(cast ? nearest.HasValue : (bool?)null);
            row.Add(nearest?.collider != null ? Id(nearest.Value.collider.gameObject) : null);
            Vector(row, nearest?.point);
            row.Add(nearest?.distance);
            row.Add(selectedId);

            GameObject task = frame.ActiveTarget;
            bool available = task != null && task.activeInHierarchy;
            bool? onTask = tracked && available ? selected == task : (bool?)null;
            row.Add(onTask);
            // A selected exploratory candidate is not the prescribed task.
            // A task takes precedence even while the user is looking elsewhere.
            GameObject candidate = Search(frame.StageIndex, tracked && frame.AttentionActive && task == null,
                selected == null ? pose : null);
            GameObject reference = task != null ? task : selected != null ? selected : candidate;
            row.Add(Id(reference));
            row.Add(task != null ? "Task" : selected != null ? "Selection" :
                candidate != null ? "NearestCandidate" : "None");
            WriteReference(row, pose, reference, dt);
            attention.Write(row, elapsedTimeSec, tracked && (frame.AttentionActive || lost),
                selectedId, available ? Id(task) : null, onTask);
            lost = false;
        }

        private static void Vector(CsvRow row, Vector3? v)
        {
            row.Add(v?.x); row.Add(v?.y); row.Add(v?.z);
        }

        private static void Rotation(CsvRow row, Quaternion? q)
        {
            row.Add(q?.x); row.Add(q?.y); row.Add(q?.z); row.Add(q?.w);
        }

        // +yaw = right (+X from +Z), +pitch = up. Azimuth is undefined at a pole.
        private static float? Yaw(Vector3 v) => v.x * v.x + v.z * v.z < 1e-12f
            ? (float?)null : Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;
        private static float Pitch(Vector3 v) =>
            Mathf.Atan2(v.y, Mathf.Sqrt(v.x * v.x + v.z * v.z)) * Mathf.Rad2Deg;
        private static float Separation(Vector3 a, Vector3 b) =>
            Mathf.Atan2(Vector3.Cross(a, b).magnitude, Vector3.Dot(a, b)) * Mathf.Rad2Deg;

        private void WritePose(CsvRow row, Transform pose, double now, double? dt)
        {
            row.Add(pose != null);
            Vector(row, pose?.position);
            Rotation(row, pose?.rotation);
            Rotation(row, pose?.localRotation); // Excludes motion of the parent rig.
            Vector3? direction = pose?.forward;
            Vector(row, direction);
            float? yaw = null, pitch = null;
            double? omega = null;
            if (dt.HasValue)
            {
                Vector3 current = direction.Value;
                float? a = Yaw(lastDirection), b = Yaw(current);
                if (a.HasValue && b.HasValue) yaw = Mathf.DeltaAngle(a.Value, b.Value);
                pitch = Pitch(current) - Pitch(lastDirection);
                omega = Separation(lastDirection, current) / dt;
            }
            // Each interval speed is located at its midpoint (variable FPS).
            double? midpoint = now - dt * 0.5;
            row.Add(yaw); row.Add(pitch);
            row.Add(yaw / dt); row.Add(pitch / dt);
            row.Add(omega); row.Add((omega - speed) / (midpoint - speedTime));
            speed = omega;
            speedTime = midpoint;
            poseTime = direction.HasValue ? now : (double?)null;
            lastDirection = direction.GetValueOrDefault();
        }

        private void WriteReference(CsvRow row, Transform pose, GameObject reference, double? dt)
        {
            bool available = reference != null && reference.activeInHierarchy;
            row.Add(available);
            Vector3? point = available ? reference.transform.position : (Vector3?)null;
            Vector(row, point);
            Vector3? offset = point - pose?.position;
            float? distance = offset?.magnitude;
            float? angle = null, yaw = null, pitch = null;
            Vector3? viewport = null;
            if (distance > 0f)
            {
                angle = Separation(pose.forward, offset.Value);
                Vector3 local = Quaternion.Inverse(pose.rotation) * offset.Value;
                yaw = Yaw(local);
                pitch = Pitch(local);
                viewport = camera.WorldToViewportPoint(point.Value);
            }
            bool same = available && lastReference == reference && dt.HasValue;
            float? change = same ? angle - lastAngle : null;
            row.Add(distance); row.Add(same ? distance - lastDistance : null);
            row.Add(angle); row.Add(change); row.Add(change / dt);
            row.Add(yaw); row.Add(pitch);
            row.Add(viewport?.x); row.Add(viewport?.y);
            row.Add(viewport.HasValue ? viewport.Value.z > 0f : (bool?)null);
            lastReference = available ? reference : null;
            lastDistance = distance;
            lastAngle = angle;
        }
    }

    // Reset totals at attempt start (or stage start before any attempts).
    // Never extrapolate a dwell or a departure across an unobserved interval.
    internal sealed class AttentionHistory
    {
        private readonly HashSet<string> seen = new HashSet<string>();
        private string previous, lastSelected, previousTask;
        private double? time;
        private bool? wasOnTask;
        private double dwell, away, totalOn, totalOff;
        private int exits, reentries, switches;

        internal void Reset(bool discontinuity)
        {
            totalOn = totalOff = 0;
            exits = reentries = switches = 0;
            BreakContinuity(discontinuity ? null : previous);
        }

        internal void BreakContinuity(string current)
        {
            seen.Clear();
            if (current != null) seen.Add(current);
            previous = lastSelected = current;
            previousTask = null;
            time = null;
            wasOnTask = null;
            dwell = away = 0;
        }

        internal void Write(CsvRow row, double now, bool active, string selected, string task, bool? onTask)
        {
            if (!active)
                BreakContinuity(null);
            else
            {
                double delta = time.HasValue ? now - time.Value : 0d;
                bool sameTask = task != null && previousTask == task;
                // Assign the preceding interval to its last observed state.
                if (sameTask && wasOnTask == true) totalOn += delta;
                if (sameTask && wasOnTask == false) totalOff += delta;
                dwell = selected != null && selected == previous ? dwell + delta : 0;
                away = sameTask && onTask == false && wasOnTask == false ? away + delta : 0;
                if (selected != previous) ChangeSelection(selected);
                time = now;
                wasOnTask = onTask;
                previousTask = task;
            }

            row.Add(active);
            row.Add(active ? dwell : (double?)null);
            row.Add(active && onTask.HasValue ? away : (double?)null);
            row.Add(active ? totalOn : (double?)null);
            row.Add(active ? totalOff : (double?)null);
            row.Add(active ? exits : (int?)null);
            row.Add(active ? reentries : (int?)null);
            row.Add(active ? switches : (int?)null);
        }

        private void ChangeSelection(string next)
        {
            if (previous != null)
            {
                exits++;
                Telemetry.GazeEvent("GazeExit", previous);
            }
            if (next != null)
            {
                if (lastSelected != null && lastSelected != next)
                {
                    switches++;
                    Telemetry.GazeEvent("TargetChanged", next);
                }
                Telemetry.GazeEvent("TargetSelected", next);
                if (seen.Add(next))
                    Telemetry.GazeEvent("GazeEnter", next);
                else
                {
                    reentries++;
                    Telemetry.GazeEvent("GazeReentry", next);
                }
                lastSelected = next;
            }
            previous = next;
        }
    }
}
