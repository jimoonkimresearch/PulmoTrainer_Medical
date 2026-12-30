using UnityEngine;

namespace PulmoTrainer.Clinical
{
    // Release only the session-owned persistent objects. The clinical menu,
    // XR lifecycle and telemetry writer each own their own teardown.
    internal static class TrainingCleanup
    {
        internal static void Run()
        {
#if UNITY_EDITOR_WIN
            EditorSimulation.DetachTraining();
#endif
            if (BluetoothManager.instance != null) BluetoothManager.instance.QuitBLE();
            Retire(ref BluetoothManager.instance);
            Retire(ref Logging.instance);
            Retire(ref TestUIManager.instance);
            Retire(ref GameManager.instance);
        }

        private static void Retire<T>(ref T singleton) where T : MonoBehaviour
        {
            T owner = singleton;
            singleton = null;
            if (owner == null) return;
            owner.gameObject.SetActive(false);
            Object.Destroy(owner.gameObject);
        }
    }
}
