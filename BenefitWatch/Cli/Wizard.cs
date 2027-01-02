using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using BenefitWatch.Domain;
using BenefitWatch.Storage;

namespace BenefitWatch.Cli;

/// <summary>First-run / `--setup` questions.</summary>
internal static class Wizard
{
    public static Settings Run(Settings settings, ILogger? logger = null)
    {
        logger ??= NullLogger.Instance;

        var theme = Theme.Err;
        Console.Error.WriteLine();
        theme.Panel(
            "BenefitWatch setup",
            ConsoleColor.Cyan,
            [
                [new Seg("Your details are saved in your user profile on this computer.")],
                [new Seg("They are not encrypted, so anything running as you can read them.")],
            ]);
        Console.Error.WriteLine();

        settings.ClientNumber = Required("Client number", settings.ClientNumber);

        while (true)
        {
            settings.DateOfBirth = Required("Date of birth (day/month/year, e.g. 20/03/1997)", settings.DateOfBirth);
            if (BirthDate.TryNormalize(settings.DateOfBirth, out _))
            {
                break;
            }

            logger.LogDebug("The date of birth entered is not a valid date, so it is asked for again.");
            Ui.Warn("That isn't a valid date. Please use day/month/year, for example 20/03/1997.");
            settings.DateOfBirth = "";
        }

        settings.RememberPin = Ui.Confirm(
            "Save your PIN on this computer? Saving means you won't be asked for it each run, but not saving is safer",
            settings.RememberPin);
        logger.LogDebug("Remember PIN: {RememberPin}.", settings.RememberPin);

        if (settings.RememberPin)
        {
            var pinLabel = settings.Pin.Length > 0 ? "PIN (press Enter to keep the current one)" : "PIN";
            while (true)
            {
                var pin = Ui.ReadSecret(pinLabel);
                if (pin.Length > 0)
                {
                    settings.Pin = pin;
                    break;
                }

                if (settings.Pin.Length > 0)
                {
                    logger.LogTrace("Nothing was entered, so the saved PIN is kept.");
                    break;
                }
            }
        }
        else
        {
            settings.Pin = "";
        }

        Console.Error.WriteLine();
        return settings;
    }

    private static string Required(string label, string current)
    {
        while (true)
        {
            var value = Ui.Prompt(label, current.Length > 0 ? current : null);
            if (value.Length > 0)
            {
                return value;
            }
        }
    }
}