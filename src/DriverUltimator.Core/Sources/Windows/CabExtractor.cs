using DriverUltimator.Core.Abstractions;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>
/// Unpacks vendor catalog .cab files with Windows' own <c>expand.exe</c>.
/// HP and Dell put a single file inside whose name equals the cab's own name, so the
/// output folder must differ from the folder the cab sits in.
/// </summary>
public sealed class CabExtractor
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);
    private readonly IProcessRunner _runner;

    public CabExtractor(IProcessRunner runner)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
    }

    /// <summary>Full path of <c>%SystemRoot%\System32\expand.exe</c>.</summary>
    public static string ExpandExePath
    {
        get
        {
            var root = Environment.GetEnvironmentVariable("SystemRoot");
            if (string.IsNullOrWhiteSpace(root))
            {
                root = @"C:\Windows";
            }

            return Path.Combine(root, "System32", "expand.exe");
        }
    }

    /// <summary>True when the file starts with the cabinet signature "MSCF".</summary>
    public static bool IsCabinet(string path)
    {
        Span<byte> head = stackalloc byte[4];
        using var stream = File.OpenRead(path);
        return stream.ReadAtLeast(head, 4, throwOnEndOfStream: false) == 4 &&
               head[0] == (byte)'M' && head[1] == (byte)'S' && head[2] == (byte)'C' && head[3] == (byte)'F';
    }

    /// <summary>
    /// Extracts a cab that holds one catalog file and returns that file's path. A file that is
    /// not a cabinet (some servers send the XML directly) is returned unchanged.
    /// </summary>
    public async Task<string> ExtractSingleFileAsync(string cabPath, string outputDirectory, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cabPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        if (!File.Exists(cabPath))
        {
            throw new FileNotFoundException($"The catalog file {cabPath} does not exist.", cabPath);
        }

        if (!IsCabinet(cabPath))
        {
            return cabPath;
        }

        var cabFolder = Path.GetFullPath(Path.GetDirectoryName(Path.GetFullPath(cabPath))!).TrimEnd(Path.DirectorySeparatorChar);
        var outFolder = Path.GetFullPath(outputDirectory).TrimEnd(Path.DirectorySeparatorChar);
        if (string.Equals(cabFolder, outFolder, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The cab must be extracted to a different folder than the one it is in, because the file inside has the same name as the cab.",
                nameof(outputDirectory));
        }

        if (Directory.Exists(outFolder))
        {
            Directory.Delete(outFolder, recursive: true);
        }

        Directory.CreateDirectory(outFolder);
        var result = await _runner.RunAsync(ExpandExePath, [cabPath, "-F:*", outFolder], Timeout, ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
            throw new InvalidOperationException($"Could not unpack {Path.GetFileName(cabPath)} (expand.exe exit code {result.ExitCode}). {detail.Trim()}".Trim());
        }

        var extracted = Directory.GetFiles(outFolder, "*", SearchOption.AllDirectories)
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.Length)
            .FirstOrDefault();
        return extracted?.FullName
            ?? throw new InvalidDataException($"{Path.GetFileName(cabPath)} was unpacked but contained no files.");
    }
}
