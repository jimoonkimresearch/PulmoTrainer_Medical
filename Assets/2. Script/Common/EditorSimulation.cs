using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using PulmoTrainer.Bluetooth;
using PulmoTrainer.Inputs;
using PulmoTrainer.Telemetry;

[DisallowMultipleComponent]
[DefaultExecutionOrder(-10000)]
public sealed class EditorSimulation : MonoBehaviour
{
    // Read only during one-time migration from the original BreathTest scene.
    // The custom Inspector edits the project setting, never this scene-local value.
    [SerializeField, HideInInspector] private bool isSimulatingOnEditor = true;
#if UNITY_EDITOR
    internal bool LegacySimulationEnabled => isSimulatingOnEditor && enabled && IsHierarchyEnabled(transform);

    private static bool IsHierarchyEnabled(Transform current)
    {
        while (current != null)
        {
            if (!current.gameObject.activeSelf) return false;
            current = current.parent;
        }
        return true;
    }
#endif

    [Header("Target")]
    [Tooltip("비워두면 현재 씬의 활성 IBreathPressureReceiver를 연결합니다. 씬 전환 시 다시 연결합니다.")]
    [SerializeField] private GameObject targetGameManager;

    [Header("Keyboard Input")]
    [SerializeField] private KeyCode exhaleKey = KeyCode.UpArrow;
    [SerializeField] private KeyCode inhaleKey = KeyCode.DownArrow;

    [Header("Pressure")]
    [SerializeField, Min(0f)] private float maxPressure = 5f;
    [SerializeField, Min(0f)] private float pressureChangeSpeed = 5f;
    [SerializeField, Min(0f)] private float pressureReturnSpeed = 8f;
    [SerializeField, Min(0f)] private float stateTriggerStep = 2.5f;

    private void Awake()
    {
#if UNITY_EDITOR_WIN
        ClaimSession();
#else
        // No bootstrap, keyboard input, scene callbacks, or BLE suppression in a player build.
        enabled = false;
#endif
    }

#if UNITY_EDITOR_WIN
    private const string SimulationStatus = "시뮬레이션 중";
    private static EditorSimulation instance;
    private static bool sessionEnabled;
    private readonly Dictionary<Text, string> previousLabels = new Dictionary<Text, string>();
    private IBreathPressureReceiver receiver;
    private MonoBehaviour receiverOwner;
    private float simulatedPressure;
    private bool waitingForKeyRelease;

    // Read-only signal used before BluetoothManager initializes its editor connection path.
    public static bool IsRunning => sessionEnabled && instance != null && instance.enabled;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetPlaySession()
    {
        // Also runs when Enter Play Mode has domain reload disabled.
        UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        if (!ReferenceEquals(instance, null)) instance.ReleaseBindings();
        sessionEnabled = false;
        instance = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Bootstrap()
    {
        sessionEnabled = PulmoEditorSimulationSettings.EnabledForPlay;
        if (!sessionEnabled) return; // No search, auto-creation, status claim or neutral write.
        UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeStateChanged;

        // Scene objects already exist here, but Awake has not run; include inactive objects
        // in the lookup and inspect the serialized hierarchy flags to reuse the scene copy.
        foreach (EditorSimulation simulation in FindObjectsByType<EditorSimulation>(
            FindObjectsInactive.Include, FindObjectsSortMode.InstanceID))
        {
            if (!simulation.enabled || !simulation.gameObject.scene.IsValid() ||
                !IsHierarchyEnabled(simulation.transform)) continue;
            simulation.ClaimSession();
            return;
        }
        new GameObject(nameof(EditorSimulation)).AddComponent<EditorSimulation>().ClaimSession();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void BindInitialScene()
    {
        // Explicit binding also covers Play Mode with scene reload disabled.
        if (IsRunning) instance.BindScene(SceneManager.GetActiveScene());
    }

    private static void OnPlayModeStateChanged(UnityEditor.PlayModeStateChange state)
    {
        if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode) ResetPlaySession();
    }

    private void ClaimSession()
    {
        if (!sessionEnabled || !Application.isPlaying || instance == this || !enabled) return;
        if (instance != null && instance != this)
        {
            enabled = false;
            // A copied standalone simulator can be removed as a whole; preserve unrelated
            // components/children if somebody attached the script to a shared object.
            if (transform.childCount == 0 && GetComponents<Component>().Length == 2)
                Destroy(gameObject);
            else Destroy(this);
            return;
        }
        instance = this;
        if (transform.parent != null) transform.SetParent(null);
        DontDestroyOnLoad(gameObject);
        // Remove before adding so Awake/OnEnable and reload-disabled Play cannot double-subscribe.
        UnsubscribeSceneEvents();
        SceneManager.sceneLoaded += OnSceneLoaded;
        SceneManager.activeSceneChanged += OnActiveSceneChanged;
    }

    private void OnEnable()
    {
        ClaimSession();
        if (IsRunning && instance == this) BindScene(SceneManager.GetActiveScene());
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode == LoadSceneMode.Single || scene == SceneManager.GetActiveScene()) BindScene(scene);
    }

