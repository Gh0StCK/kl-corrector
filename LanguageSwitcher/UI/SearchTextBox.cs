namespace LanguageSwitcher.UI;

internal sealed class SearchTextBox : TextBox
{
    private const int WmPaint = 0x000F;
    private const int WmPrint = 0x0317;
    private const int WmPrintClient = 0x0318;

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (message.Msg is not (WmPaint or WmPrint or WmPrintClient) ||
            message.Msg == WmPaint && !Focused ||
            TextLength != 0 || string.IsNullOrEmpty(PlaceholderText) || ClientSize.Width <= 0)
        {
            return;
        }

        // Keep the native editor and caret. The empty-field hint is decorative only,
        // including when Windows asks the control to render to a bitmap.
        var printing = message.Msg is WmPrint or WmPrintClient;
        if (printing && message.WParam == nint.Zero)
        {
            return;
        }
        using var graphics = printing ? Graphics.FromHdc(message.WParam) : Graphics.FromHwnd(Handle);
        var bounds = ClientRectangle;
        if (message.Msg == WmPrint)
        {
            bounds.Offset((Width - ClientSize.Width) / 2, (Height - ClientSize.Height) / 2);
        }
        var inset = Math.Max(1, DeviceDpi / 96);
        bounds.Inflate(-inset, 0);
        TextRenderer.DrawText(graphics, PlaceholderText, Font, bounds,
            SystemInformation.HighContrast ? SystemColors.WindowText : UiColors.DialogMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}
