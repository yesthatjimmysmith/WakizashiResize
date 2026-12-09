using System.Text.Json;
using Xunit;

namespace WakizashiResize.Tests;

public class AppLogTests
{
    [Theory]
    [InlineData("{}", false)]
    [InlineData("{\"loggingEnabled\":false}", false)]
    [InlineData("{\"loggingEnabled\":true}", true)]
    public void ConfigurationControlsLogging(string json, bool expected)
    {
        var config = JsonSerializer.Deserialize(json, AppConfigContext.Default.AppConfig);

        Assert.Equal(expected, config.LoggingEnabled);
    }

    [Fact]
    public void DisabledLoggingLeavesExistingFileUntouchedAndEnabledLoggingWrites()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"WakizashiResizeLogTests-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "app.log");
        Directory.CreateDirectory(directory);

        try
        {
            File.WriteAllText(path, "existing log");
            AppLog.Initialize(false, path);
            AppLog.WriteLine("disabled message");
            AppLog.Shutdown();
            Assert.Equal("existing log", File.ReadAllText(path));

            AppLog.Initialize(true, path);
            AppLog.WriteLine("enabled message");
            AppLog.Shutdown();
            string content = File.ReadAllText(path);
            Assert.Contains("enabled message", content);
            Assert.DoesNotContain("disabled message", content);
        }
        finally
        {
            AppLog.Shutdown();
            File.Delete(path);
            Directory.Delete(directory);
        }
    }
}
