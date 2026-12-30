using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static PulmoTrainer.Clinical.ClinicalLayout;

namespace PulmoTrainer.Clinical
{
    internal sealed class ClinicalView : MonoBehaviour
    {
        internal event Action<ParticipantRecord> Submitted;
        internal event Action StartRequested, AlignRequested, ExportRequested;
        internal event Action BackRequested, ReassignRequested;

        private ClinicalLayout ui;
        private Action goBack;
        private Coroutine staffHold;
        private RectTransform page;
        private int nextSession;
        private ClinicalDiagnosis[] diagnoses;

        private void Awake() => ui = new ClinicalLayout(transform);
        private void LateUpdate() => ui.FitScreen();
        private void OnDestroy() => ui?.Dispose();

        private void Page(string name, Action back = null, bool landscape = false)
        {
            CancelHold();
            goBack = back;
            page = ui.NewPage(name, landscape);
        }

        internal void HandleBack()
        {
            if (!TouchScreenKeyboard.visible) goBack?.Invoke();
        }

        private void Back() => BackRequested?.Invoke();

        private void Heading(string title, string detail)
        {
            ui.Label(page, "PulmoTrainer", 29, 610, 60, 30, Accent, true, TextAnchor.MiddleLeft);
            ui.Label(page, title, 98, 610, 82, 48, Ink, true, TextAnchor.MiddleLeft);
            ui.Label(page, detail, 182, 620, 88, 28, Secondary, false, TextAnchor.UpperLeft);
        }

        private void Actions(string title, Action accept, string back = "취소")
        {
            ui.Button(page, title, 947, 620, 110, accept);
            ui.Button(page, back, 1072, 620, 90, HandleBack, false, 28);
        }

        internal void ShowRegistration(ParticipantRecord previous, ClinicalDiagnosis[] options)
        {
            if (!ClinicalDiagnosis.ValidOptions(options))
            {
                ShowError("진단명 또는 중증도 목록을 확인할 수 없습니다.\n연구진에게 알려 주세요.");
                return;
            }
            diagnoses = options;
            if (previous == null)
            {
                Form(null, false);
                return;
            }

            Page("Staff confirmation", Back);
            Heading("연구진용 재배정", "이전 대상자의 기록은 보존됩니다.\n재배정 전에 해당 자료를 내보내 주세요.");
            ui.Label(page, "현재 배정된 연구대상자 번호를 입력해 주세요.", 388, 610, 98, 28, Ink, true);
            var number = ui.Field(page, "현재 연구대상자 번호", "병원 코드를 제외한 번호", "", 509, 19, true);
            var error = ui.Label(page, "", 659, 610, 90, 26, Warning);
            Actions("번호 확인 후 재배정", () =>
            {
                if (!string.Equals(number.text.Trim(), previous.ParticipantNumber, StringComparison.OrdinalIgnoreCase))
                {
                    error.text = "기존 연구대상자 번호를 확인해 주세요.";
                    return;
                }
                Form(null, true);
            });
        }

        private void Form(ParticipantRecord draft, bool reassign)
        {
            Page("Registration", reassign ? (Action)Back : CloseFirstRegistration);
            Heading(reassign ? "새 배정 정보" : "연구대상자 등록",
                "의료진이 연구용 번호로 등록해 주세요.\n이름·생년월일·연락처·의무기록번호 입력 금지");
            var sites = ParticipantRecord.SiteNames;
            int site = draft == null ? -1 : Array.IndexOf(sites, draft.SiteName);

            var names = Array.ConvertAll(diagnoses, option => option.Name);
            int diagnosis = draft == null ? 0 : Array.IndexOf(names, draft.Diagnosis);
            if (diagnosis < 0) diagnosis = 0;
            string severity = draft?.Diagnosis == names[diagnosis] ? draft.Severity : null;
            var message = ui.Label(page, "", 968, 620, 94, 26, Warning);
            Text hospital = null, disease = null, level = null;
            hospital = ui.Choice(page, "참여병원", site < 0 ? "병원 선택" : sites[site], 270,
                () => Choose(sites, site, 270, i =>
                {
                    site = i;
                    hospital.text = sites[i];
                    message.text = "";
                }));
            var number = ui.Field(page, "연구대상자 번호", "예: 001", draft?.ParticipantNumber, 410, 19, true);
            var device = ui.Field(page, "호흡훈련기 번호", "본체에 부착된 일련번호", draft?.DeviceId, 550, 40);
            disease = ui.Choice(page, "진단명", names[diagnosis], 690,
                () => Choose(names, diagnosis, 690, i =>
                {
                    if (diagnosis == i) return;
                    diagnosis = i;
                    disease.text = names[i];
                    severity = null;
                    level.text = "중증도 선택";
                    message.text = "";
                }));
            level = ui.Choice(page, "중증도", severity ?? "중증도 선택", 830, () =>
            {
                var levels = diagnoses[diagnosis].Levels;
                int selected = -1;
                for (int i = 0; i < levels.Count; i++)
                    if (levels[i] == severity) selected = i;
                Choose(levels, selected, 830, i =>
                {
                    severity = levels[i];
                    level.text = severity;
                    message.text = "";
                });
            });
            ui.Button(page, "입력 내용 확인", 1072, 620, 96, () =>
            {
                if (ParticipantRecord.TryCreate(site, number.text, device.text, names[diagnosis], severity,
                    out var record, out var error)) Review(record, reassign);
                else message.text = error;
            });
            if (reassign) ui.Button(page, "취소", 33, 132, 60, Back, false, 24, 243);
        }

