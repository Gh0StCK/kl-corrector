namespace LanguageSwitcher.UI;

internal static class DialogGlyphs
{
    public const string Person = "\uE77B";
    public const string Document = "\uE8A5";
    public const string Statistics = "\uE9D9";
    public const string Search = "\uE721";
    public const string Info = "\uE946";
    public const string List = "\uE8FD";
    public const string Shield = "\uEA18";
    public const string Storage = "\uE958";
    public const string Play = "\uE768";
    public const string Clock = "\uE823";
    public const string Correction = "\uE70F";
    public const string Folder = "\uE8B7";
    public const string Warning = "\uE7BA";
    public const string Delete = "\uE74D";
    public const string Accept = "\uE8FB";
    public const string Cancel = "\uE711";
    public const string Observe = "\uE890";
    public const string Disabled = "\uE769";
    public const string Application = "\uE737";
    public const string Add = "\uE710";
    public const string Switch = "\uE8AB";
    public const string Settings = "\uE713";
    public const string Theme = "\uE790";
    public const string Keyboard = "\uE765";
    public const string Notifications = "\uE7ED";
    public const string Tools = "\uE90F";
    public const string Refresh = "\uE72C";

    private static readonly Font SmallFont = new("Segoe MDL2 Assets", 10F);
    private static readonly Font LargeFont = new("Segoe MDL2 Assets", 19F);

    public static Label CreateLabel(string glyph, float points = 10F, bool badge = false)
    {
        var label = badge ? new GlyphBadge { BackColor = Color.Transparent } : new Label();
        label.AutoSize = !badge;
        label.Text = glyph;
        label.TextAlign = ContentAlignment.MiddleCenter;
        label.AccessibleName = string.Empty;
        label.ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : UiColors.DialogAccent;
        label.Margin = new Padding(0, 0, UiSpacing.Small, 0);
        UiControlFactory.SetOwnedFont(label, new Font(SmallFont.FontFamily, points));
        return label;
    }

    public static void Draw(Graphics graphics, string glyph, Rectangle bounds, Color color, bool large = false) =>
        TextRenderer.DrawText(graphics, glyph, large ? LargeFont : SmallFont, bounds, color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

    private sealed class GlyphBadge : Label
    {
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            if (SystemInformation.HighContrast)
            {
                return;
            }

            var size = Math.Min(ClientSize.Width, ClientSize.Height) - 1;
            if (size < 1)
            {
                return;
            }

            using var brush = new SolidBrush(UiColors.InformationSurface);
            var previous = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.FillEllipse(brush, (Width - size) / 2, (Height - size) / 2, size, size);
            e.Graphics.SmoothingMode = previous;
        }
    }
}
