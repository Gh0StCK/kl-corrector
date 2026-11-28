using System.Drawing.Drawing2D;
using System.ComponentModel;

namespace LanguageSwitcher.UI;

internal sealed class SettingsCard : TableLayoutPanel
{
    public SettingsCard(string? title = null, bool fill = false, string? symbol = null, string? glyph = null,
        bool spacious = true)
    {
        ColumnCount = 1;
        DoubleBuffered = true;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        AutoSize = !fill;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = fill ? DockStyle.Fill : DockStyle.Top;
        BackColor = UiColors.Surface;
        ForeColor = UiColors.DialogText;
        Padding = new Padding(spacious ? UiSpacing.Normal : UiSpacing.Information);
        Margin = new Padding(0, 0, 0, spacious ? UiSpacing.Normal : UiSpacing.Small);
        if (title is not null)
        {
            var heading = new Label
            {
                AutoSize = true,
                Text = title
            };
            UiControlFactory.SetOwnedFont(heading, new Font("Segoe UI",
                spacious ? 13F : 10.75F, FontStyle.Bold));
            heading.Dock = DockStyle.Fill;
            heading.Margin = new Padding(0, 0, 0, spacious ? UiSpacing.Information : UiSpacing.Small);
            if (symbol is null && glyph is null)
            {
                Controls.Add(heading);
            }
            else
            {
                var titleRow = new TableLayoutPanel
                {
                    AutoSize = true,
                    Dock = DockStyle.Fill,
                    ColumnCount = 2,
                    Margin = new Padding(0, 0, 0, spacious ? UiSpacing.Information : UiSpacing.Small)
                };
                titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
                var icon = glyph is not null ? DialogGlyphs.CreateLabel(glyph, spacious ? 16F : 10F) : new Label
                {
                    AutoSize = true,
                    Text = symbol,
                    ForeColor = SystemInformation.HighContrast
                        ? SystemColors.WindowText : SystemColors.Highlight,
                    BackColor = UiColors.InformationSurface,
                    Padding = new Padding(5, 2, 5, 2),
                    Margin = new Padding(0, 0, UiSpacing.Small, 0)
                };
                heading.Anchor = AnchorStyles.Left;
                heading.Margin = Padding.Empty;
                titleRow.Controls.Add(icon);
                titleRow.Controls.Add(heading);
                Controls.Add(titleRow);
            }
        }
    }

    public static SettingsCard Wrap(Control body, string? title = null, bool fill = false,
        string? glyph = null, bool spacious = true)
    {
        var card = new SettingsCard(title, fill, glyph: glyph, spacious: spacious);
        if (fill)
        {
            card.RowCount = title is null ? 1 : 2;
            if (title is not null)
            {
                card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }

            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        }

        body.Dock = fill ? DockStyle.Fill : DockStyle.Top;
        body.Margin = Padding.Empty;
        card.Controls.Add(body);
        return card;
    }

    public static SettingsCard FrameInput(TextBox input)
    {
        var frame = new SettingsCard
        {
            Padding = new Padding(10, 7, 10, 7),
            Margin = input.Margin,
            TabIndex = input.TabIndex,
            TabStop = false,
            MinimumSize = new Size(0, 34),
            Cursor = Cursors.IBeam,
            _highlightFocus = true
        };
        input.BorderStyle = BorderStyle.None;
        input.Margin = Padding.Empty;
        input.Dock = DockStyle.None;
        input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        frame.Controls.Add(input);
        frame.MouseDown += (_, args) =>
        {
            if (args.Button == MouseButtons.Left) input.Focus();
        };
        input.Enter += (_, _) => frame.Invalidate();
        input.Leave += (_, _) => frame.Invalidate();
        input.BackColorChanged += (_, _) => frame.BackColor = input.BackColor;
        return frame;
    }

    private bool _highlightFocus;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool ShowOutline { get; set; } = true;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool PillShape { get; set; }

    protected override void OnLayout(LayoutEventArgs eventArgs)
    {
        foreach (Control child in Controls)
        {
            if (child is CheckBox toggle)
            {
                var width = Math.Max(1, ClientSize.Width - Padding.Horizontal - child.Margin.Horizontal);
                var text = TextRenderer.MeasureText(toggle.Text, toggle.Font,
                    new Size(Math.Max(1, width - 24 * DeviceDpi / 96), int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                var size = new Size(width, Math.Max(24 * DeviceDpi / 96, text.Height + 6 * DeviceDpi / 96));
                toggle.AutoSize = false;
                toggle.MaximumSize = Size.Empty;
                if (toggle.Size != size) toggle.Size = size;
            }
        }
        base.OnLayout(eventArgs);
    }

    protected override void OnPaintBackground(PaintEventArgs eventArgs)
    {
        if (SystemInformation.HighContrast || Parent is null || ClientSize.Width < 2 || ClientSize.Height < 2)
        {
            base.OnPaintBackground(eventArgs);
            return;
        }
        eventArgs.Graphics.Clear(Parent.BackColor);
        using var path = UiControlFactory.CreateRoundedOutline(
            new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1),
            PillShape ? ClientSize.Height - 1 : 14 * DeviceDpi / 96);
        using var brush = new SolidBrush(BackColor);
        var smoothing = eventArgs.Graphics.SmoothingMode;
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.FillPath(brush, path);
        eventArgs.Graphics.SmoothingMode = smoothing;
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        if (!ShowOutline || ClientSize.Width < 2 || ClientSize.Height < 2)
        {
            return;
        }

        using var outline = new Pen(_highlightFocus && ContainsFocus ? UiColors.DialogAccent : UiColors.Outline);
        var bounds = new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        if (SystemInformation.HighContrast)
        {
            eventArgs.Graphics.DrawRectangle(outline, bounds);
            return;
        }

        using var path = UiControlFactory.CreateRoundedOutline(bounds,
            PillShape ? ClientSize.Height - 1 : 14 * DeviceDpi / 96);
        var smoothing = eventArgs.Graphics.SmoothingMode;
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        eventArgs.Graphics.DrawPath(outline, path);
        eventArgs.Graphics.SmoothingMode = smoothing;
    }
}
