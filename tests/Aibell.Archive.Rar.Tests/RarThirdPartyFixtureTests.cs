namespace Aibell.Archive.Rar.Tests;

/// <summary>
/// Archives from the CC0 RAR test set (fixtures/rar-sokolow): RAR 3 archives written by RAR 3.93 for DOS and RAR 5 archives written by
/// RAR 6.0.2, plain, solid, locked, with a recovery record, and (RAR 3) with an authenticity verification block. They come from other
/// RAR versions than <c>generate-rar.sh</c> runs, and carry blocks the reader has to skip.
/// </summary>
[TestFixture]
public class RarThirdPartyFixtureTests
{
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "fixtures", "rar-sokolow");

    private static readonly string[] Archives =
    [
        "testfile.rar3", "testfile.rar3.av", "testfile.rar3.locked", "testfile.rar3.rr", "testfile.rar3.solid",
        "testfile.rar5", "testfile.rar5.locked", "testfile.rar5.rr", "testfile.rar5.solid",
    ];

    private static IEnumerable<TestCaseData> Cases()
    {
        foreach (string archive in Archives)
        {
            yield return new TestCaseData(archive + ".rar", new[] { "testfile.txt" });
            yield return new TestCaseData(archive + ".cbr", new[] { "testfile.jpg", "testfile.png" });
        }
    }

    [TestCaseSource(nameof(Cases))]
    public void Extract_ReproducesEveryFile(string archive, string[] names)
    {
        RarArchive rar = RarArchive.Parse(File.ReadAllBytes(Path.Combine(Fixtures, archive)));

        Assert.That(rar.Entries.Select(e => e.Name).Order(), Is.EqualTo(names));
        foreach (RarEntry entry in rar.Entries)
        {
            Assert.That(rar.Extract(entry), Is.EqualTo(File.ReadAllBytes(Path.Combine(Fixtures, "source", entry.Name))), $"{archive}: {entry.Name}");
        }
    }

    [TestCase("testfile.rar3.solid.cbr")]
    [TestCase("testfile.rar5.solid.cbr")]
    public void Extract_SolidInReverseOrder_ReproducesEveryFile(string archive)
    {
        RarArchive rar = RarArchive.Parse(File.ReadAllBytes(Path.Combine(Fixtures, archive)));

        foreach (RarEntry entry in rar.Entries.Reverse())
        {
            Assert.That(rar.Extract(entry), Is.EqualTo(File.ReadAllBytes(Path.Combine(Fixtures, "source", entry.Name))), entry.Name);
        }
    }
}
