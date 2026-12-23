using System.Runtime.InteropServices;
using DriverUltimator.Core.Abstractions;

namespace DriverUltimator.Core.Platform.Linux;

/// <summary>
/// On Linux the app runs as a normal user and asks for the administrator password per install
/// through pkexec (polkit), so it never relaunches itself.
/// </summary>
public sealed class LinuxElevation : IElevation
{
    private readonly ToolLocator _tools;
    private readonly Func<bool> _isRoot;

    /// <param name="rootPath">Root of the file tree in which to look for pkexec; "/" on a real system.</param>
    public LinuxElevation(string rootPath = "/")
        : this(ToolLocator.ForRoot(new RootedFileSystem(rootPath)), RootCheck.IsRoot)
    {
    }

    internal LinuxElevation(ToolLocator tools, Func<bool> isRoot)
    {
        _tools = tools;
        _isRoot = isRoot;
    }

    public bool IsElevated => _isRoot();

    public bool CanInstall => IsElevated || _tools.Exists("pkexec");

    /// <summary>Always false: each install command is elevated on its own with pkexec.</summary>
    public bool TryRelaunchElevated(IReadOnlyList<string> arguments) => false;
}

/// <summary>Checks whether this process runs as root (effective user ID 0).</summary>
internal static class RootCheck
{
    public static bool IsRoot()
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            return NativeMethods.GetEffectiveUserId() == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return string.Equals(Environment.UserName, "root", StringComparison.Ordinal);
        }
    }

    private static class NativeMethods
    {
        [DllImport("libc", EntryPoint = "geteuid", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern uint GetEffectiveUserId();
    }
}
