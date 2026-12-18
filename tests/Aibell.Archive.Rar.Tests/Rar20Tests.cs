namespace Aibell.Archive.Rar.Tests;

/// <summary>
/// The RAR 2.x compression, on the archives <c>generate-rar20.py</c> writes (fixtures/rar20): an LZ stream that uses every kind of symbol
/// and matches on both sides of each length threshold, an audio stream of one to four channels with LZ blocks in between, and a solid
/// set whose first file ends with the tables of the second and whose audio files go on from one to the next.
/// </summary>
[TestFixture]
public class Rar20Tests
{
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "fixtures", "rar20");

    private static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(Fixtures, name));

    private static byte[] Source(string name) => File.ReadAllBytes(Path.Combine(Fixtures, "source", name));

    [TestCase("lz.rar")]
    [TestCase("audio.rar")]
    [TestCase("solid.rar")]
    public void Extract_ReproducesEveryFile(string archive)
    {
        RarArchive rar = RarArchive.Parse(Bytes(archive));

        foreach (RarEntry entry in rar.Entries)
        {
            Assert.That(rar.Extract(entry), Is.EqualTo(Source(entry.Name)), entry.Name);
        }
    }

    [Test]
    public void Extract_ReadsBothUnpackVersions()
    {
        RarArchive rar = RarArchive.Parse(Bytes("lz.rar"));

        Assert.That(rar.Entries.Select(e => e.UnpackVersion), Is.EqualTo(new[] { 20, 26 }));
    }

    [Test]
    public void Extract_Solid_InReverseOrder_ReplaysTheFilesBefore()
    {
        RarArchive rar = RarArchive.Parse(Bytes("solid.rar"));

        foreach (RarEntry entry in rar.Entries.Reverse())
        {
            Assert.That(rar.Extract(entry), Is.EqualTo(Source(entry.Name)), entry.Name);
        }
    }

    [Test]
    public void Extract_Solid_SecondFileAlone_TakesTheTablesTheFirstEndedWith()
    {
        RarArchive rar = RarArchive.Parse(Bytes("solid.rar"));

        Assert.That(rar.Extract(rar.Entries[1]), Is.EqualTo(Source("second.txt")));
    }

    [Test]
    public void Unpack_AnIncompleteTableAfterAFile_LeavesTheTablesAsTheyWere()
    {
        // First file: a table where literal 'A' is "0" and the table change 269 is "1", then "AAA", then 269 and the start of a four-channel
        // audio table whose precode is empty, so it cannot be read. The second (solid) file must still decode with the first file's table.
        var first = new BitWriter();
        first.Put(0, 1); // LZ
        first.Put(0, 1); // fresh lengths
        for (int symbol = 0; symbol < 19; symbol++) first.Put(symbol is 1 or 18 ? 1 : 0, 4); // precode: 1 is "0", 18 is "1"
        first.Put(1, 1); first.Put(54, 7); // 65 zeros
        first.Put(0, 1); // length 1 for 'A' (65)
        first.Put(1, 1); first.Put(127, 7); // 138 zeros
        first.Put(1, 1); first.Put(54, 7); // 65 zeros: up to 269
        first.Put(0, 1); // length 1 for 269
        first.Put(1, 1); first.Put(93, 7); // 104 zeros: the rest of the 374
        first.Put(0, 3); // "AAA"
        first.Put(1, 1); // 269
        first.Put(1, 1); first.Put(0, 1); first.Put(3, 2); // audio, fresh lengths, four channels
        first.Put(0, 4 * 19); // an empty precode
        var second = new BitWriter();
        second.Put(0, 2); // "AA"
        var decoder = new Rar20Decoder(1 << 16);

        byte[] firstBytes = first.ToArray(), secondBytes = second.ToArray();
        Assert.That(Unpack(decoder, firstBytes, 0, firstBytes.Length, 3, solid: false), Is.EqualTo("AAA"u8.ToArray()));
        Assert.That(Unpack(decoder, secondBytes, 0, secondBytes.Length, 2, solid: true), Is.EqualTo("AA"u8.ToArray()));
    }

    private sealed class BitWriter
    {
        private readonly List<int> bits = [];

        public void Put(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--) bits.Add(value >> i & 1);
        }

        public byte[] ToArray()
        {
            var bytes = new byte[(bits.Count + 7) / 8];
            for (int i = 0; i < bits.Count; i++) bytes[i / 8] |= (byte)(bits[i] << 7 - i % 8);
            return bytes;
        }
    }

    [TestCase("lz.bin")]
    [TestCase("stored20.txt")]
    [TestCase("stored15.txt")]
    public void Extract_OldCiphers_WithThePassword(string name)
    {
        // The RAR 2.x block cipher (a compressed and a stored file) and the RAR 1.5 cipher (a stored file marked with unpack version 15).
        RarArchive rar = RarArchive.Parse(Bytes("encrypted.rar"));
        RarEntry entry = rar.Entries.Single(e => e.Name == name);

        Assert.That(entry.IsEncrypted, Is.True);
        Assert.That(rar.Extract(entry, "secret"), Is.EqualTo(Source(name)));
    }

    [TestCase("lz.bin", null)]
    [TestCase("lz.bin", "Secret")]
    [TestCase("stored20.txt", "Secret")]
    [TestCase("stored15.txt", "Secret")]
    public void Extract_OldCiphers_WithoutTheRightPassword_Throws(string name, string? password)
    {
        RarArchive rar = RarArchive.Parse(Bytes("encrypted.rar"));

        Assert.Throws<RarPasswordException>(() => rar.Extract(rar.Entries.Single(e => e.Name == name), password));
    }

    [Test]
    public void Extract_StoredBlockCipherFile_IsCutToItsSize()
    {
        RarArchive rar = RarArchive.Parse(Bytes("encrypted.rar"));
        RarEntry entry = rar.Entries.Single(e => e.Name == "stored20.txt");

        Assert.That(entry.PackedSize, Is.EqualTo((entry.Size + 15) & ~15L));
        Assert.That(rar.Extract(entry, "secret"), Has.Length.EqualTo(entry.Size));
    }

    [TestCase("lz.rar")]
    [TestCase("audio.rar")]
    public void Unpack_TruncatedData_Throws(string archive)
    {
        RarEntry entry = RarArchive.Parse(Bytes(archive)).Entries[0];
        byte[] data = Bytes(archive);

        Assert.That(() => Unpack(new Rar20Decoder(1 << 20), data, entry.DataOffset, (int)entry.PackedSize / 2, entry.Size, solid: false),
            Throws.TypeOf<InvalidDataException>());
    }

    [Test]
    public void Unpack_MatchBeforeTheData_Throws()
    {
        // A table holding only main symbol 270 (a new match, length 3) and distance slot 0: the very first token reaches before the start.
        var writer = new BitWriter();
        void Put(int value, int count) => writer.Put(value, count);
        Put(0, 1); // LZ
        Put(0, 1); // fresh lengths
        int[] precode = new int[19];
        precode[1] = 1; // a length of 1 (the change from 0)
        precode[18] = 1; // a run of 11 or more zeros
        foreach (int length in precode) Put(length, 4);
        // Precode codes: symbol 1 is "0", symbol 18 is "1". Lengths: 270 zeros, then 1 at 270, 27 zeros, 1 at 298, 47 zeros.
        Put(1, 1); Put(127, 7); // 138 zeros
        Put(1, 1); Put(121, 7); // 132 zeros: 270 in all
        Put(0, 1); // main symbol 270: length 1
        Put(1, 1); Put(16, 7); // 27 zeros: up to 298
        Put(0, 1); // distance slot 0: length 1
        Put(1, 1); Put(36, 7); // 47 zeros: 48 distance slots done
        Put(1, 1); Put(17, 7); // 28 repeat-length slots: zeros
        Put(0, 1); // main symbol 270
        Put(0, 1); // distance slot 0
        byte[] packed = writer.ToArray();

        Assert.That(() => Unpack(new Rar20Decoder(1 << 16), packed, 0, packed.Length, 10, solid: false),
            Throws.TypeOf<InvalidDataException>().With.Message.Contains("before"));
    }

    private static byte[] Unpack(Rar20Decoder decoder, byte[] packed, int offset, int length, long size, bool solid)
    {
        var output = new RarOutput(size, null);
        decoder.Unpack(packed, offset, length, output, solid);
        return output.Finish();
    }
}
