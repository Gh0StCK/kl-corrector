using LanguageSwitcher.UI;

namespace LanguageSwitcher.Tests;

internal static class SettingsNavigationLayoutTests
{
    public static void TitleAndFontChangesAfterScaling()
    {
        foreach (var scale in new[] { 1F, 1.25F, 1.5F, 2F })
        {
            using var font = new Font("Segoe UI", 9.5F);
            using var form = new Form
            {
                AutoScaleMode = AutoScaleMode.None,
                ClientSize = new Size(900, 800),
                Font = font
            };
            using var navigation = new SettingsNavigationControl { Font = font };
            var applications = new Panel();
            navigation.AddCategory("Основные",
                new SettingsNavigationPage("Общие", new Panel()),
                new SettingsNavigationPage("Приложения", applications));
            navigation.AddCategory("Правила текста",
                new SettingsNavigationPage("Исключения", new Panel()),
                new SettingsNavigationPage("Замены", new Panel()));
            navigation.AddCategory("Управление",
                new SettingsNavigationPage("Горячие клавиши", new Panel()));
            navigation.AddCategory("Информация",
                new SettingsNavigationPage("О программе", new Panel()));
            form.Controls.Add(navigation);
            form.CreateControl();
            Layout(form);
            form.Scale(new SizeF(scale, scale));
            Layout(form);
            Check($"scale={scale}, after scale");
            navigation.SetPageTitle(applications, "Приложения (1)");
            Layout(form);
            Check($"scale={scale}, after title change");
            using var largerFont = new Font("Segoe UI", 12F);
            navigation.Font = largerFont;
            Layout(form);
            Check($"scale={scale}, after font change");
            navigation.SetPageTitle(applications, "Приложения");
            Layout(form);
            Check($"scale={scale}, after title reset");

            void Check(string stage)
            {
                var groupLeft = navigation.CategoryButtons.Min(button => button.Parent!.Left);
                foreach (var page in navigation.PageButtons)
                {
                    if (page.Left <= groupLeft || page.Right > page.Parent!.ClientSize.Width)
                        throw new InvalidOperationException(
                            $"{stage}: '{page.Text}' must be indented and fit inside the navigation list " +
                            $"(group left={groupLeft}, page bounds={page.Bounds}, margin={page.Margin}, " +
                            $"list width={page.Parent!.ClientSize.Width}).");
                }
                foreach (var button in navigation.PageButtons.Concat(navigation.CategoryButtons))
                {
                    var required = TextRenderer.MeasureText(button.Text, button.Font, Size.Empty,
                        TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                        TextFormatFlags.SingleLine).Width;
                    var available = button.ClientSize.Width - button.Padding.Horizontal;
                    if (required > available)
                        throw new InvalidOperationException(
                            $"{stage}: {button.Text}, required={required}, available={available}, " +
                            $"width={button.Width}, padding={button.Padding}, dpi={button.DeviceDpi}.");
                }
                if (navigation.NavigationScrollbarsEnabled)
                    throw new InvalidOperationException($"{stage}: navigation scrollbars enabled.");
            }
        }
    }

    private static void Layout(Control control)
    {
        control.PerformLayout();
        foreach (Control child in control.Controls) Layout(child);
    }
}
