using System.Drawing.Drawing2D;

namespace LanguageSwitcher.UI;

internal static class UiSpacing
{
    public const int Small = 8;
    public const int Information = 12;
    public const int Normal = 16;
    public const int Large = 24;
}

internal enum UiColorRole
{
    Canvas, Sidebar, Surface, Outline, Information, Success, DialogCanvas,
    Text, Muted, Accent, Lavender, Secondary, Running, Paused, Warning, Error,
    GridHeader, AlternateRow, Selection, SelectionText, ErrorSurface
}

internal static class UiColors
{
    private static readonly Color[] Light =
    [
        Color.FromArgb(246, 248, 252), Color.FromArgb(241, 244, 249), SystemColors.Window,
        Color.FromArgb(207, 216, 231), Color.FromArgb(230, 240, 255), Color.FromArgb(229, 246, 233),
        Color.FromArgb(240, 245, 252), Color.FromArgb(20, 24, 33), Color.FromArgb(88, 97, 114),
        Color.FromArgb(7, 105, 209), Color.FromArgb(236, 234, 250), SystemColors.GrayText,
        Color.ForestGreen, SystemColors.GrayText, Color.DarkGoldenrod, Color.Firebrick,
        Color.FromArgb(237, 241, 248), Color.FromArgb(249, 251, 254), SystemColors.Highlight,
        SystemColors.HighlightText, Color.MistyRose
    ];
    private static readonly Color[] Dark =
    [
        Color.FromArgb(24, 28, 36), Color.FromArgb(20, 24, 32), Color.FromArgb(32, 38, 48),
        Color.FromArgb(65, 76, 94), Color.FromArgb(32, 53, 79), Color.FromArgb(27, 59, 42),
        Color.FromArgb(26, 32, 42), Color.FromArgb(235, 240, 248), Color.FromArgb(179, 191, 210),
        Color.FromArgb(110, 180, 255), Color.FromArgb(47, 40, 65), Color.FromArgb(159, 171, 189),
        Color.FromArgb(117, 220, 153), Color.FromArgb(159, 171, 189), Color.FromArgb(235, 193, 100),
        Color.FromArgb(255, 133, 139), Color.FromArgb(43, 53, 69), Color.FromArgb(36, 43, 55),
        Color.FromArgb(0, 92, 184), Color.White, Color.FromArgb(79, 37, 44)
    ];

    private static Color Get(UiColorRole role)
    {
        if (SystemInformation.HighContrast)
            return role switch
            {
                UiColorRole.Sidebar => SystemColors.Control,
                UiColorRole.Selection => SystemColors.Highlight,
                UiColorRole.SelectionText => SystemColors.HighlightText,
                UiColorRole.Text or UiColorRole.Muted or UiColorRole.Accent or UiColorRole.Secondary or
                    UiColorRole.Outline or UiColorRole.Running or UiColorRole.Paused or UiColorRole.Warning or UiColorRole.Error
                    => SystemColors.WindowText,
                _ => SystemColors.Window
            };
        return (UiAppearance.UseDarkTheme ? Dark : Light)[(int)role];
    }

    internal static Color MapColor(Color value, bool foreground)
    {
        if (value.IsEmpty || value.A == 0) return value;
        var argb = value.ToArgb();
        if (foreground && (argb == SystemColors.WindowText.ToArgb() || argb == SystemColors.ControlText.ToArgb()))
            return DialogText;
        if (!foreground && argb == SystemColors.Control.ToArgb()) return Canvas;
        if (!foreground && (argb == SystemColors.Highlight.ToArgb() || argb == Light[(int)UiColorRole.Accent].ToArgb() ||
                            argb == Dark[(int)UiColorRole.Accent].ToArgb() ||
                            argb == Dark[(int)UiColorRole.Selection].ToArgb())) return Selection;
        for (var index = 0; index < Light.Length; index++)
        {
            var role = (UiColorRole)index;
            var isForeground = role is UiColorRole.Text or UiColorRole.Muted or UiColorRole.Accent or UiColorRole.Secondary or
                UiColorRole.Running or UiColorRole.Paused or UiColorRole.Warning or UiColorRole.Error;
            if (isForeground != foreground || role is UiColorRole.SelectionText or UiColorRole.Selection) continue;
            if (argb == Light[index].ToArgb() || argb == Dark[index].ToArgb()) return Get(role);
        }
        return value;
    }

