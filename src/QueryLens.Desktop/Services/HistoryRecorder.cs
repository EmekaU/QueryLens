using Microsoft.Extensions.Logging;
using QueryLens.Data.Models;
using QueryLens.History;

namespace QueryLens.Desktop.Services;

/// <summary>Records what the connected server is doing for as long as the connection is open.</summary>
public sealed class HistoryRecorder(IDiagnosticsSession session, HistoryStore store, string server,
    Func<bool> enabled, ILogger logger, TimeProvider? clock = null)
{
    public static readonly TimeSpan SampleEvery = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ReadingEvery = TimeSpan.FromSeconds(60);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    // Reading deadlocks goes through files on the server, so it is done less often.
    private static readonly TimeSpan DeadlocksEvery = TimeSpan.FromMinutes(5);
    private DateTimeOffset _readingAt = DateTimeOffset.MinValue;
    private DateTimeOffset _deadlocksAt = DateTimeOffset.MinValue;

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
        // A dropped connection would only fail again; recording resumes once the user reconnects.
        if (!enabled() || !session.IsConnected) return;
        // Reuse the screen's sample, or collect one if no recent sample exists. The recorder's
        // freshness bound remains ten seconds even when screen refresh is set to sixty seconds.
        var live = await session.GetLiveAsync(false, token, maximumAge: SampleEvery);
        // SQLite writes block, so they stay off the UI thread.
        await Task.Run(() => store.AddSample(server, live.Sessions, live.Masked), token);
        if (_clock.GetUtcNow() - _readingAt < ReadingEvery) return;
        var since = await Task.Run(() => store.LastReadingServerTime(server), token);
        var reading = await session.GetCountersAsync(since, token);
        await Task.Run(() => { store.AddReading(server, reading); store.Prune(); }, token);
        _readingAt = _clock.GetUtcNow();

        if (_clock.GetUtcNow() - _deadlocksAt < DeadlocksEvery) return;
        _deadlocksAt = _clock.GetUtcNow();
        try
        {
            var deadlocks = await session.GetDeadlocksAsync(token);
            await Task.Run(() => store.AddDeadlockLinks(server, Links(deadlocks)), token);
        }
        // Links to queries are extra: without them the recording is still good.
        catch (Exception e) when (!token.IsCancellationRequested) { logger.LogError(e, "Reading deadlocks failed"); }
    }

    public static IReadOnlyList<DeadlockLink> Links(DeadlockList list) => list.Items
        .SelectMany(d => d.Processes.SelectMany(p => p.QueryHashes.Select(h => new DeadlockLink(d.OccurredUtc, p.DatabaseName, h))))
        .Distinct().ToList();
}
