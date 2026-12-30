#if UNITY_EDITOR && UNITY_IOS
using System.IO;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEditor.iOS.Xcode;

namespace PulmoTrainer.Clinical
{
    internal static class ClinicalAppPlist
    {
        // A portrait-only launch setting can otherwise constrain the generated
        // app to portrait even after the training screen requests landscape.
        [PostProcessBuild(9999)]
        private static void Configure(BuildTarget target, string buildPath)
        {
            if (target != BuildTarget.iOS) return;
            string path = Path.Combine(buildPath, "Info.plist");
            var plist = new PlistDocument();
            plist.ReadFromString(File.ReadAllText(path));
            var root = plist.root;
            AllowTrainingOrientations(root, "UISupportedInterfaceOrientations");
            AllowTrainingOrientations(root, "UISupportedInterfaceOrientations~ipad");
            if (root.values.ContainsKey("UISupportedInterfaceOrientations~iphone"))
                AllowTrainingOrientations(root, "UISupportedInterfaceOrientations~iphone");
            root.SetBoolean("UIFileSharingEnabled", false);
            root.SetBoolean("LSSupportsOpeningDocumentsInPlace", false);
            if (!root.values.TryGetValue("NSCameraUsageDescription", out var purpose) ||
                string.IsNullOrWhiteSpace(purpose.AsString()))
                root.SetString("NSCameraUsageDescription", "VR 뷰어 설정용 QR 코드를 읽을 때 카메라를 사용합니다.");
            File.WriteAllText(path, plist.WriteToString());
        }

        private static void AllowTrainingOrientations(PlistElementDict root, string key)
        {
            var values = root.CreateArray(key);
            values.AddString("UIInterfaceOrientationPortrait");
            values.AddString("UIInterfaceOrientationLandscapeLeft");
            values.AddString("UIInterfaceOrientationLandscapeRight");
        }
    }
}
#endif
