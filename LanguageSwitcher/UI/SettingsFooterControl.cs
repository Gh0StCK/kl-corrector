namespace LanguageSwitcher.UI;

internal sealed class SettingsFooterControl : UserControl
{
    private readonly Label _status = new();
    private readonly Button _dataButton =
        new SettingsButton("Импорт и экспорт ▾");
    private readonly ContextMenuStrip _dataMenu = new();

    public SettingsFooterControl()
    {
        AutoSize = true;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(
            new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        ConfigureDataMenu();
        _dataMenu.Opening += (_, _) => UiAppearance.Apply(_dataMenu);
        _dataButton.TabIndex = 0;
        _dataButton.Margin = Padding.Empty;
        _dataButton.Click += (_, _) =>
            _dataMenu.Show(
                _dataButton,
                new Point(0, _dataButton.Height));
        layout.Controls.Add(_dataButton, 0, 0);

        _status.AutoEllipsis = true;
        _status.Dock = DockStyle.Fill;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Margin = new Padding(
            UiSpacing.Normal,
            0,
            UiSpacing.Normal,
            0);
        layout.Controls.Add(_status, 1, 0);

        Controls.Add(layout);
        SetSaveError(null);
    }

    public event Action? ImportRequested;

    public event Action? ExportRequested;

    public void SetSaveError(string? error)
    {
        _status.Text = error ?? "Настройки сохраняются автоматически";
        _status.ForeColor = error is null ? UiColors.SecondaryText : UiColors.Error;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _dataMenu.Dispose();
        }

        base.Dispose(disposing);
    }

    private void ConfigureDataMenu()
    {
        _dataMenu.Items.Add(
            "Импортировать настройки…",
            image: null,
            (_, _) => ImportRequested?.Invoke());
        _dataMenu.Items.Add(
            "Экспортировать настройки…",
            image: null,
            (_, _) => ExportRequested?.Invoke());
    }
}
