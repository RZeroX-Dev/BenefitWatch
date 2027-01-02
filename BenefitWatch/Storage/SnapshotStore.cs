using BenefitWatch.Cli;
using System.Text.Json;
using Serilog;
using BenefitWatch.Domain;
using BenefitWatch.Infrastructure;

namespace BenefitWatch.Storage;

/// <summary>The last result we saw, used to detect changes. Plain JSON (it holds payment amounts and appointments).</summary>
internal sealed class SnapshotStore(string path)
{
    public Snapshot? Load()
    {
        if (!File.Exists(path))
        {
            Log.Verbose("There is no saved snapshot.");
            return null;
        }

        try
        {
            Log.Verbose("Reading the saved snapshot.");
            return JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path), JsonOptions.Pretty);
        }
        catch (JsonException ex)
        {
            Log.Warning(ex, "The saved snapshot could not be read, so this run starts a new baseline.");
            Ui.Warn("The saved snapshot could not be read, so this run starts a new baseline and will not report any changes.");
            return null;
        }
    }

    public void Save(Snapshot snapshot) =>
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(snapshot, JsonOptions.Pretty));

    public void Delete()
    {
        if (File.Exists(path))
        {
            File.Delete(path);
            Log.Verbose("Deleted the saved snapshot.");
        }
    }
}