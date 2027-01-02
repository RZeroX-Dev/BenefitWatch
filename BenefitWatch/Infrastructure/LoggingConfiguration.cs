using System.Globalization;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace BenefitWatch.Infrastructure;

internal static class LoggingConfiguration
{
    /// <summary>Each log file is capped at this size; a new file is started when it fills.</summary>
    public const long DefaultMaxFileSizeBytes = 10 * 1024 * 1024;

    /// <summary>The levels that can be chosen: every Microsoft.Extensions.Logging level except None.</summary>
    public static IReadOnlyList<LogLevel> Levels { get; } =
        [.. Enum.GetValues<LogLevel>().Where(level => level != LogLevel.None)];

    /// <summary>The level in force. Changing it affects the logger straight away.</summary>
    public static LoggingLevelSwitch LevelSwitch { get; } = new(LogEventLevel.Information);

    /// <summary>The level with this name, whatever its capitals, or null if it can't be chosen. Numbers aren't names.</summary>
    public static LogLevel? ParseLevel(string name) =>
        Levels.Cast<LogLevel?>().FirstOrDefault(level => name.Equals(level.ToString(), StringComparison.OrdinalIgnoreCase));

    public static void Apply(LogLevel level) =>
        LevelSwitch.MinimumLevel = level switch
        {
            LogLevel.Trace => LogEventLevel.Verbose,
            LogLevel.Debug => LogEventLevel.Debug,
            LogLevel.Warning => LogEventLevel.Warning,
            LogLevel.Error => LogEventLevel.Error,
            LogLevel.Critical => LogEventLevel.Fatal,
            _ => LogEventLevel.Information,
        };

    /// <param name="directory">The folder for the log files.</param>
    /// <param name="levelSwitch">Normally null (<see cref="LevelSwitch"/>); tests pass their own.</param>
    /// <param name="maxFileSizeBytes">Where a log file is cut off and a new one started.</param>
    public static Logger CreateLogger(string directory, LoggingLevelSwitch? levelSwitch = null, long maxFileSizeBytes = DefaultMaxFileSizeBytes)
    {
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return new LoggerConfiguration()
            .MinimumLevel.ControlledBy(levelSwitch ?? LevelSwitch)
            .Enrich.FromLogContext()
            .Enrich.With<LevelNameEnricher>()
            .Enrich.With<UtcTimestampEnricher>()
            .WriteTo.File(
                Path.Combine(directory, "benefitwatch-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                fileSizeLimitBytes: maxFileSizeBytes,
                rollOnFileSizeLimit: true,
                shared: true,
                // ISO 8601 needs the Gregorian calendar and ":" separators, whatever the machine's culture is.
                formatProvider: CultureInfo.InvariantCulture,
                outputTemplate: "{Utc:yyyy-MM-ddTHH:mm:ss.fff}Z [{LevelName:l}] {SourceContext:l}: {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }
}

/// <summary>
/// Adds the event time in UTC as the "Utc" property, so every line is stamped in UTC whatever the machine's
/// time zone is. (The built-in Timestamp is local time.)
/// </summary>
internal sealed class UtcTimestampEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory) =>
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("Utc", logEvent.Timestamp.UtcDateTime));
}

/// <summary>
/// Adds the level's Microsoft.Extensions.Logging name as the "LevelName" property. Serilog's own names
/// for the first and last levels are "Verbose" and "Fatal".
/// </summary>
internal sealed class LevelNameEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        var name = logEvent.Level switch
        {
            LogEventLevel.Verbose => nameof(LogLevel.Trace),
            LogEventLevel.Fatal => nameof(LogLevel.Critical),
            var level => level.ToString(),
        };
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("LevelName", name));
    }
}
