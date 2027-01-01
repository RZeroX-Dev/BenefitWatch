using System.Diagnostics;
using System.Text;
using Serilog;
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
        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
        {
            // No real console attached; nothing to configure.
        }

        Theme.Init(options.Plain);

        if (error is not null)
        {
            Ui.Error(error);
            Console.Error.WriteLine(Options.HelpText);
            return ExitCodes.Usage;
        }

        if (options.Help)
        {
            Console.Out.WriteLine(Options.HelpText);
            return ExitCodes.Ok;
        }

        Log.Logger = LoggingConfiguration.CreateLogger(AppPaths.Files.LogDir);
        if (options.LogLevel is { } logLevel)
        {
            LoggingConfiguration.Apply(logLevel);
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };

        int exitCode;
        try
        {
            exitCode = await RunAsync(options).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "BenefitWatch crashed.");
            Ui.Error($"BenefitWatch crashed: {ex.Message}");
            exitCode = ExitCodes.Error;
        }
        finally
        {
            Log.CloseAndFlush();
        }

        // Wait for a key so a double-clicked window doesn't vanish. That only happens on Windows, so by
        // default we pause only there, and only in a live terminal (not when output is redirected, e.g.
        // `--json > file`); --pause / --no-pause override that.
        if (ShouldPause(options, OperatingSystem.IsWindows(), Console.IsOutputRedirected, Console.IsInputRedirected))
        {
            Console.Error.WriteLine();
            Theme.Err.Write(new Seg("Press any key to exit."));
            Console.ReadKey(intercept: true);
        }

        return exitCode;
    }

    private static async Task<int> RunAsync(Options options)
    {
        using var loggerFactory = new SerilogLoggerFactory(Log.Logger);
        Log.Information("Starting BenefitWatch {Version}.", AppInfo.Version);

        var stopwatch = Stopwatch.StartNew();

        Ui.Progress = ChooseProgressMode(Theme.Err.Unicode);

        using var cancellationSource = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            if (cancellationSource.IsCancellationRequested)
            {
                return; // second Ctrl+C: let the process end
            }

            e.Cancel = true;
            cancellationSource.Cancel();
            Ui.Warn("Cancelling... (press Ctrl+C again to force quit)");
        };

        var exitCode = await new App(options, loggerFactory).RunAsync(cancellationSource.Token).ConfigureAwait(false);
        Log.Information("Finished with exit code {ExitCode} in {ElapsedMilliseconds} ms.", exitCode, stopwatch.ElapsedMilliseconds);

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
