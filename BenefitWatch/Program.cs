using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Extensions.Logging;
using BenefitWatch.Cli;
using BenefitWatch.Infrastructure;

namespace BenefitWatch;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var options = Options.Parse(args, out var error);

        // Box-drawing characters and the spinner need UTF-8 output.
        Exception? encodingFailure = null;
        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
        {
            // No real console attached; nothing to configure. Logged once there is a logger.
            encodingFailure = ex;
        }

        Theme.Init(options.Plain);

        if (error is null && options.Help)
        {
            Console.Out.WriteLine(Options.HelpText);
            return ExitCodes.Ok;
        }

        if (options.LogLevel is { } logLevel)
        {
            LoggingConfiguration.Apply(logLevel);
        }

        using var serilog = CreateSerilogLogger();
        using var loggerFactory = new SerilogLoggerFactory(serilog);
        var logger = loggerFactory.CreateLogger(typeof(Program).FullName!);
        logger.LogInformation("Starting BenefitWatch {Version}.", AppInfo.Version);
        if (encodingFailure is not null)
        {
            logger.LogDebug(encodingFailure, "The console could not be switched to UTF-8.");
        }

        if (error is not null)
        {
            logger.LogError("The command line was not understood: {Problem}", error);
            Ui.Error(error);
            Console.Error.WriteLine(Options.HelpText);
            return ExitCodes.Usage;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            logger.LogCritical(e.ExceptionObject as Exception, "Unhandled exception.");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            logger.LogError(e.Exception, "Unobserved task exception.");
            e.SetObserved();
        };

        int exitCode;
        try
        {
            exitCode = await RunAsync(options, loggerFactory, logger).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "BenefitWatch crashed.");
            Ui.Error($"BenefitWatch crashed: {ex.Message}");
            exitCode = ExitCodes.Error;
        }

        // Wait for a key so a double-clicked window doesn't vanish. That only happens on Windows, so by
        // default we pause only there, and only in a live terminal (not when output is redirected, e.g.
        // `--json > file`); --pause / --no-pause override that.
        if (ShouldPause(options, OperatingSystem.IsWindows(), Console.IsOutputRedirected, Console.IsInputRedirected))
        {
            logger.LogTrace("Waiting for a key press before exiting.");
            Console.Error.WriteLine();
            Theme.Err.Write(new Seg("Press any key to exit."));
            try
            {
                Console.ReadKey(intercept: true);
            }
            catch (InvalidOperationException ex)
            {
                logger.LogDebug(ex, "There is no console to read a key press from.");
            }
        }

        return exitCode;
    }

    /// <summary>A run isn't worth failing over its log, so without a log file the app carries on.</summary>
    private static Logger CreateSerilogLogger()
    {
        // Serilog keeps its own failures (a full disk, say) to itself. Say so, once.
        var reported = 0;
        SelfLog.Enable(message =>
        {
            if (Interlocked.Exchange(ref reported, 1) == 0)
            {
                Ui.Warn($"Logging problem: {message}");
            }
        });

        try
        {
            return LoggingConfiguration.CreateLogger(AppPaths.Files.LogDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TypeInitializationException)
        {
            Ui.Warn($"No log file will be written: {ex.Message}");
            return new LoggerConfiguration().CreateLogger();
        }
    }

    private static async Task<int> RunAsync(Options options, ILoggerFactory loggerFactory, Microsoft.Extensions.Logging.ILogger logger)
    {
        var stopwatch = Stopwatch.StartNew();

        Ui.Progress = ChooseProgressMode(Theme.Err.Unicode);
        logger.LogTrace("Progress is shown as {ProgressMode}.", Ui.Progress);

        using var cancellationSource = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            if (cancellationSource.IsCancellationRequested)
            {
                logger.LogWarning("Cancel was requested again, so the program is being ended.");
                return; // second Ctrl+C: let the process end
            }

            logger.LogInformation("Cancel was requested.");
            e.Cancel = true;
            cancellationSource.Cancel();
            Ui.Warn("Cancelling... (press Ctrl+C again to force quit)");
        };

        var exitCode = await new App(options, loggerFactory).RunAsync(cancellationSource.Token).ConfigureAwait(false);
        logger.LogInformation("Finished with exit code {ExitCode} in {ElapsedMilliseconds} ms.", exitCode, stopwatch.ElapsedMilliseconds);

        return exitCode;
    }

    /// <summary>
    /// Whether to wait for a key press before exiting. Without --pause or --no-pause that is on Windows
    /// only, and only when output is not redirected. It never waits when input is redirected, because
    /// no one could press a key.
    /// </summary>
    internal static bool ShouldPause(Options options, bool isWindows, bool outputRedirected, bool inputRedirected) =>
        (options.Pause ?? (isWindows && !outputRedirected)) && !inputRedirected;

    /// <summary>The spinner redraws one line, which only works on a live terminal.</summary>
    internal static ProgressMode ChooseProgressMode(bool unicodeTerminal) =>
        unicodeTerminal ? ProgressMode.Spinner : ProgressMode.Lines;
}
