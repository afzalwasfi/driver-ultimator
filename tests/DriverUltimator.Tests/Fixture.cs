namespace DriverUltimator.Tests;

/// <summary>Reads files from the Fixtures folder copied next to the test binary.</summary>
internal static class Fixture
{
    public static string PathOf(params string[] parts) =>
        Path.Combine([AppContext.BaseDirectory, "Fixtures", .. parts]);

    public static string Read(params string[] parts) => File.ReadAllText(PathOf(parts));
}
