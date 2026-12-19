using System.IO;
using AIUsageWidget.Services;
using Xunit;

namespace AIUsageWidget.Tests;

public class AppInstallerTests
{
    [Fact]
    public void IsInstalledPath_MatchesInstalledExe() =>
        Assert.True(AppInstaller.IsInstalledPath(AppInstaller.InstalledExePath));

    [Fact]
    public void IsInstalledPath_IgnoresCase() =>
        Assert.True(AppInstaller.IsInstalledPath(AppInstaller.InstalledExePath.ToUpperInvariant()));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void IsInstalledPath_RejectsEmpty(string? path) =>
        Assert.False(AppInstaller.IsInstalledPath(path));

    [Fact]
    public void IsInstalledPath_RejectsOtherFolder() =>
        Assert.False(AppInstaller.IsInstalledPath(Path.Combine(Path.GetTempPath(), "AIUsageWidget.exe")));
}
