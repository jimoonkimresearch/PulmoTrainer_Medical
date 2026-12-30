using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using PulmoTrainer.Clinical;

namespace PulmoTrainer.Telemetry
{
    // A run is immutable with respect to device assignment. Only a committed
    // completion advances the participant's number, never a launch or an exit.
    internal sealed class ClinicalRun
    {
        private const string CounterPrefix = "Pulmo.Completed.";
        private const string StatusFile = "session.status";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        internal string Id { get; } = Guid.NewGuid().ToString("N");
        internal string Folder { get; }
        internal string Participant { get; }
        internal string Assignment { get; }
        internal int? Number { get; }
        internal string RunStartUtc { get; } = Utc();
        internal string SessionStartUtc { get; private set; }
        internal string State { get; private set; }

        private static string Utc() => DateTime.UtcNow.ToString("O", Invariant);

        internal ClinicalRun(string root, ParticipantRecord registration = null)
        {
            if (string.IsNullOrWhiteSpace(root)) throw new IOException("Unavailable persistent directory");
            string parent = Path.Combine(root, "Telemetry");
            Directory.CreateDirectory(parent);
            string codeFile = Path.Combine(root, "participant.txt");
            if (registration != null)
            {
                if (!registration.IsValid()) throw new InvalidDataException("Invalid session assignment.");
                Participant = registration.ParticipantCode;
                Number = NextNumber(root, Participant);
            }
            else if (File.Exists(codeFile))
            {
                string code = new FileInfo(codeFile).Length <= 64
                    ? File.ReadAllText(codeFile).Trim() : string.Empty;
                if (ValidCode(code))
                {
                    Participant = code;
                    Number = checked(LastCompleted(parent, code) + 1);
                }
            }
            Assignment = Participant != null ? "Assigned" : File.Exists(codeFile) ? "Invalid" : "Missing";
            if (Participant == null)
                Debug.LogWarning("[PulmoTelemetry] No valid participant.txt. This run has no clinical session number.");
            Folder = Path.Combine(parent, Id);
            if (Directory.Exists(Folder)) throw new IOException("Duplicate session directory");
            Directory.CreateDirectory(Folder);
            if (registration != null)
            {
                try { ClinicalRegistry.WriteSnapshot(Folder, registration); }
                catch (Exception error) { MarkFailure(error); throw; }
            }
        }

        internal static int NextNumber(string root, string code)
        {
            int last = LastCompleted(Path.Combine(root, "Telemetry"), code);
            // Older builds could have committed a marker just before losing the
            // preferences update. Reconcile that directory without rewriting it.
            string legacy = Application.persistentDataPath;
            if (!string.IsNullOrEmpty(legacy) && root != legacy)
                last = Math.Max(last, LastCompleted(Path.Combine(legacy, "Telemetry"), code));
            return checked(last + 1);
        }

#if UNITY_EDITOR
        internal static string EditorCounterKey(string code) =>
            !string.IsNullOrEmpty(code) && ValidCode(code) ? CounterPrefix + code : null;
#endif

        private static bool ValidCode(string code)
        {
            if (code.Length < 2 || code.Length > 24 || code[0] < 'A' || code[0] > 'Z') return false;
            bool digit = false;
            foreach (char c in code)
            {
                if (c >= '0' && c <= '9') digit = true;
                else if ((c < 'A' || c > 'Z') && c != '-' && c != '_') return false;
            }
            return digit;
        }

        private static int LastCompleted(string parent, string code)
        {
            int last = Math.Max(0, PlayerPrefs.GetInt(CounterPrefix + code, 0));
            if (!Directory.Exists(parent)) return last;
            // Reconcile a crash between publishing the completion and saving
            // preferences. Only read the tiny final markers, never the frame logs.
            foreach (string dir in Directory.EnumerateDirectories(parent))
            {
                string id = Path.GetFileName(dir);
                if (!Guid.TryParseExact(id, "N", out _)) continue;
                string path = Path.Combine(dir, StatusFile);
                if (!File.Exists(path)) continue;
                string[] lines = File.ReadAllLines(path);
                if (lines.Length != 5 || lines[0] != "sessionId=" + id ||
                    lines[1] != "participantCode=" + code || lines[3] != "state=Completed" ||
                    !lines[2].StartsWith("sessionNumber=", StringComparison.Ordinal)) continue;
                if (int.TryParse(lines[2].Substring("sessionNumber=".Length), NumberStyles.None,
                    Invariant, out int n)) last = Math.Max(last, n);
            }
            return last;
        }

        internal void BeginTraining()
        {
            SessionStartUtc ??= Utc();
        }

        internal void MarkFailure(Exception error)
        {
            // Either operation can also fail if storage has filled up.
            try
            {
                using var marker = new FileStream(Path.Combine(Folder, "recording.failed"),
                    FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                byte[] details = Encoding.UTF8.GetBytes(Utc() + " " + error.GetType().Name);
                marker.Write(details, 0, details.Length);
                marker.Flush(true);
            }
            catch (Exception) { /* The recorder also reports to logcat and the device. */ }
            try { Seal("Failed", "RecordingFailure"); }
            catch (Exception) { /* No final marker is treated as unconfirmed. */ }
        }

        internal void Seal(string state, string reason)
        {
            if (State != null) return;
            string path = Path.Combine(Folder, StatusFile);
            string text = "sessionId=" + Id + "\nparticipantCode=" + Participant +
                "\nsessionNumber=" + Number?.ToString(Invariant) + "\nstate=" + state +
                "\nreason=" + reason + "\n";
            // Missing or partial marker = unconfirmed. Rename only after both
            // CSV streams have been flushed. Never replace an existing verdict.
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            using (var file = new FileStream(path + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes, 0, bytes.Length);
                file.Flush(true);
            }
            File.Move(path + ".tmp", path);
            State = state;
            if (state != "Completed" || !Number.HasValue) return;
            PlayerPrefs.SetInt(CounterPrefix + Participant, Number.Value);
            PlayerPrefs.Save();
        }
    }
}
