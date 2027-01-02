using BenefitWatch.Cli;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using BenefitWatch.Infrastructure;

namespace BenefitWatch.Storage;

/// <summary>The contents of device.json.</summary>
internal sealed record DeviceRecord(string VerifiedDeviceCookie);

/// <summary>
/// The "verified device" cookie, saved as device.json. It lets the app skip the SMS/email code,
/// so treat the file like a password: anything that can run as you can read it.
/// </summary>
internal sealed class DeviceStore(string path, ILogger<DeviceStore>? logger = null)
{
    private readonly ILogger<DeviceStore> _logger = logger ?? NullLogger<DeviceStore>.Instance;

    public string? Load()
    {
        if (!File.Exists(path))
        {
            _logger.LogTrace("There is no device.json.");
            return null;
        }

        try
        {
            _logger.LogTrace("Reading device.json.");
            var record = JsonSerializer.Deserialize<DeviceRecord>(File.ReadAllText(path), JsonOptions.Pretty);
            return string.IsNullOrWhiteSpace(record?.VerifiedDeviceCookie) ? null : record.VerifiedDeviceCookie;
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "device.json could not be read, so this device will be verified again.");
            Ui.Warn("device.json could not be read, so this device will be verified again.");
            return null;
        }
    }

    public void Save(string cookie)
    {
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(new DeviceRecord(cookie), JsonOptions.Pretty));
        _logger.LogTrace("Wrote device.json.");
    }

    public void Clear()
    {
        if (File.Exists(path))
        {
            File.Delete(path);
            _logger.LogTrace("Deleted device.json.");
        }
    }
}