using System.Globalization;
using System.Text.RegularExpressions;
using BenefitWatch.Infrastructure;
using Microsoft.Extensions.Logging;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Xunit;

namespace BenefitWatch.Tests;

[Collection("Console")] // one test changes the shared level switch, as app runs do
public sealed class LoggingConfigurationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"benefitwatch-serilog-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static LoggingLevelSwitch Switch(LogEventLevel level = LogEventLevel.Information) => new(level);

    [Theory]
    [InlineData("Trace", LogEventLevel.Verbose)]
    [InlineData("Debug", LogEventLevel.Debug)]
    [InlineData("Information", LogEventLevel.Information)]
    [InlineData("Warning", LogEventLevel.Warning)]
    [InlineData("Error", LogEventLevel.Error)]
    [InlineData("Critical", LogEventLevel.Fatal)]
    public void Applying_a_level_moves_the_switch(string verbosity, LogEventLevel expected)
    {
        var before = LoggingConfiguration.LevelSwitch.MinimumLevel;
        try
        {
            LoggingConfiguration.Apply(Enum.Parse<LogVerbosity>(verbosity));

            Assert.Equal(expected, LoggingConfiguration.LevelSwitch.MinimumLevel);
        }
        finally
        {
            LoggingConfiguration.LevelSwitch.MinimumLevel = before;
        }
    }

    [Fact]
    public void Writes_information_and_exception_details_to_a_daily_log_file()
    {
        var logger = LoggingConfiguration.CreateLogger(_directory, Switch());
        logger.Information("BenefitWatch test started");
        logger.Error(new InvalidOperationException("test failure"), "BenefitWatch test failed");
        logger.Dispose();

        var file = Assert.Single(Directory.GetFiles(_directory, "benefitwatch-*.log"));
        var contents = File.ReadAllText(file);
        Assert.Contains("[INF] BenefitWatch test started", contents, StringComparison.Ordinal);
        Assert.Contains("[ERR] BenefitWatch test failed", contents, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException: test failure", contents, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(LogEventLevel.Verbose, "TRC")]
    [InlineData(LogEventLevel.Debug, "DBG")]
    [InlineData(LogEventLevel.Information, "INF")]
    [InlineData(LogEventLevel.Warning, "WRN")]
    [InlineData(LogEventLevel.Error, "ERR")]
    [InlineData(LogEventLevel.Fatal, "CRT")]
    public void Each_line_is_tagged_with_its_level(LogEventLevel level, string tag)
    {
        using (var logger = LoggingConfiguration.CreateLogger(_directory, Switch(LogEventLevel.Verbose)))
        {
            logger.Write(level, "Tag check");
        }

        var contents = File.ReadAllText(Assert.Single(Directory.GetFiles(_directory, "benefitwatch-*.log")));
        Assert.Contains($"[{tag}] Tag check", contents, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_line_starts_with_a_utc_timestamp_ending_in_Z()
    {
        var before = DateTime.UtcNow.AddSeconds(-1);
        var logger = LoggingConfiguration.CreateLogger(_directory, Switch());
        logger.Information("Timestamp check");
        logger.Dispose();
        var after = DateTime.UtcNow.AddSeconds(1);

        var line = File.ReadAllLines(Assert.Single(Directory.GetFiles(_directory, "benefitwatch-*.log")))[0];
        var match = Regex.Match(line, @"^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3})Z \[INF\] Timestamp check$");
        Assert.True(match.Success, $"Unexpected log line: {line}");

        var written = DateTime.ParseExact(match.Groups[1].Value, "yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture);
        Assert.InRange(written, before, after);
    }

    [Fact]
    public void Lines_from_a_class_start_with_its_name_and_other_lines_have_no_stray_colon()
    {
        var logger = LoggingConfiguration.CreateLogger(_directory, Switch());
        logger.ForContext("SourceContext", "BenefitWatch.Services.MyMsdClient").Information("Signed in.");
        logger.Information("No source here");
        logger.Dispose();

        var contents = File.ReadAllText(Assert.Single(Directory.GetFiles(_directory, "benefitwatch-*.log")));
        Assert.Contains("[INF] BenefitWatch.Services.MyMsdClient: Signed in.", contents, StringComparison.Ordinal);
        Assert.Contains("[INF] No source here", contents, StringComparison.Ordinal);
        Assert.DoesNotContain("[INF] : ", contents, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_log_file_is_started_when_the_size_limit_is_reached()
    {
        var logger = LoggingConfiguration.CreateLogger(_directory, Switch(), maxFileSizeBytes: 1024);
        for (var line = 0; line < 20; line++)
        {
            logger.Information("{Padding}", new string('x', 200));
        }

        logger.Dispose();

        var files = Directory.GetFiles(_directory, "benefitwatch-*.log");
        Assert.True(files.Length > 1, "Expected the log to roll onto more than one file.");
        Assert.All(files, file => Assert.True(new FileInfo(file).Length <= 1024 + 512, "A log file grew well past the size limit."));
    }

    [Theory]
    [InlineData(LogEventLevel.Verbose)]
    [InlineData(LogEventLevel.Debug)]
    [InlineData(LogEventLevel.Information)]
    [InlineData(LogEventLevel.Warning)]
    [InlineData(LogEventLevel.Error)]
    [InlineData(LogEventLevel.Fatal)]
    public void Only_events_at_the_chosen_level_or_above_are_written(LogEventLevel minimumLevel)
    {
        using var logger = LoggingConfiguration.CreateLogger(_directory, Switch(minimumLevel));

        foreach (var level in Enum.GetValues<LogEventLevel>())
        {
            Assert.Equal(level >= minimumLevel, logger.IsEnabled(level));
        }
    }

    [Fact]
    public void Debug_lines_from_a_class_reach_the_file()
    {
        using (var logger = LoggingConfiguration.CreateLogger(_directory, Switch(LogEventLevel.Debug)))
        using (var factory = new SerilogLoggerFactory(logger))
        {
            var classLogger = factory.CreateLogger("BenefitWatch.Services.MyMsdClient");
            classLogger.LogDebug("Debug detail");
        }

        var contents = File.ReadAllText(Assert.Single(Directory.GetFiles(_directory, "benefitwatch-*.log")));
        Assert.Contains("[DBG] BenefitWatch.Services.MyMsdClient: Debug detail", contents, StringComparison.Ordinal);
    }

    [Fact]
    public void On_linux_and_macos_the_log_folder_is_private_to_its_owner()
    {
        if (!OperatingSystem.IsWindows())
        {
            using var logger = LoggingConfiguration.CreateLogger(_directory, Switch());

            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(_directory));
        }
    }
}