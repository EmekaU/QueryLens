using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using QueryLens.Desktop.Services;

namespace QueryLens.Desktop.ViewModels;

/// <summary>Recent connections on the connect dialog.</summary>
public partial class MainWindowViewModel
{
    [ObservableProperty] private IReadOnlyList<SavedConnection> _savedConnections = [];
    [ObservableProperty] private SavedConnection? _selectedConnection;
    [ObservableProperty] private bool _rememberPassword;

    public bool HasSavedConnections => SavedConnections.Count > 0;
    partial void OnSavedConnectionsChanged(IReadOnlyList<SavedConnection> value) => OnPropertyChanged(nameof(HasSavedConnections));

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
        ErrorMessage = "";
    }

    private bool CanForget() => SelectedConnection is not null;

    [RelayCommand(CanExecute = nameof(CanForget))]
    private void ForgetConnection()
    {
        if (connectionStore is null || SelectedConnection is not { } connection) return;
        try { connectionStore.Remove(connection); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogError(e, "Removing a saved connection failed");
            ErrorMessage = "The saved connection could not be removed.";
            return;
        }
        NewConnection();
        SavedConnections = connectionStore.Load();
    }

    // Only a connection that worked is worth keeping.
    private void RememberConnection(string password)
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
            logger.LogError(e, "Saving the connection failed");
            Notice = "Connected, but the connection could not be saved.";
        }
    }
}
