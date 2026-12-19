using System.Numerics;

namespace Aibell.Audio;

/// <summary>
/// The ADPCM decoder of ITU-T G.726 (12/1990) at 16, 24, 32 and 40 kbit/s (2-, 3-, 4- and 5-bit codes), which took over G.721 (32 kbit/s) and
/// G.723 (24 and 40 kbit/s). Each step follows the bit-exact computational details of G.726 §4.2: the sub-blocks are named after the
/// Recommendation's (MIX, RECONST, ADDA, ANTILOG, ADDB, FMULT, ACCUM, the predictor and scale factor updates and the tone and transition
/// detector), and every variable keeps the Recommendation's fixed-point representation, held as a non-negative masked integer.
/// </summary>
/// <remarks>
/// <see cref="Decode"/> returns the reconstructed uniform signal SR. The Recommendation's decoder goes on to convert SR to A-law or μ-law
/// (COMPRESS) and to adjust that code for synchronous tandem coding (SYNC); both only serve a link that carries log PCM, so they are left out
/// here, as G.726 Annex A (11/1994) leaves them out for a uniform PCM interface. <see cref="Limit"/> is that annex's output block LIMO.
/// <see cref="SignalEstimate"/> and <see cref="ScaleFactor"/> expose what COMPRESS and SYNC need.
/// </remarks>
internal sealed class G726
{
    // G.726 Tables 11 to 14: DQLN by the code's magnitude (the code itself when positive, its one's complement when negative).
    private static readonly int[] Dqln40 = [2048, 4030, 28, 104, 169, 224, 274, 318, 358, 395, 429, 459, 488, 514, 539, 566];
    private static readonly int[] Dqln32 = [2048, 4, 135, 213, 273, 323, 373, 425];
    private static readonly int[] Dqln24 = [2048, 135, 273, 373];
    private static readonly int[] Dqln16 = [116, 365];

    // FUNCTW: the scale factor multiplier WI (12-bit two's complement) by magnitude.
    private static readonly int[] Wi40 = [14, 14, 24, 39, 40, 41, 58, 100, 141, 179, 219, 280, 358, 440, 529, 696];
    private static readonly int[] Wi32 = [4084, 18, 41, 64, 112, 198, 355, 1122];
    private static readonly int[] Wi24 = [4092, 30, 137, 582];
    private static readonly int[] Wi16 = [4074, 439];

    // FUNCTF: F(I) by magnitude.
    private static readonly int[] Fi40 = [0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 2, 3, 4, 5, 6, 6];
    private static readonly int[] Fi32 = [0, 0, 0, 1, 1, 1, 3, 7];
    private static readonly int[] Fi24 = [0, 1, 2, 7];
    private static readonly int[] Fi16 = [0, 7];

    /// <summary>The variables a state holds, for <see cref="Save"/> and <see cref="Restore"/>.</summary>
    public const int StateLength = 25;

    private readonly int bits;
    private readonly int[] dqln, wi, fi;

    // The delayed variables of G.726 Table 6, at their reset values after construction.
    private int a1, a2, ap, dml, dms, pk1, pk2, sr1, sr2, td, yl, yu;
    private readonly int[] b = new int[6];
    private readonly int[] dq = new int[6];

    /// <summary>A decoder for <paramref name="bits"/>-bit codes, in its reset state.</summary>
    /// <param name="bits">2 (16 kbit/s), 3 (24 kbit/s), 4 (32 kbit/s) or 5 (40 kbit/s).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bits"/> is not 2, 3, 4 or 5.</exception>
    public G726(int bits)
    {
        (dqln, wi, fi) = bits switch
        {
            2 => (Dqln16, Wi16, Fi16),
            3 => (Dqln24, Wi24, Fi24),
            4 => (Dqln32, Wi32, Fi32),
            5 => (Dqln40, Wi40, Fi40),
            _ => throw new ArgumentOutOfRangeException(nameof(bits)),
        };
        this.bits = bits;
        Reset();
    }

