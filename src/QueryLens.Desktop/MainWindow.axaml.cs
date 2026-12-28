using Avalonia.Controls;
using Microsoft.Extensions.Logging;
using QueryLens.Desktop.ViewModels;

namespace QueryLens.Desktop;

public partial class MainWindow : Window
{
    private bool _closing;
    private bool _canClose;

    // Parameterless constructor is for the XAML previewer; production uses DI below.
    public MainWindow() => InitializeComponent();

    public MainWindow(MainWindowViewModel viewModel, ILogger logger) : this()
    {
        DataContext = viewModel;
        viewModel.Connection.LoadConnections();
        viewModel.Connection.UpdateLastRecorded();
        // Native window lifecycle belongs in the view. All cancellation/disposal work stays in the VM/service.
        Closing += async (_, e) =>
        {
            if (_canClose) return;
            e.Cancel = true;
            if (_closing) return;
            _closing = true;
            IsEnabled = false;
            try { await viewModel.ShutdownAsync(); }
            catch (Exception error) { logger.LogError(error, "Window shutdown failed"); }
            finally { _canClose = true; Close(); }
        };
    }
}
