namespace LanguageSwitcher.UI;

internal sealed class SettingsFooterControl : UserControl
{
    private readonly Label _status = new();
    private readonly Button _dataButton =
        new SettingsButton("Импорт и экспорт ▾");
    private readonly Button _cancelButton =
        new SettingsButton("Отменить изменения");
    private readonly Button _saveButton =
        new SettingsButton("Сохранить", primary: true);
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
            ColumnCount = 3,
            RowCount = 1,
            Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(
            new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100F));
        layout.ColumnStyles.Add(
            new ColumnStyle(SizeType.AutoSize));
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

        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty
        };
        _cancelButton.TabIndex = 1;
        _cancelButton.Click += (_, _) =>
            CancelChangesRequested?.Invoke();
        _saveButton.TabIndex = 2;
        _saveButton.Margin = Padding.Empty;
        _saveButton.Click += (_, _) => SaveRequested?.Invoke();
        actions.Controls.Add(_cancelButton);
        actions.Controls.Add(_saveButton);
        layout.Controls.Add(actions, 2, 0);

        Controls.Add(layout);
        SetChangeState(dirty: false, valid: true);
    }

    public event Action? ImportRequested;

    public event Action? ExportRequested;

    public event Action? CancelChangesRequested;

    public event Action? SaveRequested;

    public Button SaveButton => _saveButton;

    public void SetChangeState(bool dirty, bool valid)
    {
        _cancelButton.Enabled = dirty;
        _saveButton.Enabled = dirty && valid;

        if (!valid)
        {
            _status.Text = "Исправьте ошибки перед сохранением";
            _status.ForeColor = UiColors.Error;
        }
        else if (dirty)
        {
            _status.Text = "Есть несохранённые изменения";
            _status.ForeColor = UiColors.Warning;
        }
        else
        {
            _status.Text = "Все изменения сохранены";
            _status.ForeColor = UiColors.SecondaryText;
        }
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
            "Экспортировать сохранённые настройки…",
            image: null,
            (_, _) => ExportRequested?.Invoke());
    }
}
