using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using BenefitWatch.Cli;
using BenefitWatch.Domain;
using BenefitWatch.Infrastructure;
using BenefitWatch.Services;
using BenefitWatch.Storage;

namespace BenefitWatch;

/// <param name="options">The command-line options.</param>
/// <param name="loggerFactory">Makes the loggers for the app and for the parts it uses.</param>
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
    private readonly ILoggerFactory _loggerFactory = loggerFactory;
    private readonly ILogger<App> _logger = loggerFactory.CreateLogger<App>();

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
            _logger.LogInformation("Run cancelled by the user.");
            Ui.Warn("Cancelled.");
            return ExitCodes.Cancelled;
        }
        catch (UserCancelledException ex)
        {
            _logger.LogInformation("Run cancelled: {Reason}", ex.Message);

            Ui.Warn(ex.Message);
            return ExitCodes.Cancelled;
        }
        catch (ConfigException ex)
        {
            _logger.LogError(ex, "Configuration problem.");
            Ui.Error(ex.Message);
            return ExitCodes.Config;
        }
        catch (MyMsdAuthException ex)
        {
            _logger.LogError(ex, "MyMSD authentication failed.");
            Ui.Error(ex.Message);
            return ExitCodes.AuthFailed;
        }
        catch (DeviceNotVerifiedException ex)
        {
            _logger.LogError(ex, "Device verification is required.");
            Ui.Error(ex.Message);
            return ExitCodes.VerificationRequired;
        }
        catch (MyMsdException ex)
        {
            _logger.LogError(ex, "MyMSD operation failed.");
            Ui.Error(ex.Message);
            return ExitCodes.ServiceError;
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogError(ex, "The request to MyMSD timed out.");
            Ui.Error("The request to MyMSD timed out. Try again in a moment.");
            return ExitCodes.ServiceError;
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Network request failed.");
            Ui.Error($"Network problem: {ex.Message}");
            return ExitCodes.ServiceError;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "File operation failed.");
            Ui.Error($"File problem: {ex.Message}");
            return ExitCodes.Config;
        }
        catch (Exception ex)
        {
            Ui.Error($"Unexpected error: {ex.Message}");
            _logger.LogCritical(ex, "Unexpected application error.");
            Ui.Status($"Details were written to {_files.LogDir}");

            return ExitCodes.Error;
        }
    }

    private async Task<int> RunCoreAsync(CancellationToken cancellationToken)
    {
        var settingsStore = new SettingsStore(_files.Settings, _loggerFactory.CreateLogger<SettingsStore>());
        var deviceStore = new DeviceStore(_files.Device, _loggerFactory.CreateLogger<DeviceStore>());
        var snapshotStore = new SnapshotStore(_files.LastSnapshot, _loggerFactory.CreateLogger<SnapshotStore>());

        // Settings are read first because they can hold the log level.
        Settings? settings;
        try
        {
            settings = settingsStore.Load();
        }
        catch (ConfigException ex) when (options.Reset)
        {
            // --reset keeps the settings, so it has to work even when they can't be read.
            _logger.LogWarning(ex, "The settings could not be read, so the saved log level is not used.");
            settings = null;
        }

        LoggingConfiguration.Apply(options.LogLevel ?? settings?.LogLevel ?? LogLevel.Information);
        LogStartingState(settings);

        if (options.Reset)
        {
            deviceStore.Clear();
            snapshotStore.Delete();
            _logger.LogInformation("Reset: cleared the saved device and snapshot.");
            Ui.Success("Forgot the verified device and the saved snapshot. Your settings were kept.");
            return ExitCodes.Ok;
        }

        if (options.Setup || settings is null || !settings.IsComplete)
        {
            var reason = options.Setup ? "--setup was given" : settings is null ? "there are no settings" : "a setting is missing or invalid";
            _logger.LogDebug("Setup is needed because {Reason}.", reason);

            if (!Ui.CanPrompt)
            {
                _logger.LogError("Setup is needed, but there is no terminal to ask in.");
                Ui.Error("BenefitWatch is not set up yet, or a setting is missing or invalid. Run `BenefitWatch --setup` in a terminal first.");
                return ExitCodes.Config;
            }

            var previousClientNumber = settings?.ClientNumber ?? "";
            _logger.LogDebug("Starting setup.");
            settings = Wizard.Run(settings ?? new Settings(), _loggerFactory.CreateLogger(typeof(Wizard).FullName!));
            settingsStore.Save(settings);
            _logger.LogInformation("Saved settings.");
            Ui.Success($"Saved settings to {_files.Settings}");

            if (previousClientNumber.Length > 0 && previousClientNumber != settings.ClientNumber)
            {
                // The saved device and snapshot belong to a different account.
                deviceStore.Clear();
                snapshotStore.Delete();
                _logger.LogInformation("Client number changed: cleared the saved device and snapshot.");
            }
        }

        else
        {
            _logger.LogTrace("The settings are complete, so setup is skipped.");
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
                _logger.LogError("The PIN is not saved, and there is no terminal to ask in.");
                Ui.Error("Your PIN isn't saved and BenefitWatch can't ask for it here. Run BenefitWatch in a terminal, or run `BenefitWatch --setup` to save your PIN.");
                return ExitCodes.Config;
            }

            _logger.LogTrace("Asking for the PIN.");
            pin = Ui.ReadSecret("PIN");
            if (pin.Length == 0)
            {
                throw new UserCancelledException("No PIN entered.");
            }
        }
        else
        {
            _logger.LogTrace("Using the saved PIN.");
        }

        var snapshot = await FetchSnapshotAsync(settings, dateOfBirth, pin, deviceStore, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Loaded {BenefitCount} benefit(s) and {AppointmentCount} appointment(s).", snapshot.Benefits.Count, snapshot.Appointments.Count);

        var previousSnapshot = snapshotStore.Load();
        var changes = ChangeDetector.Diff(previousSnapshot, snapshot, _loggerFactory.CreateLogger(typeof(ChangeDetector).FullName!));
        if (previousSnapshot is null)
        {
            _logger.LogInformation("No earlier snapshot, so this run is the baseline.");
        }
        else
        {
            _logger.LogTrace("Compared with the snapshot taken at {TakenAt:O}.", previousSnapshot.TakenAt);
            _logger.LogInformation("{ChangeCount} change(s) since the last run.", changes.Count);
            foreach (var change in changes)
            {
                // Summary only: the detail text can contain amounts and appointment information.
                _logger.LogInformation("Change: {ChangeSummary}", change.Summary);
            }
        }

        Output(snapshot, changes);

        snapshotStore.Save(snapshot);
        _logger.LogInformation("Saved the snapshot.");

        return ExitCodes.Ok;
    }

    /// <summary>What a run starts with, for working out later why it did what it did.</summary>
    private void LogStartingState(Settings? settings)
    {
        var source = options.LogLevel is not null ? "the command line" : settings is not null ? "settings.json" : "the default";
        _logger.LogDebug("Running on {OperatingSystem} with {Runtime}.", RuntimeInformation.OSDescription, RuntimeInformation.FrameworkDescription);
        _logger.LogDebug("The log level comes from {Source}. Setup: {Setup}, reset: {Reset}, JSON: {Json}, plain: {Plain}.", source, options.Setup, options.Reset, options.Json, options.Plain);
        _logger.LogTrace("Data folder: {Folder}", Path.GetDirectoryName(_files.Settings));
        if (settings is null)
        {
            _logger.LogDebug("No settings were loaded.");
        }
        else
        {
            _logger.LogDebug("Loaded settings. Remember PIN: {RememberPin}.", settings.RememberPin);
        }

        if (NzTime.Zone.Equals(TimeZoneInfo.Utc))
        {
            _logger.LogWarning("The New Zealand time zone is not available, so dates are shown in UTC.");
        }

        if (NzTime.Culture.Name.Length == 0)
        {
            _logger.LogWarning("The en-NZ culture is not available, so dates and amounts use a generic format.");
        }
    }

    private void Output(Snapshot snapshot, IReadOnlyList<Change> changes)
    {
        _logger.LogTrace("Writing the results as {Format}.", options.Json ? "JSON" : "a report");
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
            _logger.LogDebug("No saved device verification was found.");
        }
        else
        {
            _logger.LogTrace("A saved device verification was found, so no code is needed unless MyMSD rejects it.");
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
                _logger.LogInformation("Using the saved device verification.");
            }

            if (!usedSavedCookie)
            {
                if (!Ui.CanPrompt)
                {
                    _logger.LogDebug("A verification code is needed, but there is no terminal to ask for it in.");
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
                    _logger.LogInformation("Saved the device verification.");
                }
                else
                {
                    _logger.LogWarning("MyMSD did not issue a device cookie.");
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
                    _logger.LogDebug("MyMSD changed the device cookie.");
                    deviceStore.Save(latestCookie);
                }

                return snapshot;
            }
            catch (DeviceNotVerifiedException) when (usedSavedCookie && Ui.CanPrompt)
            {
                _logger.LogWarning("The saved device verification has expired.");
                Ui.Warn("The saved device verification has expired. Verifying again.");
                deviceStore.Clear();
                deviceCookie = null;
            }
        }
    }

    private async Task<Snapshot> LoadSnapshotAsync(MyMsdClient client, CancellationToken cancellationToken)
    {
        var clientDetailsTask = client.GetDataAsync("/rest/client", cancellationToken);
        var appointmentsTask = client.GetDataAsync("/rest/appointments", cancellationToken);
        var benefitsTask = client.GetDataAsync("/rest/benefits/summary", cancellationToken);
        var requests = Task.WhenAll(clientDetailsTask, appointmentsTask, benefitsTask);
        try
        {
            await requests.ConfigureAwait(false);
        }
        catch when (requests.Exception is { InnerExceptions.Count: > 1 } failures)
        {
            // Only the first failure is thrown on (and logged there), so record the others here.
            foreach (var failure in failures.InnerExceptions.Skip(1))
            {
                _logger.LogDebug(failure, "Another request failed as well.");
            }

            throw;
        }

        return SnapshotParser.Parse(
            await clientDetailsTask.ConfigureAwait(false),
            await appointmentsTask.ConfigureAwait(false),
            await benefitsTask.ConfigureAwait(false),
            DateTimeOffset.UtcNow,
            _loggerFactory.CreateLogger(typeof(SnapshotParser).FullName!));
    }

    private async Task VerifyDeviceAsync(MyMsdClient client, string csrfToken, CancellationToken cancellationToken)
    {
        var verificationToken = await Ui.WorkAsync("Requesting a verification code", () => client.SendDeviceCodeAsync(csrfToken, cancellationToken)).ConfigureAwait(false);
        _logger.LogInformation("Requested a verification code.");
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
                    _logger.LogDebug("The limit for new codes was reached.");
                    Ui.Warn($"You have already asked for a new code {MaxResends} times. Enter the latest code or press Enter to cancel.");
                    continue;
                }

                resends++;
                verificationToken = await Ui.WorkAsync("Requesting a new code", () => client.SendDeviceCodeAsync(csrfToken, cancellationToken)).ConfigureAwait(false);
                _logger.LogInformation("Requested a verification code.");
                Ui.Info("A new code has been sent.");
                continue;
            }

            var codeAccepted = await Ui.WorkAsync("Checking the code", () => client.VerifyDeviceCodeAsync(csrfToken, verificationToken, enteredCode, cancellationToken)).ConfigureAwait(false);
            if (codeAccepted)
            {
                _logger.LogInformation("Device verified.");
                Ui.Success("This device is now verified.");
                return;
            }

            wrongCodes++;
            _logger.LogWarning("The verification code was not accepted.");
            Ui.Warn($"That code was not accepted ({MaxCodeAttempts - wrongCodes} attempt(s) left).");
        }

        throw new MyMsdAuthException("Too many wrong verification codes. Wait a few minutes and try again.");
    }
}
