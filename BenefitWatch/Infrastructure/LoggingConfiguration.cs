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
            .WriteTo.File(
                Path.Combine(directory, "benefitwatch-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                fileSizeLimitBytes: maxFileSizeBytes,
                rollOnFileSizeLimit: true,
                shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourcePrefix:l}{Message:lj}{NewLine}{Exception}")
            .CreateLogger();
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
