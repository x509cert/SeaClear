using System.IO;
using System.Net.Http;
using System.Net.ServerSentEvents;
using System.Text;
using System.Text.Json;

namespace DiveClear.App;

internal sealed partial class ChatGptSignIn
{
    internal static async Task<string> ReadReplyAsync(HttpContent content, CancellationToken token)
    {
        const int streamLimit = 8 * 1024 * 1024;
        if (content.Headers.ContentLength > streamLimit)
            throw new InvalidDataException("The ChatGPT event stream exceeded its size limit.");
        using var source = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var bounded = new LimitedStream(source, streamLimit);
        var text = new StringBuilder();
        await foreach (var item in SseParser.Create(bounded).EnumerateAsync(token).ConfigureAwait(false))
        {
            if (item.Data == "[DONE]")
                break;
            using var json = ParseEvent(item.Data);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("ChatGPT returned an invalid event payload.");
            var type = Text(root, "type") ?? item.EventType;
            if (item.EventType != "message" && item.EventType != type)
                throw new InvalidDataException("The ChatGPT event type did not match its payload.");
            switch (type)
            {
                case "response.output_text.delta":
                    string delta = Text(root, "delta") ?? throw new InvalidDataException("The ChatGPT event did not contain a text delta.");
                    if (text.Length + delta.Length > 1024 * 1024)
                        throw new InvalidDataException("The ChatGPT reply exceeded its text limit.");
                    text.Append(delta);
                    break;
                case "response.completed":
                    string reply = text.ToString();
                    return !string.IsNullOrWhiteSpace(reply) ? reply : throw new InvalidDataException("ChatGPT completed without returning text.");
                case "response.incomplete":
                case "response.failed":
                case "error":
                    var details = root;
                    if (details.TryGetProperty("response", out var r) && r.ValueKind == JsonValueKind.Object)
                        details = r;
                    if (details.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object)
                        details = e;
                    else if (details.TryGetProperty("incomplete_details", out var i) && i.ValueKind == JsonValueKind.Object)
                        details = i;
                    string? code = Text(details, "code") ?? Text(details, "reason");
                    // Report the structured reason, not free-form provider data that could echo credentials or prompts.
                    string suffix = code is { Length: > 0 and <= 128 } && code.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
                        ? $" ({code})" : "";
                    throw new InvalidDataException($"ChatGPT stream ended with {type}{suffix}.");
            }
        }
        throw new InvalidDataException("The ChatGPT stream ended before response.completed.");
    }

    private static JsonDocument ParseEvent(string data)
    {
        try { return JsonDocument.Parse(data, StrictJson); }
        catch (JsonException) { throw new InvalidDataException("ChatGPT returned an invalid JSON event."); }
    }

    // Bound the wire bytes before the SSE parser buffers a line or joins a multiline event.
    private sealed class LimitedStream(Stream source, int limit) : Stream
    {
        private int remaining = limit;

        private int Count(int bytes)
        {
            if ((remaining -= bytes) < 0)
                throw new InvalidDataException("The ChatGPT event stream exceeded its size limit.");
            return bytes;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Count(source.Read(buffer, offset, Math.Min(count, remaining + 1)));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await source.ReadAsync(buffer[..Math.Min(buffer.Length, remaining + 1)], cancellationToken).ConfigureAwait(false));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
