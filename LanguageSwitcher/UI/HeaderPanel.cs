namespace LanguageSwitcher.UI;

internal enum HeaderState
{
    Running,
    Paused,
    Error
}

internal sealed class HeaderPanel : TableLayoutPanel
{
    private readonly StatusIndicator _stateDot = new();
    private readonly Label _stateText = new();
    private readonly SettingsCard _stateLine = new() { Dock = DockStyle.None, ShowOutline = false, PillShape = true };
    private readonly SettingsButton _pause = new("Продолжить")
    {
        Anchor = AnchorStyles.Right,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        CausesValidation = false,
        MinimumSize = new Size(0, 28),
        Margin = new Padding(UiSpacing.Small, 0, 0, 0)
    };

    public HeaderPanel()
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Anchor = AnchorStyles.Right | AnchorStyles.Top;
        Margin = Padding.Empty;

        ColumnCount = 2;
        RowCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var stateLine = _stateLine;
        stateLine.AutoSize = true;
        stateLine.Anchor = AnchorStyles.Right;
        stateLine.ColumnCount = 2;
        stateLine.RowCount = 1;
        stateLine.Margin = Padding.Empty;
        stateLine.Padding = new Padding(UiSpacing.Information, UiSpacing.Small / 2,
            UiSpacing.Information, UiSpacing.Small / 2);
        stateLine.ColumnStyles.Add(
            new ColumnStyle(SizeType.AutoSize));
        stateLine.ColumnStyles.Add(
            new ColumnStyle(SizeType.AutoSize));
        stateLine.RowStyles.Add(
            new RowStyle(SizeType.AutoSize));

        _stateDot.Anchor = AnchorStyles.None;
        _stateDot.Margin = new Padding(0, 0, 5, 0);
        _stateText.AutoSize = true;
        _stateText.BackColor = Color.Transparent;
        _stateText.Anchor = AnchorStyles.None;
        UiControlFactory.SetOwnedFont(_stateText, new Font("Segoe UI", 10.5F));
        _stateText.Margin = Padding.Empty;
        stateLine.Controls.Add(_stateDot, 0, 0);
        stateLine.Controls.Add(_stateText, 1, 0);

        Controls.Add(stateLine, 0, 0);
        _pause.Click += (_, _) => PauseToggleRequested?.Invoke();
        Controls.Add(_pause, 1, 0);

        SetStatus(HeaderState.Paused);
    }

    public event Action? PauseToggleRequested;

    internal static string GetStatusText(HeaderState state) => state switch
    {
        HeaderState.Running => "Работает",
        HeaderState.Error => "Ошибка",
        _ => "На паузе"
    };

    internal static string GetPauseCommandText(HeaderState state) => state switch
    {
        HeaderState.Running => "Пауза",
        HeaderState.Error => "Повторить",
        _ => "Продолжить"
    };

    public void SetStatus(HeaderState state)
    {
        _stateText.Text = GetStatusText(state);
        _stateDot.ForeColor = state switch
        {
            HeaderState.Running => UiColors.Running,
            HeaderState.Error => UiColors.Error,
            _ => UiColors.Paused
        };
        _pause.Text = GetPauseCommandText(state);
        _stateLine.BackColor = state == HeaderState.Running
            ? UiColors.SuccessSurface : UiColors.Sidebar;
    }
}

internal sealed class StatusIndicator : Control
{
    public StatusIndicator()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
        Size = new Size(7, 7);
        TabStop = false;
        AccessibleRole = AccessibleRole.Graphic;
        AccessibleName = "Состояние программы";
    }

    protected override void OnForeColorChanged(EventArgs eventArgs)
    {
        base.OnForeColorChanged(eventArgs);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        eventArgs.Graphics.SmoothingMode =
            System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        var diameter = Math.Max(
            1F,
            Math.Min(ClientSize.Width, ClientSize.Height) - 1F);
        var left = (ClientSize.Width - diameter) / 2F;
        var top = (ClientSize.Height - diameter) / 2F;
        using var brush = new SolidBrush(ForeColor);
        eventArgs.Graphics.FillEllipse(
            brush,
            left,
            top,
            diameter,
            diameter);
    }
}