        private static void CloseFirstRegistration()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            Application.Quit();
#endif
        }

        private void Choose(IReadOnlyList<string> items, int selected, float top, Action<int> select)
        {
            const int pageSize = 5;
            int first = Math.Max(0, selected) / pageSize * pageSize;
            Action previous = goBack;
            Image blocker = ui.Panel(page, "Dropdown backdrop", -1000, 3600, 3600,
                new Color32(13, 37, 56, 64), rounded: false);
            blocker.raycastTarget = true;
            void Close()
            {
                goBack = previous;
                blocker.gameObject.SetActive(false);
                Destroy(blocker.gameObject);
            }
            goBack = Close;
            blocker.gameObject.AddComponent<Button>().onClick.AddListener(Close);
            Image menu = null;
            void Draw()
            {
                if (menu != null)
                {
                    menu.gameObject.SetActive(false);
                    Destroy(menu.gameObject);
                }
                int count = Math.Min(pageSize, items.Count - first);
                bool paged = items.Count > pageSize;
                float height = 20 + count * 92 + (paged ? 80 : 0);
                float y = top + 138;
                if (y + height > 1190) y = top + 40 - height;
                menu = ui.Panel(blocker.transform, "Choices", 1000 + y, 620, height, Ink);
                for (int row = 0; row < count; row++)
                {
                    int index = first + row;
                    ui.Button(menu.transform, items[index], 10 + row * 92, 596, 86, () =>
                    {
                        Close();
                        select(index);
                    }, index == selected, 30);
                }
                if (!paged) return;
                float footer = height - 88;
                if (first > 0)
                    ui.Button(menu.transform, "이전", footer, 186, 74,
                        () => { first -= pageSize; Draw(); }, false, 28, -202);
                ui.Label(menu.transform, $"{first / pageSize + 1} / {(items.Count + pageSize - 1) / pageSize}",
                    footer, 180, 74, 26, Color.white);
                if (first + count < items.Count)
                    ui.Button(menu.transform, "다음", footer, 186, 74,
                        () => { first += pageSize; Draw(); }, false, 28, 202);
            }
            Draw();
        }

        private void Review(ParticipantRecord record, bool reassign)
        {
            Page("Review", () => Form(record, reassign));
            Heading("입력 내용 확인", "연구 코드: " + record.ParticipantCode + "\n대상자 번호와 훈련기 번호를 확인해 주세요.");
            ui.Panel(page, "Review card", 264, 640, 653, Color.white);
            void Row(string title, string value, float y, float h)
            {
                ui.Label(page, title, y, 582, 38, 26, Secondary, false, TextAnchor.MiddleLeft);
                var text = ui.Label(page, value, y + 38, 582, h, 29, Ink, true, TextAnchor.UpperLeft);
                if (value.Length > 18) FitLongValue(text);
            }
            Row("참여병원", record.SiteName, 289, 52);
            Row("연구대상자 번호", record.ParticipantNumber, 386, 52);
            Row("호흡훈련기 번호", record.DeviceId, 483, 83);
            Row("진단명", record.Diagnosis, 606, 113);
            Row("중증도", record.Severity, 756, 113);
            Actions(reassign ? "재배정 완료" : "등록 완료", () => Submitted?.Invoke(record), "수정하기");
        }

