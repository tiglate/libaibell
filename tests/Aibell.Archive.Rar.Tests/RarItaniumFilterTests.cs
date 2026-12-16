using System.Numerics;
using Aibell.Archive.Rar;

namespace Aibell.Archive.Rar.Tests;

/// <summary>
/// The RAR 3.x Itanium filter. No RAR that runs here writes RAR 3.x archives, so the transform is checked directly: the tests encode
/// bundles with their own bit arithmetic (a 128-bit integer, independent of the decoder's) and expect the filter to restore them.
/// </summary>
public sealed class RarItaniumFilterTests
{
    private static readonly int[] BranchSlots = [4, 4, 6, 6, 0, 0, 7, 7, 4, 4, 0, 0, 4, 4, 0, 0];

    private static BigInteger Bundle(byte[] data, int offset) => new(data.AsSpan(offset, 16), isUnsigned: true);

    private static void Store(byte[] data, int offset, BigInteger bundle)
    {
        Span<byte> bytes = stackalloc byte[17];
        bytes.Clear();
        bundle.TryWriteBytes(bytes, out _, isUnsigned: true);
        bytes[..16].CopyTo(data.AsSpan(offset, 16));
    }

    private static int Field(BigInteger bundle, int bit, int count) => (int)(bundle >> bit & (BigInteger.One << count) - 1);

    private static BigInteger WithField(BigInteger bundle, int bit, int count, int value)
    {
        BigInteger mask = (BigInteger.One << count) - 1 << bit;
        return bundle & ~mask & (BigInteger.One << 128) - 1 | (BigInteger)value << bit;
    }

    // What an encoder does: add the bundle's absolute position, in bundles, to each branch target.
    private static byte[] Encode(byte[] plain, long position)
    {
        byte[] data = (byte[])plain.Clone();
        for (int j = 0; j < data.Length - 21; j += 16)
        {
            int template = (data[j] & 0x1F) - 16;
            if (template < 0) continue;
            BigInteger bundle = Bundle(data, j);
            for (int slot = 0; slot < 3; slot++)
            {
                if ((BranchSlots[template] & 1 << slot) == 0) continue;
                int start = 5 + 41 * slot;
                if (Field(bundle, start + 37, 4) != 5) continue;
                int target = Field(bundle, start + 13, 20);
                bundle = WithField(bundle, start + 13, 20, (int)(target + (position >> 4) + (j >> 4) & 0xFFFFF));
            }
            Store(data, j, bundle);
        }
        return data;
    }

    private static byte[] Code(int bundles, int seed)
    {
        var random = new Random(seed);
        var data = new byte[bundles * 16];
        random.NextBytes(data);
        for (int j = 0; j < data.Length; j += 16)
        {
            // Mostly templates 16-31, with a branch opcode in every slot, so the filter has work in nearly every bundle.
            data[j] = (byte)(data[j] & 0xE0 | 16 + random.Next(16));
            BigInteger bundle = Bundle(data, j);
            for (int slot = 0; slot < 3; slot++)
            {
                if (random.Next(4) != 0) bundle = WithField(bundle, 5 + 41 * slot + 37, 4, 5);
            }
            Store(data, j, bundle);
        }
        return data;
    }

    [TestCase(0L)]
    [TestCase(0x30L)]
    [TestCase(0x123450L)]
    [TestCase(0x7FFFFFF0L)]
    public void Itanium_RestoresEncodedBranches(long position)
    {
        byte[] plain = Code(200, (int)position);
        byte[] data = Encode(plain, position);
        Assert.That(data, Is.Not.EqualTo(plain));

        Rar3Decoder.Itanium(data, position);

        Assert.That(data, Is.EqualTo(plain));
    }

    [Test]
    public void Itanium_SubtractsTheBundlePositionFromOneBranchTarget()
    {
        // Template 0x10 selects slot 2 only, which starts at bit 87: its opcode sits at bits 124-127 and its target at bits 100-119.
        var bundle = BigInteger.Zero;
        bundle = WithField(bundle, 0, 5, 0x10);
        bundle = WithField(bundle, 124, 4, 5);
        bundle = WithField(bundle, 100, 20, 0x00010);
        var data = new byte[64];
        Store(data, 16, bundle);

        Rar3Decoder.Itanium(data, 0x20);

        // The second bundle of a block that starts at bundle 2 is bundle 3: 0x10 - 3 = 0xD.
        Assert.That(Field(Bundle(data, 16), 100, 20), Is.EqualTo(0xD));
    }

    [Test]
    public void Itanium_WrapsTheTargetBelowZero()
    {
        var bundle = WithField(WithField(WithField(BigInteger.Zero, 0, 5, 0x10), 124, 4, 5), 100, 20, 1);
        var data = new byte[48];
        Store(data, 0, bundle);

        Rar3Decoder.Itanium(data, 0x50);

        Assert.That(Field(Bundle(data, 0), 100, 20), Is.EqualTo(0xFFFFC));
    }

    [TestCase(0x0F, 5)]
    [TestCase(0x14, 5)]
    [TestCase(0x10, 4)]
    public void Itanium_LeavesOtherBundlesAlone(int template, int opcode)
    {
        // Templates below 16, templates without branch slots, and slots without the branch opcode stay as they are.
        var bundle = WithField(WithField(WithField(BigInteger.Zero, 0, 5, template), 124, 4, opcode), 100, 20, 0x12345);
        var data = new byte[48];
        Store(data, 0, bundle);
        byte[] before = (byte[])data.Clone();

        Rar3Decoder.Itanium(data, 0x1000);

        Assert.That(data, Is.EqualTo(before));
    }

    [Test]
    public void Itanium_StopsBeforeTheLastBundles()
    {
        // Only bundles that start more than 21 bytes before the end are visited: of a 48-byte block, the first two.
        var branch = WithField(WithField(WithField(BigInteger.Zero, 0, 5, 0x10), 124, 4, 5), 100, 20, 0x100);
        var data = new byte[48];
        Store(data, 0, branch);
        Store(data, 16, branch);
        Store(data, 32, branch);

        Rar3Decoder.Itanium(data, 0);

        Assert.That(new[] { Field(Bundle(data, 0), 100, 20), Field(Bundle(data, 16), 100, 20), Field(Bundle(data, 32), 100, 20) },
            Is.EqualTo(new[] { 0x100, 0xFF, 0x100 }));
    }
}
