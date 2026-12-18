using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Gurux.DLMS.AMI.Flag.Tests;

public sealed class DirectoryTests
{
    [Fact]
    public async Task ParsesRealFeedShapeAndPreservesDifferentManufacturers()
    {
        using var client = Client("""
            {"CurrentPage":"0","HasNext":"false","TotalItems":"7","PageSize":"20","Items":[
              {"FlagID":" tii ","Company":"First Ltd","Country":"India","Address1":null},
              {"FlagID":"TII","Company":"Second Ltd","Country":"India","ZIP":"110015","City":"New Delhi","Address1":"Mohan Plaza","url":"","Status":"active"}]}
            """);
        var items = await new FlagDirectoryClient(client).DownloadAsync(default);
        Assert.Equal(2, items.Count);
        Assert.All(items, item => Assert.Equal("TII", item.FlagId));
        Assert.Equal("", items[0].Address1);
        Assert.Equal("110015", items[1].PostalCode);
        Assert.NotEqual(items[0].Id, items[1].Id);
    }

    [Fact]
    public async Task ManufacturerIdentitySurvivesAddressAndNameCasingChanges()
    {
        using var first = Client("""{"Items":[{"FlagID":"NAS","Company":"NAS Instruments OÜ","City":"Old"}]}""");
        using var second = Client("""{"Items":[{"FlagID":"nas ","Company":" NAS   INSTRUMENTS OÜ ","City":"New"}]}""");
        var a = Assert.Single(await new FlagDirectoryClient(first).DownloadAsync(default));
        var b = Assert.Single(await new FlagDirectoryClient(second).DownloadAsync(default));
        Assert.Equal(a.Id, b.Id);
        Assert.Equal("New", b.City);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Items\":[]}")]
    [InlineData("{\"Items\":[{\"FlagID\":\"AB1\",\"Company\":\"Invalid\"}]}")]
    [InlineData("{\"Items\":[{\"FlagID\":\"ABC\",\"Company\":\"\"}]}")]
    [InlineData("{\"HasNext\":\"true\",\"Items\":[{\"FlagID\":\"ABC\",\"Company\":\"Partial\"}]}")]
    public async Task RejectsEmptyInvalidOrPartialDirectory(string json)
    {
        using var client = Client(json);
        await Assert.ThrowsAsync<InvalidDataException>(() => new FlagDirectoryClient(client).DownloadAsync(default));
    }

    [Fact]
    public async Task RejectsBrokenJsonAndOversizeBodies()
    {
        using var broken = Client("{\"Items\":[");
        await Assert.ThrowsAnyAsync<JsonException>(() => new FlagDirectoryClient(broken).DownloadAsync(default));
        using var huge = Client(new string(' ', FlagDirectoryClient.MaximumResponseBytes + 1));
        await Assert.ThrowsAsync<InvalidDataException>(() => new FlagDirectoryClient(huge).DownloadAsync(default));
    }

    [Fact]
    public async Task PropagatesHttpFailuresAndCancellation()
    {
        using var failed = Client("unavailable", HttpStatusCode.ServiceUnavailable);
        await Assert.ThrowsAsync<HttpRequestException>(() => new FlagDirectoryClient(failed).DownloadAsync(default));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        using var client = Client("{}");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new FlagDirectoryClient(client).DownloadAsync(cancelled.Token));
    }

    [Fact]
    public async Task RejectsOversizeStreamWithoutContentLength()
    {
        using var client = new HttpClient(new ContentHandler(new ChunkedContent(new string(' ', FlagDirectoryClient.MaximumResponseBytes + 1))));
        await Assert.ThrowsAsync<InvalidDataException>(() => new FlagDirectoryClient(client).DownloadAsync(default));
    }

    [Fact]
    public async Task CancellationDuringStreamReadStopsTheDownload()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new ContentHandler(new StreamContent(new WaitingStream(started))));
        using var cancellation = new CancellationTokenSource();
        var download = new FlagDirectoryClient(client).DownloadAsync(cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
    }

    private sealed class ContentHandler(HttpContent content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }

    private sealed class ChunkedContent(string text) : HttpContent
    {
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => stream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();
        protected override Task<Stream> CreateContentReadStreamAsync()
            => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(text)));
    }

    private sealed class WaitingStream(TaskCompletionSource started) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return 0;
        }
    }
    internal static HttpClient Client(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new(new ResponseHandler(json, status));

    private sealed class ResponseHandler(string json, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
