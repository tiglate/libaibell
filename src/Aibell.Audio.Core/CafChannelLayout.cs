using System.Buffers.Binary;

namespace Aibell.Audio;

/// <summary>
/// Maps a CAF channel layout chunk ('chan': Apple, Core Audio Format Specification 1.0) onto WAVE speakers. The layout is a layout tag, a
/// channel bitmap, or a description (a channel label) per channel; the tags, labels and bitmap bits are those of Apple's CoreAudioBaseTypes.h
/// (AudioChannelLayoutTag, AudioChannelLabel, AudioChannelBitmap), whose header comments give each tag's channel order. A layout whose every
/// channel has a WAVE speaker yields the WAVE speaker mask and the order that puts the channels in WAVE order; any other layout (ambisonics,
/// mid/side, wide or top-middle speakers, discrete channels) yields nothing, and the channels stay as stored.
/// </summary>
internal static class CafChannelLayout
{
    private const uint UseChannelDescriptions = 0;
    private const uint UseChannelBitmap = 1u << 16;

    // AudioChannelLabel values.
    private const int Left = 1, Right = 2, Center = 3, Lfe = 4, LeftSurround = 5, RightSurround = 6, LeftCenter = 7, RightCenter = 8,
        CenterSurround = 9, LeftSurroundDirect = 10, RightSurroundDirect = 11, TopCenterSurround = 12, VerticalHeightLeft = 13,
        VerticalHeightCenter = 14, VerticalHeightRight = 15, TopBackLeft = 16, TopBackCenter = 17, TopBackRight = 18, RearSurroundLeft = 33,
        RearSurroundRight = 34, LeftWide = 35, RightWide = 36, Lfe2 = 37, LeftTotal = 38, RightTotal = 39, HearingImpaired = 40, Narration = 41,
        Mono = 42, CenterSurroundDirect = 44, Haptic = 45, LeftTopMiddle = 49, RightTopMiddle = 51, LeftTopRear = 52, CenterTopRear = 53,
        RightTopRear = 54, HeadphonesLeft = 301, HeadphonesRight = 302;

    // The abbreviations of the header's channel-order comments.
    private static readonly Dictionary<string, int> Labels = new(StringComparer.Ordinal)
    {
        ["L"] = Left,
        ["R"] = Right,
        ["C"] = Center,
        ["LFE"] = Lfe,
        ["LFE1"] = Lfe,
        ["Ls"] = LeftSurround,
        ["Rs"] = RightSurround,
        ["Lc"] = LeftCenter,
        ["Rc"] = RightCenter,
        ["Cs"] = CenterSurround,
        ["Lsd"] = LeftSurroundDirect,
        ["Rsd"] = RightSurroundDirect,
        ["Ts"] = TopCenterSurround,
        ["Vhl"] = VerticalHeightLeft,
        ["Vhc"] = VerticalHeightCenter,
        ["Vhr"] = VerticalHeightRight,
        ["Rls"] = RearSurroundLeft,
        ["Rrs"] = RearSurroundRight,
        ["Lw"] = LeftWide,
        ["Rw"] = RightWide,
        ["LFE2"] = Lfe2,
        ["Lt"] = LeftTotal,
        ["Rt"] = RightTotal,
        ["HI"] = HearingImpaired,
        ["VI"] = Narration,
        ["Csd"] = CenterSurroundDirect,
        ["Haptic"] = Haptic,
        ["Ltm"] = LeftTopMiddle,
        ["Rtm"] = RightTopMiddle,
        ["Ltr"] = LeftTopRear,
        ["Ctr"] = CenterTopRear,
        ["Rtr"] = RightTopRear,
        ["Mono"] = Mono,
    };

