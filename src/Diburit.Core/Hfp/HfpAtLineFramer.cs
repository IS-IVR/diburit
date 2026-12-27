using System.Text;

namespace Diburit.Core.Hfp;

/// <summary>
/// Converts arbitrary RFCOMM byte chunks into complete ASCII AT lines.
/// RFCOMM read boundaries are not message boundaries.
/// </summary>
public sealed class HfpAtLineFramer
{
    private readonly StringBuilder _pending = new();
    private readonly int _maximumLineLength;

    public HfpAtLineFramer(int maximumLineLength = 1_024)
    {
        if (maximumLineLength is < 16 or > 16_384)
            throw new ArgumentOutOfRangeException(nameof(maximumLineLength));

        _maximumLineLength = maximumLineLength;
    }

    public IReadOnlyList<string> Append(ReadOnlySpan<byte> bytes)
    {
        var completed = new List<string>();

        foreach (var value in bytes)
        {
            if (value == (byte)'\n')
            {
                var line = _pending.ToString().TrimEnd('\r');
                _pending.Clear();

                if (line.Length > 0)
                    completed.Add(line);

                continue;
            }

            if (value > 0x7F)
                throw new InvalidDataException("HFP AT control messages must be ASCII.");

            if (_pending.Length >= _maximumLineLength)
            {
                _pending.Clear();
                throw new InvalidDataException($"HFP AT line exceeded {_maximumLineLength} characters.");
            }

            _pending.Append((char)value);
        }

        return completed;
    }

    public void Reset() => _pending.Clear();
}