using BenefitWatch.Cli;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using BenefitWatch.Domain;
using BenefitWatch.Infrastructure;

namespace BenefitWatch.Storage;

/// <summary>The last result we saw, used to detect changes. Plain JSON (it holds payment amounts and appointments).</summary>
internal sealed class SnapshotStore(string path, ILogger<SnapshotStore>? logger = null)
{
    private readonly ILogger<SnapshotStore> _logger = logger ?? NullLogger<SnapshotStore>.Instance;

    public Snapshot? Load()
    {
        if (!File.Exists(path))
        {
            _logger.LogTrace("There is no saved snapshot.");
            return null;
        }

        try
        {
            _logger.LogTrace("Reading the saved snapshot.");
            return JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path), JsonOptions.Pretty);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "The saved snapshot could not be read, so this run starts a new baseline.");
            Ui.Warn("The saved snapshot could not be read, so this run starts a new baseline and will not report any changes.");
            return null;
        }
    }

    public void Save(Snapshot snapshot)
    {
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(snapshot, JsonOptions.Pretty));
        _logger.LogTrace("Wrote the saved snapshot.");
    }

    public void Delete()
    {
        if (File.Exists(path))
        {
            File.Delete(path);
            _logger.LogTrace("Deleted the saved snapshot.");
        }
    }
}