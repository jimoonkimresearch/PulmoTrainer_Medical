using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace PulmoTrainer.Clinical
{
    // Run off the Unity thread with a fixed registration and the bundled schema bytes.
    // Source files are opened read-only. Hash the exact uncompressed bytes sent to ZIP.
    internal sealed class ClinicalArchive
    {
        [Serializable]
        private sealed class Item
        {
            public string path, sha256;
            public long size;
        }

        [Serializable]
        private sealed class Manifest
        {
            public string exportedAtUtc, appVersion, participantCode;
            public List<Item> files = new List<Item>();
        }

        private static readonly string[] SessionFiles =
        {
            "participant.json", "participant.json.tmp", "events.csv", "frame_telemetry.csv", "session.status",
            "session.status.tmp", "recording.failed"
        };
        private readonly byte[] buffer = new byte[128 * 1024];
        private readonly Manifest manifest;
        private readonly ClinicalRegistry registry;
        private readonly string legacyRoot;
        private readonly byte[] schema;
        private readonly HashSet<string> sessions = new HashSet<string>();
        private ZipArchive zip;
        internal bool NeedsReview { get; private set; }

        internal ClinicalArchive(ClinicalRegistry registry, string legacyRoot, string version, byte[] schema)
        {
            this.registry = registry;
            this.legacyRoot = legacyRoot;
            this.schema = schema;
            manifest = new Manifest
            {
                appVersion = version, participantCode = registry.Current.ParticipantCode,
                exportedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)
            };
        }

        internal int Create(string path)
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using (zip = new ZipArchive(file, ZipArchiveMode.Create, true))
            {
                AddBytes("participant.json", Encoding.UTF8.GetBytes(JsonUtility.ToJson(registry.Current, true)));
                AddBytes("schema.csv", schema);
                foreach (string dir in Directory.EnumerateDirectories(registry.History))
                {
                    if (!int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out _))
                        continue;
                    if (ReadCode(dir) == manifest.participantCode)
                        AddFile(dir, "participant.json", "Registrations/" + Path.GetFileName(dir) + "/");
                }

                AddSessions(registry.ParticipantRoot, false);
                AddTextLogs(registry.ParticipantRoot, "Log/");
                // Work 2-1 stored sessions in a shared directory. Do not infer
                // ownership from whichever registration happens to be current.
                if (!string.IsNullOrEmpty(legacyRoot))
                {
                    bool allOwned = AddSessions(legacyRoot, true);
                    string assignment = Path.Combine(legacyRoot, "participant.txt");
                    if (allOwned && File.Exists(assignment) &&
                        File.ReadAllText(assignment).Trim() == manifest.participantCode)
                        AddTextLogs(legacyRoot, "Log/Legacy/");
                }

                byte[] json = Encoding.UTF8.GetBytes(JsonUtility.ToJson(manifest, true));
                using var output = zip.CreateEntry("export_manifest.json").Open();
                output.Write(json, 0, json.Length);
            }
            file.Flush(true);
            return sessions.Count;
        }

        private string ReadCode(string dir)
        {
            try { return ClinicalRegistry.Read(dir).ParticipantCode; }
            catch (Exception error) when (error is InvalidDataException || error is ArgumentException ||
                                          error is FileNotFoundException)
            {
                NeedsReview = true;
                return null;
            }
        }

        private void AddTextLogs(string root, string prefix)
        {
            string dir = Path.Combine(root, "Log");
            if (!Directory.Exists(dir)) return;
            foreach (string path in Directory.EnumerateFiles(dir, "log*.txt"))
                AddFile(dir, Path.GetFileName(path), prefix);
        }

        private bool AddSessions(string root, bool legacy)
        {
            string parent = Path.Combine(root, "Telemetry");
            if (!Directory.Exists(parent)) return false;
            bool any = false, allOwned = true;
            foreach (string dir in Directory.EnumerateDirectories(parent))
            {
                string id = Path.GetFileName(dir);
                if (!Guid.TryParseExact(id, "N", out _)) continue;
                if (legacy && !MatchesLegacy(dir, id))
                {
                    allOwned = false;
                    continue;
                }
                // Interrupted writes in the participant's private directory are
                // evidence too. Never guess ownership in the shared legacy root.
                if (File.Exists(Path.Combine(dir, "participant.json")))
                {
                    string code = ReadCode(dir);
                    if ((code != null || legacy) && code != manifest.participantCode)
                    {
                        NeedsReview = true;
                        allOwned = false;
                        continue;
                    }
                }
                else if (!legacy) NeedsReview = true;
                if (!sessions.Add(id)) throw new InvalidDataException("Duplicate session directory.");
                any = true;
                foreach (string name in SessionFiles)
                    if (File.Exists(Path.Combine(dir, name))) AddFile(dir, name, "Telemetry/" + id + "/");
            }
            return any && allOwned;
        }

        private bool MatchesLegacy(string folder, string id)
        {
            string status = Path.Combine(folder, "session.status");
            if (File.Exists(status))
            {
                using var input = File.OpenText(status);
                if (input.ReadLine() != "sessionId=" + id ||
                    input.ReadLine() != "participantCode=" + manifest.participantCode) return false;
            }
            // The first Work 2-1 event is SessionStart with empty scene and task fields.
            string events = Path.Combine(folder, "events.csv");
            if (!File.Exists(events)) return File.Exists(status);
            using var reader = File.OpenText(events);
            string[] header = reader.ReadLine()?.Split(',');
            string[] row = reader.ReadLine()?.Split(',');
            if (row == null || header == null) return File.Exists(status);
            int code = Array.IndexOf(header, "participantCode");
            return code >= 0 && row.Length > code && row[0] == id && row[code] == manifest.participantCode;
        }

        private void AddFile(string directory, string name, string prefix)
        {
            using var input = File.OpenRead(Path.Combine(directory, name));
            Add(prefix + name, input);
        }

        private void AddBytes(string name, byte[] bytes)
        {
            using var input = new MemoryStream(bytes, false);
            Add(name, input);
        }

        private void Add(string name, Stream input)
        {
            using var sha = SHA256.Create();
            using var output = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.Fastest).Open();
            long size = 0;
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                output.Write(buffer, 0, count);
                sha.TransformBlock(buffer, 0, count, buffer, 0);
                size += count;
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            manifest.files.Add(new Item
            {
                path = name, size = size,
                sha256 = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant()
            });
        }
    }
}
