using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using QueryLens.Data.Models;
using QueryLens.Desktop.Services;

namespace QueryLens.Desktop.ViewModels;

/// <summary>The connect dialog and its recent connections.</summary>
public partial class ConnectionViewModel(Workspace workspace, IDiagnosticsSessionFactory factory, ConnectionStore? connectionStore) : ObservableObject
{
    [ObservableProperty] private string _host = "localhost";
    [ObservableProperty] private string _port = "1433";
    [ObservableProperty] private string _database = "master";
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _trustServerCertificate;
    [ObservableProperty] private bool _isConnecting;
    [ObservableProperty] private string _lastRecordedLabel = "";
    [ObservableProperty] private IReadOnlyList<SavedConnection> _savedConnections = [];
    [ObservableProperty] private SavedConnection? _selectedConnection;
    [ObservableProperty] private bool _rememberPassword;

    public Workspace Workspace { get; } = workspace;
    public bool CanEditConnection => !IsConnecting;
    public bool HasSavedConnections => SavedConnections.Count > 0;
    /// <summary>Takes over a connection that opened and loads the first page.</summary>
    public Func<DiagnosticsConnection, ConnectionOverview, Task>? Connected { get; set; }

    partial void OnSavedConnectionsChanged(IReadOnlyList<SavedConnection> value) => OnPropertyChanged(nameof(HasSavedConnections));
    partial void OnHostChanged(string value) => UpdateLastRecorded();
    partial void OnPortChanged(string value) => UpdateLastRecorded();
    partial void OnIsConnectingChanged(bool value) { OnPropertyChanged(nameof(CanEditConnection)); ConnectCommand.NotifyCanExecuteChanged(); }

    public void UpdateCommands() => ConnectCommand.NotifyCanExecuteChanged();

    public void UpdateLastRecorded()
    {
        if (Workspace.History is not { } history) return;
        try
        {
            LastRecordedLabel = history.LastRecorded(Workspace.ServerKey(Host, Port)) is { } at
                ? $"QueryLens last recorded this server at {at.ToLocalTime():d MMM HH:mm}."
                : "No recorded history for this server in the last 24 hours.";
        }
        catch (Exception e) { Workspace.Logger.LogError(e, "Reading history failed"); LastRecordedLabel = ""; }
    }

    private bool CanConnect() => !IsConnecting && !Workspace.IsConnected && !Workspace.IsClosing;

    [RelayCommand(CanExecute = nameof(CanConnect), IncludeCancelCommand = true)]
    private async Task ConnectAsync(CancellationToken token)
    {
        Workspace.ErrorMessage = "";
        if (string.IsNullOrWhiteSpace(Host) || string.IsNullOrWhiteSpace(Database) || string.IsNullOrWhiteSpace(Username) || string.IsNullOrEmpty(Password))
        { Workspace.ErrorMessage = "Enter a host, database, SQL username and password."; return; }
        if (!int.TryParse(Port, out var port) || port is < 1 or > 65535)
        { Workspace.ErrorMessage = "Port must be a number between 1 and 65535."; return; }
        if (Host.Any(char.IsWhiteSpace) || Host.IndexOfAny([',', ';', '\\', '/', '=']) >= 0)
        { Workspace.ErrorMessage = "Use a hostname or IP address without an instance name or connection-string fields. Enter the TCP port separately."; return; }
        IsConnecting = true;
        DiagnosticsConnection? opened = null;
        ConnectionOverview? overview = null;
        try
        {
            opened = await factory.OpenAsync(new DbConnectionInfo
            {
                Host = Host.Trim(), Port = port, DatabaseName = Database.Trim(), Username = Username.Trim(),
                Password = Password, TrustServerCertificate = TrustServerCertificate
            }, token);
            overview = await opened.Session.InspectAsync(token);
            token.ThrowIfCancellationRequested();
        }
        catch (Exception) when (token.IsCancellationRequested) { Workspace.ErrorMessage = "Connection cancelled."; overview = null; }
        catch (Exception e) { Workspace.ReportError(e); overview = null; }
        finally
        {
            if (overview is null && opened is not null) await opened.DisposeAsync();
            IsConnecting = false;
        }
        if (opened is null || overview is null || Connected is null) return;
        var password = Password;
        Password = "";
        var load = Connected(opened, overview);
        Remember(password);
        await load;
    }

    /// <summary>Fills the form from the most recently used connection.</summary>
    public void LoadConnections()
    {
        if (connectionStore is null) return;
        SavedConnections = connectionStore.Load();
        SelectedConnection = SavedConnections.FirstOrDefault();
    }

    partial void OnSelectedConnectionChanged(SavedConnection? value)
    {
        ForgetConnectionCommand.NotifyCanExecuteChanged();
        if (value is null || connectionStore is null) return;
        (Host, Port, Database, Username, TrustServerCertificate) =
            (value.Host, value.Port, value.Database, value.Username, value.TrustServerCertificate);
        var password = connectionStore.Password(value);
        Password = password ?? "";
        RememberPassword = password is not null;
    }

    [RelayCommand]
    private void NewConnection()
    {
        SelectedConnection = null;
        (Host, Port, Database, Username, Password) = ("localhost", "1433", "master", "", "");
        TrustServerCertificate = false;
        RememberPassword = false;
        Workspace.ErrorMessage = "";
    }

    private bool CanForget() => SelectedConnection is not null;

    [RelayCommand(CanExecute = nameof(CanForget))]
    private void ForgetConnection()
    {
        if (connectionStore is null || SelectedConnection is not { } connection) return;
        try { connectionStore.Remove(connection); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Workspace.Logger.LogError(e, "Removing a saved connection failed");
            Workspace.ErrorMessage = "The saved connection could not be removed.";
            return;
        }
        NewConnection();
        SavedConnections = connectionStore.Load();
    }

    // Only a connection that worked is worth keeping.
    private void Remember(string password)
    {
        if (connectionStore is null) return;
        var connection = new SavedConnection(Host.Trim(), Port.Trim(), Database.Trim(), Username.Trim(),
            TrustServerCertificate, null, DateTimeOffset.UtcNow);
        try
        {
            connectionStore.Save(connection, RememberPassword ? password : null);
            SavedConnections = connectionStore.Load();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Workspace.Logger.LogError(e, "Saving the connection failed");
            Workspace.Notice = "Connected, but the connection could not be saved.";
        }
    }
}
