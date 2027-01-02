using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Serilog;
using BenefitWatch.Cli;
using BenefitWatch.Domain;
using BenefitWatch.Infrastructure;
using BenefitWatch.Services;
using BenefitWatch.Storage;

namespace BenefitWatch;

/// <param name="options">The command-line options.</param>
/// <param name="loggerFactory">Used to make the logger for each <see cref="MyMsdClient"/>.</param>
/// <param name="files">Where the settings, device and snapshot files are. Normally null (the real data folder); tests pass a temporary one.</param>
/// <param name="clientFactory">
/// Makes the client for one login session, given the saved device cookie. Normally null (a real
/// client); tests pass one that talks to a fake server.
/// </param>
internal sealed class App(
    Options options,
    ILoggerFactory loggerFactory,
    AppFiles? files = null,
    Func<string?, MyMsdClient>? clientFactory = null)
{
    private const int MaxCodeAttempts = 3;
    private const int MaxResends = 2;

    private readonly AppFiles _files = files ?? AppFiles.Default;

    private readonly Func<string?, MyMsdClient> _createClient =
        clientFactory ?? (cookie => new MyMsdClient(cookie, loggerFactory.CreateLogger<MyMsdClient>()));

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await RunCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Log.Information("Run cancelled by the user.");
            Ui.Warn("Cancelled.");
            return ExitCodes.Cancelled;
        }
        catch (UserCancelledException ex)
        {
            Log.Information("Run cancelled: {Reason}", ex.Message);

            Ui.Warn(ex.Message);
            return ExitCodes.Cancelled;
        }
        catch (ConfigException ex)
        {
            Log.Error(ex, "Configuration problem.");
            Ui.Error(ex.Message);
            return ExitCodes.Config;
        }
        catch (MyMsdAuthException ex)
        {
            Log.Error(ex, "MyMSD authentication failed.");
            Ui.Error(ex.Message);
            return ExitCodes.AuthFailed;
        }
        catch (DeviceNotVerifiedException ex)
        {
            Log.Error(ex, "Device verification is required.");
            Ui.Error(ex.Message);
            return ExitCodes.VerificationRequired;
        }
        catch (MyMsdException ex)
        {
            Log.Error(ex, "MyMSD operation failed.");
            Ui.Error(ex.Message);
            return ExitCodes.ServiceError;
        }
        catch (OperationCanceledException ex)
        {
            Log.Error(ex, "The request to MyMSD timed out.");
            Ui.Error("The request to MyMSD timed out. Try again in a moment.");
            return ExitCodes.ServiceError;
        }
        catch (HttpRequestException ex)
        {
            Log.Error(ex, "Network request failed.");
            Ui.Error($"Network problem: {ex.Message}");
            return ExitCodes.ServiceError;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error(ex, "File operation failed.");
            Ui.Error($"File problem: {ex.Message}");
            return ExitCodes.Config;
        }
        catch (Exception ex)
        {
            Ui.Error($"Unexpected error: {ex.Message}");
            Log.Fatal(ex, "Unexpected application error.");
            Ui.Status($"Details were written to {_files.LogDir}");

            return ExitCodes.Error;
        }
    }

    private async Task<int> RunCoreAsync(CancellationToken cancellationToken)
    {
        var settingsStore = new SettingsStore(_files.Settings);
        var deviceStore = new DeviceStore(_files.Device);
        var snapshotStore = new SnapshotStore(_files.LastSnapshot);

        if (options.Reset)
        {
            deviceStore.Clear();
            snapshotStore.Delete();
            Log.Information("Reset: cleared the saved device and snapshot.");
            Ui.Success("Forgot the verified device and the saved snapshot. Your settings were kept.");
            return ExitCodes.Ok;
        }

        var settings = settingsStore.Load();
        LoggingConfiguration.Apply(options.LogLevel ?? settings?.LogLevel ?? LogVerbosity.Information);
        Log.Debug("Running on {OperatingSystem:l} with {Runtime:l}.", RuntimeInformation.OSDescription, RuntimeInformation.FrameworkDescription);
        Log.Debug("Log level {LogLevel}. Setup: {Setup}, JSON: {Json}, plain: {Plain}.", LoggingConfiguration.LevelSwitch.MinimumLevel, options.Setup, options.Json, options.Plain);
        Log.Verbose("Data folder: {Folder:l}", Path.GetDirectoryName(_files.Settings));
        if (settings is null)
        {
            Log.Debug("No settings were found.");
        }
        else
        {
            Log.Debug("Loaded settings. Remember PIN: {RememberPin}.", settings.RememberPin);
        }

        if (options.Setup || settings is null || !settings.IsComplete)
        {
            if (!Ui.CanPrompt)
            {
                Log.Error("Setup is needed, but there is no terminal to ask in.");
                Ui.Error("BenefitWatch is not set up yet, or a setting is missing or invalid. Run `BenefitWatch --setup` in a terminal first.");
                return ExitCodes.Config;
            }

            var previousClientNumber = settings?.ClientNumber ?? "";
            Log.Debug("Starting setup.");
            settings = Wizard.Run(settings ?? new Settings());
            settingsStore.Save(settings);
            Log.Information("Saved settings.");
            Ui.Success($"Saved settings to {_files.Settings}");

            if (previousClientNumber.Length > 0 && previousClientNumber != settings.ClientNumber)
            {
                // The saved device and snapshot belong to a different account.
                deviceStore.Clear();
                snapshotStore.Delete();
                Log.Information("Client number changed: cleared the saved device and snapshot.");
            }
        }

        // Settings hold the date of birth as typed (20/03/1997); MyMSD wants 1997-03-20.
        if (!BirthDate.TryNormalize(settings.DateOfBirth, out var dateOfBirth))
        {
            throw new ConfigException(
                "The date of birth in your settings isn't a valid date. Use day/month/year, for example 20/03/1997. Run `BenefitWatch --setup` to change it.");
        }

        // If the PIN isn't saved, ask for it now (before any spinner is running).
        var pin = settings.Pin;
        if (pin.Length == 0)
        {
            if (!Ui.CanPrompt)
            {
                Log.Error("The PIN is not saved, and there is no terminal to ask in.");
                Ui.Error("Your PIN isn't saved and BenefitWatch can't ask for it here. Run BenefitWatch in a terminal, or run `BenefitWatch --setup` to save your PIN.");
                return ExitCodes.Config;
            }

            Log.Verbose("Asking for the PIN.");
            pin = Ui.ReadSecret("PIN");
            if (pin.Length == 0)
            {
                throw new UserCancelledException("No PIN entered.");
            }
        }

        var snapshot = await FetchSnapshotAsync(settings, dateOfBirth, pin, deviceStore, cancellationToken).ConfigureAwait(false);
        Log.Information("Loaded {BenefitCount} benefit(s) and {AppointmentCount} appointment(s).", snapshot.Benefits.Count, snapshot.Appointments.Count);

        var previousSnapshot = snapshotStore.Load();
        var changes = ChangeDetector.Diff(previousSnapshot, snapshot);
        if (previousSnapshot is null)
        {
            Log.Information("No earlier snapshot, so this run is the baseline.");
        }
        else
        {
            Log.Verbose("Compared with the snapshot taken at {TakenAt:O}.", previousSnapshot.TakenAt);
            Log.Information("{ChangeCount} change(s) since the last run.", changes.Count);
            foreach (var change in changes)
            {
                // Summary only: the detail text can contain amounts and appointment information.
                Log.Information("Change: {ChangeSummary}", change.Summary);
            }
        }

        Output(snapshot, changes);

        snapshotStore.Save(snapshot);
        Log.Information("Saved the snapshot.");

        return ExitCodes.Ok;
    }

    private void Output(Snapshot snapshot, IReadOnlyList<Change> changes)
    {
        Log.Verbose("Writing the results as {Format:l}.", options.Json ? "JSON" : "a report");
        if (options.Json)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(new { snapshot, changes }, JsonOptions.Pretty));
        }
        else
        {
            ConsoleReport.Print(snapshot, changes);
        }
    }

    /// <summary>
    /// Logs in, verifies the device if needed, and loads everything. If a saved device cookie turns
    /// out to be expired (403), it is discarded and - when a person is at the keyboard - verification
    /// is done once more. Never loops more than once.
    /// </summary>
    private async Task<Snapshot> FetchSnapshotAsync(
        Settings settings, string dateOfBirth, string pin, DeviceStore deviceStore, CancellationToken cancellationToken)
    {
        var deviceCookie = deviceStore.Load();
        if (string.IsNullOrEmpty(deviceCookie))
        {
            Log.Debug("No saved device verification was found.");
        }
        else
        {
            Log.Verbose("A saved device verification was found.");
        }

        while (true)
        {
            var usedSavedCookie = !string.IsNullOrEmpty(deviceCookie);
            using var client = _createClient(deviceCookie);

            var csrfToken = await Ui.WorkAsync("Signing in", async () =>
            {
                await client.LoginAsync(settings.ClientNumber, dateOfBirth, pin, cancellationToken).ConfigureAwait(false);
                return await client.GetCsrfTokenAsync(cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);

            if (usedSavedCookie)
            {
                Log.Information("Using the saved device verification.");
            }

            if (!usedSavedCookie)
            {
                if (!Ui.CanPrompt)
                {
                    throw new DeviceNotVerifiedException();
                }

                if (string.IsNullOrEmpty(csrfToken))
                {
                    throw new MyMsdApiException("Could not read the CSRF token from the session response. The website may have changed.");
                }

                await VerifyDeviceAsync(client, csrfToken, cancellationToken).ConfigureAwait(false);

                var issuedCookie = client.VerifiedDeviceCookie;
                if (!string.IsNullOrEmpty(issuedCookie))
                {
                    deviceStore.Save(issuedCookie);
                    deviceCookie = issuedCookie;
                    Log.Information("Saved the device verification.");
                }
                else
                {
                    Log.Warning("MyMSD did not issue a device cookie.");
                    Ui.Warn("MyMSD did not issue a device cookie, so you will be asked for a code again next time.");
                }
            }

            try
            {
                var snapshot = await Ui.WorkAsync("Loading your details", () => LoadSnapshotAsync(client, cancellationToken)).ConfigureAwait(false);

                // The server may rotate the cookie; keep the newest one.
                var latestCookie = client.VerifiedDeviceCookie;
                if (!string.IsNullOrEmpty(latestCookie) && latestCookie != deviceCookie)
                {
                    Log.Debug("MyMSD changed the device cookie.");
                    deviceStore.Save(latestCookie);
                }

                return snapshot;
            }
            catch (DeviceNotVerifiedException) when (usedSavedCookie && Ui.CanPrompt)
            {
                Log.Warning("The saved device verification has expired.");
                Ui.Warn("The saved device verification has expired. Verifying again.");
                deviceStore.Clear();
                deviceCookie = null;
            }
        }
    }

    private static async Task<Snapshot> LoadSnapshotAsync(MyMsdClient client, CancellationToken cancellationToken)
    {
        var clientDetailsTask = client.GetDataAsync("/rest/client", cancellationToken);
        var appointmentsTask = client.GetDataAsync("/rest/appointments", cancellationToken);
        var benefitsTask = client.GetDataAsync("/rest/benefits/summary", cancellationToken);
        await Task.WhenAll(clientDetailsTask, appointmentsTask, benefitsTask).ConfigureAwait(false);

        return SnapshotParser.Parse(
            await clientDetailsTask.ConfigureAwait(false),
            await appointmentsTask.ConfigureAwait(false),
            await benefitsTask.ConfigureAwait(false),
            DateTimeOffset.UtcNow);
    }

    private static async Task VerifyDeviceAsync(MyMsdClient client, string csrfToken, CancellationToken cancellationToken)
    {
        var verificationToken = await Ui.WorkAsync("Requesting a verification code", () => client.SendDeviceCodeAsync(csrfToken, cancellationToken)).ConfigureAwait(false);
        Log.Information("Requested a verification code.");
        Ui.Info("A verification code has been sent to your registered device.");

        var wrongCodes = 0;
        var resends = 0;
        while (wrongCodes < MaxCodeAttempts)
        {
            var enteredCode = Ui.Prompt("Enter the verification code (r = resend, blank = cancel)");
            if (enteredCode.Length == 0)
            {
                throw new UserCancelledException("Verification cancelled.");
            }

            if (enteredCode.Equals("r", StringComparison.OrdinalIgnoreCase))
            {
                if (resends >= MaxResends)
                {
                    Log.Debug("The limit for new codes was reached.");
                    Ui.Warn($"You have already asked for a new code {MaxResends} times. Enter the latest code or press Enter to cancel.");
                    continue;
                }

                resends++;
                verificationToken = await Ui.WorkAsync("Requesting a new code", () => client.SendDeviceCodeAsync(csrfToken, cancellationToken)).ConfigureAwait(false);
                Log.Information("Requested a verification code.");
                Ui.Info("A new code has been sent.");
                continue;
            }

            var codeAccepted = await Ui.WorkAsync("Checking the code", () => client.VerifyDeviceCodeAsync(csrfToken, verificationToken, enteredCode, cancellationToken)).ConfigureAwait(false);
            if (codeAccepted)
            {
                Log.Information("Device verified.");
                Ui.Success("This device is now verified.");
                return;
            }

            wrongCodes++;
            Log.Warning("The verification code was not accepted.");
            Ui.Warn($"That code was not accepted ({MaxCodeAttempts - wrongCodes} attempt(s) left).");
        }

        throw new MyMsdAuthException("Too many wrong verification codes. Wait a few minutes and try again.");
    }
}