    // The predefined layout tags (the high 16 bits; the low 16 are the channel count) and their channel order, from the header's comments.
    // Tags without a speaker order (ambisonics, mid/side, X-Y, binaural, cube) are left out, so they map to nothing.
    private static readonly Dictionary<int, string> Tags = new()
    {
        [100] = "Mono",
        [101] = "L R",
        [102] = "L R",
        [103] = "Lt Rt",
        [108] = "L R Ls Rs",
        [109] = "L R Ls Rs C",
        [110] = "L R Ls Rs C Cs",
        [111] = "L R Ls Rs C Cs Lw Rw",
        [113] = "L R C",
        [114] = "C L R",
        [115] = "L R C Cs",
        [116] = "C L R Cs",
        [117] = "L R C Ls Rs",
        [118] = "L R Ls Rs C",
        [119] = "L C R Ls Rs",
        [120] = "C L R Ls Rs",
        [121] = "L R C LFE Ls Rs",
        [122] = "L R Ls Rs C LFE",
        [123] = "L C R Ls Rs LFE",
        [124] = "C L R Ls Rs LFE",
        [125] = "L R C LFE Ls Rs Cs",
        [126] = "L R C LFE Ls Rs Lc Rc",
        [127] = "C Lc Rc L R Ls Rs LFE",
        [128] = "L R C LFE Ls Rs Rls Rrs",
        [129] = "L R Ls Rs C LFE Lc Rc",
        [130] = "L R C LFE Ls Rs Lt Rt",
        [131] = "L R Cs",
        [132] = "L R Ls Rs",
        [133] = "L R LFE",
        [134] = "L R LFE Cs",
        [135] = "L R LFE Ls Rs",
        [136] = "L R C LFE",
        [137] = "L R C LFE Cs",
        [138] = "L R Ls Rs LFE",
        [139] = "L R Ls Rs C Cs",
        [140] = "L R Ls Rs C Rls Rrs",
        [141] = "C L R Ls Rs Cs",
        [142] = "C L R Ls Rs Cs LFE",
        [143] = "C L R Ls Rs Rls Rrs",
        [144] = "C L R Ls Rs Rls Rrs Cs",
        [145] = "L R C Vhc Lsd Rsd Ls Rs Vhl Vhr Lw Rw Csd Cs LFE1 LFE2",
        [146] = "L R C Vhc Lsd Rsd Ls Rs Vhl Vhr Lw Rw Csd Cs LFE1 LFE2 Lc Rc HI VI Haptic",
        [148] = "L R Ls Rs C Lc Rc",
        [149] = "C LFE",
        [150] = "L C R",
        [151] = "L C R Cs",
        [152] = "L C R LFE",
        [153] = "L R Cs LFE",
        [154] = "L C R Cs LFE",
        [155] = "L C R Ls Rs Cs",
        [156] = "L C R Ls Rs Rls Rrs",
        [157] = "L C R Ls Rs LFE Cs",
        [158] = "L C R Ls Rs LFE Ts",
        [159] = "L C R Ls Rs LFE Vhc",
        [160] = "L C R Ls Rs LFE Rls Rrs",
        [161] = "L C R Ls Rs LFE Lc Rc",
        [162] = "L C R Ls Rs LFE Lsd Rsd",
        [163] = "L C R Ls Rs LFE Lw Rw",
        [164] = "L C R Ls Rs LFE Vhl Vhr",
        [165] = "L C R Ls Rs LFE Cs Ts",
        [166] = "L C R Ls Rs LFE Cs Vhc",
        [167] = "L C R Ls Rs LFE Ts Vhc",
        [168] = "C L R LFE",
        [169] = "C L R Cs LFE",
        [170] = "Lc Rc L R Ls Rs",
        [171] = "C L R Rls Rrs Ts",
        [172] = "C Cs L R Rls Rrs",
        [173] = "Lc Rc L R Ls Rs LFE",
        [174] = "C L R Rls Rrs Ts LFE",
        [175] = "C Cs L R Rls Rrs LFE",
        [176] = "Lc C Rc L R Ls Rs",
        [177] = "Lc C Rc L R Ls Rs LFE",
        [178] = "Lc Rc L R Ls Rs Rls Rrs",
        [179] = "Lc C Rc L R Ls Cs Rs",
        [180] = "Lc Rc L R Ls Rs Rls Rrs LFE",
        [181] = "Lc C Rc L R Ls Cs Rs LFE",
        [182] = "C L R Ls Rs LFE Cs",
        [183] = "C L R Ls Rs Rls Rrs LFE",
        [184] = "C L R Ls Rs LFE Vhl Vhr",
        [185] = "L R Rls Rrs",
        [186] = "L R C Rls Rrs",
        [187] = "L R C LFE Rls Rrs",
        [188] = "L R C LFE Cs Ls Rs",
        [189] = "L R C LFE Rls Rrs Ls Rs",
        [192] = "L R C LFE Ls Rs Rls Rrs Vhl Vhr Ltr Rtr",
        [193] = "L R C LFE Ls Rs Rls Rrs Lw Rw Vhl Vhr Ltm Rtm Ltr Rtr",
        [194] = "L R C LFE Ls Rs Ltm Rtm",
        [195] = "L R C LFE Ls Rs Vhl Vhr Ltr Rtr",
        [196] = "L R C LFE Ls Rs Rls Rrs Ltm Rtm",
    };

    /// <summary>
    /// The WAVE speaker mask of <paramref name="chunk"/> (the contents of a 'chan' chunk) and, for each output channel in WAVE order, the stored
    /// channel it comes from. False when the chunk is damaged, does not describe <paramref name="channels"/> channels, or has a channel no WAVE
    /// speaker stands for.
    /// </summary>
    public static bool TryMap(ReadOnlySpan<byte> chunk, int channels, out int mask, out int[] order)
    {
        mask = 0;
        order = [];
        int[]? labels = ReadLabels(chunk, channels);
        return labels is not null && TryAssign(labels, out mask, out order);
    }

