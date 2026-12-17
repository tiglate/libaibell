namespace Aibell.Archive.Rar.Tests;

/// <summary>
/// RAR 5 encryption (AES-256 with keys from PBKDF2-HMAC-SHA256): the archives of fixtures/rar made with <c>-ptest</c> and <c>-hptest</c>,
/// and those of fixtures/rar5-encrypted made with the password <c>secret</c> (stored, solid, a volume set with encrypted headers, and
/// BLAKE2sp checksums).
/// </summary>
[TestFixture]
public class Rar5EncryptionTests
{
    private static string Path(string set, string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "fixtures", set, name);

    private static byte[] Source(string set, string name) => File.ReadAllBytes(Path(set, "source/" + name));

    private static RarArchive OpenFile(string path, string? password) =>
        RarArchive.Open(File.OpenRead(path), index => File.Exists(RarArchive.VolumeName(path, index)) ? File.OpenRead(RarArchive.VolumeName(path, index)) : null, password);

    [Test]
    public void DeriveRar5_MatchesAKnownAnswer()
    {
        byte[] salt = [.. Enumerable.Range(0, 16).Select(i => (byte)i)];

        Rar5Keys keys = RarCrypto.DeriveRar5("Example", salt, 15);

        Assert.That(Convert.ToHexString(keys.Key), Is.EqualTo("CB20A9F6AE2FE99A22085BA9D0B9CB8A53505A79ECDB3C7F01A4CE799D88B647"));
        Assert.That(Convert.ToHexString(keys.HashKey), Is.EqualTo("D1FAB7C8884896E4A9894DBC00D49A9A31DD2E1B6B09BAF0F41773177C3062B5"));
        Assert.That(RarCrypto.CheckRejects(Convert.FromHexString("C899874170DECF5BC00438BF"), keys), Is.False);
        Assert.That(RarCrypto.CheckRejects(Convert.FromHexString("C899874170DECF5CC00438BF"), keys), Is.False, "a damaged check rejects nothing");
        Assert.That(RarCrypto.CheckRejects(Convert.FromHexString("C899874170DECF5BC00438BF"), RarCrypto.DeriveRar5("example", salt, 15)), Is.True);
    }

    [Test]
    public void DeriveRar5_WithOneIteration_TakesTheFirstBlock()
    {
        Rar5Keys keys = RarCrypto.DeriveRar5("p", new byte[16], 0);

        Assert.That(keys.Key, Is.EqualTo(System.Security.Cryptography.HMACSHA256.HashData("p"u8.ToArray(), (byte[])[.. new byte[16], 0, 0, 0, 1])));
    }

    [Test]
    public void Extract_EncryptedFiles_WithThePassword()
    {
        RarArchive rar = OpenFile(Path("rar", "r5_encrypted.rar"), null);

        foreach (RarEntry entry in rar.Entries.Where(e => !e.IsDirectory))
        {
            Assert.That(entry.IsEncrypted, Is.True);
            Assert.That(rar.Extract(entry, "test"), Is.EqualTo(Source("rar", entry.Name)), entry.Name);
        }
    }

    [TestCase(null)]
    [TestCase("wrong")]
    public void Extract_EncryptedFile_WithoutTheRightPassword_Throws(string? password)
    {
        RarArchive rar = OpenFile(Path("rar", "r5_encrypted.rar"), null);

        Assert.Throws<RarPasswordException>(() => rar.Extract(rar.Entries.First(e => !e.IsDirectory), password));
    }

    [Test]
    public void Open_EncryptedHeaders_WithThePassword_ListsAndExtracts()
    {
        RarArchive rar = OpenFile(Path("rar", "r5_encrypted_headers.rar"), "test");

        var files = rar.Entries.Where(e => !e.IsDirectory).ToList();
        Assert.That(files.Select(e => e.Name), Is.EquivalentTo(new[] { "text.txt", "binary.bin", "tone.wav", "code.bin", "empty.txt", "sub/nested.txt" }));
        foreach (RarEntry entry in files) Assert.That(rar.Extract(entry), Is.EqualTo(Source("rar", entry.Name)), entry.Name);
    }

    [TestCase(null)]
    [TestCase("wrong")]
    public void Open_EncryptedHeaders_WithoutTheRightPassword_Throws(string? password)
    {
        Assert.Throws<RarPasswordException>(() => OpenFile(Path("rar", "r5_encrypted_headers.rar"), password));
    }

