using System.Text;

namespace Aibell.Archive.Rar.Tests;

/// <summary>
/// Links and copies: the RAR 5 archives RAR writes with <c>-ol -oh -oi</c> (fixtures/rar5-links), and rarfile's archives with Windows links,
/// a junction, a chain of copies and a RAR 3 Unix symbolic link (fixtures/rar-rarfile).
/// </summary>
[TestFixture]
public class RarLinkTests
{
    private static RarArchive Open(string set, string name) =>
        RarArchive.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", set, name)));

    private static byte[] Source(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "rar5-links", "source", name));

    private static RarEntry Entry(RarArchive rar, string name) => rar.Entries.Single(e => e.Name == name);

    [TestCase("links.rar")]
    [TestCase("links_solid.rar")]
    public void Extract_CopiesAndHardLinks_HaveTheDataOfTheFileTheyReferTo(string archive)
    {
        RarArchive rar = Open("rar5-links", archive);

        foreach (string name in new[] { "original.txt", "copy1.txt", "copy2.txt" })
        {
            Assert.That(rar.Extract(Entry(rar, name)), Is.EqualTo(Source("original.txt")), name);
        }
        foreach (string name in new[] { "target.txt", "hardlink.txt" })
        {
            Assert.That(rar.Extract(Entry(rar, name)), Is.EqualTo(Source("target.txt")), name);
        }
        Assert.That(rar.Extract(Entry(rar, "dir/inner.txt")), Is.EqualTo(Source("inner.txt")));
    }

    [Test]
    public void Entries_DescribeCopiesAndHardLinks()
    {
        RarArchive rar = Open("rar5-links", "links.rar");

        Assert.That((Entry(rar, "copy1.txt").LinkKind, Entry(rar, "copy1.txt").LinkTarget), Is.EqualTo((RarLinkKind.FileCopy, "original.txt")));
        Assert.That((Entry(rar, "hardlink.txt").LinkKind, Entry(rar, "hardlink.txt").LinkTarget), Is.EqualTo((RarLinkKind.HardLink, "target.txt")));
        Assert.That((Entry(rar, "original.txt").LinkKind, Entry(rar, "original.txt").LinkTarget), Is.EqualTo((RarLinkKind.None, (string?)null)));
        Assert.That(Entry(rar, "copy1.txt").Size, Is.EqualTo(Source("original.txt").Length));
    }

    [TestCase("links.rar", "symlink.txt", "target.txt")]
    [TestCase("links.rar", "dirlink", "dir")]
    [TestCase("links.rar", "dangling", "missing/nowhere.txt")]
    [TestCase("links_solid.rar", "symlink.txt", "target.txt")]
    public void Extract_UnixSymbolicLink_GivesItsTarget(string archive, string name, string target)
    {
        RarArchive rar = Open("rar5-links", archive);
        RarEntry entry = Entry(rar, name);

        Assert.That((entry.LinkKind, entry.LinkTarget), Is.EqualTo((RarLinkKind.UnixSymbolicLink, target)));
        Assert.That(rar.Extract(entry), Is.EqualTo(Encoding.UTF8.GetBytes(target)));
    }

    [Test]
    public void Extract_ChainOfCopies_GivesTheFirstFile()
    {
        RarArchive rar = Open("rar-rarfile", "rar5-dups.rar");
        byte[] first = rar.Extract(rar.Entries[0]);

        Assert.That(first, Has.Length.EqualTo(2048));
        foreach (RarEntry entry in rar.Entries.Skip(1))
        {
            Assert.That(entry.LinkKind, Is.EqualTo(RarLinkKind.FileCopy));
            Assert.That(rar.Extract(entry), Is.EqualTo(first), entry.Name);
        }
    }

    [Test]
    public void Extract_WindowsLinksAndJunctions_HaveNoData()
    {
        RarArchive rar = Open("rar-rarfile", "rar5-symlink-win.rar");

        RarEntry file = Entry(rar, "links/file_link");
        Assert.That((file.LinkKind, file.LinkTarget), Is.EqualTo((RarLinkKind.WindowsSymbolicLink, "../content/file.txt")));
        Assert.That(rar.Extract(file), Is.Empty);
        RarEntry junction = Entry(rar, "links/dir_junction");
        Assert.That((junction.LinkKind, junction.IsDirectory), Is.EqualTo((RarLinkKind.Junction, true)));
        Assert.That(Entry(rar, "links/dir_link").LinkTarget, Is.EqualTo("../content/dir1"));
        Assert.That(rar.Extract(Entry(rar, "content/file.txt")), Is.EqualTo("a-file \r\n"u8.ToArray()));
    }

    [Test]
    public void Extract_Rar3UnixSymbolicLink_IsMarked_AndItsDataIsTheTarget()
    {
        RarArchive rar = Open("rar-rarfile", "rar3-symlink-unix.rar");
        RarEntry link = Entry(rar, "data_link");

        Assert.That((link.LinkKind, link.LinkTarget), Is.EqualTo((RarLinkKind.UnixSymbolicLink, (string?)null)));
        Assert.That(rar.Extract(link), Is.EqualTo("data.txt"u8.ToArray()));
        Assert.That(Entry(rar, "data.txt").LinkKind, Is.EqualTo(RarLinkKind.None));
    }

    [Test]
    public void Extract_LongChainOfCopies_IsFollowedWithoutRecursion()
    {
        const int Links = 20000;
        var files = new List<(string Name, byte[] Data, int LinkType, string? Target)> { ("f0", "content"u8.ToArray(), 0, null) };
        for (int i = 1; i <= Links; i++) files.Add(($"f{i}", [], 5, $"f{i - 1}"));
        RarArchive rar = RarArchive.Parse(Stored(files, size: 7));

        Assert.That(rar.Extract(rar.Entries[Links]), Is.EqualTo("content"u8.ToArray()));
    }

    [Test]
    public void Extract_CopyOfAMissingFile_Throws()
    {
        RarArchive rar = RarArchive.Parse(Stored([("a", "abc"u8.ToArray(), 0, null), ("b", [], 5, "nowhere")], size: 3));

        Assert.Throws<InvalidDataException>(() => rar.Extract(rar.Entries[1]));
    }

    [Test]
    public void Extract_CopyOfALaterFile_Throws()
    {
        RarArchive rar = RarArchive.Parse(Stored([("b", [], 4, "a"), ("a", "abc"u8.ToArray(), 0, null)], size: 3));

        Assert.That(rar.Entries[0].LinkKind, Is.EqualTo(RarLinkKind.HardLink));
        Assert.Throws<InvalidDataException>(() => rar.Extract(rar.Entries[0]));
    }

    [Test]
    public void Extract_CopyOfAnotherSize_Throws()
    {
        RarArchive rar = RarArchive.Parse(Stored([("a", "abc"u8.ToArray(), 0, null), ("b", [], 5, "a")], size: 4));

        Assert.Throws<InvalidDataException>(() => rar.Extract(rar.Entries[1]));
    }

    [Test]
    public void Extract_SymbolicLinkWithAnotherSize_GivesItsTarget()
    {
        // As in a crafted archive that points a directory link outside and then writes through it: the link gives its target, nothing more.
        RarArchive rar = RarArchive.Parse(Stored([("up", [], 1, ".."), ("up/pwned.txt", "x"u8.ToArray(), 0, null)], size: 0));

        Assert.That(rar.Extract(rar.Entries[0]), Is.EqualTo(".."u8.ToArray()));
    }

    [Test]
    public void Extract_UnknownLinkType_IsRefused()
    {
        RarArchive rar = RarArchive.Parse(Stored([("a", [], 9, "x")], size: 0));

        Assert.That((rar.Entries[0].LinkKind, rar.Entries[0].LinkTarget), Is.EqualTo((RarLinkKind.None, "x")));
        Assert.Throws<NotSupportedException>(() => rar.Extract(rar.Entries[0]));
    }

    // --- Building an archive -----------------------------------------------------------------------------------------------------

    // A RAR 5 archive of stored files; an entry with a link type has a redirection record to its target and no data. Every entry
    // declares the unpacked size given (the copies stand for files of that size).
    private static byte[] Stored(IEnumerable<(string Name, byte[] Data, int LinkType, string? Target)> files, long size)
    {
        var output = new List<byte>();
        output.AddRange(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00 });
        output.AddRange(Header([.. Vint(1), .. Vint(0), .. Vint(0)]));
        foreach ((string name, byte[] data, int linkType, string? target) in files)
        {
            byte[] extra = [];
            if (linkType != 0)
            {
                byte[] targetBytes = Encoding.UTF8.GetBytes(target!);
                byte[] record = [.. Vint(5), .. Vint(linkType), .. Vint(0), .. Vint(targetBytes.Length), .. targetBytes];
                extra = [.. Vint(record.Length), .. record];
            }
            byte[] nameBytes = Encoding.UTF8.GetBytes(name);
            var header = new List<byte>();
            header.AddRange(Vint(2));
            header.AddRange(Vint(0x02 | (extra.Length > 0 ? 0x01 : 0)));
            if (extra.Length > 0) header.AddRange(Vint(extra.Length));
            header.AddRange(Vint(data.Length));
            header.AddRange(Vint(0)); // no CRC: the data of a link is not its own
            header.AddRange(Vint(size));
            header.AddRange(Vint(0));
            header.AddRange(Vint(0)); // stored
            header.AddRange(Vint(1));
            header.AddRange(Vint(nameBytes.Length));
            header.AddRange(nameBytes);
            header.AddRange(extra);
            output.AddRange(Header([.. header]));
            output.AddRange(data);
        }
        output.AddRange(Header([.. Vint(5), .. Vint(0), .. Vint(0)]));
        return [.. output];
    }

    private static byte[] Header(byte[] body)
    {
        byte[] sized = [.. Vint(body.Length), .. body];
        return [.. BitConverter.GetBytes(RarCrc32.Compute(sized)), .. sized];
    }

    private static byte[] Vint(long value)
    {
        var bytes = new List<byte>();
        do
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            bytes.Add(value != 0 ? (byte)(b | 0x80) : b);
        }
        while (value != 0);
        return [.. bytes];
    }
}