    private void OnActiveSceneChanged(Scene previous, Scene next) { BindScene(next); }

    private void BindScene(Scene scene)
    {
        if (!IsRunning || instance != this || !scene.IsValid() || !scene.isLoaded) return;
        ResetPressure();
        receiver = null;
        receiverOwner = null;
        RestoreLabels();

        if (targetGameManager != null && targetGameManager.scene == scene)
            foreach (MonoBehaviour behaviour in targetGameManager.GetComponents<MonoBehaviour>())
                if (TryBindReceiver(behaviour)) break;

        // Resolve only on scene events, never in Update. Login/menu scenes need no receiver.
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            if (receiver == null)
                foreach (MonoBehaviour behaviour in root.GetComponentsInChildren<MonoBehaviour>(true))
                    if (TryBindReceiver(behaviour)) break;

            foreach (Text label in root.GetComponentsInChildren<Text>(true))
            {
                if (label.name != "ArduinoState") continue;
                PulmoBluetoothStatusView view = label.GetComponent<PulmoBluetoothStatusView>();
                if (view == null) view = label.gameObject.AddComponent<PulmoBluetoothStatusView>();
                view.Initialize(label);
                previousLabels[label] = label.text == SimulationStatus ? string.Empty : label.text;
                view.SetStatus(SimulationStatus);
                // Visibility and layout remain owned by the existing UI code.
            }
        }
        SendPressure(0f);
    }

    private bool TryBindReceiver(MonoBehaviour behaviour)
    {
        if (behaviour == null || !behaviour.isActiveAndEnabled ||
            !(behaviour is IBreathPressureReceiver target)) return false;
        receiver = target;
        receiverOwner = behaviour;
        return true;
    }

    private void Update()
    {
        if (!IsRunning || instance != this || receiverOwner == null) return;
        bool exhalePressed = PulmoInput.KeyHeld(exhaleKey);
        bool inhalePressed = PulmoInput.KeyHeld(inhaleKey);
        // A held key must not carry the previous scene's breath into the next scene.
        if (waitingForKeyRelease)
        {
            waitingForKeyRelease = exhalePressed || inhalePressed;
            SendPressure(0f);
            return;
        }

        float limit = Mathf.Max(0f, maxPressure);
        float targetPressure = exhalePressed == inhalePressed ? 0f : (exhalePressed ? limit : -limit);
        if (PulmoInput.KeyPressed(inhaleKey) && !exhalePressed)
            simulatedPressure = -Mathf.Min(Mathf.Max(0f, stateTriggerStep), limit);
        else if (PulmoInput.KeyPressed(exhaleKey) && !inhalePressed)
            simulatedPressure = Mathf.Min(Mathf.Max(0f, stateTriggerStep), limit);

        float speed = targetPressure == 0f ? pressureReturnSpeed : pressureChangeSpeed;
        simulatedPressure = Mathf.MoveTowards(simulatedPressure, targetPressure,
            Mathf.Max(0f, speed) * Time.deltaTime);
        SendPressure(simulatedPressure);
    }

    private void SendPressure(float pressure)
    {
        // Keep the Unity object alongside the interface to respect destroyed/disabled targets.
        if (receiverOwner != null && receiverOwner.isActiveAndEnabled && receiver != null)
        {
            receiver.SetPressure(pressure);
            Telemetry.Pressure?.Simulated(receiverOwner.gameObject, pressure);
        }
    }

    // Keep the original Play Mode policy and scene subscriptions for the next
    // run, but never send a held key or synthetic zero back to the old receiver.
    internal static void DetachTraining()
    {
        if (instance == null) return;
        instance.receiver = null;
        instance.receiverOwner = null;
        instance.RestoreLabels();
        instance.ResetPressure();
    }

    private void ResetPressure()
    {
        simulatedPressure = 0f;
        waitingForKeyRelease = true;
        SendPressure(0f);
    }

    private void OnApplicationFocus(bool focused)
    {
        if (IsRunning && instance == this) ResetPressure();
    }

    private void UnsubscribeSceneEvents()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.activeSceneChanged -= OnActiveSceneChanged;
    }

    private void RestoreLabels()
    {
        foreach (var entry in previousLabels)
        {
            // A BLE/status writer that has taken over already owns its new value.
            if (entry.Key != null && entry.Key.text == SimulationStatus)
                entry.Key.text = entry.Value;
        }
        previousLabels.Clear();
    }

    private void ReleaseBindings()
    {
        UnsubscribeSceneEvents();
        RestoreLabels();
        // Release a non-neutral pressure once when the owner stops.
        if (sessionEnabled && simulatedPressure != 0f) SendPressure(0f);
        receiver = null;
        receiverOwner = null;
        simulatedPressure = 0f;
        waitingForKeyRelease = true;
    }

    private void OnDisable()
    {
        if (instance != this) return;
        ReleaseBindings();
        instance = null;
    }
#endif
}
