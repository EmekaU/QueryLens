using QueryLens.Desktop.Services;
using QueryLens.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class ConnectionStoreTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("querylens-connections");
    private ConnectionStore Store() => new(_folder.FullName);
    public void Dispose() => _folder.Delete(true);
    private static SavedConnection Sample(string host = "localhost") =>
        new(host, "14333", "example", "user", false, null, DateTimeOffset.UtcNow);
    private string Saved => File.ReadAllText(Path.Combine(_folder.FullName, "connections.json"));

    [Fact]
    public void A_password_is_stored_encrypted_and_read_back()
    {
        Store().Save(Sample(), "not-a-real-secret");
        Assert.DoesNotContain("not-a-real-secret", Saved);
        Assert.Equal("not-a-real-secret", Store().Password(Assert.Single(Store().Load())));
        if (!OperatingSystem.IsWindows())
            foreach (var file in _folder.GetFiles())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file.FullName));
    }

    [Fact]
    public void A_password_does_not_decrypt_for_a_different_server()
    {
        Store().Save(Sample(), "not-a-real-secret");
        var moved = Store().Load()[0] with { Host = "elsewhere.example.com" };
        Assert.Null(Store().Password(moved));
    }

    [Fact]
    public void Saving_without_a_password_forgets_it_and_remove_deletes_the_entry()
    {
        Store().Save(Sample(), "not-a-real-secret");
        Store().Save(Sample(), null);
        var entry = Assert.Single(Store().Load());
        Assert.Null(entry.ProtectedPassword);
        Store().Remove(entry);
        Assert.Empty(Store().Load());
    }

    [Fact]
    public async Task Connecting_saves_the_connection_and_disconnecting_fills_it_back_in()
    {
        var vm = new MainWindowViewModel(new FakeFactory(new FakeSession()), NullLogger.Instance, connectionStore: Store());
        var form = vm.Connection;
        (form.Host, form.Port, form.Database, form.Username, form.Password, form.RememberPassword) =
            ("localhost", "14333", "example", "user", "not-a-real-secret", true);
        await form.ConnectCommand.ExecuteAsync(null);
        Assert.Equal("", form.Password);
        await vm.DisconnectCommand.ExecuteAsync(null);
        Assert.Equal("not-a-real-secret", form.Password);
        Assert.True(form.RememberPassword);
        form.ForgetConnectionCommand.Execute(null);
        Assert.Empty(form.SavedConnections);
        Assert.Equal("", form.Password);
        await vm.ShutdownAsync();
    }
}
