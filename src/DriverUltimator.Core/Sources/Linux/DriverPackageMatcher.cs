namespace DriverUltimator.Core.Sources.Linux;

/// <summary>
/// Decides which distribution packages are driver-related: firmware, kernels, microcode, graphics
/// stacks and Bluetooth. Everything else (browsers, libraries, ...) is left to the normal system updater.
/// </summary>
internal static class DriverPackageMatcher
{
    /// <summary>Offer category used for kernel packages; the installer uses it to know a restart is needed.</summary>
    public const string KernelCategory = "Kernel";

    private static readonly HashSet<string> KernelExact = new(StringComparer.Ordinal)
    {
        "kernel", "kernel-core", "kernel-modules", "kernel-modules-core", "kernel-modules-extra", "kernel-default",
        "linux", "linux-lts", "linux-zen", "linux-hardened",
    };

    // linux-headers-* go with the kernel: without them DKMS cannot rebuild NVIDIA and other modules for it.
    private static readonly string[] KernelPrefixes = ["linux-image-", "linux-generic", "linux-modules-", "linux-headers-"];

    // Debian/Ubuntu, Fedora, Arch, then openSUSE names.
    private static readonly HashSet<string> MicrocodeExact = new(StringComparer.Ordinal)
    {
        "intel-microcode", "amd64-microcode", "microcode_ctl", "intel-ucode", "amd-ucode", "ucode-intel", "ucode-amd",
    };

    /// <summary>True for packages this app should offer to update.</summary>
    public static bool IsDriverPackage(string name) => Classify(name) is not null;

    public static bool IsKernelPackage(string name) =>
        KernelExact.Contains(name) || KernelPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal));

    public static bool IsMicrocodePackage(string name) => MicrocodeExact.Contains(name);

    /// <summary>Offer category for a driver package, or null when the package is not driver-related.</summary>
    public static string? Classify(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (IsKernelPackage(name))
        {
            return KernelCategory;
        }

        if (IsMicrocodePackage(name)
            || name.StartsWith("linux-firmware", StringComparison.Ordinal)
            || name.StartsWith("firmware-", StringComparison.Ordinal)
            || name.StartsWith("kernel-firmware", StringComparison.Ordinal)
            || name.EndsWith("-firmware", StringComparison.Ordinal))
        {
            return "Firmware";
        }

        // openSUSE spells Mesa with a capital M (Mesa, Mesa-dri, Mesa-libGL1); Arch and openSUSE
        // name X.Org drivers xf86-video-*; RPM Fusion ships the NVIDIA kernel module as akmod/kmod-nvidia.
        if (name.StartsWith("mesa", StringComparison.OrdinalIgnoreCase)
            || name.Contains("-mesa", StringComparison.Ordinal)
            || name == "nvidia"
            || name.StartsWith("nvidia-", StringComparison.Ordinal)
            || name.StartsWith("libnvidia-", StringComparison.Ordinal)
            || name.StartsWith("xserver-xorg-video-", StringComparison.Ordinal)
            || name.StartsWith("xorg-x11-drv-", StringComparison.Ordinal)
            || name.StartsWith("xf86-video-", StringComparison.Ordinal)
            || name.StartsWith("akmod-nvidia", StringComparison.Ordinal)
            || name.StartsWith("kmod-nvidia", StringComparison.Ordinal))
        {
            return "Graphics";
        }

        if (name.StartsWith("bluez", StringComparison.Ordinal))
        {
            return "Bluetooth";
        }

        return null;
    }
}
