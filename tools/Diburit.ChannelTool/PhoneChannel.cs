using System.Numerics;
using System.Runtime.InteropServices;

namespace Diburit.ChannelTool;

/// <summary>
/// Offline stand-in for the phone path: G.711 A-law (PBX leg) followed by AMR-NB (cellular leg),
/// with optional loss of 20 ms AMR frames. It does not model noise suppression, gain control,
/// jitter buffers or Bluetooth, so passing here is necessary but not sufficient.
/// Requires libopencore-amrnb (Debian/Ubuntu package libopencore-amrnb0).
/// </summary>
public static class PhoneChannel
{
    public const int AmrFrameSamples = 160;
    public const int Amr122 = 7;
    public const int Amr74 = 4;

    private const string Library = "libopencore-amrnb.so.0";

    [DllImport(Library)] private static extern IntPtr Encoder_Interface_init(int dtx);
    [DllImport(Library)] private static extern void Encoder_Interface_exit(IntPtr state);
    [DllImport(Library)] private static extern int Encoder_Interface_Encode(IntPtr state, int mode, short[] speech, byte[] serial, int forceSpeech);
    [DllImport(Library)] private static extern IntPtr Decoder_Interface_init();
    [DllImport(Library)] private static extern void Decoder_Interface_exit(IntPtr state);
    [DllImport(Library)] private static extern void Decoder_Interface_Decode(IntPtr state, byte[] serial, short[] speech, int badFrame);

    public static short[] Apply(ReadOnlySpan<short> pcm, int amrMode, double frameLoss = 0, int seed = 1) =>
        Amr(ALaw(pcm), amrMode, frameLoss, new Random(seed));

    public static short[] Amr(ReadOnlySpan<short> pcm, int mode, double frameLoss, Random random)
    {
        var encoder = Encoder_Interface_init(0);
        var decoder = Decoder_Interface_init();
        try
        {
            var frames = (pcm.Length + AmrFrameSamples - 1) / AmrFrameSamples + 1;
            var output = new short[frames * AmrFrameSamples];
            var input = new short[AmrFrameSamples];
            var decoded = new short[AmrFrameSamples];
            var serial = new byte[64];

            for (var frame = 0; frame < frames; frame++)
            {
                Array.Clear(input);
                var offset = frame * AmrFrameSamples;
                if (offset < pcm.Length)
                    pcm.Slice(offset, Math.Min(AmrFrameSamples, pcm.Length - offset)).CopyTo(input);

                Encoder_Interface_Encode(encoder, mode, input, serial, 0);
                if (random.NextDouble() < frameLoss)
                    serial[0] = 0x7C; // frame type 15 (NO_DATA): the decoder conceals the gap

                Decoder_Interface_Decode(decoder, serial, decoded, 0);
                decoded.CopyTo(output, offset);
            }

            return output;
        }
        finally
        {
            Encoder_Interface_exit(encoder);
            Decoder_Interface_exit(decoder);
        }
    }

    public static short[] ALaw(ReadOnlySpan<short> pcm)
    {
        var output = new short[pcm.Length];
        for (var index = 0; index < pcm.Length; index++)
        {
            var positive = pcm[index] >= 0;
            var magnitude = positive ? pcm[index] >> 3 : -(pcm[index] >> 3) - 1; // 0..4095
            var segment = 32 - BitOperations.LeadingZeroCount((uint)(magnitude >> 5));
            var mantissa = (magnitude >> Math.Max(segment, 1)) & 0x0F;
            var value = segment == 0
                ? (mantissa << 4) + 8
                : ((mantissa << 4) + 0x108) << (segment - 1);
            output[index] = (short)(positive ? value : -value);
        }

        return output;
    }
}
