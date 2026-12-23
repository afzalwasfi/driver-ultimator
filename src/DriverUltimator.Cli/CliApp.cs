using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform;
using DriverUltimator.Core.Search;

namespace DriverUltimator.Cli;

/// <summary>Exit codes, documented in --help and README.md.</summary>
internal static class ExitCodes
{
    public const int Ok = 0;
    public const int Error = 1;
    public const int UpdatesAvailable = 2;
}

/// <summary>
/// The dutool commands. Results go to <c>stdout</c>; progress, warnings and errors go to
/// <c>stderr</c>, so <c>--json</c> output can be piped as is. There is deliberately no install
/// command: nothing here touches the installer, the install coordinator or restore points.
/// </summary>
internal static class CliApp
{
    public static string ToolVersion { get; } = ReadVersion();

    /// <param name="args">The command line.</param>
    /// <param name="createServices">Builds the platform services; the flag asks for sample data (--demo). Only called by commands that need it.</param>
    /// <param name="stdout">Where results go.</param>
    /// <param name="stderr">Where progress and errors go.</param>
    /// <param name="ct">Cancelled by Ctrl+C.</param>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> args, Func<bool, PlatformServices> createServices, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var (parsed, error) = CliArguments.Parse(args);
        if (parsed is null || error is not null)
        {
            stderr.WriteLine($"dutool: {error}");
            stderr.WriteLine("Run 'dutool --help' to see the commands.");
            return ExitCodes.Error;
        }

