namespace Aibell.Archive.Rar.Tests;

/// <summary>
/// BLAKE2sp, the hash RAR 5 stores instead of CRC-32 with <c>rar -htb</c>: known answers (from Python's <c>hashlib.blake2s</c> in tree
/// mode), and the archives of fixtures/rar5-encrypted, plain and with the hash keyed by the password.
/// </summary>
[TestFixture]
public class RarBlake2Tests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "rar5-encrypted", name);

    [TestCase(0, "DD0E891776933F43C7D032B08A917E25741F8AA9A12C12E1CAC8801500F2CA4F")]
    [TestCase(1, "A6B9EECC25227AD788C99D3F236DEBC8DA408849E9A5178978727A81457F7239")]
    [TestCase(64, "9BA0C37F1AB9FDD4B656B42702049EEC67F76C1EF76C3722B7B1E2A019674230")]
    [TestCase(65, "8180A53BAA5BDB2CFD292E8B084CE88DBD6B2B61B60193732E392B11F46AC605")]
    [TestCase(511, "9FD65FF5DC12AD5C1A7C78324962642EF712BFF6FE4EA12E03A9DABB3807A6A8")]
    [TestCase(512, "90F6DD8EBE5EB20CBDD81CEDDC069FD64C4BFC2E1A29EAF45034C0CA325DA579")]
    [TestCase(513, "65E380035328477CEF671B0578AE23423A40A839AB75572845F12636A4B5B636")]
    [TestCase(4100, "FDB1BA9D430E028CD2BE4AA3C6CAEE22DAF1074611F314ED871841BD6A41DF02")]
    public void Hash_MatchesKnownAnswers(int length, string expected)
    {
        byte[] data = [.. Enumerable.Range(0, length).Select(i => (byte)(i * 7))];
        var digest = new byte[Blake2sp.Size];

        Blake2sp.Hash(data, digest);

        Assert.That(Convert.ToHexString(digest), Is.EqualTo(expected));
    }

    [TestCase("blake2_plain.rar", null)]
    [TestCase("blake2.rar", "secret")]
    public void Extract_ChecksTheHash(string archive, string? password)
    {
        RarArchive rar = RarArchive.Parse(File.ReadAllBytes(Fixture(archive)));

        foreach (RarEntry entry in rar.Entries.Where(e => !e.IsDirectory))
        {
            Assert.That(entry.Crc32, Is.Null, entry.Name);
            Assert.That(entry.Blake2, Is.Not.Null, entry.Name);
            Assert.That(rar.Extract(entry, password), Is.EqualTo(File.ReadAllBytes(Fixture("source/" + entry.Name))), entry.Name);
        }
    }

    [Test]
    public void Extract_WrongHash_Throws()
    {
        RarArchive rar = RarArchive.Parse(File.ReadAllBytes(Fixture("blake2_plain.rar")));
        RarEntry entry = rar.Entries.Single(e => e.Name == "words.txt");
        entry.Blake2![0] ^= 0x01;

        Assert.Throws<InvalidDataException>(() => rar.Extract(entry));
    }

    [Test]
    public void Extract_WrongKeyedHash_IsTakenForAWrongPassword()
    {
        RarArchive rar = RarArchive.Parse(File.ReadAllBytes(Fixture("blake2.rar")));
        RarEntry entry = rar.Entries.Single(e => e.Name == "words.txt");
        entry.Blake2![31] ^= 0x01;

        Assert.Throws<RarPasswordException>(() => rar.Extract(entry, "secret"));
    }
}