    // The label of each stored channel, or null.
    internal static int[]? ReadLabels(ReadOnlySpan<byte> chunk, int channels)
    {
        if (chunk.Length < 12 || channels is < 1 or > 32) return null;
        uint tag = BinaryPrimitives.ReadUInt32BigEndian(chunk);
        uint bitmap = BinaryPrimitives.ReadUInt32BigEndian(chunk[4..]);
        if (tag == UseChannelDescriptions)
        {
            uint count = BinaryPrimitives.ReadUInt32BigEndian(chunk[8..]);
            if (count != channels || chunk.Length - 12 < channels * 20L) return null;
            int[] labels = new int[channels];
            for (int i = 0; i < channels; i++)
            {
                uint label = BinaryPrimitives.ReadUInt32BigEndian(chunk[(12 + i * 20)..]);
                labels[i] = label > int.MaxValue ? 0 : (int)label;
            }
            return labels;
        }
        if (tag == UseChannelBitmap)
        {
            // The lowest set bit is the first channel; bits 0 to 17 are the labels 1 to 18, and the top bits have labels of their own.
            List<int> labels = [];
            for (int bit = 0; bit < 32; bit++)
            {
                if ((bitmap & 1u << bit) == 0) continue;
                labels.Add(bit switch
                {
                    < 18 => bit + 1,
                    21 => LeftTopMiddle,
                    23 => RightTopMiddle,
                    24 => LeftTopRear,
                    25 => CenterTopRear,
                    26 => RightTopRear,
                    _ => 0,
                });
            }
            return labels.Count == channels ? [.. labels] : null;
        }
        if ((tag & 0xFFFF) != channels || !Tags.TryGetValue((int)(tag >> 16), out string? names)) return null;
        string[] parts = names.Split(' ');
        return parts.Length == channels ? [.. parts.Select(name => Labels[name])] : null;
    }

    // Gives every label a WAVE speaker. Surrounds have two candidates: a layout with both surround and rear surround pairs (7.1) puts the rear
    // pair at the back and the surround pair at the sides, as the header's WAVE_7_1 tag (L R C LFE Rls Rrs Ls Rs) lines them up with WAVE's 7.1
    // order; on its own a surround pair is the back pair of WAVE 5.1 (the header's labels note Ls and Rs as WAVE's back left and right).
    internal static bool TryAssign(int[] labels, out int mask, out int[] order)
    {
        mask = 0;
        order = [];
        if (labels.Length == 0) return false;
        int[] speakers = new int[labels.Length];
        // Labels with a single speaker first, then the rear surrounds, then the direct surrounds, then the surrounds, so each pair takes the
        // first of its candidates still free.
        for (int pass = 0; pass < 4; pass++)
        {
            for (int i = 0; i < labels.Length; i++)
            {
                int[] candidates = Candidates(labels[i]);
                int rank = labels[i] switch
                {
                    RearSurroundLeft or RearSurroundRight => 1,
                    LeftSurroundDirect or RightSurroundDirect => 2,
                    LeftSurround or RightSurround => 3,
                    _ => 0,
                };
                if (rank != pass) continue;
                int speaker = -1;
                foreach (int bit in candidates)
                {
                    if ((mask & 1 << bit) != 0) continue;
                    speaker = bit;
                    break;
                }
                if (speaker < 0) return false;
                speakers[i] = speaker;
                mask |= 1 << speaker;
            }
        }
        order = [.. Enumerable.Range(0, labels.Length).OrderBy(i => speakers[i])];
        return true;
    }

    // The WAVE speaker bits a label may stand for, preferred first (bit 0 front left, 1 front right, 2 front centre, 3 LFE, 4 back left,
    // 5 back right, 6 front left of centre, 7 front right of centre, 8 back centre, 9 side left, 10 side right, 11 top centre, 12 to 14 top
    // front left, centre and right, 15 to 17 top back left, centre and right).
    private static int[] Candidates(int label) => label switch
    {
        Left or LeftTotal or HeadphonesLeft => [0],
        Right or RightTotal or HeadphonesRight => [1],
        Center or Mono => [2],
        Lfe => [3],
        LeftSurround or RearSurroundLeft => [4, 9],
        RightSurround or RearSurroundRight => [5, 10],
        LeftCenter => [6],
        RightCenter => [7],
        CenterSurround => [8],
        LeftSurroundDirect => [9, 4],
        RightSurroundDirect => [10, 5],
        TopCenterSurround => [11],
        VerticalHeightLeft => [12],
        VerticalHeightCenter => [13],
        VerticalHeightRight => [14],
        TopBackLeft => [15],
        TopBackCenter => [16],
        TopBackRight => [17],
        _ => [],
    };
}