    /// <summary>The signal estimate SE (15-bit two's complement) of the last <see cref="Decode"/>.</summary>
    public int SignalEstimate { get; private set; }

    /// <summary>The quantizer scale factor Y (13 bits) of the last <see cref="Decode"/>.</summary>
    public int ScaleFactor { get; private set; }

    /// <summary>Sets every delayed variable to its reset value (G.726 Table 6, column 4).</summary>
    public void Reset()
    {
        a1 = a2 = ap = dml = dms = pk1 = pk2 = td = 0;
        Array.Clear(b);
        Array.Fill(dq, 32);
        sr1 = sr2 = 32;
        yl = 34816;
        yu = 544;
    }

    /// <summary>Copies the state to <paramref name="destination"/>.</summary>
    /// <param name="destination">Room for <see cref="StateLength"/> values.</param>
    public void Save(Span<int> destination)
    {
        destination[0] = a1;
        destination[1] = a2;
        destination[2] = ap;
        destination[3] = dml;
        destination[4] = dms;
        destination[5] = pk1;
        destination[6] = pk2;
        destination[7] = sr1;
        destination[8] = sr2;
        destination[9] = td;
        destination[10] = yl;
        destination[11] = yu;
        b.CopyTo(destination[12..]);
        dq.CopyTo(destination[18..]);
    }

    /// <summary>Sets the state from values <see cref="Save"/> wrote.</summary>
    /// <param name="source">The saved state.</param>
    public void Restore(ReadOnlySpan<int> source)
    {
        a1 = source[0];
        a2 = source[1];
        ap = source[2];
        dml = source[3];
        dms = source[4];
        pk1 = source[5];
        pk2 = source[6];
        sr1 = source[7];
        sr2 = source[8];
        td = source[9];
        yl = source[10];
        yu = source[11];
        source.Slice(12, 6).CopyTo(b);
        source.Slice(18, 6).CopyTo(dq);
    }

