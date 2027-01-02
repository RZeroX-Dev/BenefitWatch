using System.Globalization;
using System.Text.Json.Serialization;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace BenefitWatch.Infrastructure;

/// <summary>
/// The levels that can be chosen, named as in Microsoft.Extensions.Logging. Serilog calls Trace "Verbose"
/// and Critical "Fatal".
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<LogVerbosity>))]
internal enum LogVerbosity
{
    Trace,
    Debug,
    Information,
    Warning,
    Error,
    Critical,
}

internal static class LoggingConfiguration
{
    /// <summary>Each log file is capped at this size; a new file is started when it fills.</summary>
    public const long DefaultMaxFileSizeBytes = 10 * 1024 * 1024;

    /// <summary>The level in force. Changing it affects the logger straight away.</summary>
    public static LoggingLevelSwitch LevelSwitch { get; } = new(LogEventLevel.Information);

    public static void Apply(LogVerbosity verbosity) =>
        LevelSwitch.MinimumLevel = verbosity switch
        {
            LogVerbosity.Trace => LogEventLevel.Verbose,
            LogVerbosity.Debug => LogEventLevel.Debug,
            LogVerbosity.Warning => LogEventLevel.Warning,
            LogVerbosity.Error => LogEventLevel.Error,
            LogVerbosity.Critical => LogEventLevel.Fatal,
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
            .Enrich.With<SourcePrefixEnricher>()
            .Enrich.With<LevelTagEnricher>()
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
                outputTemplate: "{Utc:yyyy-MM-ddTHH:mm:ss.fff}Z [{LevelTag:l}] {SourcePrefix:l}{Message:lj}{NewLine}{Exception}")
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
/// Adds the three-letter level shown in the file as the "LevelTag" property. Serilog's own would be VRB and
/// FTL; these follow the names that can be chosen, Trace and Critical.
/// </summary>
internal sealed class LevelTagEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        var tag = logEvent.Level switch
        {
            LogEventLevel.Verbose => "TRC",
            LogEventLevel.Debug => "DBG",
            LogEventLevel.Information => "INF",
            LogEventLevel.Warning => "WRN",
            LogEventLevel.Error => "ERR",
            _ => "CRT",
        };
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("LevelTag", tag));
    }
}

/// <summary>
/// Adds "Namespace.Class: " to events logged from a class, and nothing to events without a source,
/// so those lines don't start with a stray ": ".
/// </summary>
internal sealed class SourcePrefixEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        var source = logEvent.Properties.TryGetValue("SourceContext", out var value) && value is ScalarValue { Value: string contextName }
            ? contextName
            : null;
        var prefix = string.IsNullOrEmpty(source) ? "" : $"{source}: ";
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("SourcePrefix", prefix));
    }
}
