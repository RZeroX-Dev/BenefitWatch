# BenefitWatch

A small console tool that signs in to **your own** MyMSD account and shows your benefit payments, appointments and traffic-light status. It tells you what changed since the last time you ran it, and writes a log file so you can see what happened.

> **Unofficial.** This is an independent project. It is not made, endorsed or supported by the Ministry of Social Development or the MyMSD service it connects to, and the icon is original artwork, not an official logo.

## Quick start

```
dotnet run --project BenefitWatch -- --setup
```

Setup asks for your client number, date of birth and whether to save your PIN (the default is No). Your PIN appears as bullets while you type it. Setup then signs in and asks for the verification code that MyMSD sends you. After that, just run `BenefitWatch` to see where things stand.

## What it looks like

Progress shows as a spinner that turns into a tick, and the result is laid out in boxed sections (colours are not shown here):

```
✓ Signing in
✓ Loading your details

╭────────────────────────────────────────────────────────────────╮
│ BenefitWatch  ·  Summary                                       │
│ Checked Tue 24 Nov 2026, 8:51 pm                               │
╰────────────────────────────────────────────────────────────────╯

╭─ What changed ─────────────────────────────────────────────────╮
│ ▲ Example benefit: next payment is now Thu 4 Dec 2026 (was Thu │
│   27 Nov 2026)                                                 │
╰────────────────────────────────────────────────────────────────╯

╭─ Benefits ─────────────────────────────────────────────────────╮
│ Example benefit                                                │
│   Amount        $123.45                                        │
│   Next payment  Thu 4 Dec 2026 · In 10 days                    │
╰────────────────────────────────────────────────────────────────╯

╭─ Appointments ─────────────────────────────────────────────────╮
│ Example topic                                                  │
│   When          Tue 1 Dec 2026, 11:30 am - 12:00 pm · In 7 days│
│   With          N/A                                            │
│   Where         Example Community Link                         │
│   Address       Example Street, Example City                   │
│   ID            123                                            │
╰────────────────────────────────────────────────────────────────╯

● Traffic light  GREEN
```

Anything the service doesn't give is shown as `N/A`.

**Colour.** The program only colours specific parts: the `BenefitWatch` heading, benefit and appointment names and the box borders (cyan), amounts (green), "What changed" markers and a payment or appointment that is **Today** or **Tomorrow** (yellow or green), the traffic light (its own colour) and errors (red). Everything else, including the "Checked ..." line, has no colour set, so it uses your terminal's normal text colour. No text is greyed out. PIN entry shows a bullet per character. It uses only the built-in console colours, so it works in any terminal on Windows, Linux and macOS. When output is redirected, `TERM=dumb`, or you pass `--plain`, it falls back to plain ASCII with no colour or spinner. Setting `NO_COLOR` turns off colour only; the boxes and spinner stay.

## Commands

| Option | What it does |
|---|---|
| `--setup` | Enter or change your details, then verify this device |
| `--reset` | Forget the verified device and the saved snapshot (settings are kept) |
| `--json` | Print `{ snapshot, changes }` as JSON on stdout. Prompts and messages go to stderr |
| `--log-level <level>` | Log level for this run: `Trace`, `Debug`, `Information`, `Warning`, `Error` or `Critical`. Without it `logLevel` in `settings.json` is used. `Trace` and `Debug` include raw server responses, which contain personal data |
| `--plain` | No colour, boxes or spinner (also automatic when output is redirected) |
| `--pause` / `--no-pause` | Force or suppress "Press any key to exit". On Windows it waits at the end by default (so a double-clicked window stays open), unless output is redirected. On Linux and macOS it never waits by default |

Exit codes: `0` ok, `2` not set up or settings unreadable, `3` device needs verifying, `4` network or service problem, `5` login or code rejected, `64` bad arguments, `130` cancelled.

## Change detection and the snapshot

After every successful run the tool saves what it saw (your benefits, appointments and traffic light) to `last-snapshot.json`. That file is the **snapshot**. On the next run the new result is compared with it, and the differences are shown in the **What changed** box. Without a snapshot there would be nothing to compare against.

You are told when:

- a benefit's **next payment date** or **amount** changes (the date moves forward after each payment, so expect that after every pay day),
- a benefit appears or disappears,
- an appointment is **added, moved (date, end time or place) or removed** (appointments that have simply happened are ignored),
- the **traffic-light status** changes.

The first run only records a baseline and reports nothing. `--reset` deletes the snapshot, so the next run is a baseline again. The snapshot is stored only on your computer and is never sent anywhere.

## Logging

The app logs through Microsoft's `ILogger`, with Serilog as the provider writing a daily file in the `logs` folder inside the data folder (see [Where things are stored](#where-things-are-stored)). The files are named `benefitwatch-yyyyMMdd.log`, and each is capped at 10 MB: a busier day continues in `benefitwatch-yyyyMMdd_001.log`, `_002` and so on. The 14 most recent files are kept.

