using System.Diagnostics;

namespace Tropicast.Station.App;

/// <summary>Shows a folder in the platform's file manager.</summary>
public interface IFolderLauncher
{
    /// <exception cref="IOException">The folder could not be created or shown.</exception>
    void Open(string folder);
}

internal sealed class FolderLauncher : IFolderLauncher
{
    public void Open(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        try
        {
            // A local directory only, so the shell never runs a program or opens a URL.
            var path = Directory.CreateDirectory(Path.GetFullPath(folder)).FullName;
            using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            throw new IOException("The recordings folder could not be opened.", ex);
        }
    }
}
