using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace PulmoTrainer.Telemetry
{
    // Reuse the line and numeric scratch space. No boxing, per-cell strings or
    // culture-dependent delimiters. Never write an incomplete or misaligned row.
    internal sealed class CsvRow : IDisposable
    {
        private static readonly char[] Special = { ',', '"', '\r', '\n' };
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private readonly StreamWriter writer;
        private readonly int width;
        private char[] line = new char[2048];
        private int length;
        private int count;

        internal CsvRow(string path, string header)
        {
            width = header.Split(',').Length;
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 32768);
            try { writer = new StreamWriter(stream, new UTF8Encoding(false), 32768); }
            catch { stream.Dispose(); throw; }
            try { writer.WriteLine(header); }
            catch { writer.Dispose(); throw; }
        }

        private void Begin(int space = 32)
        {
            if (length + space + 2 > line.Length)
                Array.Resize(ref line, Math.Max(line.Length * 2, length + space + 2));
            if (count++ > 0) line[length++] = ',';
        }

        internal void Add(string value)
        {
            if (string.IsNullOrEmpty(value)) { Begin(); return; }
            bool escape = value.IndexOfAny(Special) >= 0;
            Begin(escape ? value.Length * 2 + 2 : value.Length);
            if (!escape)
            {
                value.CopyTo(0, line, length, value.Length);
                length += value.Length;
                return;
            }
            line[length++] = '"';
            foreach (char c in value)
            {
                if (c == '"') line[length++] = '"';
                line[length++] = c;
            }
            line[length++] = '"';
        }

        internal void Add(bool? value)
        {
            Begin();
            if (value.HasValue) line[length++] = value.Value ? '1' : '0';
        }

        internal void Add(int? value) => Add((long?)value);
        internal void Add(long? value)
        {
            Begin();
            if (!value.HasValue) return;
            if (!value.Value.TryFormat(line.AsSpan(length), out int written, default, Invariant))
                throw new InvalidDataException("Integer formatting failed");
            length += written;
        }

        internal void Add(float? value)
        {
            Begin();
            if (!value.HasValue || float.IsNaN(value.Value) || float.IsInfinity(value.Value)) return;
            if (!value.Value.TryFormat(line.AsSpan(length), out int written, "G9", Invariant))
                throw new InvalidDataException("Single formatting failed");
            length += written;
        }

        internal void Add(double? value)
        {
            Begin();
            if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value)) return;
            if (!value.Value.TryFormat(line.AsSpan(length), out int written, "G17", Invariant))
                throw new InvalidDataException("Double formatting failed");
            length += written;
        }

        internal void End()
        {
            if (count != width)
                throw new InvalidDataException($"Telemetry schema expects {width} columns, received {count}.");
            writer.WriteLine(line, 0, length);
            count = length = 0;
        }

        internal void Flush(bool durable = false)
        {
            writer.Flush();
            if (durable) ((FileStream)writer.BaseStream).Flush(true);
        }
        public void Dispose() => writer.Dispose();
    }
}