    /// <summary>Decodes one ADPCM code and returns the reconstructed signal SR as a signed value (14 bits of magnitude, ±8192 full scale).</summary>
    /// <param name="code">The code; only its low <c>bits</c> bits are used.</param>
    /// <returns>The reconstructed signal, sign-extended.</returns>
    public int Decode(int code)
    {
        int i = code & ((1 << bits) - 1);
        int signBit = 1 << (bits - 1);
        int dqs = (i & signBit) != 0 ? 1 : 0;
        int im = dqs == 0 ? i : ~i & (signBit - 1);

        // FMULT and ACCUM: the signal estimate from the predictor coefficients and the delayed signals.
        int sezi = 0;
        for (int n = 0; n < 6; n++) sezi = (sezi + Fmult(b[n], dq[n])) & 65535;
        int sei = (((sezi + Fmult(a2, sr2)) & 65535) + Fmult(a1, sr1)) & 65535;
        int sez = sezi >> 1;
        int se = sei >> 1;

        // LIMA and MIX: the scale factor.
        int al = ap >= 256 ? 64 : ap >> 2;
        int dif = (yu + 16384 - (yl >> 6)) & 16383;
        int difs = dif >> 13;
        int difm = difs == 0 ? dif : (16384 - dif) & 8191;
        int prodm = (difm * al) >> 6;
        int prod = difs == 0 ? prodm : (16384 - prodm) & 16383;
        int y = ((yl >> 6) + prod) & 8191;

        // RECONST, ADDA and ANTILOG: the quantized difference signal, as 16-bit signed magnitude.
        int dql = (dqln[im] + (y >> 2)) & 4095;
        int dqMag = 0;
        if ((dql >> 11) == 0)
        {
            int dex = (dql >> 7) & 15;
            dqMag = ((128 + (dql & 127)) << 7) >> (14 - dex);
        }
        int dqv = (dqs << 15) + dqMag;

        // ADDB: the reconstructed signal; ADDC: the sign of DQ + SEZ.
        int dqi = dqs == 0 ? dqv : (65536 - dqMag) & 65535;
        int sr = (dqi + (se >> 14 == 0 ? se : 32768 + se)) & 65535;
        int dqsez = (dqi + (sez >> 14 == 0 ? sez : 32768 + sez)) & 65535;
        int pk0 = dqsez >> 15;
        int sigpk = dqsez == 0 ? 1 : 0;

        // TRANS: the transition detector, from the delayed TD and YL. Below 40 kbit/s DQ is taken as 15-bit signed magnitude.
        int ylint = yl >> 15;
        int thr1 = (32 + ((yl >> 10) & 31)) << ylint;
        int thr2 = bits == 5 ? (ylint > 9 ? 31 << 10 : thr1) : (ylint > 8 ? 31 << 9 : thr1);
        int dqthr = (thr2 + (thr2 >> 1)) >> 1;
        int tr = dqMag > dqthr && td == 1 ? 1 : 0;

        // UPA2 and LIMC: the a2 coefficient.
        int pks1 = pk0 ^ pk1;
        int pks2 = pk0 ^ pk2;
        int uga2a = pks2 == 0 ? 16384 : 114688;
        int fa1 = (a1 >> 15) == 0 ? (a1 <= 8191 ? a1 << 2 : 8191 << 2) : (a1 >= 57345 ? (a1 << 2) & 131071 : 24577 << 2);
        int fa = pks1 == 1 ? fa1 : (131072 - fa1) & 131071;
        int uga2b = (uga2a + fa) & 131071;
        int uga2 = sigpk == 1 ? 0 : (uga2b >> 16) == 0 ? uga2b >> 7 : (uga2b >> 7) + 64512;
        int ula2 = (a2 >> 15) == 0 ? (65536 - (a2 >> 7)) & 65535 : (65536 - ((a2 >> 7) + 65024)) & 65535;
        int a2t = (a2 + ((uga2 + ula2) & 65535)) & 65535;
        int a2p = a2t >= 32768 && a2t <= 53248 ? 53248 : a2t >= 12288 && a2t <= 32767 ? 12288 : a2t;

        // UPA1 and LIMD: the a1 coefficient.
        int uga1 = sigpk == 1 ? 0 : pks1 == 0 ? 192 : 65344;
        int ula1 = (a1 >> 15) == 0 ? (65536 - (a1 >> 8)) & 65535 : (65536 - ((a1 >> 8) + 65280)) & 65535;
        int a1t = (a1 + ((uga1 + ula1) & 65535)) & 65535;
        int a1ul = (15360 + 65536 - a2p) & 65535;
        int a1ll = (a2p + 65536 - 15360) & 65535;
        int a1p = a1t >= 32768 && a1t <= a1ll ? a1ll : a1t >= a1ul && a1t <= 32767 ? a1ul : a1t;

        // XOR and UPB: the sixth-order coefficients, with the leak of the rate (1/512 at 40 kbit/s, else 1/256).
        int leak = bits == 5 ? 9 : 8;
        int leakSign = bits == 5 ? 65408 : 65280;
        for (int n = 0; n < 6; n++)
        {
            int u = dqs ^ (dq[n] >> 10);
            int ugb = dqMag == 0 ? 0 : u == 0 ? 128 : 65408;
            int ulb = (b[n] >> 15) == 0 ? (65536 - (b[n] >> leak)) & 65535 : (65536 - ((b[n] >> leak) + leakSign)) & 65535;
            int bp = (b[n] + ((ugb + ulb) & 65535)) & 65535;
            b[n] = tr == 1 ? 0 : bp;
        }

        // TONE, and TRIGB for the second-order coefficients and the tone detector.
        int tdp = a2p >= 32768 && a2p < 53760 ? 1 : 0;
        a1 = tr == 1 ? 0 : a1p;
        a2 = tr == 1 ? 0 : a2p;

        // FUNCTW, FILTD, LIMB and FILTE: the fast and slow scale factors.
        int wiv = wi[im];
        int difd = ((wiv << 5) + 131072 - y) & 131071;
        int yut = (y + ((difd >> 16) == 0 ? difd >> 5 : (difd >> 5) + 4096)) & 8191;
        int yup = ((yut + 15840) & 16383) >> 13 == 1 ? 544 : ((yut + 11264) & 16383) >> 13 == 0 ? 5120 : yut;
        int dife = (yup + ((1048576 - yl) >> 6)) & 16383;
        int ylp = (yl + ((dife >> 13) == 0 ? dife : dife + 507904)) & 524287;

        // FUNCTF, FILTA, FILTB, SUBTC, FILTC and TRIGA: the adaptation speed control.
        int fiv = fi[im];
        int difa = ((fiv << 9) + 8192 - dms) & 8191;
        int dmsp = (((difa >> 12) == 0 ? difa >> 5 : (difa >> 5) + 3840) + dms) & 4095;
        int difb = ((fiv << 11) + 32768 - dml) & 32767;
        int dmlp = (((difb >> 14) == 0 ? difb >> 7 : (difb >> 7) + 16128) + dml) & 16383;
        int difc = ((dmsp << 2) + 32768 - dmlp) & 32767;
        int difcm = (difc >> 14) == 0 ? difc : (32768 - difc) & 16383;
        int ax = y >= 1536 && difcm < dmlp >> 3 && tdp == 0 ? 0 : 1;
        int diff = ((ax << 9) + 2048 - ap) & 2047;
        int app = (((diff >> 10) == 0 ? diff >> 4 : (diff >> 4) + 896) + ap) & 1023;

        // FLOATA and FLOATB, then the delays.
        for (int n = 5; n > 0; n--) dq[n] = dq[n - 1];
        dq[0] = Float(dqs, dqMag);
        sr2 = sr1;
        sr1 = Float(sr >> 15, (sr >> 15) == 0 ? sr : (65536 - sr) & 32767);
        pk2 = pk1;
        pk1 = pk0;
        td = tr == 1 ? 0 : tdp;
        yu = yup;
        yl = ylp;
        dms = dmsp;
        dml = dmlp;
        ap = tr == 1 ? 256 : app;

        SignalEstimate = se;
        ScaleFactor = y;
        return sr >= 32768 ? sr - 65536 : sr;
    }

