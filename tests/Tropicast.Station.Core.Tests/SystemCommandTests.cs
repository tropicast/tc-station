namespace Tropicast.Station.Core.Tests;

public sealed class SystemCommandTests
{
    private static string[] Directories => ["/usr/bin", "/bin", "/run/current-system/sw/bin"];

    [Fact]
    public void Resolves_the_first_system_directory_that_has_the_command()
    {
        Assert.Equal("/bin/pactl", SystemCommand.Resolve("pactl", Directories, path => path == "/bin/pactl"));
        Assert.Equal("/run/current-system/sw/bin/secret-tool",
            SystemCommand.Resolve("secret-tool", Directories, path => path.StartsWith("/run/", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_missing_command_resolves_to_an_absolute_path_that_fails_to_start()
    {
        Assert.Equal("/usr/bin/dbus-send", SystemCommand.Resolve("dbus-send", Directories, _ => false));
    }

    [Theory]
    [InlineData("")]
    [InlineData("../evil")]
    [InlineData("/tmp/pactl")]
    public void Only_bare_command_names_are_accepted(string name)
    {
        Assert.ThrowsAny<ArgumentException>(() => SystemCommand.Resolve(name, Directories, _ => true));
    }

    [Fact]
    public void Never_searches_path()
    {
        Assert.StartsWith("/", SystemCommand.Resolve("pactl"), StringComparison.Ordinal);
        Assert.DoesNotContain(".", SystemCommand.Directories);
    }
}
