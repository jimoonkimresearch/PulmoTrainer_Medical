using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace PulmoTrainer.Clinical
{
    internal static class ClinicalExport
    {
        // Native picker and desktop save panel share the original saved/cancelled codes.
        private const int Saved = 1, Cancelled = 2, SavedWithAndroidPicker = 3;

        private static string Cache(ClinicalRegistry registry) => Path.Combine(registry.Root, "ExportCache");

        internal static void ClearTemporaryCopies(ClinicalRegistry registry)
        {
            try
            {
                string folder = Cache(registry);
                if (Directory.Exists(folder))
                    foreach (string file in Directory.EnumerateFiles(folder, "PulmoTrainer_*.zip"))
                        File.Delete(file);
            }
            catch (Exception e) { Debug.LogWarning("Export cache: " + e.GetType().Name); }
        }

        internal static IEnumerator Save(ClinicalRegistry registry, ClinicalView view)
        {
            view.ShowBusy("연구자료를 압축하고 있습니다.\n앱을 닫지 말고 기다려 주세요.");
            Task<int> task;
            ClinicalArchive archive;
            string name = "PulmoTrainer_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)
                + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".zip";
            string path = Path.Combine(Cache(registry), name);
            try
            {
                Directory.CreateDirectory(Cache(registry));
                var schema = Resources.Load<TextAsset>("ClinicalTelemetrySchema");
                if (schema == null) throw new FileNotFoundException("Telemetry schema missing.");
                archive = new ClinicalArchive(registry, Application.persistentDataPath,
                    Application.version, schema.bytes);
                task = Task.Run(() => archive.Create(path));
            }
            catch (Exception error)
            {
                ReportError(view, error);
                yield break;
            }

            while (!task.IsCompleted) yield return null;
            int result = 0;
            try
            {
                task.GetAwaiter().GetResult();
                view.ShowBusy("ZIP 파일을 저장하고 있습니다.\n저장이 끝날 때까지 기다려 주세요.");
                ClinicalPlatform.BeginExport(path, name);
            }
            catch (Exception error)
            {
                ClearTemporaryCopies(registry);
                ReportError(view, error);
                yield break;
            }

            while (result == 0)
            {
                yield return null;
                try { result = ClinicalPlatform.PollExport(); }
                catch (Exception e)
                {
                    Debug.LogError("Export result: " + e.GetType().Name);
                    result = -1;
                }
            }
            ClearTemporaryCopies(registry);
            if (result == Saved || result == SavedWithAndroidPicker)
            {
                string message = "선택한 위치에 ZIP 파일을 저장했습니다.";
#if UNITY_ANDROID && !UNITY_EDITOR
                if (result == Saved) message = "내부 저장공간의 다운로드 폴더에 저장했습니다.\n" + name;
#endif
                message += "\n훈련 기록 폴더: " + task.Result + "개";
                if (archive.NeedsReview)
                    message += "\n일부 등록정보를 확인할 수 없습니다.\n연구진에게 ZIP 검증을 요청해 주세요.";
                view.ShowNotice(archive.NeedsReview ? "저장 완료 · 확인 필요" : "내보내기 완료", message);
            }
            else if (result == Cancelled)
                view.ShowNotice("저장 취소", "연구자료는 앱에 보관되어 있습니다.");
            else ReportError(view, null);
        }

        private static void ReportError(ClinicalView view, Exception error)
        {
            if (error != null) Debug.LogError("Clinical export: " + error.GetBaseException().GetType().Name);
            view.ShowError("저장할 수 없습니다. 휴대전화의 저장 공간과 저장 위치를 확인한 뒤 다시 시도해 주세요.");
        }
    }
}