Each line has its time in UTC in ISO 8601 format to the millisecond (the `Z` means UTC), the level, the class that wrote it and the message. The date in a file name is the local date, so a file can hold lines from the previous or next UTC day. Every run starts by logging the version, including any pre-release suffix such as `-rc.1`.

```
2026-11-24T07:51:03.412Z [Information] BenefitWatch.Program: Starting BenefitWatch 1.4.0.
2026-11-24T07:51:04.090Z [Information] BenefitWatch.Services.MyMsdClient: POST /session/login/pin -> 200 in 640 ms
2026-11-24T07:51:04.100Z [Information] BenefitWatch.Services.MyMsdClient: Signed in.
2026-11-24T07:51:04.420Z [Information] BenefitWatch.Services.MyMsdClient: GET /rest/session -> 200 in 310 ms
2026-11-24T07:51:04.425Z [Information] BenefitWatch.App: Using the saved device verification.
2026-11-24T07:51:04.780Z [Information] BenefitWatch.Services.MyMsdClient: GET /rest/client -> 200 in 350 ms
2026-11-24T07:51:04.860Z [Information] BenefitWatch.Services.MyMsdClient: GET /rest/appointments -> 200 in 430 ms
2026-11-24T07:51:04.990Z [Information] BenefitWatch.Services.MyMsdClient: GET /rest/benefits/summary -> 200 in 560 ms
2026-11-24T07:51:05.002Z [Information] BenefitWatch.App: Loaded 1 benefit(s) and 1 appointment(s).
2026-11-24T07:51:05.003Z [Information] BenefitWatch.App: 1 change(s) since the last run.
2026-11-24T07:51:05.003Z [Information] BenefitWatch.App: Change: Next payment date updated
2026-11-24T07:51:05.100Z [Information] BenefitWatch.App: Saved the snapshot.
2026-11-24T07:51:05.120Z [Information] BenefitWatch.Program: Finished with exit code 0 in 2144 ms.
```

### Choosing the level

The default is `Information`. To change it for every run, set `logLevel` in `settings.json`. To change it for one run, use `--log-level`, for example `BenefitWatch --log-level debug`. Capitals don't matter. Each level includes everything more serious than itself. It only changes the log file, not what is shown on screen.

Lines written before `settings.json` has been read, such as the version, use the `--log-level` value, or `Information` without it. To trace the reading of the settings themselves, use `--log-level trace`.

| Level | What it adds |
|---|---|
| `Trace` | The steps behind each decision: requests before they are sent, response sizes, where a benefit's name came from, and files read, written or deleted |
| `Debug` | The system it runs on, where the log level came from, why setup or verification is needed, missing fields, the raw server responses and why a request attempt failed |
| `Information` | The normal record of a run, as above |
| `Warning` | Things that went wrong but were handled: retries, unreadable saved files, a rejected or expired verification, values or lists in a response that could not be read |
| `Error` | Why a run failed, including a bad command line and needing an answer with no terminal to ask in |
| `Critical` | Crashes and unexpected errors |

### What is kept out

- At `Information` and above there are no PINs, dates of birth, client numbers, cookies, verification codes, CSRF tokens, response bodies, or the amounts, names and dates in the report. Errors include their stack trace, and a file error names the path, which can include your user name.
- A `Debug` or `Trace` log holds the raw server responses, so it contains personal details such as your payments and appointments. Only use it when you need it, and do not share the file without checking it. What you send (such as your PIN and verification codes) and cookies are never written, and tokens in a response are replaced with `(hidden)`.
- When adding a log message, do not log PINs, dates of birth, client numbers, cookies, CSRF tokens, or, above `Debug`, raw response bodies.

## Where things are stored

Everything is in one folder in your local (non-roaming) profile, so it does not follow you between PCs:

| System | Folder |
|---|---|
| Windows | `%LOCALAPPDATA%\BenefitWatch` |
| Linux and macOS | `~/.local/share/BenefitWatch` (or `$XDG_DATA_HOME/BenefitWatch` if that is set) |

**Nothing is encrypted.** The files rely on your account's normal file permissions (on Linux and macOS the app also limits them to your user), so anything running as you, including malware, can read them.

| File | Contents |
|---|---|
| `settings.json` | client number, date of birth, PIN (if you chose to save it), options. Plain, hand-editable JSON |
| `device.json` | the "verified device" cookie, as JSON. It lets you skip the code, so treat it like a password |
| `last-snapshot.json` | the last result (amounts, dates, appointments) for change detection |
| `logs` folder | the daily log files described above |

