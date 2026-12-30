using System;
using System.IO;
using UnityEngine;
#if UNITY_IOS && !UNITY_EDITOR
using System.Runtime.InteropServices;
#elif UNITY_EDITOR
using System.Threading.Tasks;
#endif

namespace PulmoTrainer.Clinical
{
    // Main-thread entry points. The caller owns the temporary ZIP until a
    // terminal result: 0 pending, 1 saved, 2 cancelled, 3 Android picker saved, -1 failed.
    internal static class ClinicalPlatform
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        private const string PickerClass = "com.playlab.pulmo.ClinicalExportActivity";

        private static AndroidJavaObject CurrentActivity()
        {
            using var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            return unity.GetStatic<AndroidJavaObject>("currentActivity");
        }
#elif UNITY_IOS && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern IntPtr PTClinicalRoot();
        [DllImport("__Internal")] private static extern void PTBeginClinicalExport(string zipPath);
        [DllImport("__Internal")] private static extern int PTPollClinicalExport();
#elif UNITY_EDITOR
        private static Task<int> editorExport;
#endif

        internal static string StorageRoot()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var activity = CurrentActivity();
            using var folder = activity.Call<AndroidJavaObject>("getNoBackupFilesDir");
            string root = Path.Combine(folder.Call<string>("getAbsolutePath"), "PulmoTrainer");
#elif UNITY_IOS && !UNITY_EDITOR
            string root = Marshal.PtrToStringAnsi(PTClinicalRoot());
#else
            string root = Application.persistentDataPath;
#endif
            if (string.IsNullOrWhiteSpace(root)) throw new IOException("Private storage unavailable.");
            Directory.CreateDirectory(root);
            return root;
        }

        internal static void BeginExport(string temporaryZipPath, string fileName)
        {
            if (!File.Exists(temporaryZipPath)) throw new IOException("Export copy missing.");
#if UNITY_ANDROID && !UNITY_EDITOR
            using var activity = CurrentActivity();
            using var picker = new AndroidJavaClass(PickerClass);
            picker.CallStatic("begin", activity, temporaryZipPath, fileName);
#elif UNITY_IOS && !UNITY_EDITOR
            PTBeginClinicalExport(temporaryZipPath);
#elif UNITY_EDITOR
            string path = UnityEditor.EditorUtility.SaveFilePanel("데이터 내보내기", "",
                Path.GetFileNameWithoutExtension(fileName), "zip");
            if (string.IsNullOrEmpty(path)) { editorExport = Task.FromResult(2); return; }
            editorExport = Task.Run(() =>
            {
                try { File.Copy(temporaryZipPath, path, false); return 1; }
                catch (Exception) { return -1; }
            });
#else
            throw new PlatformNotSupportedException();
#endif
        }

        internal static int PollExport()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var picker = new AndroidJavaClass(PickerClass);
            return picker.CallStatic<int>("poll");
#elif UNITY_IOS && !UNITY_EDITOR
            return PTPollClinicalExport();
#elif UNITY_EDITOR
            if (editorExport == null) return -1;
            return editorExport.IsCompleted ? editorExport.Result : 0;
#else
            return -1;
#endif
        }
    }
}