    public static Color Canvas => Get(UiColorRole.Canvas);
    public static Color Sidebar => Get(UiColorRole.Sidebar);
    public static Color Surface => Get(UiColorRole.Surface);
    public static Color Outline => Get(UiColorRole.Outline);
    public static Color InformationSurface => Get(UiColorRole.Information);
    public static Color SuccessSurface => Get(UiColorRole.Success);
    public static Color DialogCanvas => Get(UiColorRole.DialogCanvas);
    public static Color DialogText => Get(UiColorRole.Text);
    public static Color DialogMuted => Get(UiColorRole.Muted);
    public static Color DialogAccent => Get(UiColorRole.Accent);
    public static Color DialogLavender => Get(UiColorRole.Lavender);
    public static Color SecondaryText => Get(UiColorRole.Secondary);
    public static Color Running => Get(UiColorRole.Running);
    public static Color Paused => Get(UiColorRole.Paused);
    public static Color Warning => Get(UiColorRole.Warning);
    public static Color Error => Get(UiColorRole.Error);
    public static Color GridHeader => Get(UiColorRole.GridHeader);
    public static Color AlternateRow => Get(UiColorRole.AlternateRow);
    public static Color Selection => Get(UiColorRole.Selection);
    public static Color SelectionText => Get(UiColorRole.SelectionText);
    public static Color ErrorSurface => Get(UiColorRole.ErrorSurface);
}

internal static class UiFonts
{
    public static Font CreateBody() => new("Segoe UI", 11F);

    public static Font CreateWindowTitle(Font? baseFont) =>
        new(
            (baseFont ?? Control.DefaultFont).FontFamily,
            19F,
            FontStyle.Bold);

    public static Font CreateSectionTitle(Font? baseFont) =>
        new(
            (baseFont ?? Control.DefaultFont).FontFamily,
            10F,
            FontStyle.Bold);

    public static Font CreateProductTitle(Font? baseFont) =>
        new(
            (baseFont ?? Control.DefaultFont).FontFamily,
            14F,
            FontStyle.Bold);

    public static Font CreateEmphasis(Font? baseFont) =>
        new(baseFont ?? Control.DefaultFont, FontStyle.Bold);
}

internal static class UiControlFactory
{
    public static void FillScrollablePage(ScrollableControl page, Control body, int minimumHeight,
        Func<int>? minimumContentHeight = null)
    {
        page.AutoScroll = true;
        body.Dock = DockStyle.Top;
        page.Controls.Add(body);
        page.ClientSizeChanged += (_, _) => ResizeBody();
        page.DpiChangedAfterParent += (_, _) => ResizeBody();
        if (minimumContentHeight is not null)
        {
            var resizeQueued = false;
            body.Layout += (_, _) =>
            {
                if (page.IsDisposed || page.Disposing || body.IsDisposed) return;
                if (!page.IsHandleCreated || !page.Visible)
                {
                    ResizeBody();
                    return;
                }
                if (resizeQueued) return;
                resizeQueued = true;
                // Layout fires before TableLayoutPanel has committed its new child bounds.
                page.BeginInvoke(() =>
                {
                    resizeQueued = false;
                    if (!page.IsDisposed && !page.Disposing && !body.IsDisposed) ResizeBody();
                });
            };
        }
        ResizeBody();

        void ResizeBody()
        {
            body.Height = Math.Max(page.ClientSize.Height, Math.Max(
                minimumHeight * page.DeviceDpi / 96, minimumContentHeight?.Invoke() ?? 0));
        }
    }

