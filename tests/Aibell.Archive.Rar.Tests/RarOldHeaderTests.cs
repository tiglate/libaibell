using System.Text;

namespace Aibell.Archive.Rar.Tests;

/// <summary>
/// Archives written before RAR 2.9, from the rarfile test set (fixtures/rar-rarfile): RAR 1.5 and RAR 2.0 archives whose comments sit inside
/// the main and file headers, outside the header checksums, and a RAR 2.0 archive with an old Unix-owner block, whose checksum covers its
/// data. The RAR 1.5 archive is also the only RAR 1.5-container archive using the RAR 1.5 compression.
/// </summary>
[TestFixture]
public class RarOldHeaderTests
{
    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "rar-rarfile", name));

    [TestCase("rar15-comment.rar", "FILE1.TXT", "foooo\r\n", "FILE2.TXT", "baaaar\r\n")]
    [TestCase("rar202-comment-nopsw.rar", "FILE1.TXT", "file1\r\n", "FILE2.TXT", "file2\r\n")]
    public void Extract_ReadsArchivesWithEmbeddedComments(string archive, string name1, string text1, string name2, string text2)
    {
        RarArchive rar = RarArchive.Parse(Read(archive));

        Assert.That(rar.Entries.Select(e => e.Name), Is.EqualTo(new[] { name1, name2 }));
        Assert.That(Encoding.ASCII.GetString(rar.Extract(rar.Entries[0])), Is.EqualTo(text1));
        Assert.That(Encoding.ASCII.GetString(rar.Extract(rar.Entries[1])), Is.EqualTo(text2));
    }

    [Test]
    public void Extract_DecodesTheRar15CompressionInARar15Container()
    {
        RarArchive rar = RarArchive.Parse(Read("rar15-comment.rar"));

        // FILE1.TXT is compressed (method 3); FILE2.TXT is stored.
        RarEntry compressed = rar.Entries[0];
        Assert.That((compressed.UnpackVersion, compressed.IsStored), Is.EqualTo((15, false)));
        Assert.That(rar.Extract(compressed), Is.EqualTo("foooo\r\n"u8.ToArray()));
    }

    // Offsets in rar15-comment.rar: the main header starts at 7 (13 fixed bytes, then its comment up to 51) and the first file header at 51
    // (its name ends at 92, then its comment up to 123).
    [TestCase(30, TestName = "Open_IgnoresDamageInTheArchiveComment")]
    [TestCase(100, TestName = "Open_IgnoresDamageInAFileComment")]
    public void Open_IgnoresDamageOutsideTheCheckedHeader(int offset)
    {
        byte[] bytes = Read("rar15-comment.rar");
        bytes[offset] ^= 0x55;

        RarArchive rar = RarArchive.Parse(bytes);

        Assert.That(rar.Extract(rar.Entries[0]), Is.EqualTo("foooo\r\n"u8.ToArray()));
    }

    [TestCase("rar15-comment.rar", 18, TestName = "Open_RefusesDamageInTheFixedMainHeader")]
    [TestCase("rar15-comment.rar", 85, TestName = "Open_RefusesDamageInAFileNameBeforeItsComment")]
    [TestCase("rar2-unix-owner.rar", 100, TestName = "Open_RefusesDamageInTheDataOfAnOldServiceBlock")]
    public void Open_RefusesDamageInsideTheCheckedHeader(string archive, int offset)
    {
        byte[] bytes = Read(archive);
        bytes[offset] ^= 0x55;

        Assert.That(() => RarArchive.Parse(bytes), Throws.TypeOf<InvalidDataException>().With.Message.Contains("checksum"));
    }

    [Test]
    public void Open_ReadsAnOldUnixOwnerBlock_ButRefusesTheRar20Compression()
    {
        RarArchive rar = RarArchive.Parse(Read("rar2-unix-owner.rar"));

        Assert.That(rar.Entries.Select(e => e.Name), Is.EqualTo(new[] { "file.txt" }));
        Assert.That(() => rar.Extract(rar.Entries[0]), Throws.TypeOf<NotSupportedException>().With.Message.Contains("RAR 2.x"));
    }
}
