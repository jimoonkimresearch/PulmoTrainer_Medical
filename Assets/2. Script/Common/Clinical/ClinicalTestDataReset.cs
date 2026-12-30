#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using PulmoTrainer.Telemetry;
using UnityEditor;
using UnityEngine;

namespace PulmoTrainer.Clinical
{
    // Same assembly as the recorder so the editor uses its participant key format.
    internal static class ClinicalTestDataReset
    {
        private const string Menu = "Tools/PulmoTrainer/테스트 데이터 초기화";

        [MenuItem(Menu, true)]
        private static bool CanReset() => !EditorApplication.isPlayingOrWillChangePlaymode &&
            !EditorApplication.isCompiling && !EditorApplication.isUpdating;

        [MenuItem(Menu)]
        private static void Reset()
        {
            if (!CanReset()) return;
            try
            {
                var plan = new ResetPlan(Application.persistentDataPath);
                if (!EditorUtility.DisplayDialog("테스트 데이터 초기화",
                    $"이 PC의 에디터 등록 이력과 모든 테스트 회기를 삭제합니다.\n" +
                    $"등록 이력 {plan.Registrations}건 · 회기 기록 {plan.Sessions}건 · 호흡 로그 {plan.Logs}개\n\n" +
                    "내보낸 ZIP, 게임 순서 및 시뮬레이션 설정은 유지됩니다.\n삭제한 기록은 복구할 수 없습니다.",
                    "초기화", "취소") || !CanReset()) return;

                plan.Apply();
                Debug.Log("[PulmoTrainer] 테스트 데이터 초기화 완료. ClinicalMenu에서 다시 등록할 수 있습니다.");
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                EditorUtility.DisplayDialog("초기화 실패", "Console에서 오류를 확인한 후 다시 시도해 주세요.", "확인");
            }
        }

        // Build the complete list before changing anything. Never recursively delete
        // a directory: the editor can save a ZIP or other files anywhere.
        private sealed class ResetPlan
        {
            private readonly HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            private readonly List<string> files = new List<string>();
            private readonly List<string> directories = new List<string>();
            internal int Registrations { get; private set; }
            internal int Sessions { get; private set; }
            internal int Logs { get; private set; }

            internal ResetPlan(string root)
            {
                if (string.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root))
                    throw new IOException("Invalid editor data path.");
                if (!Directory.Exists(root)) return;
                CheckPath(root);
                foreach (string dir in Folders(root, "Registrations"))
                {
                    string name = Path.GetFileName(dir);
                    if (!Regex.IsMatch(name, @"^(?:[0-9]{8,10}|\.new-[a-fA-F0-9]{32})$")) continue;
                    foreach (string file in Directory.GetFileSystemEntries(dir))
                    {
                        if (Path.GetFileName(file) != "participant.json" &&
                            Path.GetFileName(file) != "participant.json.tmp")
                            throw new IOException("등록 폴더의 별도 파일을 먼저 옮겨 주세요: " + file);
                        CheckPath(file);
                        files.Add(file);
                        try { Remember(JsonUtility.FromJson<ParticipantRecord>(File.ReadAllText(file))?.ParticipantCode); }
                        catch (ArgumentException) { /* Interrupted snapshot; check participant folders too. */ }
                    }
                    directories.Add(dir);
                    Registrations++;
                }

                foreach (string dir in Folders(root, "Participants"))
                {
                    if (Remember(Path.GetFileName(dir))) CollectSessions(dir);
                }
                // Direct scene Play and older editor builds used this shared root.
                string assignment = Path.Combine(root, "participant.txt");
                if (File.Exists(assignment))
                {
                    CheckPath(assignment);
                    Remember(File.ReadAllText(assignment).Trim());
                    files.Add(assignment);
                }
                CollectSessions(root);
            }

            private bool Remember(string code)
            {
                string key = ClinicalRun.EditorCounterKey(code);
                if (key == null) return false;
                keys.Add(key);
                return true;
            }

            private void CollectSessions(string root)
            {
                foreach (string dir in Folders(root, "Telemetry"))
                {
                    if (!Guid.TryParseExact(Path.GetFileName(dir), "N", out _)) continue;
                    foreach (string file in Directory.GetFiles(dir))
                    {
                        string name = Path.GetFileName(file);
                        switch (name)
                        {
                            case "session.status":
                            case "session.status.tmp":
                                CheckPath(file);
                                const string prefix = "participantCode=";
                                string line = File.ReadLines(file).Skip(1).FirstOrDefault();
                                if (line != null && line.StartsWith(prefix, StringComparison.Ordinal))
                                    Remember(line.Substring(prefix.Length));
                                break;
                            case "participant.json": case "participant.json.tmp":
                            case "events.csv": case "frame_telemetry.csv": case "recording.failed":
                                CheckPath(file);
                                break;
                            default: continue;
                        }
                        files.Add(file);
                    }
                    directories.Add(dir);
                    Sessions++;
                }
                string logs = Path.Combine(root, "Log");
                if (!Directory.Exists(logs)) return;
                CheckPath(logs);
                foreach (string file in Directory.GetFiles(logs))
                {
                    if (!Regex.IsMatch(Path.GetFileName(file), @"^log[0-9]*\.txt$")) continue;
                    CheckPath(file);
                    files.Add(file);
                    Logs++;
                }
            }

            private static IEnumerable<string> Folders(string root, string name)
            {
                string parent = Path.Combine(root, name);
                if (!Directory.Exists(parent)) yield break;
                CheckPath(parent);
                foreach (string dir in Directory.GetDirectories(parent))
                {
                    CheckPath(dir);
                    yield return dir;
                }
            }

            private static void CheckPath(string path)
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("연결된 파일이나 폴더는 초기화할 수 없습니다: " + path);
            }

            internal void Apply()
            {
                foreach (string key in keys) PlayerPrefs.DeleteKey(key);
                if (keys.Count != 0) PlayerPrefs.Save();
                foreach (string file in files) File.Delete(file);
                foreach (string dir in directories)
                    if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
        }
    }
}
#endif
