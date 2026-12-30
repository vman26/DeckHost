using System.Reflection;
using DeckHost.App;

namespace DeckHost.Tests;

/// <summary>What the build stamps into DeckHost.</summary>
public sealed class AppInfoTests
{
    /// <summary>
    /// Without the date a pre-release build is offered releases older than itself. The build reads it through each
    /// system's own shell, so this has to run on all of them.
    /// </summary>
    [Test]
    public void CommitDate_BuiltFromGit_IsTheDateTheBuildRead()
    {
        // Arrange
        var stamped = typeof(AppInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(static attribute => attribute.Key == "CommitDate")?.Value;
        if (stamped is null)
        {
            Assert.Ignore("Built without git.");
        }

        // Act
        var date = AppInfo.CommitDate;

        // Assert
        Assert.That(date, Is.Not.Null, $"The build stamped \"{stamped}\", which isn't a date.");
    }
}
