using UnityEngine;

namespace PulmoTrainer.Telemetry
{
    internal sealed class RecordingFailureNotice : MonoBehaviour
    {
        private void OnGUI()
        {
            GUI.Box(new Rect(8, 8, 360, 35), "훈련 기록 저장 실패 · 연구자에게 알려주세요");
        }
    }
}
