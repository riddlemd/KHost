using System.Net;

namespace KHost.UnitTests.Domain.Services;

/// <summary>Answers, sends a few bytes of the body, then nothing ever again without closing the
/// connection: a wifi link that died with no reset. Counts the requests it answered.</summary>
internal sealed class GoesSilentHandler : HttpMessageHandler
{
    private int _requests;

    public int Requests => _requests;

    /// <summary>The body a request would get, for reading it directly.</summary>
    public async Task<Stream> ReadBodyAsync()
    {
        using var invoker = new HttpMessageInvoker(this, disposeHandler: false);
        var response = await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "https://example.test/"), CancellationToken.None);
        return await response.Content.ReadAsStreamAsync();
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requests);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SilentStream()) });
    }

    private sealed class SilentStream : Stream
    {
        private bool _sent;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sent)
            {
                _sent = true;
                buffer.Span[..4].Fill(1);
                return 4;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
