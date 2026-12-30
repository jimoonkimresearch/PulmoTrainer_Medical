using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace PulmoTrainer.Clinical
{
    // A revision is committed by renaming its fully written directory. The greatest
    // committed revision wins, independently of phone clock changes.
    internal sealed class ClinicalRegistry
    {
        internal string Root { get; }
        internal ParticipantRecord Current { get; private set; }
        internal string ParticipantRoot => Path.Combine(Root, "Participants", Current.ParticipantCode);
        internal string History => Path.Combine(Root, "Registrations");

        internal ClinicalRegistry(string root)
        {
            Root = root;
            Directory.CreateDirectory(History);
            int latest = 0;
            foreach (string dir in Directory.EnumerateDirectories(History))
                if (int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out int n))
                    latest = Math.Max(latest, n);
            if (latest == 0) return;
            Current = Read(RevisionPath(latest));
            if (Current.Revision != latest) throw new InvalidDataException("Registration revision mismatch.");
        }

        private string RevisionPath(int n) => Path.Combine(History, n.ToString("D8", CultureInfo.InvariantCulture));

        internal void Save(ParticipantRecord draft)
        {
            var record = draft.Register(Current);
            if (!record.IsValid()) throw new InvalidDataException("Invalid registration.");
            string staging = Path.Combine(History, ".new-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            WriteSnapshot(staging, record);
            Directory.Move(staging, RevisionPath(record.Revision));
            Current = record;
        }

        internal static ParticipantRecord Read(string dir)
        {
            string json = File.ReadAllText(Path.Combine(dir, "participant.json"));
            var record = JsonUtility.FromJson<ParticipantRecord>(json);
            if (record == null || !record.IsValid()) throw new InvalidDataException("Invalid registration.");
            return record;
        }

        internal static void WriteSnapshot(string folder, ParticipantRecord record)
        {
            byte[] data = Encoding.UTF8.GetBytes(JsonUtility.ToJson(record, true));
            string path = Path.Combine(folder, "participant.json");
            using (var file = new FileStream(path + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data, 0, data.Length);
                file.Flush(true);
            }
            File.Move(path + ".tmp", path);
        }
    }
}
