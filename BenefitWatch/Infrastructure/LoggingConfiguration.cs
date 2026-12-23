using System.Globalization;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace BenefitWatch.Infrastructure;

internal static class LoggingConfiguration
{
    /// <summary>Each log file is capped at this size; a new file is started when it fills.</summary>
    public const long DefaultMaxFileSizeBytes = 10 * 1024 * 1024;

    public static Logger CreateLogger(string directory, bool verbose, long maxFileSizeBytes = DefaultMaxFileSizeBytes)
    {
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return new LoggerConfiguration()
            .MinimumLevel.Is(verbose ? LogEventLevel.Debug : LogEventLevel.Information)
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
/// Adds "Namespace.Class: " to events logged from a class in a sub-namespace, such as BenefitWatch.Services.
/// App-level events (from Program and App, which sit in the root namespace, or with no source) get nothing.
/// </summary>
internal sealed class SourcePrefixEnricher : ILogEventEnricher
{
    private const string RootNamespace = "BenefitWatch.";

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        var source = logEvent.Properties.TryGetValue("SourceContext", out var value) && value is ScalarValue { Value: string contextName }
            ? contextName
            : null;
        var prefix = string.IsNullOrEmpty(source) || IsAppLevel(source) ? "" : $"{source}: ";
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("SourcePrefix", prefix));
    }

    private static bool IsAppLevel(string source) =>
        source.StartsWith(RootNamespace, StringComparison.Ordinal) && source.IndexOf('.', RootNamespace.Length) < 0;
}
