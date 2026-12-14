#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// Kept in ProjectSettings, not Resources: the policy and its migration never ship in the player.
[FilePath("ProjectSettings/PulmoEditorSimulation.asset", FilePathAttribute.Location.ProjectFolder)]
internal sealed class PulmoEditorSimulationSettings : ScriptableSingleton<PulmoEditorSimulationSettings>
{
    private const string LegacySceneGuid = "dd0cdfc71c6cb419f9695ba9cc314e5c";
    [SerializeField] private bool initialized;
    [SerializeField] private bool isSimulatingOnEditor;

    internal static bool EnabledForPlay => instance.initialized && instance.isSimulatingOnEditor;

    [InitializeOnLoadMethod]
    private static void RegisterMigration()
    {
        EditorApplication.playModeStateChanged -= PrepareForPlay;
        EditorApplication.playModeStateChanged += PrepareForPlay;
    }

    private static void PrepareForPlay(PlayModeStateChange state)
    {
        // Still in Edit mode. Never open the source scene in a running game.
        if (state == PlayModeStateChange.ExitingEditMode) instance.MigrateOnce();
    }

    private void MigrateOnce()
    {
        if (initialized) return;
        string path = AssetDatabase.GUIDToAssetPath(LegacySceneGuid);
        Scene preview = default;
        bool requested = false;
        try
        {
            if (!string.IsNullOrEmpty(path))
            {
                Scene scene = SceneManager.GetSceneByPath(path);
                if (!scene.IsValid() || !scene.isLoaded)
                    scene = preview = EditorSceneManager.OpenPreviewScene(path);
                // A loaded scene includes unsaved Inspector edits. Use a temporary
                // preview only on first migration from a different starting scene.
                requested = ReadLegacyPolicy(scene);
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("EditorSimulation 설정을 읽지 못해 OFF로 시작합니다: " + ex.Message);
            requested = false;
        }
        finally
        {
            if (preview.IsValid()) EditorSceneManager.ClosePreviewScene(preview);
        }
        SetEnabled(requested); // Missing source or component is also OFF.
    }

    private static bool ReadLegacyPolicy(Scene scene)
    {
        bool found = false;
        foreach (var root in scene.GetRootGameObjects())
            foreach (var simulator in root.GetComponentsInChildren<EditorSimulation>(true))
            {
                if (!simulator.LegacySimulationEnabled) return false;
                found = true;
            }
        return found;
    }

    private void SetEnabled(bool value)
    {
        initialized = true;
        isSimulatingOnEditor = value;
        Save(true);
    }

    internal static void DrawToggle()
    {
        bool locked = EditorApplication.isPlayingOrWillChangePlaymode;
        if (!locked) instance.MigrateOnce();
        using (new EditorGUI.DisabledScope(locked))
        {
            var label = new GUIContent("Is Simulating On Editor", "모든 씬에 공통 적용되는 Windows Editor 키보드 호흡 시뮬레이션 설정입니다.");
            bool value = EditorGUILayout.Toggle(label, EnabledForPlay);
            if (!locked && value != EnabledForPlay) instance.SetEnabled(value);
        }
        EditorGUILayout.HelpBox("모든 씬에 적용됩니다. 이 설정은 Play를 종료한 뒤 변경할 수 있습니다.", MessageType.Info);
    }

    [SettingsProvider]
    private static SettingsProvider CreateProvider()
    {
        return new SettingsProvider("Project/PulmoTrainer/Editor Simulation", SettingsScope.Project)
        {
            guiHandler = _ => DrawToggle()
        };
    }
}

[CustomEditor(typeof(EditorSimulation))]
internal sealed class PulmoEditorSimulationInspector : Editor
{
    public override void OnInspectorGUI()
    {
        PulmoEditorSimulationSettings.DrawToggle();
        DrawDefaultInspector(); // The old per-scene flag is hidden.
    }
}
#endif
