namespace Aibell.Archive.Rar.Tests;

/// <summary>
/// RAR 3.x/4.x encryption (AES-128 with keys from 2^18 rounds of SHA-1): rar/r4_encrypted.rar made by RAR 6 with <c>-ptest</c>, and the
/// archives of fixtures/rar3-aes written by <c>generate-rar3-aes.py</c> (long passwords, encrypted headers) and checked by UnRAR.
/// </summary>
[TestFixture]
public class Rar3EncryptionTests
{
    private static string Fixture(string set, string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", set, name);

    private static byte[] Source(string set, string name) => File.ReadAllBytes(Fixture(set, "source/" + name));

    [Test]
    public void Extract_EncryptedFiles_WithThePassword()
    {
        RarArchive rar = RarArchive.Parse(File.ReadAllBytes(Fixture("rar", "r4_encrypted.rar")));

        foreach (RarEntry entry in rar.Entries.Where(e => !e.IsDirectory))
        {
            Assert.That(entry.IsEncrypted, Is.True);
            Assert.That(rar.Extract(entry, "test"), Is.EqualTo(Source("rar", entry.Name)), entry.Name);
        }
    }

    [Test]
    public void Extract_EncryptedFile_WithAWrongPassword_Throws()
    {
        RarArchive rar = RarArchive.Parse(File.ReadAllBytes(Fixture("rar", "r4_encrypted.rar")));

        Assert.Throws<RarPasswordException>(() => rar.Extract(rar.Entries.First(e => e.Name == "text.txt"), "tset"));
    }

    [TestCase("first.txt", "a password of thirty characters")]
    [TestCase("second.txt", "a much longer password, with accents (é, ü) and seventy-five characters in all")]
    public void Extract_LongPasswords_ThatChangeTheHashInput(string name, string password)
    {
        RarArchive rar = RarArchive.Parse(File.ReadAllBytes(Fixture("rar3-aes", "long.rar")));

        Assert.That(rar.Extract(rar.Entries.Single(e => e.Name == name), password), Is.EqualTo(Source("rar3-aes", name)));
    }

    [Test]
    public void Open_EncryptedHeaders_WithThePassword_ListsAndExtracts()
    {
        RarArchive rar = RarArchive.Open(File.OpenRead(Fixture("rar3-aes", "headers.rar")), null, "headers");

        Assert.That(rar.Entries.Select(e => e.Name), Is.EqualTo(new[] { "one.txt", "two.txt" }));
        foreach (RarEntry entry in rar.Entries) Assert.That(rar.Extract(entry), Is.EqualTo(Source("rar3-aes", entry.Name)), entry.Name);
    }

    [TestCase(null)]
    [TestCase("wrong")]
    public void Open_EncryptedHeaders_WithoutTheRightPassword_Throws(string? password)
    {
        Assert.Throws<RarPasswordException>(() => RarArchive.Parse(File.ReadAllBytes(Fixture("rar3-aes", "headers.rar")), password));
    }

    [TestCase("", 1, "DA39A3EE5E6B4B0D3255BFEF95601890AFD80709")]
    [TestCase("abc", 1, "A9993E364706816ABA3E25717850C26C9CD0D89D")]
    [TestCase("abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq", 1, "84983E441C3BD26EBAAE4AA1F95129E5E54670F1")]
    [TestCase("a", 1000000, "34AA973CD4C4DAA4F61EEB2BDBAD27316534016F")]
    public void Rar3Sha1_WithoutChangingItsInput_IsSha1(string text, int repeat, string expected)
    {
        byte[] data = System.Text.Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(text, repeat)));
        var sha = new Rar3Sha1();
        sha.Update(data.AsSpan(0, data.Length / 3), mutate: false);
        sha.Update(data.AsSpan(data.Length / 3), mutate: false);
        var digest = new byte[20];
        sha.Final(digest);

        Assert.That(Convert.ToHexString(digest), Is.EqualTo(expected));
    }

    [Test]
    public void Rar3Sha1_ChangesOnlyTheBlocksItReadsDirectly()
    {
        var sha = new Rar3Sha1();
        sha.Update(new byte[10], mutate: false);
        byte[] input = [.. Enumerable.Repeat((byte)1, 200)];
        sha.Update(input, mutate: true);

        Assert.That(input.AsSpan(0, 54).ToArray(), Is.All.EqualTo(1), "the block completed through the buffer");
        Assert.That(input.AsSpan(54, 64).ToArray(), Has.Some.Not.EqualTo(1), "the first block read directly");
        Assert.That(input.AsSpan(54 + 64, 64).ToArray(), Has.Some.Not.EqualTo(1), "the second block read directly");
        Assert.That(input.AsSpan(182).ToArray(), Is.All.EqualTo(1), "the tail kept for the next update");
    }
}
