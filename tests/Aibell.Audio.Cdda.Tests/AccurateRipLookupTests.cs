using System.Buffers.Binary;
using System.Net;

namespace Aibell.Audio.Cdda.Tests;

/// <summary>The online lookup, against a stub server: no test reaches the network.</summary>
[TestFixture]
public sealed class AccurateRipLookupTests
{
    private static readonly AccurateRipDiscId Disc = AccurateRipDiscId.Compute([(0, true), (15000, true), (30000, true)], 45000);

    private sealed class StubServer(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(answer(request));
        }
    }

    private static byte[] Record(byte confidence, uint checksum)
    {
        byte[] record = new byte[13 + 9 * 3];
        record[0] = 3;
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(1), Disc.Id1);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(5), Disc.Id2);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(9), Disc.CddbId);
        for (int i = 0; i < 3; i++)
        {
            record[13 + 9 * i] = confidence;
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(14 + 9 * i), checksum + (uint)i);
        }
        return record;
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, byte[] body) => new(status) { Content = new ByteArrayContent(body) };

    [Test]
    public async Task Lookup_FetchesTheDiscsFile_AndReadsItsRecords()
    {
        using StubServer server = new(_ => Answer(HttpStatusCode.OK, [.. Record(12, 0x1000), .. Record(3, 0x2000)]));
        using HttpClient http = new(server);
        AccurateRipDatabase? database = await AccurateRipLookup.LookupAsync(http, Disc);
        Assert.That(server.Requests.Single(), Is.EqualTo(new Uri("http://www.accuraterip.com/accuraterip/0/9/f/dBAR-003-00015f90-000493e1-0c025803.bin")));
        Assert.That(database!.Records, Has.Count.EqualTo(2));
        Assert.That(AccurateRipVerifier.VerifyTrack(database, 2, new AccurateRipTrackChecksums(0x2001, 0x9999, 0, 0)),
            Is.EqualTo(new AccurateRipTrackResult(AccurateRipStatus.Verified, AccurateRipVersions.V1, 3, 1, 0)));
    }

    [Test]
    public async Task Lookup_OfADiscTheDatabaseDoesNotHave_IsNull_WithoutReadingTheErrorPage()
    {
        using StubServer server = new(_ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("<html>404</html>") });
        using HttpClient http = new(server);
        Assert.That(await AccurateRipLookup.LookupAsync(http, Disc), Is.Null);
    }

    [Test]
    public async Task Lookup_ReportsServerErrorsAndDamagedFiles()
    {
        using StubServer failing = new(_ => Answer(HttpStatusCode.ServiceUnavailable, []));
        using HttpClient http = new(failing);
        await Assert.ThrowsAsync<HttpRequestException>(() => AccurateRipLookup.LookupAsync(http, Disc));

        using StubServer truncated = new(_ => Answer(HttpStatusCode.OK, Record(5, 1)[..39]));
        using HttpClient http2 = new(truncated);
        await Assert.ThrowsAsync<InvalidDataException>(() => AccurateRipLookup.LookupAsync(http2, Disc));

        using StubServer huge = new(_ => Answer(HttpStatusCode.OK, new byte[AccurateRipDatabase.MaxBytes + 1]));
        using HttpClient http3 = new(huge);
        await Assert.ThrowsAsync<InvalidDataException>(() => AccurateRipLookup.LookupAsync(http3, Disc));

        await Assert.ThrowsAsync<ArgumentNullException>(() => AccurateRipLookup.LookupAsync(null!, Disc));
        await Assert.ThrowsAsync<ArgumentNullException>(() => AccurateRipLookup.LookupAsync(http, null!));
    }

    [Test]
    public async Task Lookup_RefusesAnOversizedBodyWithoutALength_AsItArrives()
    {
        using StubServer server = new(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new EndlessStream()) });
        using HttpClient http = new(server);
        await Assert.ThrowsAsync<InvalidDataException>(() => AccurateRipLookup.LookupAsync(http, Disc));
    }

    [Test]
    public void Address_UsesTheServerGiven()
    {
        Assert.That(AccurateRipLookup.AddressOf(Disc, new Uri("http://mirror.example/")).ToString(),
            Is.EqualTo("http://mirror.example/accuraterip/0/9/f/dBAR-003-00015f90-000493e1-0c025803.bin"));
        Assert.That(AccurateRipLookup.AddressOf(Disc), Is.EqualTo(new Uri(AccurateRipLookup.DefaultServer, Disc.LookupPath)));
        Assert.Throws<ArgumentNullException>(() => AccurateRipLookup.AddressOf(null!));
    }

    // A body with no length that never ends.
    private sealed class EndlessStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => count;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
