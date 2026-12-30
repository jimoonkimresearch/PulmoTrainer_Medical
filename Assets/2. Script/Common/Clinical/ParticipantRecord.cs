using System;
using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;

namespace PulmoTrainer.Clinical
{
    [Serializable]
    internal sealed class ParticipantRecord
    {
        private static readonly string[] Sites =
            { "전남대학교병원", "양산부산대학교병원", "부산대학교병원", "충남대학교병원" };
        private static readonly string[] Codes = { "CNUH", "PNUY", "PNUH", "CNUD" };
        internal static string[] SiteNames => (string[])Sites.Clone();

        [SerializeField] private string siteCode, siteName, participantNumber, participantCode;
        [SerializeField] private string deviceId, diagnosis, severity;
        [SerializeField] private string installationId, registeredAtUtc, phoneModel, osVersion, appVersion;
        [SerializeField] private int revision;

        internal string SiteCode => siteCode;
        internal string SiteName => siteName;
        internal string ParticipantNumber => participantNumber;
        internal string ParticipantCode => participantCode;
        internal string DeviceId => deviceId;
        internal string Diagnosis => diagnosis;
        internal string Severity => severity;
        internal string InstallationId => installationId;
        internal int Revision => revision;

        internal static bool ValidText(string text, int length)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > length) return false;
            foreach (char c in text) if (char.IsControl(c)) return false;
            return !Regex.IsMatch(text, @"(?:01[016789][- ]?\d{3,4}[- ]?\d{4}|\d{6}[- ]?[1-8]\d{6})");
        }

        internal static bool TryCreate(int siteIndex, string number, string device, string disease,
            string level, out ParticipantRecord record, out string error)
        {
            record = null;
            number = number?.Trim().ToUpperInvariant();
            device = device?.Trim();
            disease = disease?.Trim();
            level = level?.Trim();
            if (siteIndex < 0 || siteIndex >= Codes.Length)
                error = "참여병원을 선택해주세요.";
            else if (!ValidText(number, 19) || !Regex.IsMatch(number, @"^(?=.*[0-9])[A-Z0-9][A-Z0-9_-]*$"))
                error = "연구대상자 번호는 숫자를 포함해 영문·숫자·하이픈·밑줄로 19자 이내로 입력해주세요.";
            else if (!ValidText(device, 40))
                error = "기기 본체의 호흡훈련기 번호를 40자 이내로 입력해주세요.";
            else if (string.IsNullOrWhiteSpace(level))
                error = "중증도를 선택해 주세요.";
            else if (!ValidText(disease, 64) || !ValidText(level, 64))
                error = "대상 질환과 중증도를 각각 64자 이내로 입력해주세요. 개인정보는 제외해주세요.";
            else
            {
                record = new ParticipantRecord
                {
                    siteCode = Codes[siteIndex], siteName = Sites[siteIndex], participantNumber = number,
                    participantCode = Codes[siteIndex] + "-" + number, deviceId = device,
                    diagnosis = disease, severity = level
                };
                error = null;
                return true;
            }
            return false;
        }

        internal ParticipantRecord Register(ParticipantRecord previous)
        {
            var saved = (ParticipantRecord)MemberwiseClone();
            saved.installationId = previous?.installationId ?? Guid.NewGuid().ToString("D");
            saved.revision = checked((previous?.revision ?? 0) + 1);
            saved.registeredAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            saved.phoneModel = SystemInfo.deviceModel;
            saved.osVersion = SystemInfo.operatingSystem;
            saved.appVersion = Application.version;
            return saved;
        }

        internal bool IsValid()
        {
            int i = Array.IndexOf(Codes, siteCode);
            return revision > 0 && Guid.TryParseExact(installationId, "D", out _) &&
                !string.IsNullOrEmpty(registeredAtUtc) &&
                TryCreate(i, participantNumber, deviceId, diagnosis, severity, out var clean, out _) &&
                clean.participantCode == participantCode && clean.siteName == siteName;
        }
    }
}
