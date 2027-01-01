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

    public static Logger CreateLogger(string directory, LogEventLevel minimumLevel, long maxFileSizeBytes = DefaultMaxFileSizeBytes)
    {
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return new LoggerConfiguration()
            .MinimumLevel.Is(minimumLevel)
            .Enrich.With<SourcePrefixEnricher>()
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
                outputTemplate: "{Utc:yyyy-MM-ddTHH:mm:ss.fff}Z [{Level:u3}] {SourcePrefix:l}{Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }

    /// <summary>Makes the factory for the <see cref="ILogger{T}"/> that classes use, writing through <paramref name="logger"/>.</summary>
    public static ILoggerFactory CreateLoggerFactory(Serilog.ILogger logger) =>
        // Let everything through here (the default drops Debug and Trace), so the Serilog level alone decides.
        LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddSerilog(logger, dispose: false));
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
