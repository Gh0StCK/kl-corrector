using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LanguageSwitcher.UI;

// Application-only appearance. Never changes Windows preferences or input settings.
internal static class UiAppearance
{
    private static readonly ConditionalWeakTable<Control, object> Attached = new();
    internal static bool UseDarkTheme { get; private set; }

    internal static void SetDarkTheme(bool enabled)
    {
        UseDarkTheme = enabled;
        foreach (var form in Application.OpenForms.Cast<Form>().ToArray()) Apply(form);
    }

    internal static void Apply(Control root)
    {
        if (root.IsDisposed) return;
        if (!Attached.TryGetValue(root, out _))
        {
            Attached.Add(root, new object());
            root.ControlAdded += (_, args) => { if (args.Control is { } child) Apply(child); };
            if (root is Form attachedForm)
                attachedForm.HandleCreated += (_, _) => ApplyTitleBar(attachedForm);
            if (root is TabControl tabs && tabs.DrawMode != TabDrawMode.OwnerDrawFixed)
            {
                tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
                tabs.DrawItem += (_, args) => PaintTab(tabs, args);
            }
        }
        root.BackColor = UiColors.MapColor(root.BackColor, foreground: false);
        root.ForeColor = UiColors.MapColor(root.ForeColor, foreground: true);
        if (root is ComboBox or TextBoxBase or ListBox)
        {
            if (root.BackColor.ToArgb() != UiColors.ErrorSurface.ToArgb()) root.BackColor = UiColors.Surface;
            root.ForeColor = UiColors.DialogText;
        }
        if (root is Button button && button.FlatStyle == FlatStyle.Flat)
        {
            var hover = button.FlatAppearance.MouseOverBackColor;
            var pressed = button.FlatAppearance.MouseDownBackColor;
            button.FlatAppearance.MouseOverBackColor = hover.IsEmpty ? UiColors.InformationSurface : UiColors.MapColor(hover, false);
            button.FlatAppearance.MouseDownBackColor = pressed.IsEmpty ? UiColors.InformationSurface : UiColors.MapColor(pressed, false);
            if (button.BackColor.ToArgb() == UiColors.Selection.ToArgb())
            {
                button.ForeColor = UiColors.SelectionText;
                button.FlatAppearance.MouseOverBackColor = UiColors.Selection;
                button.FlatAppearance.MouseDownBackColor = UiColors.Selection;
            }
        }
        if (root is DataGridView grid)
        {
            grid.BackgroundColor = UiColors.Surface;
            grid.GridColor = UiColors.Outline;
            grid.DefaultCellStyle.BackColor = UiColors.Surface;
            grid.DefaultCellStyle.ForeColor = UiColors.DialogText;
            grid.DefaultCellStyle.SelectionBackColor = UiColors.Selection;
            grid.DefaultCellStyle.SelectionForeColor = UiColors.SelectionText;
            grid.AlternatingRowsDefaultCellStyle.BackColor = UiColors.AlternateRow;
            grid.ColumnHeadersDefaultCellStyle.BackColor = UiColors.GridHeader;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = UiColors.DialogText;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = UiColors.GridHeader;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = UiColors.DialogText;
        }
        if (root is ToolStrip strip)
        {
            strip.BackColor = UiColors.Surface;
            strip.ForeColor = UiColors.DialogText;
            strip.Renderer = new ToolStripProfessionalRenderer(new AppearanceColorTable());
            foreach (ToolStripItem item in strip.Items)
            {
                item.ForeColor = UiColors.DialogText;
                item.BackColor = UiColors.Surface;
                if (item is ToolStripDropDownItem dropdown) Apply(dropdown.DropDown);
            }
        }
        if (root.ContextMenuStrip is { } contextMenu) Apply(contextMenu);
        foreach (Control child in root.Controls) Apply(child);
        if (root is Form form) ApplyTitleBar(form);
        root.Invalidate();
    }

    private static void PaintTab(TabControl tabs, DrawItemEventArgs args)
    {
        if (args.Index < 0 || args.Index >= tabs.TabPages.Count) return;
        var selected = args.Index == tabs.SelectedIndex;
        using var fill = new SolidBrush(selected ? UiColors.Surface : UiColors.Sidebar);
        args.Graphics.FillRectangle(fill, args.Bounds);
        TextRenderer.DrawText(args.Graphics, tabs.TabPages[args.Index].Text, tabs.Font, args.Bounds,
            selected ? UiColors.DialogAccent : UiColors.DialogText,
            TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
    }

    private static void ApplyTitleBar(Form form)
    {
        if (!form.IsHandleCreated) return;
        var dark = UseDarkTheme && !SystemInformation.HighContrast ? 1 : 0;
        _ = DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int));
        if (form.Visible)
        {
            // Control.Invalidate covers only the client area, not the native caption.
            const uint redrawFrameNow = 0x0001 | 0x0040 | 0x0100 | 0x0400;
            _ = RedrawWindow(form.Handle, nint.Zero, nint.Zero, redrawFrameNow);
        }
    }

    private sealed class AppearanceColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => UiColors.Surface;
        public override Color MenuBorder => UiColors.Outline;
        public override Color MenuItemSelected => UiColors.InformationSurface;
        public override Color MenuItemBorder => UiColors.Outline;
        public override Color ImageMarginGradientBegin => UiColors.Sidebar;
        public override Color ImageMarginGradientMiddle => UiColors.Sidebar;
        public override Color ImageMarginGradientEnd => UiColors.Sidebar;
        public override Color SeparatorDark => UiColors.Outline;
        public override Color SeparatorLight => UiColors.Surface;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RedrawWindow(nint window, nint updateRectangle, nint updateRegion, uint flags);
}
