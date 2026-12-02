using LanguageSwitcher.Settings;

namespace LanguageSwitcher.UI;

internal sealed class GeneralSettingsControl : UserControl
{
    private readonly RadioButton _automaticMode = new();
    private readonly RadioButton _manualMode = new();
    private readonly RadioButton _disabledMode = new();
    private readonly CheckBox _autoStart = new();
    private readonly CheckBox _startMinimizedToTray = new();
    private readonly CheckBox _showAccessRequestNotifications = new();
    private readonly CheckBox _playBlockedHotkeySound = new();
    private readonly CheckBox _enableShortPhraseCorrection = new();
    private readonly CheckBox _darkTheme = new();
    private bool _loading;

    public GeneralSettingsControl()
    {
        Dock = DockStyle.Fill;
        AutoScroll = true;
        Margin = Padding.Empty;
        UiControlFactory.SetOwnedFont(this, UiFonts.CreateBody());

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = new Padding(0, 0, UiSpacing.Small, 0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0F));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var main = CreateColumn();
        var secondary = CreateColumn();
        layout.SuspendLayout();
        main.SuspendLayout();
        secondary.SuspendLayout();

        var mode = new SettingsCard("Режим работы", glyph: DialogGlyphs.Settings);
        main.Controls.Add(mode);
        var modeHelp = UiControlFactory.CreateHelpLabel(
            "Этот режим используется для приложений без отдельного профиля.");
        modeHelp.Margin =
            new Padding(0, 0, 0, UiSpacing.Small);
        mode.Controls.Add(modeHelp);

