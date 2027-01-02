using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using BenefitWatch.Infrastructure;

namespace BenefitWatch.Storage;

/// <summary>
/// settings.json, stored as plain, hand-editable JSON in your user profile. It is NOT encrypted:
/// anything that can run as you can read it. If that matters, turn off "remember PIN" so the PIN
/// is never written to disk.
/// </summary>
internal sealed class SettingsStore(string path, ILogger<SettingsStore>? logger = null)
{
    private readonly ILogger<SettingsStore> _logger = logger ?? NullLogger<SettingsStore>.Instance;

    public Settings? Load()
    {
        if (!File.Exists(path))
        {
            _logger.LogTrace("There is no settings.json.");
            return null;
        }

        Settings settings;
        try
        {
            // Only reaches the file if the level was set by --log-level: the saved level is inside this file.
            _logger.LogTrace("Reading settings.json.");
            settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), JsonOptions.Pretty) ?? new Settings();
        }
        catch (JsonException ex)
        {
            throw new ConfigException($"settings.json could not be read ({ex.Message}). Fix it, or run `BenefitWatch --setup` to enter your details again.", ex);
        }

        if (settings.LogLevel == LogLevel.None)
        {
            throw new ConfigException("settings.json has logLevel \"None\", which can't be chosen. Use Trace, Debug, Information, Warning, Error or Critical.");
        }

        // A hand-edited file may contain explicit nulls.
        settings.ClientNumber ??= "";
        settings.DateOfBirth ??= "";
        settings.Pin ??= "";

        if (!settings.RememberPin)
        {
            if (settings.Pin.Length > 0)
            {
                _logger.LogDebug("settings.json has a PIN but rememberPin is false, so the PIN is ignored.");
            }

            settings.Pin = "";
        }

        return settings;
    }

    public void Save(Settings settings)
    {
        var toWrite = new Settings
        {
            ClientNumber = settings.ClientNumber,
            DateOfBirth = settings.DateOfBirth,
            Pin = settings.RememberPin ? settings.Pin : "",
            RememberPin = settings.RememberPin,
            LogLevel = settings.LogLevel,
        };

        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(toWrite, JsonOptions.Pretty));
        _logger.LogTrace("Wrote settings.json.");
    }
}