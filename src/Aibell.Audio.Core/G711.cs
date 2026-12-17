namespace Aibell.Audio;

/// <summary>ITU-T G.711 expansion tables (A-law and μ-law), built once from the companding laws; shared by the AIFF-C and CAF readers.</summary>
internal static class G711
{
    /// <summary>The A-law codes as floats in [−1, 1).</summary>
    public static readonly float[] ALaw = BuildALaw();

    /// <summary>The μ-law codes as floats in [−1, 1).</summary>
    public static readonly float[] MuLaw = BuildMuLaw();

    private static float[] BuildALaw()
    {
        float[] table = new float[256];
        for (int code = 0; code < 256; code++)
        {
            int a = code ^ 0x55;
            int exponent = (a >> 4) & 7;
            int mantissa = a & 0xF;
            int magnitude = exponent == 0 ? (mantissa << 4) + 8 : ((mantissa << 4) + 0x108) << (exponent - 1);
            table[code] = ((a & 0x80) != 0 ? magnitude : -magnitude) * (1f / 32768f);
        }
        return table;
    }

    private static float[] BuildMuLaw()
    {
        float[] table = new float[256];
        for (int code = 0; code < 256; code++)
        {
            int u = ~code & 0xFF;
            int magnitude = (((u & 0xF) << 3) + 0x84 << ((u >> 4) & 7)) - 0x84;
            table[code] = ((u & 0x80) != 0 ? -magnitude : magnitude) * (1f / 32768f);
        }
        return table;
    }
}
