using System;
using System.Collections.Generic;
using UnityEngine;

namespace PulmoTrainer.Clinical
{
    // Choices for new registrations only. Stored snapshots retain the exact labels
    // selected at registration, even after the available options change.
    [Serializable]
    internal sealed class ClinicalDiagnosis
    {
        [SerializeField] private string name;
        [SerializeField] private string[] levels;

        internal string Name => name;
        internal IReadOnlyList<string> Levels => levels;

        internal ClinicalDiagnosis(string name, params string[] levels)
        {
            this.name = name;
            this.levels = levels;
        }

        internal static bool ValidOptions(ClinicalDiagnosis[] options)
        {
            if (options == null || options.Length == 0) return false;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var option in options)
            {
                if (option == null || !ValidLabel(option.name) || !names.Add(option.name) ||
                    option.levels == null || option.levels.Length == 0) return false;
                var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string level in option.levels)
                    if (!ValidLabel(level) || !labels.Add(level)) return false;
            }
            return true;
        }

        private static bool ValidLabel(string value) =>
            ParticipantRecord.ValidText(value, 64) && value == value.Trim();
    }
}
