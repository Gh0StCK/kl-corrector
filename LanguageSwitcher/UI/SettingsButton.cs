using System.Drawing.Drawing2D;

namespace LanguageSwitcher.UI;

internal sealed class SettingsButton : Button
{
    private bool _primary;
    private readonly bool _danger;
    private readonly string? _glyph;
    private bool _hovered;
    private Font? _captionFont;

    public SettingsButton(string text, bool primary = false, bool danger = false, string? glyph = null)
    {
        Text = text;
        _primary = primary;
        _danger = danger;
        _glyph = glyph;
        AutoSize = true;
        MinimumSize = new Size(0, 36);
        Padding = new Padding(glyph is null ? UiSpacing.Small : 25, 3, UiSpacing.Small, 3);
        Margin = new Padding(0, 0, UiSpacing.Small, 0);
        UpdateCaptionFont();
    }

    private Font CaptionFont => _captionFont ?? Font;

    protected override void OnFontChanged(EventArgs e)
    {
        UpdateCaptionFont();
        base.OnFontChanged(e);
    }

    private void UpdateCaptionFont()
    {
        var previous = _captionFont;
        _captionFont = new Font("Segoe UI Semibold", Font.Size,
            Font.Style & ~FontStyle.Bold, Font.Unit, Font.GdiCharSet);
        previous?.Dispose();
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var size = base.GetPreferredSize(proposedSize);
        var emphasized = TextRenderer.MeasureText(Text, CaptionFont, Size.Empty, TextFormatFlags.SingleLine);
        // GrowOnly can return the width already assigned by layout. Use an absolute
        // minimum for the caption instead of adding to that width on each layout pass.
        return new Size(Math.Max(size.Width, emphasized.Width + Padding.Horizontal),
            Math.Max(size.Height, emphasized.Height + Padding.Vertical));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _captionFont?.Dispose();
        base.Dispose(disposing);
    }

    public void SetPrimary(bool primary)
    {
        if (_primary != primary)
        {
            _primary = primary;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (SystemInformation.HighContrast || ClientSize.Width < 2 || ClientSize.Height < 2)
        {
            base.OnPaint(e);
            return;
        }

        var accent = _primary && Enabled;
        var danger = _danger && Enabled && !accent;
        var fill = !Enabled ? UiColors.Sidebar
            : accent ? SystemColors.Highlight
            : danger && _hovered ? UiColors.ErrorSurface
            : _hovered ? UiColors.InformationSurface
            : UiColors.Surface;
        var text = !Enabled ? UiColors.SecondaryText
            : accent ? SystemColors.HighlightText
            : danger ? UiColors.Error
            : UiColors.DialogText;
        var bounds = new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        using var path = UiControlFactory.CreateRoundedOutline(bounds, 10 * DeviceDpi / 96);
        using var brush = new SolidBrush(fill);
        using var outline = new Pen(accent ? fill : danger ? UiColors.Error : UiColors.Outline);
        var smoothing = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.FillPath(brush, path);
        e.Graphics.DrawPath(outline, path);
        e.Graphics.SmoothingMode = smoothing;

        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        if (!UseMnemonic)
        {
            flags |= TextFormatFlags.NoPrefix;
        }
        else if (!ShowKeyboardCues)
        {
            flags |= TextFormatFlags.HidePrefix;
        }

        var content = Rectangle.Inflate(bounds, -4, -2);
        if (_glyph is not null && content.Width > 0)
        {
            var iconSpace = Math.Min(17 * DeviceDpi / 96, content.Width / 3);
            var textWidth = TextRenderer.MeasureText(e.Graphics, Text, CaptionFont,
                new Size(int.MaxValue, int.MaxValue), flags & ~TextFormatFlags.EndEllipsis).Width;
            var left = content.Left + Math.Max(0, (content.Width - textWidth - iconSpace) / 2);
            DialogGlyphs.Draw(e.Graphics, _glyph, new Rectangle(left, content.Top, iconSpace, content.Height), text);
            content = Rectangle.FromLTRB(left + iconSpace, content.Top, content.Right, content.Bottom);
            flags = (flags & ~TextFormatFlags.HorizontalCenter) | TextFormatFlags.Left;
        }

        TextRenderer.DrawText(e.Graphics, Text, CaptionFont, content, text, flags);
        if (Focused && ShowFocusCues && Width > 12 && Height > 12)
        {
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -4, -4), text, fill);
        }
    }
}
