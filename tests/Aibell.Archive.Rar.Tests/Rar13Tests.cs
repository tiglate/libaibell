namespace Aibell.Archive.Rar.Tests;

/// <summary>RAR 1.3/1.4 archives (fixtures/rar13, written by generate-rar13.py and checked with UnRAR).</summary>
[TestFixture]
public class Rar13Tests
{
    private const string Password = "secret";

    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "fixtures", "rar13");

    private static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(Fixtures, name));

    private static byte[] Source(string name) => Bytes(Path.Combine("source", name));

    [TestCase("literals.rar", "LITERALS.BIN", "literals.bin")]
    [TestCase("stored.rar", "DIR/STORED.TXT", "stored.txt")]
    public void Extract_ReproducesTheFile(string archive, string entryName, string source)
    {
        RarArchive rar = RarArchive.Parse(Bytes(archive));

        RarEntry entry = rar.Entries.Single(e => e.Name == entryName);
        Assert.Multiple(() =>
        {
            Assert.That(rar.Extract(entry), Is.EqualTo(Source(source)));
            Assert.That(entry.IsEncrypted, Is.False);
            Assert.That(entry.Modified, Is.EqualTo(new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Local)));
        });
    }

    [Test]
    public void Entries_ListTheDirectory_AndSkipTheArchiveComment()
    {
        RarArchive rar = RarArchive.Parse(Bytes("stored.rar"));

        Assert.Multiple(() =>
        {
            Assert.That(rar.Entries.Select(e => e.Name), Is.EqualTo(new[] { "DIR", "DIR/STORED.TXT" }));
            Assert.That(rar.Entries[0].IsDirectory, Is.True);
            Assert.That(rar.Extract(rar.Entries[0]), Is.Empty);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Extract_Solid_ReproducesEveryFile(bool reverse)
    {
        RarArchive rar = RarArchive.Parse(Bytes("solid.rar"));
        IEnumerable<RarEntry> order = reverse ? rar.Entries.Reverse() : rar.Entries;

        foreach (RarEntry entry in order)
        {
            string source = entry.Name == "FIRST.TXT" ? "first.txt" : "second.txt";
            Assert.That(rar.Extract(entry), Is.EqualTo(Source(source)), entry.Name);
        }
    }

    [TestCase("encrypted.rar", "literals.bin")]
    [TestCase("stored_encrypted.rar", "stored.txt")]
    public void Extract_Encrypted_WithThePassword_ReproducesTheFile(string archive, string source)
    {
        RarArchive rar = RarArchive.Parse(Bytes(archive));

        Assert.Multiple(() =>
        {
            Assert.That(rar.Entries[0].IsEncrypted, Is.True);
            Assert.That(rar.Extract(rar.Entries[0], Password), Is.EqualTo(Source(source)));
        });
    }

    [TestCase("encrypted.rar", null)]
    [TestCase("encrypted.rar", "wrong")]
    [TestCase("stored_encrypted.rar", null)]
    [TestCase("stored_encrypted.rar", "wrong")]
    public void Extract_Encrypted_WithoutTheRightPassword_IsAPasswordError(string archive, string? password)
    {
        RarArchive rar = RarArchive.Parse(Bytes(archive));

        Assert.Throws<RarPasswordException>(() => rar.Extract(rar.Entries[0], password));
    }

    [Test]
    public void Extract_LaterEncryption_UsesItsOwnCipher()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures", "rar", "r4_encrypted.rar");
        RarArchive rar = RarArchive.Parse(File.ReadAllBytes(path));
        RarEntry entry = rar.Entries.First(e => e.Name == "text.txt");

        Assert.That(rar.Extract(entry, "test"), Is.EqualTo(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "rar", "source", "text.txt"))));
    }

    [Test]
    public void VolumeSet_JoinsTheSplitFile()
    {
        byte[] second = Bytes("volume.r00");
        RarArchive rar = RarArchive.Open(new MemoryStream(Bytes("volume.rar")), index => index == 1 ? new MemoryStream(second) : null);

        Assert.That(rar.Extract(rar.Entries.Single()), Is.EqualTo(Source("stored.txt")));
    }

    [Test]
    public void VolumeSet_OpenedFromAFile_FindsTheNextVolume()
    {
        using FileStream file = File.OpenRead(Path.Combine(Fixtures, "volume.rar"));
        RarArchive rar = RarArchive.Open(file);

        Assert.That(rar.Extract(rar.Entries.Single()), Is.EqualTo(Source("stored.txt")));
    }

    [Test]
    public void VolumeSet_WithoutItsSecondVolume_RefusesTheSplitFile()
    {
        RarArchive rar = RarArchive.Parse(Bytes("volume.rar"));

        Assert.Throws<InvalidDataException>(() => rar.Extract(rar.Entries.Single()));
    }

    [Test]
    public void Sniff_RecognizesTheOldSignature()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RarArchive.Sniff(Bytes("literals.rar")), Is.True);
            Assert.That(RarArchive.Sniff("RE~^"u8), Is.False);
        });
    }

    [Test]
    public void Open_FindsTheArchiveBehindAnExecutableStub()
    {
        byte[] stub = new byte[3000];
        new Random(7).NextBytes(stub);
        stub[0] = (byte)'M';
        stub[1] = (byte)'Z';
        RarArchive rar = RarArchive.Parse([.. stub, .. Bytes("literals.rar")]);

        Assert.That(rar.Extract(rar.Entries.Single()), Is.EqualTo(Source("literals.bin")));
    }

    [Test]
    public void Open_SkipsTheOldSignatureInAStub_WhenNoArchiveFollowsIt()
    {
        byte[] stub = new byte[512];
        "RE~^"u8.CopyTo(stub.AsSpan(100));
        stub[104] = 7; // a plausible archive header length, then bytes that are no file header
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures", "rar", "r5_store.rar");
        RarArchive rar = RarArchive.Parse([.. stub, .. File.ReadAllBytes(path)]);

        Assert.That(rar.Entries.Where(e => !e.IsDirectory), Is.Not.Empty);
        foreach (RarEntry entry in rar.Entries) rar.Extract(entry);
    }

    [Test]
    public void Extract_DamagedData_FailsItsChecksum()
    {
        byte[] bytes = Bytes("stored.rar");
        bytes[^5] ^= 0x20;
        RarArchive rar = RarArchive.Parse(bytes);

        Assert.Throws<InvalidDataException>(() => rar.Extract(rar.Entries[^1]));
    }

    [Test]
    public void Extract_UnknownCompressionVersion_IsRefused()
    {
        byte[] bytes = Bytes("literals.rar");
        bytes[7 + 18] = 1; // the version byte of the file header after the 7-byte archive header
        RarArchive rar = RarArchive.Parse(bytes);

        Assert.Throws<NotSupportedException>(() => rar.Extract(rar.Entries.Single()));
    }

    [Test]
    public void Open_TruncatedHeader_IsDamaged()
    {
        byte[] bytes = Bytes("stored.rar");

        Assert.Throws<InvalidDataException>(() => RarArchive.Parse(bytes[..^80]));
    }
}
