namespace Tropicast.Station.Core;

/// <summary>
/// The absolute path of an OS tool the app runs (<c>secret-tool</c>, <c>pactl</c>, <c>parec</c>, <c>dbus-send</c>),
/// found in the system's own directories only: never through <c>PATH</c>, which a user-writable directory could
/// shadow with a program of the same name.
/// </summary>
public static class SystemCommand
{
    /// <summary>Where distributions install these tools; the last one is NixOS's system profile.</summary>
    internal static readonly string[] Directories = ["/usr/bin", "/bin", "/usr/local/bin", "/run/current-system/sw/bin"];

    /// <summary>The first existing <paramref name="name"/> in <see cref="Directories"/>; otherwise the first candidate,
    /// so starting it fails like a missing tool.</summary>
    public static string Resolve(string name) => Resolve(name, Directories, File.Exists);

    internal static string Resolve(string name, IReadOnlyList<string> directories, Func<string, bool> exists)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Contains('/', StringComparison.Ordinal))
        {
            throw new ArgumentException("Give the command's name, not a path.", nameof(name));
        }
        // Unix paths on every OS (the tests run on Windows too): not Path.Combine.
        var candidates = directories.Select(directory => directory + "/" + name).ToList();
        return candidates.FirstOrDefault(exists) ?? candidates[0];
    }
}