    [Test]
    public void Parse_EncryptedHeaders_LeavesTheArrayAsItIs()
    {
        byte[] bytes = File.ReadAllBytes(Path("rar", "r5_encrypted_headers.rar"));
        byte[] copy = [.. bytes];

        RarArchive rar = RarArchive.Parse(bytes, "test");

        Assert.That(bytes, Is.EqualTo(copy));
        Assert.That(rar.Extract(rar.Entries.First(e => e.Name == "text.txt")), Is.EqualTo(Source("rar", "text.txt")));
    }

    [Test]
    public void Open_EncryptedHeaders_ThatAreDamaged_Throws()
    {
        byte[] bytes = File.ReadAllBytes(Path("rar", "r5_encrypted_headers.rar"));
        bytes[^8] ^= 0x01; // inside the end header (its IV, then one encrypted block), behind the password check

        Assert.That(() => RarArchive.Parse(bytes, "test"), Throws.InstanceOf<InvalidDataException>());
    }

    [TestCase("stored.rar")]
    [TestCase("solid.rar")]
    [TestCase("volumes.part1.rar")]
    [TestCase("blake2.rar")]
    public void Extract_ReproducesEveryFile(string archive)
    {
        string path = Path("rar5-encrypted", archive);
        RarArchive rar = archive.StartsWith("volumes", StringComparison.Ordinal) ? OpenFile(path, "secret") : OpenFile(path, null);

        var files = rar.Entries.Where(e => !e.IsDirectory).ToList();
        Assert.That(files, Is.Not.Empty);
        foreach (RarEntry entry in files) Assert.That(rar.Extract(entry, "secret"), Is.EqualTo(Source("rar5-encrypted", entry.Name)), entry.Name);
    }

    [Test]
    public void Extract_StoredEncryptedFile_IsCutToItsSize()
    {
        RarArchive rar = OpenFile(Path("rar5-encrypted", "stored.rar"), null);
        RarEntry entry = rar.Entries.Single(e => e.Name == "short.txt");

        Assert.That((entry.Size, entry.PackedSize), Is.EqualTo((31L, 32L)));
        Assert.That(rar.Extract(entry, "secret"), Has.Length.EqualTo(31));
    }

    [Test]
    public void Extract_DamagedEncryptedData_Throws()
    {
        byte[] bytes = File.ReadAllBytes(Path("rar5-encrypted", "stored.rar"));
        RarArchive clean = RarArchive.Parse(bytes);
        int at = clean.Entries.Single(e => e.Name == "block.txt").DataOffset + 20;
        bytes[at] ^= 0x01;
        RarArchive rar = RarArchive.Parse(bytes);

        Assert.Throws<RarPasswordException>(() => rar.Extract(rar.Entries.Single(e => e.Name == "block.txt"), "secret"));
    }

    [Test]
    public void Extract_FileWithTooManyKeyRounds_IsRefused_ButListed()
    {
        // Raise the key derivation exponent of the first file (the byte before its salt) past what RAR writes, and fix its header checksum.
        byte[] bytes = File.ReadAllBytes(Path("rar", "r5_encrypted.rar"));
        RarEntry original = RarArchive.Parse(bytes).Entries[0];
        int salt = bytes.AsSpan().IndexOf(original.Crypt!.Salt);
        bytes[salt - 1] = 40;
        FixHeaderCrc(bytes, salt, original.DataOffset);
        RarArchive rar = RarArchive.Parse(bytes);

        Assert.That(rar.Entries.Count(e => !e.IsDirectory), Is.EqualTo(6));
        Assert.Throws<NotSupportedException>(() => rar.Extract(rar.Entries[0], "test"));
        Assert.That(rar.Extract(rar.Entries[1], "test"), Is.EqualTo(Source("rar", rar.Entries[1].Name)));
    }

    // Rewrites the CRC-32 of the RAR 5 header that holds byte `inside` and ends at `end`: a CRC, then a size vint that reaches `end`. A
    // header can hold bytes that look like such a start, so each candidate is tried until the archive reads.
    private static void FixHeaderCrc(byte[] bytes, int inside, int end)
    {
        for (int start = inside - 5; start >= 8; start--)
        {
            int p = start + 4;
            long size = 0;
            for (int shift = 0; p < end && shift < 28; shift += 7)
            {
                byte b = bytes[p++];
                size |= (long)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
            }
            if (p + size != end) continue;
            byte[] attempt = [.. bytes];
            BitConverter.GetBytes(RarCrc32.Compute(attempt.AsSpan(start + 4, end - start - 4))).CopyTo(attempt, start);
            try
            {
                RarArchive.Parse(attempt);
            }
            catch (InvalidDataException)
            {
                continue;
            }
            attempt.CopyTo(bytes, 0);
            return;
        }
        Assert.Fail("The header was not found.");
    }
}
