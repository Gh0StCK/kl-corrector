using System.Reflection;

namespace LanguageSwitcher.Diagnostics;

internal static class AppVersionInfo
{
    public static string Current =>
        GetDisplayVersion(Assembly.GetExecutingAssembly());

    public static string BuildLabel =>
        GetBuildLabel(Current);

    public static string ShortBuildLabel =>
        GetBuildLabel(Current, compact: true);

    public static string ProductVersion =>
        GetProductVersion(Current);

    internal static string GetDisplayVersion(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            return informational.Trim();
        }

        return assembly.GetName().Version?.ToString(3) ?? "unknown";
    }

    internal static string GetBuildLabel(string displayVersion, bool compact = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayVersion);

        var metadataSeparator = displayVersion.IndexOf('+');
        if (metadataSeparator < 0 ||
            metadataSeparator == displayVersion.Length - 1)
        {
            return displayVersion;
        }

        var metadata = displayVersion[(metadataSeparator + 1)..];
        var parts = metadata.Split('.', count: compact ? 3 : 2);
        return parts.Length >= 2
            ? $"{parts[0]} {parts[1]}"
            : metadata;
    }

    internal static string GetProductVersion(string displayVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayVersion);

        var metadataSeparator = displayVersion.IndexOf('+');
        return metadataSeparator < 0
            ? displayVersion
            : displayVersion[..metadataSeparator];
    }
}
