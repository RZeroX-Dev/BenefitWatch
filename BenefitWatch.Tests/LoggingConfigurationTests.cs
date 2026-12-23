using System.Globalization;
using System.Text.RegularExpressions;
using BenefitWatch.Infrastructure;
using Serilog.Events;
using Xunit;

namespace BenefitWatch.Tests;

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

    [Fact]
    public void Writes_information_and_exception_details_to_a_daily_log_file()
    {
        var logger = LoggingConfiguration.CreateLogger(_directory, verbose: false);
        logger.Information("BenefitWatch test started");
        logger.Error(new InvalidOperationException("test failure"), "BenefitWatch test failed");
        logger.Dispose();

        var file = Assert.Single(Directory.GetFiles(_directory, "benefitwatch-*.log"));
        var contents = File.ReadAllText(file);
        Assert.Contains("[INF] BenefitWatch test started", contents, StringComparison.Ordinal);
        Assert.Contains("[ERR] BenefitWatch test failed", contents, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException: test failure", contents, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_line_starts_with_a_utc_timestamp_ending_in_Z()
    {
        var before = DateTime.UtcNow.AddSeconds(-1);
        var logger = LoggingConfiguration.CreateLogger(_directory, verbose: false);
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
        var logger = LoggingConfiguration.CreateLogger(_directory, verbose: false);
        logger.ForContext("SourceContext", "BenefitWatch.Services.MyMsdClient").Information("Signed in.");
        logger.Information("No source here");
        logger.Dispose();

        var contents = File.ReadAllText(Assert.Single(Directory.GetFiles(_directory, "benefitwatch-*.log")));
        Assert.Contains("[INF] BenefitWatch.Services.MyMsdClient: Signed in.", contents, StringComparison.Ordinal);
        Assert.Contains("[INF] No source here", contents, StringComparison.Ordinal);
        Assert.DoesNotContain("[INF] : ", contents, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("BenefitWatch.Program")]
    [InlineData("BenefitWatch.App")]
    public void App_level_lines_have_no_source_prefix(string source)
    {
        var logger = LoggingConfiguration.CreateLogger(_directory, verbose: false);
        logger.ForContext("SourceContext", source).Information("App-level event");
        logger.Dispose();

        var line = File.ReadAllLines(Assert.Single(Directory.GetFiles(_directory, "benefitwatch-*.log")))[0];
        Assert.EndsWith("Z [INF] App-level event", line, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_log_file_is_started_when_the_size_limit_is_reached()
    {
        var logger = LoggingConfiguration.CreateLogger(_directory, verbose: false, maxFileSizeBytes: 1024);
        for (var line = 0; line < 20; line++)
        {
            logger.Information("{Padding}", new string('x', 200));
        }

        logger.Dispose();

        var files = Directory.GetFiles(_directory, "benefitwatch-*.log");
        Assert.True(files.Length > 1, "Expected the log to roll onto more than one file.");
        Assert.All(files, file => Assert.True(new FileInfo(file).Length <= 1024 + 512, "A log file grew well past the size limit."));
    }

    [Fact]
    public void Debug_events_are_only_enabled_in_verbose_mode()
    {
        using var normalLogger = LoggingConfiguration.CreateLogger(_directory, verbose: false);
        Assert.False(normalLogger.IsEnabled(LogEventLevel.Debug));

        using var verboseLogger = LoggingConfiguration.CreateLogger(_directory, verbose: true);
        Assert.True(verboseLogger.IsEnabled(LogEventLevel.Debug));
    }

    [Fact]
    public void On_linux_and_macos_the_log_folder_is_private_to_its_owner()
    {
        if (!OperatingSystem.IsWindows())
        {
            using var logger = LoggingConfiguration.CreateLogger(_directory, verbose: false);

            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(_directory));
        }
    }
}