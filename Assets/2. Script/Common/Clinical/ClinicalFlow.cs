using System;
using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using PulmoTrainer.Telemetry;
using PulmoTrainer.Training;

namespace PulmoTrainer.Clinical
{
    // Only the build's entry scene creates this coordinator. Direct Play of a game
    // in the editor keeps its original simulation and exit behavior.
    [DefaultExecutionOrder(-31500)]
    internal sealed class ClinicalFlow : MonoBehaviour
    {
        private const string MenuScene = "ClinicalMenu";
        private const string TrainingScene = "0. BreathTest";
        private enum Phase { Menu, Rotate, Align, Center, Loading, Training, Returning, Export }
        private static ClinicalFlow owner;
        [SerializeField, Min(2f)] private float trackingTimeoutSeconds = 12f;
        [SerializeField] private ClinicalDiagnosis[] diagnoses =
        {
            new ClinicalDiagnosis("뇌성마비", "GMFCS Level I", "GMFCS Level II", "GMFCS Level III",
                "GMFCS Level IV", "GMFCS Level V")
        };
        private readonly ClinicalXr xr = new ClinicalXr();
        private ClinicalRegistry registry;
        private ClinicalView view;
        private Phase phase;
        private int landscapeFrames;
        private bool notifyFailure;

        internal static bool IsTraining => owner != null && owner.phase == Phase.Training;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            if (owner != null) SceneManager.sceneLoaded -= owner.OnSceneLoaded;
            owner = null;
        }

        private void Awake()
        {
            if (owner != null && owner != this) { Destroy(gameObject); return; }
            owner = this;
            DontDestroyOnLoad(gameObject);
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private void OnDestroy()
        {
            if (owner != this) return;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            owner = null;
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name == MenuScene)
            {
                // These objects stay in the menu scene. The controller alone persists.
                var screen = new GameObject("Clinical 2D");
                var cam = screen.AddComponent<Camera>();
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.cullingMask = 0;
                cam.stereoTargetEye = StereoTargetEyeMask.None;
                view = screen.AddComponent<ClinicalView>();
                view.Submitted += SaveRegistration;
                view.ReassignRequested += () => view.ShowRegistration(registry.Current, diagnoses);
                view.BackRequested += Menu;
                view.StartRequested += Rotate;
                view.AlignRequested += Center;
                view.ExportRequested += () => StartCoroutine(Export());
                Menu();
            }
            else if (phase == Phase.Loading && scene.name == TrainingScene)
            {
                phase = Phase.Training;
                TrainingTelemetryLogger.BeginTraining(registry.ParticipantRoot, registry.Current);
            }
        }

        private void Menu()
        {
            phase = Phase.Menu;
            ClinicalXr.Portrait();
            try
            {
                if (registry == null)
                {
                    registry = new ClinicalRegistry(ClinicalPlatform.StorageRoot());
                    ClinicalExport.ClearTemporaryCopies(registry);
                }
                if (notifyFailure)
                {
                    notifyFailure = false;
                    view.ShowError("훈련 기록을 저장하는 중 문제가 발생했습니다. 연구진에게 알려주세요.");
                }
                else if (registry.Current == null) view.ShowRegistration(null, diagnoses);
                else view.ShowMenu(ClinicalRun.NextNumber(registry.ParticipantRoot, registry.Current.ParticipantCode));
            }
            catch (Exception error) { StorageError(error); }
        }

        private void SaveRegistration(ParticipantRecord draft)
        {
            try { registry.Save(draft); }
            catch (Exception error) { StorageError(error); return; }
            Menu();
        }

        private void StorageError(Exception error)
        {
            Debug.LogError("Clinical storage: " + error.GetType().Name);
            view.ShowError("등록정보를 열거나 저장할 수 없습니다. 저장 공간을 확인하고 연구진에게 알려주세요.");
        }

        private IEnumerator Export()
        {
            if (phase != Phase.Menu) yield break;
            phase = Phase.Export;
            yield return ClinicalExport.Save(registry, view);
            phase = Phase.Menu;
        }

        private void Rotate()
        {
            if (phase != Phase.Menu) return;
            phase = Phase.Rotate;
            landscapeFrames = 0;
            view.ShowRotate();
            ClinicalXr.AllowRotation();
        }

        private void Update()
        {
            if (Keyboard.current?.escapeKey.wasPressedThisFrame == true)
            {
                if (IsTraining) ReturnToMenu();
                else if (view != null && (phase == Phase.Menu || phase == Phase.Rotate || phase == Phase.Align))
                    view.HandleBack();
                return;
            }
            if (phase == Phase.Rotate)
            {
                landscapeFrames = ClinicalXr.Landscape ? landscapeFrames + 1 : 0;
                if (landscapeFrames < 3) return;
                phase = Phase.Align;
                view.ShowAlign();
            }
            else if (phase == Phase.Align && !ClinicalXr.Landscape)
            {
                phase = Phase.Rotate;
                landscapeFrames = 0;
                view.ShowRotate();
            }
        }

        private void Center()
        {
            if (phase != Phase.Align || !ClinicalXr.Landscape) return;
            phase = Phase.Center;
            view.ShowBusy("정면을 설정하고 있습니다.\n휴대전화를 잠시 그대로 유지해 주세요.");
            StartCoroutine(EnterTraining());
        }

        private IEnumerator EnterTraining()
        {
            // Allow the start touch and layout to settle before entering XR.
            yield return null;
            var starting = xr.StartAndCenter(Mathf.Max(2f, trackingTimeoutSeconds));
            while (true)
            {
                bool pending;
                try { pending = starting.MoveNext(); }
                catch (Exception error)
                {
                    Debug.LogError("Cardboard initialization: " + error.GetType().Name);
                    pending = false;
                }
                if (!pending) break;
                yield return starting.Current;
            }
            if (!xr.Ready || !Application.CanStreamedLevelBeLoaded(TrainingScene))
            {
                xr.Stop();
                phase = Phase.Menu;
                view.ShowError("정면 설정을 완료하지 못했습니다. 가로 방향과 기기 추적 상태를 확인한 뒤 다시 시도해 주세요.");
                yield break;
            }
            phase = Phase.Loading;
            SceneManager.LoadScene(TrainingScene, LoadSceneMode.Single);
        }

        internal static void ReturnToMenu(bool afterNarration = false)
        {
            if (!IsTraining || (!afterNarration && TrainingEndSequence.IsInputBlocked)) return;
            owner.phase = Phase.Returning;
            TrainingTelemetryLogger.EndTraining();
            owner.notifyFailure = TrainingTelemetryLogger.RecordingFailed;
            TrainingCleanup.Run();
            owner.xr.Stop();
            ClinicalXr.Portrait();
            SceneManager.LoadScene(MenuScene, LoadSceneMode.Single);
        }
    }
}
