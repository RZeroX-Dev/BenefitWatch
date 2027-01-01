using Serilog.Events;

namespace BenefitWatch.Cli;

internal sealed class Options
{
    public bool Setup { get; private set; }
    public bool Reset { get; private set; }
    public bool Json { get; private set; }
    public bool Verbose { get; private set; }
    public bool Plain { get; private set; }
    public bool Help { get; private set; }

    private LogEventLevel? _requestedLogLevel;

    /// <summary>How much is written to the log file: --log-level if given, else Debug with --verbose, else Information.</summary>
    public LogEventLevel LogLevel => _requestedLogLevel ?? (Verbose ? LogEventLevel.Debug : LogEventLevel.Information);

    private const string LogLevelNames = "trace, debug, information, warning, error or fatal";

    /// <summary>null = decide automatically (on Windows, pause at the end unless output is redirected; never on other systems).</summary>
    public bool? Pause { get; private set; }

    public const string HelpText = """
        BenefitWatch - check MyMSD benefits, payments and appointments

        Usage: BenefitWatch [options]

          --setup           Enter or change your details, then verify this device
          --reset           Forget the verified device and the saved snapshot (settings are kept)
          --json            Print the result as JSON on stdout (diagnostics stay on stderr)
          --verbose         Also print raw server responses (contains personal data) and log
                            at debug level
          --log-level LEVEL How much to write to the log file: trace, debug, information
                            (default), warning, error or fatal
          --plain           No colour, boxes or spinner (also automatic when output is redirected
                            or TERM=dumb; NO_COLOR turns off colour only)
          --pause           Always wait for a key press before exiting
          --no-pause        Never wait for a key press (on Windows it waits by default, unless output is redirected)
          -h, --help        Show this help

        Exit codes: 0 ok, 2 not set up, 3 device needs verifying, 4 service/network problem,
                    5 login or code rejected, 64 bad arguments, 130 cancelled.
        """;

    public static Options Parse(string[] args, out string? error)
    {
        var parsed = new Options();
        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            switch (arg.ToLowerInvariant())
            {
                case "--setup": parsed.Setup = true; break;
                case "--reset": parsed.Reset = true; break;
                case "--json": parsed.Json = true; break;
                case "--verbose": parsed.Verbose = true; break;
                case "--plain": parsed.Plain = true; break;
                case "--pause": parsed.Pause = true; break;
                case "--no-pause": parsed.Pause = false; break;
                case "--log-level":
                    if (++index >= args.Length)
                    {
                        error = $"--log-level needs a level: {LogLevelNames}.";
                        return parsed;
                    }

                    parsed._requestedLogLevel = ParseLogLevel(args[index]);
                    if (parsed._requestedLogLevel is null)
                    {
                        error = $"Unknown log level: {args[index]}. Use {LogLevelNames}.";
                        return parsed;
                    }

                    break;
                case "-h":
                case "-?":
                case "--help":
                    parsed.Help = true;
                    break;
                default:
                    error = $"Unknown option: {arg}";
                    return parsed;
            }
        }

        error = null;
        return parsed;
    }

    /// <summary>Serilog calls the lowest level Verbose; on the command line it is "trace", as in Microsoft's logging.</summary>
    private static LogEventLevel? ParseLogLevel(string name) => name.ToLowerInvariant() switch
    {
        "trace" => LogEventLevel.Verbose,
        "debug" => LogEventLevel.Debug,
        "information" => LogEventLevel.Information,
        "warning" => LogEventLevel.Warning,
        "error" => LogEventLevel.Error,
        "fatal" => LogEventLevel.Fatal,
        _ => null,
    };
}