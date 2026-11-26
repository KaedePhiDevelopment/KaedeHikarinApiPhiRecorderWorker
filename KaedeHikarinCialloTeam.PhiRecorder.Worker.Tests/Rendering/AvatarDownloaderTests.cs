using System.Net;
using KaedeHikarinCialloTeam.PhiRecorder.Worker.Rendering;
using Microsoft.Extensions.Logging.Abstractions;

namespace KaedeHikarinCialloTeam.PhiRecorder.Worker.Tests.Rendering;

public sealed class AvatarDownloaderTests : IDisposable
{
    private readonly string _work = Path.Combine(
        Path.GetTempPath(),
        "avatar-tests",
        Guid.NewGuid().ToString("N"));

    public AvatarDownloaderTests() => Directory.CreateDirectory(_work);

    public void Dispose() => Directory.Delete(_work, recursive: true);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task NoUrl_ReturnsNullWithoutRequest(string? url)
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var downloader = Create(handler);

        var path = await downloader.TryDownloadAsync(url, _work, CancellationToken.None);

        Assert.Null(path);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Success_WritesFileIntoWorkDirectory()
    {
        var bytes = new byte[] { 1, 2, 3, 4 };
        var downloader = Create(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes),
        }));

        var path = await downloader.TryDownloadAsync("https://x/avatar", _work, CancellationToken.None);

        Assert.NotNull(path);
        Assert.StartsWith(_work, path);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task HttpError_FallsBackToNull_AndLeavesNoFile()
    {
        var downloader = Create(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)));

        var path = await downloader.TryDownloadAsync("https://x/avatar", _work, CancellationToken.None);

        Assert.Null(path);
        Assert.False(File.Exists(Path.Combine(_work, "avatar")));
    }

    [Fact]
    public async Task NetworkException_FallsBackToNull()
    {
        var downloader = Create(new StubHandler(_ => throw new HttpRequestException("boom")));

        var path = await downloader.TryDownloadAsync("https://x/avatar", _work, CancellationToken.None);

        Assert.Null(path);
    }

    [Fact]
    public async Task OversizedBody_WithoutContentLength_IsRejectedAndDeleted()
    {
        var big = new byte[AvatarDownloader.MaxBytes + 1];
        var downloader = Create(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new NoLengthContent(big),
        }));

        var path = await downloader.TryDownloadAsync("https://x/avatar", _work, CancellationToken.None);

        Assert.Null(path);
        Assert.False(File.Exists(Path.Combine(_work, "avatar")));
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var downloader = Create(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1]),
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => downloader.TryDownloadAsync("https://x/avatar", _work, cts.Token));
    }

    private static AvatarDownloader Create(StubHandler handler) =>
        new(new StubFactory(handler), NullLogger<AvatarDownloader>.Instance);

    private sealed class StubFactory(StubHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }

    /// <summary>不声明 Content-Length 的内容，模拟服务端撒谎或使用分块传输。</summary>
    private sealed class NoLengthContent(byte[] data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(data).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