    public static GraphicsPath CreateRoundedOutline(Rectangle bounds, int diameter)
    {
        diameter = Math.Min(Math.Min(bounds.Width, bounds.Height), diameter);
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Label CreateSectionTitle(string text) =>
        new()
        {
            AutoSize = true,
            Text = text,
            Font = UiFonts.CreateSectionTitle(SystemFonts.MessageBoxFont),
            Margin = new Padding(0, UiSpacing.Normal, 0, UiSpacing.Small)
        };

    public static Label CreateHelpLabel(string text) =>
        new()
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Text = text,
            ForeColor = UiColors.SecondaryText,
            Margin = new Padding(0, 0, 0, UiSpacing.Normal)
        };

    public static Control CreateDialogHeader(string title, string? description, string symbol)
    {
        var header = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = description is null ? 1 : 2,
            Margin = new Padding(0, 0, 0, UiSpacing.Normal)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        var icon = DialogGlyphs.CreateLabel(symbol, points: 20F, badge: true);
        icon.AutoSize = false;
        icon.Size = new Size(56, 56);
        icon.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        icon.Margin = new Padding(0, 0, UiSpacing.Normal, 0);
        var heading = new Label { AutoSize = true, Text = title, Margin = Padding.Empty };
        heading.ForeColor = UiColors.DialogText;
        SetOwnedFont(heading, new Font((SystemFonts.MessageBoxFont ?? Control.DefaultFont).FontFamily,
            21F, FontStyle.Bold));
        header.Controls.Add(icon, 0, 0);
        header.Controls.Add(heading, 1, 0);
        if (description is not null)
        {
            var help = CreateHelpLabel(description);
            help.ForeColor = UiColors.DialogMuted;
            help.Margin = new Padding(0, 2, 0, 0);
            header.SetRowSpan(icon, 2);
            header.Controls.Add(help, 1, 1);
        }
        else
        {
            heading.Anchor = AnchorStyles.Left;
        }
        return header;
    }

    public static SettingsCard CreateDialogNote(string title, string text, string? glyph = null, Color? surface = null)
    {
        var card = new SettingsCard(title, glyph: glyph)
        {
            BackColor = SystemInformation.HighContrast ? SystemColors.Window : surface ?? UiColors.InformationSurface,
            RowCount = 2
        };
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var help = CreateHelpLabel(text);
        help.ForeColor = UiColors.DialogText;
        help.Margin = Padding.Empty;
        card.Controls.Add(help);
        return card;
    }

    internal static void SetOwnedFont(Control control, Font font)
    {
        control.Font = font;
        control.Disposed += (_, _) => font.Dispose();
    }

    public static Label CreateFieldLabel(string text, Control field)
    {
        var label = new Label
        {
            AutoSize = true,
            Text = text,
            Margin = new Padding(0, UiSpacing.Small, UiSpacing.Small, 4),
            UseMnemonic = true,
            TabStop = false
        };
        label.Click += (_, _) => field.Focus();
        return label;
    }

    public static Button CreateButton(string text) =>
        new()
        {
            AutoSize = true,
            Text = text,
            Padding = new Padding(UiSpacing.Small, 4, UiSpacing.Small, 4),
            Margin = new Padding(0, 0, UiSpacing.Small, 0),
            UseVisualStyleBackColor = true
        };