        internal void ShowMenu(int session)
        {
            nextSession = session;
            Page("Menu");
            var title = Rect(page, "PulmoTrainer", 48, 620, 100);
            var footer = Rect(page, "Export", 1070, 620, 100);
            ui.PinToSafeArea(title, footer);
            for (int i = 0; i < 5; ++i)
            {
                float h = 82 - Mathf.Abs(2 - i) * 27;
                ui.Panel(title, "Breath", 50 - h / 2, 11, h, Accent, -212 + i * 18, false);
            }
            ui.Label(title, "PulmoTrainer", 0, 410, 100, 49, Ink, true, x: 52);
            EnableStaffHold(title);

            ui.Panel(page, "Session", 309, 620, 397, Color.white);
            ui.Label(page, "현재 훈련 회기", 355, 580, 60, 32, Secondary, true);
            ui.Label(page, session + "회차", 414, 580, 158, 99, Ink, true);
            ui.Label(page, session > 12 ? "추가 훈련" : "기본 훈련 12회", 579, 560, 70, 28, Accent, true);
            ui.Button(page, "훈련 실행", 749, 620, 137, () => StartRequested?.Invoke(), size: 42);
            ui.Button(footer, "데이터 내보내기", 0, 356, 90, ConfirmExport, false, 30);
        }

        private void EnableStaffHold(RectTransform title)
        {
            var hit = title.gameObject.AddComponent<Image>();
            hit.color = Color.clear;
            var trigger = title.gameObject.AddComponent<EventTrigger>();
            void On(EventTriggerType type, Action action)
            {
                var entry = new EventTrigger.Entry { eventID = type };
                entry.callback.AddListener(_ => action());
                trigger.triggers.Add(entry);
            }
            On(EventTriggerType.PointerDown, () =>
            {
                CancelHold();
                staffHold = StartCoroutine(HoldTitle());
            });
            On(EventTriggerType.PointerUp, CancelHold);
            On(EventTriggerType.PointerExit, CancelHold);
        }

        private IEnumerator HoldTitle()
        {
            yield return new WaitForSecondsRealtime(5f);
            staffHold = null;
            ReassignRequested?.Invoke();
        }

        private void CancelHold()
        {
            if (staffHold != null) StopCoroutine(staffHold);
            staffHold = null;
        }

        private void ConfirmExport()
        {
            Page("Export confirmation", () => ShowMenu(nextSession));
            Heading("데이터 내보내기", "연구진이 자료를 회수할 때 사용해 주세요.");
#if UNITY_ANDROID && !UNITY_EDITOR
            const string destination = "다운로드 폴더에 자동으로 저장합니다.\n저장 창이 열리면 ‘저장’을 눌러 주세요.";
#else
            const string destination = "ZIP 파일을 저장할 위치를 선택해 주세요.";
#endif
            ui.Label(page, "현재 대상자의 등록 정보와 훈련 기록을\nZIP 파일로 내보냅니다.\n\n" + destination,
                361, 630, 385, 31, Ink);
            Actions("내보내기", () => ExportRequested?.Invoke());
        }

        internal void ShowRotate()
        {
            Page("Rotate", Back);
            Heading("훈련 준비", "스마트폰을 가로 방향으로 돌려 주세요.");
            ui.Panel(page, "Phone", 451, 424, 237, Accent);
            ui.Panel(page, "Screen", 467, 392, 205, Background);
            ui.Label(page, "가로 화면", 482, 370, 174, 39, Accent, true);
            ui.Button(page, "돌아가기", 1050, 460, 100, Back, false);
        }

        internal void ShowAlign()
        {
            Page("Align", Back, true);
            ui.Label(page, "정면 맞추기", 34, 1060, 83, 48, Accent, true);
            ui.Label(page, "스마트폰을 가로로 세우고, 환아가 편안하게 바라볼 정면을 향하도록 맞춰주세요.",
                142, 1010, 138, 38, Ink, true);
            ui.Label(page, "좌우 정면은 앱에서 설정합니다. 상하 각도와 좌우 기울기는 편안한 자세에 맞춰 주세요.",
                304, 1030, 100, 26, Secondary);
            ui.Button(page, "정면 설정 및 시작", 439, 616, 118, () => AlignRequested?.Invoke(), size: 38, x: 164);
            ui.Button(page, "돌아가기", 439, 280, 118, Back, false, 30, -307);
        }

        internal void ShowBusy(string message)
        {
            bool wide = Screen.width > Screen.height;
            Page("Working", null, wide);
            ui.Label(page, "PulmoTrainer", wide ? 155 : 413, 620, 90, 44, Accent, true);
            ui.Label(page, message, wide ? 245 : 503, 624, 205, 30, Ink);
        }

        internal void ShowError(string message) => ShowNotice("확인해 주세요", message);

        internal void ShowNotice(string title, string message)
        {
            bool wide = Screen.width > Screen.height;
            Page("Notice", Back, wide);
            ui.Label(page, title, wide ? 49 : 234, 620, 109, 42, Ink, true);
            ui.Label(page, message, wide ? 167 : 360, wide ? 980 : 620, wide ? 245 : 410, 30, Secondary);
            ui.Button(page, "돌아가기", wide ? 457 : 975, 560, 109, Back);
        }
    }
}
