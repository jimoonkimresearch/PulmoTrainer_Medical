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
                view.ShowBusy("저장할 위치를 선택해 주세요.\n저장이 끝나면 안내가 표시됩니다.");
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
            if (result == 1 && archive.NeedsReview)
                view.ShowNotice("저장 완료 · 확인 필요", "등록정보가 불완전하거나 일치하지 않는 기록이 있습니다.\n연구진에게 ZIP 파일 검증을 요청해 주세요.");
            else if (result == 1)
                view.ShowNotice("내보내기 완료", "선택한 위치에 ZIP 파일을 저장했습니다.\n훈련 기록 폴더: " + task.Result + "개");
            else if (result == 2)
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
