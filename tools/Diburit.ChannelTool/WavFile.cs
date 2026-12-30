namespace Diburit.ChannelTool;

/// <summary>Reads recordings in the common WAV formats as 8 kHz mono, and writes 8 kHz mono 16-bit.</summary>
public static class WavFile
{
    public const int Rate = 8_000;

    public static void Write(string path, ReadOnlySpan<short> pcm)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8);
        writer.Write(36 + pcm.Length * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Rate);
        writer.Write(Rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(pcm.Length * 2);
        foreach (var sample in pcm)
            writer.Write(sample);
    }

    public static short[] Read(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (new string(reader.ReadChars(4)) != "RIFF")
            throw new InvalidDataException("Not a WAV file.");
        reader.ReadInt32();
        if (new string(reader.ReadChars(4)) != "WAVE")
            throw new InvalidDataException("Not a WAV file.");

        int format = 0, channels = 0, rate = 0, bits = 0;
        while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
        {
            var id = new string(reader.ReadChars(4));
            var length = reader.ReadUInt32();
            var next = reader.BaseStream.Position + length + (length & 1);
            if (id == "fmt ")
            {
                format = reader.ReadUInt16();
                channels = reader.ReadUInt16();
                rate = reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadInt16();
                bits = reader.ReadUInt16();
                if (format == 0xFFFE) // extensible: the real format starts the sub-format GUID
                {
                    reader.ReadBytes(8);
                    format = reader.ReadUInt16();
                }
            }
            else if (id == "data")
            {
                if (channels == 0 || rate <= 0 || !(format == 1 && bits is 16 or 24 or 32 || format == 3 && bits == 32))
                    throw new InvalidDataException($"Unsupported WAV format {format}, {bits} bit.");

                // A recorder that was killed may leave a wrong length, so read what is there.
                var available = reader.BaseStream.Length - reader.BaseStream.Position;
                var size = length == 0 ? available : Math.Min(length, available);
                var bytes = reader.ReadBytes(checked((int)size));
                var width = bits / 8;
                var mono = new float[bytes.Length / (width * channels)];
                for (var frame = 0; frame < mono.Length; frame++)
                {
                    var sum = 0f;
                    for (var channel = 0; channel < channels; channel++)
                    {
                        var at = (frame * channels + channel) * width;
                        sum += format == 3 ? BitConverter.ToSingle(bytes, at)
                            : bits == 16 ? BitConverter.ToInt16(bytes, at) / 32768f
                            : bits == 24 ? ((bytes[at] << 8 | bytes[at + 1] << 16 | bytes[at + 2] << 24) >> 8) / 8388608f
                            : BitConverter.ToInt32(bytes, at) / 2147483648f;
                    }

                    mono[frame] = sum / channels;
                }

                return Resample(mono, rate);
            }

            reader.BaseStream.Position = next;
        }

        throw new InvalidDataException("The WAV file has no audio data.");
    }

    // Windowed-sinc resampling with a low-pass below 4 kHz.
    private static short[] Resample(float[] input, int rate)
    {
        var step = (double)rate / Rate;
        var cutoff = Math.Min(1.0, 1.0 / step) * 0.92;
        var half = rate == Rate ? 0 : (int)Math.Ceiling(16 / cutoff);
        var output = new short[(int)(input.Length / step)];

        for (var n = 0; n < output.Length; n++)
        {
            double value;
            if (half == 0)
            {
                value = input[n];
            }
            else
            {
                var position = n * step;
                var centre = (int)position;
                value = 0;
                for (var k = Math.Max(0, centre - half); k <= Math.Min(input.Length - 1, centre + half); k++)
                {
                    var x = position - k;
                    var sinc = x == 0 ? 1 : Math.Sin(Math.PI * x * cutoff) / (Math.PI * x * cutoff);
                    value += input[k] * cutoff * sinc * (0.54 + 0.46 * Math.Cos(Math.PI * x / (half + 1)));
                }
            }

            output[n] = (short)Math.Clamp(Math.Round(value * 32767), short.MinValue, short.MaxValue);
        }

        return output;
    }
}
