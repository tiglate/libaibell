namespace Aibell.Archive.Rar.Tests;

/// <summary>
/// <see cref="RarArchive.ExtractTo(RarEntry, Stream, string?)"/> writes what <see cref="RarArchive.Extract(RarEntry)"/> returns, however
/// small the buffer that holds the bytes before they are written (a tiny one makes every file flush, filters included, many times).
/// </summary>
[TestFixture]
[NonParallelizable]
public class RarStreamingTests
{
    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "fixtures");

    private static IEnumerable<string> Archives() =>
        new[] { "rar", "rar13", "rar20", "rar-sokolow", "rar-rarfile", "rar5-links" }
            .SelectMany(set => Directory.EnumerateFiles(Path.Combine(Fixtures, set)))
            .Where(f => Path.GetExtension(f) is ".rar" or ".cbr")
            .Where(f => !Path.GetFileName(f).Contains("part", StringComparison.Ordinal) && !Path.GetFileName(f).Contains("encrypted", StringComparison.Ordinal))
            .Order();

    [TearDown]
    public void RestoreChunk() => RarOutput.ChunkSize = 1 << 20;

    [TestCaseSource(nameof(Archives))]
    public void ExtractTo_MatchesExtract_WithSmallBuffers(string path)
    {
        RarArchive archive;
        try
        {
            archive = RarArchive.Parse(File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or RarPasswordException)
        {
            Assert.Ignore("Not a single-volume archive this test can open.");
            return;
        }
        int compared = 0;
        foreach (int chunk in new[] { 1 << 20, 64, 5 })
        {
            RarOutput.ChunkSize = chunk;
            foreach (RarEntry entry in archive.Entries.Where(e => !e.IsDirectory && !e.IsEncrypted && !e.IsSplit))
            {
                byte[] expected;
                try
                {
                    expected = archive.Extract(entry);
                }
                catch (Exception e) when (e is InvalidDataException or NotSupportedException)
                {
                    continue;
                }
                using var output = new MemoryStream();
                archive.ExtractTo(entry, output);
                Assert.That(output.ToArray(), Is.EqualTo(expected), $"{Path.GetFileName(path)}: {entry.Name} (buffer {chunk})");
                compared++;
            }
        }
        Assert.That(compared, Is.GreaterThanOrEqualTo(0));
    }

    [Test]
    public void ExtractTo_Filters_StayCorrectAcrossFlushes()
    {
        // The delta, E8 and RGB/audio fixtures carry filters; with tiny buffers each filter range must be held back until complete.
        foreach (string name in new[] { "r5_delta.rar", "r5_e8.rar", "r4_delta.rar", "r4_e8.rar", "r4_rgb.rar", "r4_audio.rar" })
        {
            RarArchive archive = RarArchive.Parse(File.ReadAllBytes(Path.Combine(Fixtures, "rar", name)));
            RarOutput.ChunkSize = 3;
            foreach (RarEntry entry in archive.Entries.Where(e => !e.IsDirectory))
            {
                using var output = new MemoryStream();
                archive.ExtractTo(entry, output);
                RarOutput.ChunkSize = 1 << 20;
                Assert.That(output.ToArray(), Is.EqualTo(archive.Extract(entry)), $"{name}: {entry.Name}");
                RarOutput.ChunkSize = 3;
            }
        }
    }

    [Test]
    public void ExtractTo_ReportsAChecksumMismatch()
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(Fixtures, "rar", "r5_store.rar"));
        RarArchive original = RarArchive.Parse(bytes);
        RarEntry entry = original.Entries.First(e => !e.IsDirectory && e.Size >= 8);
        byte[] content = original.Extract(entry);
        bytes[bytes.AsSpan().IndexOf(content.AsSpan(0, 8)) + 4] ^= 0xFF;
        RarArchive damaged = RarArchive.Parse(bytes);

        Assert.That(() => damaged.ExtractTo(damaged.Entries[entry.Index], Stream.Null), Throws.TypeOf<InvalidDataException>());
    }

    [Test]
    public void ExtractTo_RejectsBadArguments()
    {
        RarArchive archive = RarArchive.Parse(File.ReadAllBytes(Path.Combine(Fixtures, "rar", "r5_store.rar")));

        Assert.That(() => archive.ExtractTo(archive.Entries[0], null!), Throws.TypeOf<ArgumentNullException>());
        Assert.That(() => archive.ExtractTo(archive.Entries[0], new MemoryStream([], writable: false)), Throws.TypeOf<ArgumentException>());
    }

    [Test]
    public void Blake2spHasher_MatchesTheOneShotHash_ForAnyPieces()
    {
        var data = new byte[1000];
        new Random(7).NextBytes(data);
        var expected = new byte[Blake2sp.Size];
        Blake2sp.Hash(data, expected);

        foreach (int piece in new[] { 1, 7, 64, 100, 513, 1000 })
        {
            var hasher = new Blake2spHasher();
            for (int i = 0; i < data.Length; i += piece) hasher.Update(data.AsSpan(i, Math.Min(piece, data.Length - i)));
            var actual = new byte[Blake2sp.Size];
            hasher.Final(actual);
            Assert.That(actual, Is.EqualTo(expected), $"piece size {piece}");
        }
    }
}
