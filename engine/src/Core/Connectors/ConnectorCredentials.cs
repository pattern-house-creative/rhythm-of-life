using System.Text;

namespace Knowledge.Connectors;

// The credentials people enter for installed providers' connections: one file each, connections/<id>.credential in the
// engine's data folder, private to the engine (mode 0600), written whole and then moved into place. The database holds
// only the reference (connection:<id>); nothing logs, answers or exports a credential. A backup of the archive does not
// carry them, so a restored install asks for each key again (docs/dev/connectors.md).
public sealed class ConnectorCredentials(string dataDirectory)
{
    public const int MaxLength = 4096;
    internal static string DefaultDirectory => Environment.GetEnvironmentVariable("RHYTHM_DATA") ?? "/var/lib/rhythm";
    readonly string folder = Path.Combine(dataDirectory, "connections");

    public static string Reference(Guid connection) => $"connection:{connection:D}";
    string PathOf(Guid connection) => Path.Combine(folder, $"{connection:D}.credential");

    // A credential a person may enter: 1-4096 characters on one line.
    public static bool Valid(string? credential) =>
        credential is { Length: > 0 and <= MaxLength } && credential.Trim().Length > 0 && !credential.Any(char.IsControl);

    public void Save(Guid connection, string credential)
    {
        if (!Valid(credential)) throw new ArgumentException("A key is 1-4096 characters on one line.");
        Directory.CreateDirectory(folder);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var temporary = Path.Combine(folder, $".{connection:D}.{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var file = new FileStream(temporary, options)) file.Write(Encoding.UTF8.GetBytes(credential.Trim()));
        File.Move(temporary, PathOf(connection), overwrite: true);
    }

    // The connection's credential, or null when it has none (never entered, or lost with a restore).
    public string? Read(Guid connection)
    {
        var path = PathOf(connection);
        try { return File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } value ? value : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Delete(Guid connection)
    {
        try { File.Delete(PathOf(connection)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
