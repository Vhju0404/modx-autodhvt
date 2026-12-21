using System;
using System.IO;

internal static class AppDataPaths
{
    private const string PrimaryOverrideVariable = "NRO250_DATA_DIR";
    private static readonly string root = ResolveRoot();

    internal static string Root => root;
    internal static string Cache => Path.Combine(root, "cache");
    internal static string Logs => Path.Combine(root, "logs");

    private static string ResolveRoot()
    {
        string overridePath = Environment.GetEnvironmentVariable(PrimaryOverrideVariable);
        if (!string.IsNullOrWhiteSpace(overridePath))
            return Path.GetFullPath(overridePath);

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NroClient250");
    }
}
