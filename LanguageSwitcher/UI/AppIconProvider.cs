using System.Reflection;

namespace LanguageSwitcher.UI;

internal static class AppIconProvider
{
    private const string ResourceName =
        "LanguageSwitcher.Assets.KL-Corrector.ico";

    private static readonly Lazy<Icon> WindowIcon = new(
        () => LoadIcon(SystemInformation.IconSize));

    private static readonly Lazy<Icon> TrayIcon = new(
        () => LoadIcon(SystemInformation.SmallIconSize));

    private static readonly Lazy<Icon> AboutIcon = new(
        () => LoadIcon(new Size(64, 64)));

    public static Icon ForWindow => WindowIcon.Value;

    public static Icon ForTray => TrayIcon.Value;

    public static Icon ForAbout => AboutIcon.Value;

    private static Icon LoadIcon(Size size)
    {
        using var stream = Assembly
            .GetExecutingAssembly()
            .GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                $"Не найден встроенный ресурс {ResourceName}.");
        using var icon = new Icon(stream, size);
        return (Icon)icon.Clone();
    }
}
