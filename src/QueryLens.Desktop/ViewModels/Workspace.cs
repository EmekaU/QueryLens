using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using QueryLens.Desktop.Services;
using QueryLens.History;

namespace QueryLens.Desktop.ViewModels;

/// <summary>
/// What every page shares: the settings, the open connection, and the one queue for server reads.
/// </summary>
public sealed partial class Workspace(ILogger logger, SettingsStore settings, HistoryStore? history) : ObservableObject
{
    // The connection runs one command at a time, so pages wait their turn here.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DiagnosticsConnection? _connection;
    private CancellationTokenSource? _lifetime;
    private const string LostMessage = "The connection to SQL Server was lost. Press Reconnect when the server is ready.";
    private int _pending;
    // Reads that failed and haven't succeeded since, oldest first. Another read working says nothing about them.
    private readonly List<(string Operation, string Message)> _failures = [];

    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private bool _isDisconnecting;
    [ObservableProperty] private bool _isLost;
    [ObservableProperty] private bool _isReconnecting;
    [ObservableProperty] private bool _reconnectFailed;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _autoRefresh = true;
    [ObservableProperty] private bool _isStale;
    [ObservableProperty] private string _errorMessage = "";
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private string _sampleStatus = "No sample collected";

    public ILogger Logger { get; } = logger;
    public HistoryStore? History { get; } = history;
    public AppSettings Settings => settings.Current;
    public ConnectionOverview? Overview { get; private set; }
    /// <summary>The key this server's history and baseline are saved under.</summary>
    public string Server { get; private set; } = "";
    /// <summary>Goes up when collected data is thrown away, so late results can be told apart.</summary>
    public int Revision { get; private set; }
    public bool IsClosing { get; set; }
    public bool CanRun => IsConnected && !IsDisconnecting && !IsClosing;
    public bool CanMonitor => Overview?.CanMonitor == true;
    public LiveSnapshot? Live { get; private set; }
    public DiagnosticsConnection? Connection => _connection;
    public CancellationToken Lifetime => _lifetime?.Token ?? new CancellationToken(true);

    /// <summary>A newer live sample arrived.</summary>
    public event Action<LiveSnapshot>? LiveArrived;
    public event Action<AppSettings>? SettingsChanged;

    public static string ServerKey(string host, string port) => $"{host.Trim().ToLowerInvariant()}:{port.Trim()}";

    public void Change(AppSettings next)
    {
        next = next.Sanitized();
        var previous = settings.Current;
        if (next == previous) return;
        if (!settings.Update(next)) Notice = "The setting applies now but could not be saved for next time.";
        SettingsChanged?.Invoke(previous);
    }

    public void Open(DiagnosticsConnection connection, ConnectionOverview overview, string server)
    {
        _connection = connection;
        Overview = overview;
        Server = server;
        _lifetime = new CancellationTokenSource();
        Notice = overview.Notice;
        _failures.Clear();
        IsStale = IsLost = ReconnectFailed = false;
        AutoRefresh = overview.CanMonitor;
        IsConnected = true;
    }

    public void Cancel() => _lifetime?.Cancel();

    /// <summary>Waits for work that was cancelled, then closes the connection.</summary>
    public async Task CloseAsync()
    {
        await _gate.WaitAsync();
        _gate.Release();
        if (_connection is not null) await _connection.DisposeAsync();
        _connection = null;
        _lifetime?.Dispose(); _lifetime = null;
    }

    public void Reset()
    {
        Overview = null; Live = null;
        _failures.Clear();
        Revision++;
        IsConnected = false; IsStale = false; IsLost = ReconnectFailed = false;
        Notice = ErrorMessage = "";
        SampleStatus = "No sample collected";
    }

    public void Discard()
    {
        Revision++;
        Live = null;
        _failures.Clear();
        ShowFailures();
    }

    /// <summary>Failures are remembered by the method that asked, until that same method succeeds.</summary>
    public async Task RunAsync(Func<IDiagnosticsSession, CancellationToken, Task> operation,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "")
    {
        var name = $"{file}:{caller}";
        if (!CanRun || _connection is null || _lifetime is null) return;
        var session = _connection.Session;
        var token = _lifetime.Token;
        _pending++;
        IsBusy = true;
        var held = false;
        try
        {
            await _gate.WaitAsync(token);
            held = true;
            await operation(session, token);
            token.ThrowIfCancellationRequested();
            if (_failures.RemoveAll(f => f.Operation == name) > 0) ShowFailures();
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception e)
        {
            ReportError(e);
            _failures.RemoveAll(f => f.Operation == name);
            _failures.Add((name, ErrorMessage));
        }
        finally
        {
            if (held) _gate.Release();
            IsBusy = --_pending > 0;
        }
    }

    /// <summary>Notices a connection that dropped, including while only the history recorder was using it.</summary>
    public void CheckConnection()
    {
        if (IsLost || !CanRun || _connection is null || _connection.Session.IsConnected) return;
        Logger.LogWarning("Connection to SQL Server was lost");
        MarkLost();
    }

    private void MarkLost()
    {
        IsLost = true;
        IsStale = true;
        AutoRefresh = false;
        ErrorMessage = LostMessage;
    }

    /// <summary>Opens the same connection again. Returns true when it worked.</summary>
    public async Task<bool> ReconnectAsync()
    {
        if (!IsLost || IsReconnecting || !CanRun || _connection is null || _lifetime is null) return false;
        var session = _connection.Session;
        var token = _lifetime.Token;
        IsReconnecting = true;
        var held = false;
        try
        {
            await _gate.WaitAsync(token);
            held = true;
            await session.ReconnectAsync(token);
            token.ThrowIfCancellationRequested();
            IsLost = ReconnectFailed = false;
            _failures.Clear();
            ShowFailures();
            AutoRefresh = CanMonitor;
            return true;
        }
        catch (Exception) when (token.IsCancellationRequested) { return false; }
        catch (Exception e)
        {
            Logger.LogError(e, "Reconnect failed");
            ReconnectFailed = true;
            ErrorMessage = $"Could not reconnect. {UserError.Describe(e)}";
            return false;
        }
        finally
        {
            if (held) _gate.Release();
            IsReconnecting = false;
        }
    }

    public Task RefreshLiveAsync(bool force)
    {
        if (!CanMonitor) return Task.CompletedTask;
        return RunAsync(async (session, token) =>
        {
            var revision = Revision;
            var snapshot = await session.GetLiveAsync(force, token);
            token.ThrowIfCancellationRequested();
            if (revision != Revision) return;
            SampleStatus = $"Captured {snapshot.CapturedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} (local) · every {Settings.RefreshSeconds}s";
            if (Live?.CapturedAt == snapshot.CapturedAt) return;
            Live = snapshot;
            LiveArrived?.Invoke(snapshot);
        });
    }

    private void ShowFailures()
    {
        ErrorMessage = _failures.Count > 0 ? _failures[^1].Message : "";
        IsStale = _failures.Count > 0;
    }

    public void ReportError(Exception exception)
    {
        Logger.LogError(exception, "Dashboard operation failed");
        if (IsConnected && _connection?.Session.IsConnected == false)
        {
            MarkLost();
            return;
        }
        ErrorMessage = UserError.Describe(exception);
        IsStale = IsConnected;
        AutoRefresh = false;
    }
}
