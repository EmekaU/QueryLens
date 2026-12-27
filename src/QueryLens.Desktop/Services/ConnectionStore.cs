using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace QueryLens.Desktop.Services;

public sealed record SavedConnection(string Host, string Port, string Database, string Username,
    bool TrustServerCertificate, string? ProtectedPassword, DateTimeOffset LastUsed)
{
    public string Title => $"{Host},{Port}";
    public string Subtitle => $"{Username} · {Database}";
    public bool Matches(SavedConnection other) =>
        string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase) && Port == other.Port
        && Database == other.Database && Username == other.Username;
}

/// <summary>
/// Recent connections in a local file. Passwords are encrypted with a key kept beside it, both readable
/// only by this user. That keeps them out of plain sight; it does not protect them from anyone who can
/// read this user's files.
/// </summary>
public sealed class ConnectionStore(string folder)
{
    private const int Limit = 10;
    private const int NonceSize = 12, TagSize = 16, KeySize = 32;
    private string ListPath => Path.Combine(folder, "connections.json");
    private string KeyPath => Path.Combine(folder, "connections.key");

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QueryLens");

    /// <summary>Most recently used first. An unreadable file is treated as empty.</summary>
    public IReadOnlyList<SavedConnection> Load()
    {
        if (!File.Exists(ListPath)) return [];
        try
        {
            var all = JsonSerializer.Deserialize<List<SavedConnection>>(File.ReadAllText(ListPath)) ?? [];
            return all.OrderByDescending(c => c.LastUsed).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    /// <param name="password">Null saves the connection without one, and forgets any saved before.</param>
    public void Save(SavedConnection connection, string? password)
    {
        var entry = connection with { ProtectedPassword = password is null ? null : Protect(connection, password) };
        Write(Load().Where(c => !c.Matches(entry)).Prepend(entry).Take(Limit).ToArray());
    }

    public void Remove(SavedConnection connection) => Write(Load().Where(c => !c.Matches(connection)).ToArray());

    /// <returns>Null when none is saved or it can no longer be decrypted.</returns>
    public string? Password(SavedConnection connection)
    {
        if (connection.ProtectedPassword is null || !File.Exists(KeyPath)) return null;
        try
        {
            var data = Convert.FromBase64String(connection.ProtectedPassword);
            if (data.Length < NonceSize + TagSize) return null;
            var plain = new byte[data.Length - NonceSize - TagSize];
            using var aes = new AesGcm(File.ReadAllBytes(KeyPath), TagSize);
            aes.Decrypt(data.AsSpan(0, NonceSize), data.AsSpan(NonceSize + TagSize), data.AsSpan(NonceSize, TagSize),
                plain, Bound(connection));
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException or IOException) { return null; }
    }

    // A password only decrypts for the server and login it was saved for, so editing the file
    // can't send it somewhere else.
    private static byte[] Bound(SavedConnection c) =>
        Encoding.UTF8.GetBytes($"{c.Host.ToLowerInvariant()}\n{c.Port}\n{c.Username}\n{c.TrustServerCertificate}");

    private string Protect(SavedConnection connection, string password)
    {
        if (!File.Exists(KeyPath)) WritePrivate(KeyPath, RandomNumberGenerator.GetBytes(KeySize));
        var plain = Encoding.UTF8.GetBytes(password);
        var data = new byte[NonceSize + TagSize + plain.Length];
        RandomNumberGenerator.Fill(data.AsSpan(0, NonceSize));
        using var aes = new AesGcm(File.ReadAllBytes(KeyPath), TagSize);
        aes.Encrypt(data.AsSpan(0, NonceSize), plain, data.AsSpan(NonceSize + TagSize), data.AsSpan(NonceSize, TagSize), Bound(connection));
        return Convert.ToBase64String(data);
    }

    private void Write(SavedConnection[] connections) =>
        WritePrivate(ListPath, JsonSerializer.SerializeToUtf8Bytes(connections, new JsonSerializerOptions { WriteIndented = true }));

    // Restricted before the content goes in, then moved into place so a crash can't leave half a file.
    private void WritePrivate(string path, byte[] content)
    {
        Directory.CreateDirectory(folder);
        var temporary = path + ".tmp";
        File.Delete(temporary);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(temporary, options)) stream.Write(content);
        File.Move(temporary, path, overwrite: true);
    }
}