        try
        {
            return parsed.Command switch
            {
                CliCommand.Help => WriteHelp(stdout),
                CliCommand.Version => WriteVersion(stdout),
                CliCommand.Scan => await ScanAsync(parsed, createServices(parsed.Demo), stdout, stderr, ct).ConfigureAwait(false),
                CliCommand.Find => await FindAsync(parsed, createServices(parsed.Demo), stdout, stderr, ct).ConfigureAwait(false),
                CliCommand.Download => await DownloadAsync(parsed, createServices(parsed.Demo), stdout, stderr, ct).ConfigureAwait(false),
                _ => ExitCodes.Error,
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            stderr.WriteLine("Cancelled.");
            return ExitCodes.Error;
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"dutool: {ex.Message}");
            return ExitCodes.Error;
        }
    }

    // ----- scan -----

    private static async Task<int> ScanAsync(CliArguments args, PlatformServices services, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var result = await services.CreateScanEngine().ScanAsync(new ConsoleStatus(stderr), ct).ConfigureAwait(false);
        var groups = ScanGroups.From(result);

        if (args.Json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(JsonMapper.Scan(result, ToolVersion), CliJsonContext.Default.ScanJson));
        }
        else
        {
            WriteScan(result, groups, stdout);
        }

        var failed = result.Sources.Where(s => !s.Succeeded).ToList();
        foreach (var source in failed)
        {
            stderr.WriteLine($"warning: {source.SourceName} could not be checked. {source.Error}");
        }

        if (groups.HasSomethingToInstall)
        {
            return ExitCodes.UpdatesAvailable;
        }

        // Nothing found while a source failed is not "up to date": say so to the script.
        return failed.Count > 0 ? ExitCodes.Error : ExitCodes.Ok;
    }

    private static void WriteScan(ScanResult result, ScanGroups groups, TextWriter stdout)
    {
        var s = result.System;
        stdout.WriteLine($"{(string.IsNullOrWhiteSpace(s.Model) ? s.Manufacturer ?? "Unknown PC" : s.Model)} | {s.OsName} {s.OsVersion} {s.Architecture}");

        WriteDeviceGroup(stdout, "Missing drivers", groups.Missing);
        WriteDeviceGroup(stdout, "Updates available", groups.Updates);

        stdout.WriteLine();
        stdout.WriteLine($"Firmware and system updates ({groups.Firmware.Count})");
        WriteTable(stdout, ["Update", "Kind", "Offered", "Source"],
            [.. groups.Firmware.Select(o => new[] { o.Title, o.IsFirmware ? "firmware" : "system update", o.Version, o.SourceName })]);

        WriteDeviceGroup(stdout, "Up to date", groups.UpToDate);

        var ok = result.Sources.Count(x => x.Succeeded);
        stdout.WriteLine();
        stdout.WriteLine($"Checked {ok} of {result.Sources.Count} sources: {string.Join(", ", result.Sources.Select(x => x.Succeeded ? x.SourceName : x.SourceName + " (failed)"))}");
        stdout.WriteLine("dutool never installs. Use the Driver Ultimator app to install what it found.");
    }

    private static void WriteDeviceGroup(TextWriter stdout, string title, IReadOnlyList<DeviceReport> rows)
    {
        stdout.WriteLine();
        stdout.WriteLine($"{title} ({rows.Count})");
        WriteTable(stdout, ["Device", "Installed", "Offered", "Source"],
            [.. rows.Select(r => new[]
            {
                r.Device.Name,
                r.Device.DriverVersion ?? "none",
                r.BestOffer?.Version ?? (r.Status == DriverStatus.MissingNoFix ? "no official driver found" : "-"),
                r.BestOffer?.SourceName ?? "-",
            })]);
    }

    // ----- find -----

    private static async Task<int> FindAsync(CliArguments args, PlatformServices services, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        if (!TryGetFinder(services, args.Query, stderr, out var finder, out var query))
        {
            return ExitCodes.Error;
        }

        var result = await finder.SearchAsync(query, new ConsoleStatus(stderr), ct).ConfigureAwait(false);
        if (args.Json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(JsonMapper.Find(result, ToolVersion), CliJsonContext.Default.FindJson));
        }
        else
        {
            WriteFind(result, stdout);
        }

        foreach (var source in result.Sources.Where(s => !s.Succeeded))
        {
            stderr.WriteLine($"warning: {source.SourceName} could not be searched. {source.Error}");
        }

        var nothing = result.Models.Count == 0 && result.Drivers.Count == 0;
        return nothing && result.Sources.Count > 0 && result.Sources.All(s => !s.Succeeded) ? ExitCodes.Error : ExitCodes.Ok;
    }

    private static void WriteFind(FinderResult result, TextWriter stdout)
    {
        if (result.Models.Count == 0 && result.Drivers.Count == 0)
        {
            stdout.WriteLine($"Nothing matches '{result.Query}'. Try fewer words, the model key or a hardware ID.");
            return;
        }

        if (result.Models.Count > 0)
        {
            stdout.WriteLine($"Models ({result.Models.Count})");
            WriteTable(stdout, ["Model", "Vendor", "Key", "Also sold as"],
                [.. result.Models.Select(m => new[] { m.Name, m.Vendor, m.Key, m.Aliases.Count == 0 ? "-" : string.Join("; ", m.Aliases) })]);
            stdout.WriteLine($"Save a model's drivers with: dutool download <key> --to <folder>");
        }

        if (result.Drivers.Count > 0)
        {
            if (result.Models.Count > 0)
            {
                stdout.WriteLine();
            }

            stdout.WriteLine($"Drivers ({result.Drivers.Count})");
            WriteTable(stdout, ["Driver", "Version", "Released", "Category", "Source"],
                [.. result.Drivers.Select(d => new[] { d.Title, d.Version, Date(d.ReleaseDate), d.Category, d.SourceName })]);
        }
    }

    // ----- download -----

    private static async Task<int> DownloadAsync(CliArguments args, PlatformServices services, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        if (!TryGetFinder(services, args.Query, stderr, out var finder, out var query))
        {
            return ExitCodes.Error;
        }

        var status = new ConsoleStatus(stderr);
        var found = await finder.SearchAsync(query, status, ct).ConfigureAwait(false);

        var models = found.Models
            .GroupBy(m => (m.CatalogId.ToUpperInvariant(), m.Key.ToUpperInvariant()))
            .Select(g => g.First())
            .ToList();

        List<DriverOffer> offers;
        if (models.Count > 1)
        {
            stderr.WriteLine($"dutool: '{query}' matches {models.Count} models. Use a longer name or the model key:");
            foreach (var m in models)
            {
                stderr.WriteLine($"  {m.Key,-8} {m.Name} ({m.Vendor})");
            }

            return ExitCodes.Error;
        }
        else if (models.Count == 1)
        {
            var picked = await ModelOffersAsync(finder, models[0], services, status, stdout, stderr, ct).ConfigureAwait(false);
            if (picked is null)
            {
                return ExitCodes.Error;
            }

            offers = [.. picked.Where(o => args.IncludeFirmware || !o.IsFirmware)];
            var skipped = picked.Count - offers.Count;
            if (skipped > 0)
            {
                stdout.WriteLine($"Leaving out {skipped} firmware and BIOS package{(skipped == 1 ? "" : "s")}. Add --include-firmware to save {(skipped == 1 ? "it" : "them")}.");
            }
        }
        else if (found.Drivers.Count > 0)
        {
            // Device search lists every version it knows, newest first. One driver per query keeps
            // a script from pulling twenty versions of the same package.
            var newest = found.Drivers[0];
            offers = [newest];
            stdout.WriteLine($"Newest match of {found.Drivers.Count} for '{query}': {newest.Title} {newest.Version}{(string.IsNullOrWhiteSpace(newest.Description) ? "" : $" ({newest.Description})")}");
        }
        else
        {
            foreach (var source in found.Sources.Where(s => !s.Succeeded))
            {
                stderr.WriteLine($"warning: {source.SourceName} could not be searched. {source.Error}");
            }

            stderr.WriteLine($"dutool: nothing matches '{query}'.");
            return ExitCodes.Error;
        }

        var noDownload = offers.Where(o => o.Download is null).ToList();
        foreach (var o in noDownload)
        {
            stdout.WriteLine($"Skipping {o.Title} {o.Version}: no direct download.{(o.DetailsUrl is { } url ? " Get it from " + url.AbsoluteUri : "")}");
        }

        var toSave = offers.Where(o => o.Download is not null).ToList();
        if (toSave.Count == 0)
        {
            stderr.WriteLine("dutool: there is nothing to save.");
            return ExitCodes.Error;
        }

        var folder = Path.GetFullPath(args.To!);
        stdout.WriteLine($"Saving {toSave.Count} package{(toSave.Count == 1 ? "" : "s")} to {folder}");
        // The saver reports each start itself, and the downloader's own reports reach us later
        // through Progress<T>, so a package is announced the first time it shows up only.
        var started = new HashSet<DriverOffer>(ReferenceEqualityComparer.Instance);
        var progress = new InlineProgress<(DriverOffer Offer, double? Fraction)>(p =>
        {
            if (started.Add(p.Offer))
            {
                stderr.WriteLine($"Downloading {started.Count}/{toSave.Count}: {p.Offer.Title} {p.Offer.Version}");
            }
        });
        var completed = new InlineProgress<SavedDriver>(s => stdout.WriteLine(s.Succeeded
            ? $"  saved   {s.Offer.Title} {s.Offer.Version} -> {Path.GetFileName(s.FilePath)}{(s.Signer is null ? "" : $" (signed by {s.Signer})")}"
            : $"  failed  {s.Offer.Title} {s.Offer.Version}: {s.Error}"));

        var saved = await services.CreateDriverSaver().SaveAsync(toSave, folder, progress, completed, ct).ConfigureAwait(false);
        var ok = saved.Count(s => s.Succeeded);
        stdout.WriteLine($"Saved {ok} of {saved.Count} to {folder}. Nothing was installed.");
        return ok == saved.Count ? ExitCodes.Ok : ExitCodes.Error;
    }

    /// <summary>Lists a model's packages for the Windows version the app would pick, or null after printing why not.</summary>
    private static async Task<IReadOnlyList<DriverOffer>?> ModelOffersAsync(
        DriverFinder finder, ModelMatch model, PlatformServices services, IProgress<string> status, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        if (finder.CatalogFor(model) is not { } catalog)
        {
            stderr.WriteLine($"dutool: no catalog lists {model.Name}.");
            return null;
        }

        var options = await catalog.GetOsOptionsAsync(model, ct).ConfigureAwait(false);
        if (options.Count == 0)
        {
            stderr.WriteLine($"dutool: {model.Vendor} has no Windows driver list for {model.Name}.");
            return null;
        }

        // Like the app: this PC's own Windows when the model is this PC, else the newest.
        var system = await TryGetSystemAsync(services, ct).ConfigureAwait(false);
        var isThisPc = system is not null && FinderHelpers.IsThisPc(model, FinderHelpers.ThisPcQuery(system));
        var os = FinderHelpers.PickOs(options, isThisPc ? system!.WindowsBuild : null)!;
        stdout.WriteLine($"{model.Name} ({model.Vendor}, key {model.Key}){(isThisPc ? ", this PC" : "")}: drivers for {os.Display}");

        return await catalog.GetDriversAsync(model, os, status, ct).ConfigureAwait(false);
    }

    private static async Task<SystemInfo?> TryGetSystemAsync(PlatformServices services, CancellationToken ct)
    {
        try
        {
            return await services.SystemInfo.GetAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            services.Log.Warn($"Could not read this PC's details: {ex.Message}");
            return null;
        }
    }

    private static bool TryGetFinder(PlatformServices services, string? rawQuery, TextWriter stderr, [NotNullWhen(true)] out DriverFinder? finder, out string query)
    {
        query = DriverFinder.Normalize(rawQuery);
        finder = services.Finder is { IsAvailable: true } available ? available : null;
        if (finder is null)
        {
            stderr.WriteLine("dutool: find and download work on Windows only. On Linux, drivers come from fwupd and the distribution's packages.");
            return false;
        }

        if (query.Length < DriverFinder.MinQueryLength)
        {
            stderr.WriteLine($"dutool: the search text needs at least {DriverFinder.MinQueryLength} characters.");
            return false;
        }

        return true;
    }

    // ----- help, version, formatting -----

    internal const string HelpText = """
        Usage:
          dutool scan [--json]
          dutool find <model, model key, device or hardware ID> [--json]
          dutool download <query> --to <folder> [--include-firmware]
          dutool --version
          dutool --help

        Commands:
          scan       Checks this PC's drivers against the official sources, read-only, and
                     lists them in four groups: missing, updates, firmware (firmware and
                     system updates) and up to date.
          find       Searches the HP, Dell and Lenovo model catalogs and the Microsoft Update
                     Catalog by PC model, model key, device name or hardware ID. Windows only.
          download   Saves official packages to a folder, checked against the maker's
                     checksum and, on Windows, the digital signature (a file that fails is
                     deleted). For a PC model: its drivers for its Windows version, firmware
                     and BIOS only with --include-firmware. For a device or hardware ID: the
                     newest matching driver. Windows only.

        There is no install command in this version: dutool never installs or changes
        drivers. Install with the Driver Ultimator app.

        Options:
          --json               Machine-readable output for scan and find (schema version 1).
          --to <folder>        Where download saves packages. Created when missing.
          --include-firmware   Also save firmware and BIOS packages (download).
          --demo               Use built-in sample data. Reads nothing from this PC.
          -h, --help           Show this help.
          --version            Show the version.

        Exit codes:
          0  Success. For scan: nothing to install.
          1  Error or cancelled (Ctrl+C). For scan, also: a source failed and nothing was found.
          2  scan found something to install: a missing driver with a fix, a newer driver,
             or a firmware or system update.

        Progress and warnings go to stderr, results to stdout.
        """;

    private static int WriteHelp(TextWriter stdout)
    {
        stdout.WriteLine($"dutool {ToolVersion}: the Driver Ultimator command line");
        stdout.WriteLine();
        stdout.WriteLine(HelpText);
        return ExitCodes.Ok;
    }

    private static int WriteVersion(TextWriter stdout)
    {
        stdout.WriteLine($"dutool {ToolVersion}");
        return ExitCodes.Ok;
    }

    private static string ReadVersion()
    {
        var assembly = typeof(CliApp).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            // The SDK appends "+<commit>" to the informational version.
            return informational.Split('+')[0];
        }

        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    private const int MaxCell = 60;

    private static void WriteTable(TextWriter stdout, string[] headers, IReadOnlyList<string[]> rows)
    {
        if (rows.Count == 0)
        {
            stdout.WriteLine("  (none)");
            return;
        }

        var cells = rows.Select(r => r.Select(Clip).ToArray()).ToList();
        var widths = headers.Select((h, i) => Math.Max(h.Length, cells.Max(r => r[i].Length))).ToArray();
        stdout.WriteLine(Line(headers, widths));
        foreach (var row in cells)
        {
            stdout.WriteLine(Line(row, widths));
        }

        static string Line(string[] values, int[] widths) =>
            ("  " + string.Join("  ", values.Select((v, i) => i == values.Length - 1 ? v : v.PadRight(widths[i])))).TrimEnd();

        static string Clip(string value) => value.Length <= MaxCell ? value : value[..(MaxCell - 3)] + "...";
    }

    private static string Date(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-";
}
