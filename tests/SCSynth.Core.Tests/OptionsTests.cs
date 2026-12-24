namespace SCSynth.Tests;

public class OptionsTests
{
    [Fact]
    public void LeavesOutWhatIsNotSet() =>
        Assert.Equal(["-u", "57110", "-B", "127.0.0.1", "-l", "4", "-D", "0", "-R", "0"], new ServerOptions().ToArguments());

    [Fact]
    public void PassesDeviceNamesWithSpacesAsOneArgument()
    {
        var arguments = new ServerOptions { Device = "ASIO : My Interface", Outputs = 8, MoreArguments = ["-v", "1"] }.ToArguments();
        Assert.Contains("ASIO : My Interface", arguments);
        Assert.Equal(["-v", "1"], arguments.TakeLast(2));
    }

    [Theory]
    [InlineData("SuperCollider-3.14.1", "3.14.1")]
    [InlineData("SuperCollider-3.9.0-rc1", "3.9.0")]
    [InlineData("SuperCollider", "0.0")]
    public void FindsTheVersionOfAnInstallation(string folder, string version) =>
        Assert.Equal(Version.Parse(version), ServerProcess.VersionOf(Path.Combine("programs", folder)));
}