        var modes = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Top,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Margin = Padding.Empty
        };
        ConfigureMode(
            _automaticMode,
            "Автоматически исправлять",
            tabIndex: 0);
        ConfigureMode(
            _manualMode,
            "Только ручное исправление",
            tabIndex: 1);
        ConfigureMode(
            _disabledMode,
            "Не обрабатывать ввод",
            tabIndex: 2);
        modes.Controls.Add(_automaticMode);
        modes.Controls.Add(_manualMode);
        modes.Controls.Add(_disabledMode);
        mode.Controls.Add(modes);

        var appearance = new SettingsCard("Оформление", glyph: DialogGlyphs.Theme);
        _darkTheme.AutoSize = true;
        _darkTheme.Text = "Тёмная тема";
        _darkTheme.Margin = Padding.Empty;
        _darkTheme.CheckedChanged += OnValueChanged;
        appearance.Controls.Add(_darkTheme);
        secondary.Controls.Add(appearance);

        _enableShortPhraseCorrection.AutoSize = true;
        _enableShortPhraseCorrection.Text =
            "Исправлять короткие русские слова по контексту";
        _enableShortPhraseCorrection.Margin = new Padding(0, UiSpacing.Normal, 0, 0);
        _enableShortPhraseCorrection.TabIndex = 3;
        _enableShortPhraseCorrection.CheckedChanged += OnValueChanged;
        mode.Controls.Add(_enableShortPhraseCorrection);

        var recognitionHelp = UiControlFactory.CreateHelpLabel(
            "Срабатывает только перед уверенно распознанным русским словом.");
        recognitionHelp.Margin =
            new Padding(0, UiSpacing.Small, 0, 0);
        mode.Controls.Add(recognitionHelp);

        var launch = new SettingsCard("Запуск", glyph: DialogGlyphs.Play);
        main.Controls.Add(launch);
        _autoStart.AutoSize = true;
        _autoStart.Text = "Запускать KL Corrector вместе с Windows";
        _autoStart.Margin = Padding.Empty;
        _autoStart.TabIndex = 4;
        _autoStart.CheckedChanged += OnValueChanged;
        launch.Controls.Add(_autoStart);

        _startMinimizedToTray.AutoSize = true;
        _startMinimizedToTray.Text = "Сворачивать в трей при запуске";
        _startMinimizedToTray.Margin =
            new Padding(0, UiSpacing.Small, 0, 0);
        _startMinimizedToTray.TabIndex = 5;
        _startMinimizedToTray.CheckedChanged += OnValueChanged;
        launch.Controls.Add(_startMinimizedToTray);

        var notifications = new SettingsCard("Уведомления", glyph: DialogGlyphs.Notifications);
        secondary.Controls.Add(notifications);

        _showAccessRequestNotifications.AutoSize = true;
        _showAccessRequestNotifications.Text =
            "Уведомлять о запросах доступа";
        _showAccessRequestNotifications.Margin = Padding.Empty;
        _showAccessRequestNotifications.TabIndex = 6;
        _showAccessRequestNotifications.CheckedChanged += OnValueChanged;
        notifications.Controls.Add(_showAccessRequestNotifications);

        _playBlockedHotkeySound.AutoSize = true;
        _playBlockedHotkeySound.Text =
            "Звук при блокировке ручного исправления";
        _playBlockedHotkeySound.Margin =
            new Padding(0, UiSpacing.Small, 0, 0);
        _playBlockedHotkeySound.TabIndex = 7;
        _playBlockedHotkeySound.CheckedChanged += OnValueChanged;
        notifications.Controls.Add(_playBlockedHotkeySound);

        var secondaryCards = secondary.Controls.Cast<Control>().ToArray();
        bool? wasWide = null;
        (int Width, int Gap)? measuredColumns = null;
        var arrangementQueued = false;
        layout.Controls.Add(main, 0, 0);
        layout.Controls.Add(secondary, 1, 0);
        Controls.Add(layout);
        ClientSizeChanged += (_, _) => QueueColumnArrangement();
        DpiChangedAfterParent += (_, _) => QueueColumnArrangement();
        ArrangeColumns();
        secondary.ResumeLayout(false);
        main.ResumeLayout(false);
        layout.ResumeLayout(true);

        void QueueColumnArrangement()
        {
            if (arrangementQueued || IsDisposed || Disposing)
            {
                return;
            }

            if (!IsHandleCreated && FindForm()?.IsHandleCreated != true)
            {
                ArrangeColumns();
                return;
            }

            // A DPI transition changes scale and width in several steps.
            // Move cards only once the final client size is available.
            arrangementQueued = true;
            BeginInvoke(() =>
            {
                arrangementQueued = false;
                if (!IsDisposed && !Disposing)
                {
                    ArrangeColumns();
                }
            });
        }

        void ArrangeColumns()
        {
            var wide = ClientSize.Width >= 740 * DeviceDpi / 96;
            var width = GetContentWidth();
            var gap = wide ? UiSpacing.Small * DeviceDpi / 96 : 0;
            var columns = (Width: width, Gap: gap);
            var moveCards = wasWide != wide;
            if (!moveCards && measuredColumns == columns)
            {
                return;
            }

            wasWide = wide;
            measuredColumns = columns;
            layout.SuspendLayout();
            main.SuspendLayout();
            secondary.SuspendLayout();
            try
            {
                // The viewport already constrains the width. Let WinForms
                // measure card heights without repeatedly negotiating column widths.
                var primaryWidth = wide ? width / 2 : width;
                layout.ColumnStyles[0].Width = primaryWidth;
                layout.ColumnStyles[1].Width = width - primaryWidth;
                main.Margin = new Padding(0, 0, gap, 0);
                main.ColumnStyles[0].Width = Math.Max(0, primaryWidth - gap);
                secondary.ColumnStyles[0].Width = width - primaryWidth;
                if (moveCards)
                {
                    foreach (var card in secondaryCards)
                    {
                        (wide ? secondary : main).Controls.Add(card);
                    }

                    secondary.Visible = wide;
                }
            }
            finally
            {
                layout.ResumeLayout(true);
                secondary.ResumeLayout(true);
                main.ResumeLayout(true);
            }
        }

        int GetContentWidth() => Math.Max(0, ClientSize.Width - layout.Padding.Horizontal);
    }

    private static TableLayoutPanel CreateColumn()
    {
        var column = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = Padding.Empty
        };
        column.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0F));
        return column;
    }

    public event Action? Changed;

    public ApplicationCorrectionMode DefaultMode =>
        _automaticMode.Checked
            ? ApplicationCorrectionMode.Automatic
            : _manualMode.Checked
                ? ApplicationCorrectionMode.ManualOnly
                : ApplicationCorrectionMode.Disabled;

    public bool AutoStart => _autoStart.Checked;

    public bool StartMinimizedToTray =>
        _startMinimizedToTray.Checked;

    public bool ShowAccessRequestNotifications =>
        _showAccessRequestNotifications.Checked;

    public bool PlayBlockedHotkeySound =>
        _playBlockedHotkeySound.Checked;

    public bool EnableShortPhraseCorrection =>
        _enableShortPhraseCorrection.Checked;

    public bool UseDarkTheme => _darkTheme.Checked;

    public void LoadValues(
        ApplicationCorrectionMode defaultMode,
        bool autoStart,
        bool startMinimizedToTray,
        bool showAccessRequestNotifications,
        bool playBlockedHotkeySound,
        bool enableShortPhraseCorrection,
        bool useDarkTheme = false)
    {
        _loading = true;
        try
        {
            _automaticMode.Checked =
                defaultMode == ApplicationCorrectionMode.Automatic;
            _manualMode.Checked =
                defaultMode == ApplicationCorrectionMode.ManualOnly;
            _disabledMode.Checked =
                defaultMode == ApplicationCorrectionMode.Disabled;
            _autoStart.Checked = autoStart;
            _startMinimizedToTray.Checked = startMinimizedToTray;
            _showAccessRequestNotifications.Checked =
                showAccessRequestNotifications;
            _playBlockedHotkeySound.Checked = playBlockedHotkeySound;
            _enableShortPhraseCorrection.Checked =
                enableShortPhraseCorrection;
            _darkTheme.Checked = useDarkTheme;
        }
        finally
        {
            _loading = false;
        }
    }

    private void ConfigureMode(
        RadioButton radioButton,
        string text,
        int tabIndex)
    {
        radioButton.AutoSize = true;
        radioButton.Text = text;
        radioButton.Margin = Padding.Empty;
        radioButton.TabIndex = tabIndex;
        radioButton.CheckedChanged += OnValueChanged;
    }

    private void OnValueChanged(object? sender, EventArgs eventArgs)
    {
        if (!_loading && sender is not RadioButton { Checked: false })
        {
            Changed?.Invoke();
        }
    }
}
