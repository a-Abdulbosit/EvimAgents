using System.Collections.Concurrent;
using Telegram.Bot;
using Telegram.Bot.Args;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Requests;
using Telegram.Bot.Requests.Abstractions;
using Telegram.Bot.Types;

namespace Evim_agent_bot.Tests;

/// <summary>Stands in for Telegram: records what the bot sends, serves a small JPEG for any file.</summary>
public sealed class FakeBot : ITelegramBotClient
{
    public ConcurrentQueue<object> Sent { get; } = new();
    public IEnumerable<SendMessageRequest> Messages => Sent.OfType<SendMessageRequest>();
    public int Downloads;

    public long BotId => 1;
    public bool LocalBotServer => false;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
    public IExceptionParser ExceptionsParser { get; set; } = new DefaultExceptionParser();
#pragma warning disable CS0067
    public event AsyncEventHandler<ApiRequestEventArgs>? OnMakingApiRequest;
    public event AsyncEventHandler<ApiResponseEventArgs>? OnApiResponseReceived;
#pragma warning restore CS0067

    public async Task<TResponse> SendRequest<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        Sent.Enqueue(request);
        await Task.Delay(5, cancellationToken); // like a network call: lets parallel updates interleave
        object result = request switch
        {
            GetFileRequest g => new TGFile { FileId = g.FileId, FilePath = "photos/" + g.FileId + ".jpg" },
            _ when typeof(TResponse) == typeof(bool) => true,
            _ => Activator.CreateInstance(typeof(TResponse))!,
        };
        return (TResponse)result;
    }

    public Task<bool> TestApi(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public async Task DownloadFile(string filePath, Stream destination, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Downloads);
        await destination.WriteAsync(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, cancellationToken);
    }

    public Task DownloadFile(TGFile file, Stream destination, CancellationToken cancellationToken = default) =>
        DownloadFile(file.FilePath!, destination, cancellationToken);
}