    /// <summary>
    /// LIMO, the output limiting of G.726 Annex A (§ A.3.5, as Corrigendum 1 (05/2005) amends it): SR limited to the 14-bit two's complement
    /// uniform PCM output SO.
    /// </summary>
    /// <param name="sr">The reconstructed signal, sign-extended, as <see cref="Decode"/> returns it.</param>
    /// <returns>SO, sign-extended: −8192 to 8191.</returns>
    public static int Limit(int sr) => Math.Clamp(sr, -8192, 8191);

    // FLOATA / FLOATB: a sign and a magnitude as the 11-bit floating point word (sign, 4 exponent bits, 6 mantissa bits).
    private static int Float(int sign, int magnitude)
    {
        int exp = 32 - BitOperations.LeadingZeroCount((uint)magnitude);
        int mant = magnitude == 0 ? 1 << 5 : (magnitude << 6) >> exp;
        return (sign << 10) + (exp << 6) + mant;
    }

    // FMULT: a 16-bit two's complement coefficient times an 11-bit floating point signal, as 16-bit two's complement.
    private static int Fmult(int an, int srn)
    {
        int anS = an >> 15;
        int anMag = anS == 0 ? an >> 2 : (16384 - (an >> 2)) & 8191;
        int anExp = 32 - BitOperations.LeadingZeroCount((uint)anMag);
        int anMant = anMag == 0 ? 1 << 5 : (anMag << 6) >> anExp;
        int wanS = (srn >> 10) ^ anS;
        int wanExp = ((srn >> 6) & 15) + anExp;
        int wanMant = (((srn & 63) * anMant) + 48) >> 4;
        int wanMag = wanExp <= 26 ? (wanMant << 7) >> (26 - wanExp) : ((wanMant << 7) << (wanExp - 26)) & 32767;
        return wanS == 0 ? wanMag : (65536 - wanMag) & 65535;
    }
}
