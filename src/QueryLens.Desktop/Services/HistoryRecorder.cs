using Microsoft.Extensions.Logging;
using QueryLens.History;

namespace QueryLens.Desktop.Services;

/// <summary>Records what the connected server is doing for as long as the connection is open.</summary>
public sealed class HistoryRecorder(IDiagnosticsSession session, HistoryStore store, string server,
    Func<bool> enabled, ILogger logger, TimeProvider? clock = null)
{
    public static readonly TimeSpan SampleEvery = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ReadingEvery = TimeSpan.FromSeconds(60);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private DateTimeOffset _readingAt = DateTimeOffset.MinValue;

    public async Task RunAsync(CancellationToken token)
    {
        try
        {
            while (true)
            {
                try { await TickAsync(token); }
                catch (Exception e) when (!token.IsCancellationRequested)
                {
                    // Recording stops showing as covered until a later sample succeeds.
                    logger.LogError(e, "Recording history failed");
                }
                await Task.Delay(SampleEvery, _clock, token);
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { }
    }

    public async Task TickAsync(CancellationToken token)
    {
        if (!enabled()) return;
        var live = await session.GetLiveAsync(true, token);
        // SQLite writes block, so they stay off the UI thread.
        await Task.Run(() => store.AddSample(server, live.Sessions, live.Masked), token);
        if (_clock.GetUtcNow() - _readingAt < ReadingEvery) return;
        var since = await Task.Run(() => store.LastReadingServerTime(server), token);
        var reading = await session.GetCountersAsync(since, token);
        await Task.Run(() => { store.AddReading(server, reading); store.Prune(); }, token);
        _readingAt = _clock.GetUtcNow();
    }
}
