using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using BenefitWatch.Domain;
using BenefitWatch.Infrastructure;

namespace BenefitWatch.Storage;

internal sealed class Settings
{
    public string ClientNumber { get; set; } = "";

    /// <summary>As you type it, day/month/year (20/03/1997). It is converted to yyyy-MM-dd when logging in.</summary>
    public string DateOfBirth { get; set; } = "";

    /// <summary>The PIN, saved in plain text. Empty when <see cref="RememberPin"/> is false.</summary>
    public string Pin { get; set; } = "";

    /// <summary>
    /// false (the default): nothing is saved and you are asked for the PIN each run.
    /// true: the PIN is saved so you aren't asked for it each run.
    /// </summary>
    public bool RememberPin { get; set; } = false;

    /// <summary>How much is written to the log file. --log-level overrides it for one run.</summary>
    [JsonConverter(typeof(LogLevelConverter))]
    public LogLevel LogLevel { get; set; } = LogLevel.Information;

    [JsonIgnore]
    public bool IsComplete =>
        !string.IsNullOrWhiteSpace(ClientNumber)
        && BirthDate.TryNormalize(DateOfBirth, out _)
        && (!RememberPin || !string.IsNullOrWhiteSpace(Pin));
}

/// <summary>Reads and writes a log level by its name. Numbers are refused.</summary>
internal sealed class LogLevelConverter() : JsonStringEnumConverter<LogLevel>(namingPolicy: null, allowIntegerValues: false);