**Your PIN is not saved by default.** `--setup` asks "Save your PIN on this computer?" and the default answer is No, so you'll be asked for it each run. Answer Yes (or set `"rememberPin": true`) if you would rather not type it each time, or if you run BenefitWatch unattended, for example from Task Scheduler or cron, where it can't ask you. With the PIN saved, runs need no typing at all, because the saved device cookie already skips the verification code. The trade-off is that the PIN sits on disk in plain text. The device cookie is saved either way, so if the PIN is not saved, someone with your files could skip the code step but would still need your PIN.

If you ever think the files were exposed, change your PIN on MyMSD, then run `BenefitWatch --reset`.

## Settings

`settings.json` looks like this:

```json
{
  "clientNumber": "121212121",
  "dateOfBirth": "20/03/1997",
  "pin": "1234",
  "rememberPin": true,
  "logLevel": "Information"
}
```

This example is for someone who chose to save their PIN. By default `rememberPin` is `false` and `pin` is empty. A file that doesn't contain `rememberPin` is treated as `false`, so any `pin` in it is ignored.

Type the date of birth as day/month/year, the way you do on the MyMSD login page. It is sent to MyMSD as `1997-03-20`. Dashes, dots, `20 Mar 1997` and `1997-03-20` are also accepted. Slash dates are always read day-first.

## Things to know

- The endpoints are undocumented (they are what the MyMSD website calls) and could change without notice. Check the MyMSD terms of use for automated access, and keep polling gentle. Repeated wrong PINs can lock the account.
- The label for each benefit comes from the first of `benefitName`, `name`, `benefitType`, `type`, `description`, `displayName`, `title` that exists; otherwise it shows "Benefit 1", "Benefit 2". Run once with `--log-level debug`, find the response in the log file and add the right field name to `BenefitLabelKeys` in `SnapshotParser.cs` if needed.
- Appointments use the `endDate` the service provides for the time range, and the location's address is shown on its own row. When no person is named for an appointment, "With" shows `N/A`.
- Dates are always shown in New Zealand time and formatted for en-NZ, whatever the machine's own settings are. On Linux and macOS that relies on the system time zone data (`tzdata`) and the ICU library. Normal desktops and servers have both; a minimal container may need `tzdata` and `libicu` installed, otherwise times fall back to UTC and dates use a generic format.

## Dependencies

The application uses the following NuGet packages:

- **Serilog** for structured logging.
- **Serilog.Extensions.Logging** to integrate Serilog with Microsoft's `ILogger<T>` abstraction.
- **Serilog.Sinks.File** to write daily rolling log files.

The test project uses xUnit v3 (`xunit.v3`) and `Microsoft.NET.Test.Sdk` for unit testing, and `Microsoft.Testing.Extensions.CodeCoverage` for code coverage.

## Build and run

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) on Windows, Linux or macOS. These commands are the same on all three:

```
dotnet build -c Release
dotnet test
dotnet run --project BenefitWatch -c Release -- --setup    # first run: enter your details
dotnet run --project BenefitWatch -c Release
```

Self-contained build (the .NET runtime is included), for the system you want to run it on:

```
dotnet publish BenefitWatch -c Release -r win-x64 --self-contained true -o publish/win-x64        # Windows
dotnet publish BenefitWatch -c Release -r linux-x64 --self-contained true -o publish/linux-x64    # Linux
dotnet publish BenefitWatch -c Release -r osx-arm64 --self-contained true -o publish/osx-arm64    # macOS, Apple silicon
dotnet publish BenefitWatch -c Release -r osx-x64 --self-contained true -o publish/osx-x64        # macOS, Intel
```

Then run `BenefitWatch.exe` (Windows) or `./BenefitWatch` (Linux and macOS) from that folder, keeping the other files beside it.

### Tests

The tests use xUnit v3 on Microsoft Testing Platform. `global.json` only tells `dotnet test` to use that runner; it doesn't pin an SDK version.

```
dotnet test                                                    # run all tests
dotnet test --coverage --coverage-output-format cobertura      # with code coverage
dotnet run --project BenefitWatch.Tests                        # the test project is also a runnable exe
```

## Continuous integration and releases

- `.github/workflows/ci.yml` builds and tests on Windows, Linux and macOS for every push to `master` and every pull request.
- `.github/workflows/release.yml` makes a release when you push a tag that starts with `v`. It builds and tests on Windows, Linux and macOS, publishes BenefitWatch for `win-x64`, `linux-x64`, `osx-arm64` and `osx-x64`, and creates a GitHub release with those downloads. Extract a download into its own folder, as it contains many files. GitHub writes the release notes from the merged pull requests. A tag with a dash in it, like `v1.4.0-rc.1`, is marked as a pre-release.

To make a release, first merge everything you want in it to `master`, then update your local copy and tag it:

```
git switch master
git pull
git tag v1.4.0
git push origin v1.4.0
```

Pulling first matters: a tag points at the commit you are on when you create it. The published programs take their version from the tag, so `v1.4.0` gives `1.4.0`. Also change `<Version>` in `BenefitWatch/BenefitWatch.csproj` to the same number, so builds you make yourself report it too.