    public static void ConfigureGrid(DataGridView grid)
    {
        SetOwnedFont(grid, UiFonts.CreateBody());
        grid.Dock = DockStyle.Fill;
        grid.AutoGenerateColumns = false;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.MultiSelect = false;
        grid.ReadOnly = true;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.ShowCellToolTips = true;
        grid.BackgroundColor = UiColors.Surface;
        grid.BorderStyle = BorderStyle.FixedSingle;
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersHeightSizeMode =
            DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        grid.GridColor = UiColors.Outline;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.ColumnHeadersDefaultCellStyle.BackColor =
            UiColors.Sidebar;
        grid.ColumnHeadersDefaultCellStyle.ForeColor =
            SystemColors.ControlText;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor =
            UiColors.Sidebar;
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor =
            SystemColors.ControlText;
        grid.ColumnHeadersDefaultCellStyle.Font =
            UiFonts.CreateEmphasis(grid.Font);
        grid.ColumnHeadersDefaultCellStyle.Alignment =
            DataGridViewContentAlignment.MiddleLeft;
        grid.DefaultCellStyle.Padding = new Padding(4);
        grid.DefaultCellStyle.SelectionBackColor =
            SystemColors.Highlight;
        grid.DefaultCellStyle.SelectionForeColor =
            SystemColors.HighlightText;
    }

    public static void ConfigureDialogGrid(DataGridView grid)
    {
        ConfigureGrid(grid);
        if (SystemInformation.HighContrast)
        {
            return;
        }

        grid.BorderStyle = BorderStyle.None;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        grid.ColumnHeadersDefaultCellStyle.BackColor = UiColors.GridHeader;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = grid.ColumnHeadersDefaultCellStyle.BackColor;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = UiColors.DialogText;
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 4, 6, 4);
        grid.DefaultCellStyle.ForeColor = UiColors.DialogText;
        grid.DefaultCellStyle.SelectionBackColor = UiColors.Selection;
        grid.DefaultCellStyle.SelectionForeColor = UiColors.SelectionText;
        grid.AlternatingRowsDefaultCellStyle.BackColor = UiColors.AlternateRow;
    }

    public static void ConfigureEmptyGridState(
        DataGridView grid,
        string text,
        string? glyph = null,
        int minimumGlyphHeight = 80)
    {
        grid.Paint += (_, eventArgs) =>
        {
            if (grid.Rows.GetRowCount(DataGridViewElementStates.Visible) != 0)
            {
                return;
            }

            var top = grid.ColumnHeadersVisible
                ? grid.ColumnHeadersHeight
                : 0;
            var bounds = new Rectangle(
                UiSpacing.Normal,
                top + UiSpacing.Small,
                Math.Max(0, grid.ClientSize.Width - UiSpacing.Large * 2),
                Math.Max(
                    0,
                    grid.ClientSize.Height - top - UiSpacing.Normal));
            if (glyph is not null && grid.Rows.Count == 0 && bounds.Height >= minimumGlyphHeight * grid.DeviceDpi / 96)
            {
                var iconHeight = 26 * grid.DeviceDpi / 96;
                var gap = 6 * grid.DeviceDpi / 96;
                var contentHeight = iconHeight + gap + grid.Font.Height * 2;
                var iconTop = bounds.Top + Math.Max(0, (bounds.Height - contentHeight) / 2);
                DialogGlyphs.Draw(eventArgs.Graphics, glyph,
                    new Rectangle(bounds.X, iconTop, bounds.Width, iconHeight),
                    UiColors.DialogMuted, large: true);
                bounds = Rectangle.FromLTRB(bounds.Left, iconTop + iconHeight + gap, bounds.Right, bounds.Bottom);
            }
            TextRenderer.DrawText(
                eventArgs.Graphics,
                grid.Rows.Count == 0 ? text : "Нет строк, подходящих под фильтр.",
                grid.Font,
                bounds,
                glyph is null ? UiColors.SecondaryText : UiColors.DialogMuted,
                TextFormatFlags.HorizontalCenter |
                TextFormatFlags.VerticalCenter |
                TextFormatFlags.WordBreak |
                TextFormatFlags.EndEllipsis);
        };
        grid.RowsAdded += (_, _) => grid.Invalidate();
        grid.RowsRemoved += (_, _) => grid.Invalidate();
    }
}
