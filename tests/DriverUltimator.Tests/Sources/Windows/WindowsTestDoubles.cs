using System.Net;
using System.Text;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Tests.Sources.Windows;

/// <summary>Serves canned responses by URL so source tests never touch the network.</summary>
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _routes = new(StringComparer.OrdinalIgnoreCase);

    public List<HttpRequestMessage> Requests { get; } = [];

    public List<string> Bodies { get; } = [];

    public FakeHttpHandler Add(string url, string body, HttpStatusCode code = HttpStatusCode.OK, string mediaType = "text/xml")
    {
        _routes[url] = _ => new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, mediaType) };
        return this;
    }

    public FakeHttpHandler Add(string url, byte[] body)
    {
        _routes[url] = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        return this;
    }

    private readonly Lock _gate = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Sources send several requests at once, so record each request and its body together.
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (_gate)
        {
            Requests.Add(request);
            Bodies.Add(body);
        }

        var url = request.RequestUri!.AbsoluteUri;
        return _routes.TryGetValue(url, out var route)
            ? route(request)
            : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("not found") };
    }
}

/// <summary>Records process launches and returns a scripted result.</summary>
internal sealed class FakeProcessRunner(Func<string, IReadOnlyList<string>, ProcessResult>? behaviour = null) : IProcessRunner
{
    public List<(string File, IReadOnlyList<string> Args)> Calls { get; } = [];

    public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct, string? workingDirectory = null)
    {
        lock (Calls)
        {
            Calls.Add((fileName, arguments));
        }

        return Task.FromResult(behaviour?.Invoke(fileName, arguments) ?? new ProcessResult(0, string.Empty, string.Empty));
    }
}

/// <summary>Keeps log lines so tests can check what a source reported.</summary>
internal sealed class ListLog : IAppLog
{
    public List<string> Lines { get; } = [];

    public void Info(string message) => Add("INFO " + message);

    public void Warn(string message) => Add("WARN " + message);

    public void Error(string message, Exception? exception = null) => Add("ERROR " + message);

    private void Add(string line)
    {
        lock (Lines)
        {
            Lines.Add(line);
        }
    }
}

/// <summary>A temporary folder deleted at the end of the test.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "du-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

internal static class TestSystems
{
    public static SystemInfo HpEliteBook840G5 { get; } = new()
    {
        Os = OsFamily.Windows,
        OsName = "Windows 10 Pro",
        OsVersion = "10.0.19045",
        WindowsBuild = 19045,
        WindowsDisplayVersion = "22H2",
        Architecture = "x64",
        Manufacturer = "HP",
        Model = "HP EliteBook 840 G5",
        BaseboardProduct = "83B2",
    };

    /// <summary>This PC's Intel UHD 620, running on Microsoft Basic Display Adapter.</summary>
    public static DeviceInfo Uhd620 { get; } = new()
    {
        InstanceId = @"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C&REV_07\3&11583659&0&10",
        Name = "Microsoft Basic Display Adapter",
        DeviceClass = "Display",
        Manufacturer = "(Standard display types)",
        HardwareIds =
        [
            @"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C&REV_07",
            @"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C",
            @"PCI\VEN_8086&DEV_5917&CC_030000",
            @"PCI\VEN_8086&DEV_5917&CC_0300",
        ],
        DriverVersion = "10.0.19041.868",
        DriverProvider = "Microsoft",
        Bus = "PCI",
        VendorId = "8086",
        ProductId = "5917",
        UsesGenericDriver = true,
    };

    public static DeviceInfo Device(string instanceId, params string[] hardwareIds) => new()
    {
        InstanceId = instanceId,
        Name = instanceId,
        HardwareIds = hardwareIds,
        DriverVersion = "1.0",
    };
}
