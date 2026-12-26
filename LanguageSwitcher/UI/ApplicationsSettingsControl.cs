using System.IO;
using LanguageSwitcher.Input;
using LanguageSwitcher.Settings;

namespace LanguageSwitcher.UI;

internal sealed class ApplicationsSettingsControl : UserControl
{
    private static readonly ModeOption[] ModeOptions =
    [
        new(
            ProfileModeSelection.Automatic,
            "Автоматически исправлять"),
        new(
            ProfileModeSelection.ManualOnly,
            "Только ручное исправление"),
        new(
            ProfileModeSelection.Disabled,
            "Не обрабатывать ввод")
    ];

    private static readonly AccessOption[] AccessOptions =
    [
        new(
            AccessSelection.Ask,
            "Спрашивать"),
        new(
            AccessSelection.Block,
            "Блокировать"),
        new(
            AccessSelection.Allow,
            "Разрешить")
    ];

    private readonly PictureBox _currentIcon = new();
    private readonly ComboBox _applicationPicker = new();
    private readonly Label _currentProcessName = new();
    private readonly Label _currentMode = new();
    private readonly Label _currentAccessState = new();
    private readonly Button _addButton =
        new SettingsButton("Добавить профиль", primary: true, glyph: DialogGlyphs.Add);
    private readonly TableLayoutPanel _pendingNotice = new();
    private readonly Label _pendingNoticeTitle = new();
    private readonly Label _pendingNoticeTarget = new();
    private readonly Button _resolvePendingButton =
        new SettingsButton("Решить…", glyph: DialogGlyphs.Warning);
    private readonly TableLayoutPanel _layout = new();
    private readonly DataGridView _grid = new();
    private readonly SearchTextBox _profileSearch = new();
    private readonly ComboBox _accessFilter = new();
    private readonly Label _profileCount = new();
    private readonly Button _deleteButton =
        new SettingsButton("Удалить настройки", glyph: DialogGlyphs.Delete);
    private readonly ToolTip _toolTip = new();
    private readonly List<ApplicationChoice> _applicationChoices = [];
    private LanguageSwitcherSettingsSnapshot _savedSettings = new();
    private bool _loading;
    private bool _loadingApplicationPicker;
    private bool _filteringProfiles;
    private AccessSelection _accessBeforeEdit = AccessSelection.Ask;
    private int _lastPendingApplicationCount;
    private bool _hasCurrentIcon;
    private string? _currentIconSource;

    public ApplicationsSettingsControl()
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        UiControlFactory.SetOwnedFont(this, UiFonts.CreateBody());

        _layout.ColumnCount = 1;
        _layout.RowCount = 4;
        _layout.Margin = Padding.Empty;
        _layout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100F));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        _layout.Controls.Add(UiControlFactory.CreateHelpLabel(
            "Доступ относится только к полям, безопасность которых Windows не определила. " +
            "Парольные поля защищены."), 0, 0);
        _layout.Controls.Add(CreatePendingNotice(), 0, 1);
        _addButton.TabIndex = 1;
        _addButton.Click += (_, _) => AddProfileRequested?.Invoke();
        _deleteButton.Enabled = false;
        _deleteButton.TabIndex = 2;
        _deleteButton.Click += (_, _) =>
            RemoveSelectedApplicationSettings();
        _toolTip.SetToolTip(
            _deleteButton,
            "Удаляет профиль режима и сохранённое решение о доступе. " +
            "Изменение применяется после сохранения.");
        _layout.Controls.Add(CreateCurrentApplicationCard(), 0, 2);

        ConfigureGrid();
        _grid.Margin = new Padding(0, UiSpacing.Small, 0, 0);
        var profilesCard = CreateProfilesCard();
        _layout.Controls.Add(profilesCard, 0, 3);

        UiControlFactory.FillScrollablePage(this, _layout, minimumHeight: 400,
            minimumContentHeight: () => _layout.Controls.Cast<Control>().Take(3)
                .Where(control => control != _pendingNotice || _lastPendingApplicationCount > 0)
                .Sum(control => control.Height + control.Margin.Vertical) +
                profilesCard.Padding.Vertical + profilesCard.Margin.Vertical +
                profilesCard.Controls[0].Height + profilesCard.Controls[0].Margin.Vertical +
                Math.Max(80 * DeviceDpi / 96, _grid.ColumnHeadersHeight + _grid.RowTemplate.Height));
        RebindApplicationPicker(selectedKey: null);
        RefreshEmptyState();
    }

    public event Action? Changed;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<bool>? ConfirmRemoval { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Action<UnverifiedInputDialog>? ConfirmAccess { get; set; }

    public event Action? AddProfileRequested;

    public event Action<ForegroundApplicationIdentity>? AccessRequested;

    public event Action? ApplicationChoicesRefreshRequested;

    public event Action? ApplicationSelectionChanged;

    public event Action<int>? PendingApplicationCountChanged;

    public string? CurrentApplication { get; private set; }

    public string? CurrentExecutablePath { get; private set; }

    public ForegroundApplicationIdentity? CurrentApplicationIdentity
    {
        get;
        private set;
    }

    public int PendingApplicationCount =>
        _applicationChoices.Count(choice => choice.RequiresDecision);

    public void SetSavedSettings(LanguageSwitcherSettingsSnapshot settings)
    {
        if (ReferenceEquals(_savedSettings, settings))
        {
            return;
        }

        _savedSettings = settings;
        UpdateCurrentApplicationStatus(_applicationPicker.SelectedItem as ApplicationChoice);
    }

    public IReadOnlyList<ApplicationProfile> Profiles
    {
        get
        {
            var profiles = new List<ApplicationProfile>();
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (row.Tag is not ApplicationRowState state ||
                    !state.HasProfile ||
                    row.Cells[1].Value is not
                        ProfileModeSelection selection)
                {
                    continue;
                }

                profiles.Add(ToApplicationProfile(
                    state.ProcessName,
                    selection));
            }

            return profiles;
        }
    }

    public IReadOnlyList<UnverifiedInputApplication>
        UnverifiedInputApplications
    {
        get
        {
            var applications = new List<UnverifiedInputApplication>();
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (row.Tag is not ApplicationRowState state ||
                    row.Cells[2].Value is not AccessSelection selection ||
                    selection == AccessSelection.Ask)
                {
                    continue;
                }

                var decision = selection == AccessSelection.Allow
                    ? UnverifiedInputDecision.Allowed
                    : UnverifiedInputDecision.Blocked;
                if (decision == UnverifiedInputDecision.Allowed &&
                    state.ExecutablePath is null)
                {
                    throw new InvalidDataException(
                        $"Для разрешения приложения «{state.ProcessName}» " +
                        "сначала переключитесь в него и снова откройте настройки.");
                }

                applications.Add(new UnverifiedInputApplication(
                    state.ProcessName,
                    state.ExecutablePath,
                    decision));
            }

            return applications;
        }
    }

    public void LoadApplications(
        IEnumerable<ApplicationProfile> profiles,
        IEnumerable<UnverifiedInputApplication>
            unverifiedInputApplications)
    {
        _loading = true;
        try
        {
            _grid.Rows.Clear();
            foreach (var profile in profiles)
            {
                var name = LanguageSwitcherSettingsSnapshot.NormalizeApplication(profile.ProcessName);
                if (!_applicationChoices.Any(choice => string.Equals(
                        choice.Application.ProcessName, name, StringComparison.OrdinalIgnoreCase)))
                {
                    UpsertApplicationChoice(new ForegroundApplicationIdentity(0, profile.ProcessName, null), requiresDecision: false);
                }
                AddProfileRow(
                    profile.ProcessName,
                    profile.Mode);
            }

            foreach (var application in unverifiedInputApplications)
            {
                SetUnverifiedInputDecision(
                    application.ProcessName,
                    application.ExecutablePath,
                    application.Decision);
            }

            _grid.ClearSelection();
            _grid.CurrentCell = null;
            RebindApplicationPicker(
                CurrentApplicationIdentity is null
                    ? null
                    : GetApplicationKey(CurrentApplicationIdentity));
            RefreshEmptyState();
            RefreshButtons();
        }
        finally
        {
            _loading = false;
        }
    }

    public void SetCurrentApplication(string? processName)
    {
        SetCurrentApplication(
            string.IsNullOrWhiteSpace(processName)
                ? null
                : new ForegroundApplicationIdentity(
                    0,
                    processName,
                    null));
    }

    public void SetCurrentApplication(
        ForegroundApplicationIdentity? application)
    {
        if (application is null ||
            string.IsNullOrWhiteSpace(application.ProcessName))
        {
            SelectApplication(null);
            return;
        }

        AddDetectedApplication(
            application,
            requiresDecision: false,
            select: true);
    }

    public void AddDetectedApplication(
        ForegroundApplicationIdentity application,
        bool requiresDecision,
        bool select = false)
    {
        ArgumentNullException.ThrowIfNull(application);

        var choice = UpsertApplicationChoice(
            application,
            requiresDecision);

        RebindApplicationPicker(select ? choice.Key : null);
    }

    public void SetApplicationChoices(
        IEnumerable<ForegroundApplicationIdentity> applications)
    {
        ArgumentNullException.ThrowIfNull(applications);

        var selectedKey = CurrentApplicationIdentity is null
            ? null
            : GetApplicationKey(CurrentApplicationIdentity);
        _applicationChoices.RemoveAll(choice => !choice.RequiresDecision);
        foreach (var application in applications)
        {
            UpsertApplicationChoice(
                application,
                requiresDecision: false);
        }

        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.Tag is ApplicationRowState { HasProfile: true } profile &&
                !_applicationChoices.Any(choice => string.Equals(
                    choice.Application.ProcessName, profile.ProcessName, StringComparison.OrdinalIgnoreCase)))
            {
                UpsertApplicationChoice(new ForegroundApplicationIdentity(
                    0, profile.ProcessName, profile.ExecutablePath), requiresDecision: false);
            }
        }

        RebindApplicationPicker(selectedKey);
    }

    public void SetPendingApplications(
        IEnumerable<ForegroundApplicationIdentity> applications)
    {
        ArgumentNullException.ThrowIfNull(applications);
        var selectedKey = CurrentApplicationIdentity is null
            ? null
            : GetApplicationKey(CurrentApplicationIdentity);
        foreach (var choice in _applicationChoices)
        {
            choice.RequiresDecision = false;
        }

        foreach (var application in applications)
        {
            UpsertApplicationChoice(application, requiresDecision: true);
        }

        RebindApplicationPicker(selectedKey);
    }

    public void MarkApplicationResolved(
        ForegroundApplicationIdentity application)
    {
        var key = GetApplicationKey(application);
        var choice = _applicationChoices.FirstOrDefault(existing =>
            string.Equals(
                existing.Key,
                key,
                StringComparison.OrdinalIgnoreCase));
        if (choice is null)
        {
            return;
        }

        choice.RequiresDecision = false;
        RebindApplicationPicker(key);
    }

    private void SelectApplication(ApplicationChoice? choice)
    {
        CurrentApplicationIdentity = choice?.Application;
        CurrentApplication = choice?.Application.ProcessName;
        CurrentExecutablePath = choice?.Application.ExecutablePath;

        if (choice is null)
        {
            _currentProcessName.Text = string.Empty;
            UpdateCurrentApplicationStatus(choice);
            SetCurrentApplicationIcon(executablePath: null);
            UpdateCurrentApplicationToolTips();
            RefreshButtons();
            ApplicationSelectionChanged?.Invoke();
            return;
        }

        var existing = FindRow(CurrentApplication!);
        if (existing?.Tag is ApplicationRowState state &&
            existing.Cells[2].Value is AccessSelection.Ask &&
            CurrentExecutablePath is not null)
        {
            state.ExecutablePath = CurrentExecutablePath;
            existing.Cells[0].ToolTipText = CurrentExecutablePath;
        }

        _currentProcessName.Text = CurrentExecutablePath ??
            $"{CurrentApplication}.exe";
        UpdateCurrentApplicationStatus(choice);
        SetCurrentApplicationIcon(CurrentExecutablePath);
        UpdateCurrentApplicationToolTips();
        RefreshButtons();
        ApplicationSelectionChanged?.Invoke();
    }

    private void UpdateCurrentApplicationStatus(ApplicationChoice? choice)
    {
        if (choice is null)
        {
            _currentMode.Text = string.Empty;
            _currentAccessState.Text = string.Empty;
            return;
        }

        var processName = choice.Application.ProcessName;
        var mode = ToProfileModeSelection(_savedSettings.GetApplicationMode(processName));
        var scope = _savedSettings.ApplicationProfiles.Any(profile =>
            string.Equals(profile.ProcessName, processName, StringComparison.OrdinalIgnoreCase))
            ? "профиль"
            : "общий";
        _currentMode.Text = $"Сохранённый режим ({scope}): " +
            ModeOptions.First(option => option.Value == mode).Text;

        var access = _savedSettings.GetUnverifiedInputDecision(
            processName, choice.Application.ExecutablePath);
        var pending = access is null && choice.RequiresDecision;
        _currentAccessState.Text = access switch
        {
            UnverifiedInputDecision.Allowed => "Неопределённые поля: разрешено.",
            UnverifiedInputDecision.Blocked => "Неопределённые поля: заблокировано.",
            _ when pending => "Требуется решение: тип поля не определён.",
            _ => "Неопределённые поля: спрашивать."
        };
        _currentAccessState.ForeColor = pending ? UiColors.Warning : UiColors.SecondaryText;
    }

    public void AddCurrentProfile()
    {
        if (CurrentApplication is null)
        {
            return;
        }

        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.Tag is ApplicationRowState state &&
                string.Equals(
                    state.ProcessName,
                    CurrentApplication,
                    StringComparison.OrdinalIgnoreCase))
            {
                if (!state.HasProfile)
                {
                    state.ExecutablePath ??= CurrentExecutablePath;
                    row.Cells[0].ToolTipText =
                        state.ExecutablePath ?? string.Empty;
                    row.Cells[1].Value =
                        ProfileModeSelection.Automatic;
                }

                row.Selected = true;
                _grid.CurrentCell = row.Cells[1];
                RefreshButtons();
                return;
            }
        }

        var index = AddProfileRow(
            CurrentApplication,
            ApplicationCorrectionMode.Automatic,
            CurrentExecutablePath);
        _grid.ClearSelection();
        _grid.Rows[index].Selected = true;
        _grid.CurrentCell = _grid.Rows[index].Cells[1];
        RefreshEmptyState();
        RefreshButtons();
        Changed?.Invoke();
    }

    public void SetUnverifiedInputDecision(
        string processName,
        string? executablePath,
        UnverifiedInputDecision decision)
    {
        var wasLoading = _loading;
        _loading = true;
        try
        {
            var normalized =
                LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                    processName);
            var choice = UpsertApplicationChoice(
                new ForegroundApplicationIdentity(
                    0,
                    normalized,
                    executablePath),
                requiresDecision: false);
            choice.RequiresDecision = false;
            var row = FindRow(normalized);
            if (row is null)
            {
                var index = AddApplicationRow(
                    normalized,
                    executablePath,
                    hasProfile: true,
                    ApplicationCorrectionMode.Automatic,
                    ToAccessSelection(decision));
                row = _grid.Rows[index];
            }
            else if (row.Tag is ApplicationRowState state)
            {
                state.ExecutablePath =
                    LanguageSwitcherSettingsSnapshot.NormalizeExecutablePath(
                        executablePath);
                row.Cells[0].ToolTipText =
                    state.ExecutablePath ?? string.Empty;
                if (!state.HasProfile)
                {
                    state.HasProfile = true;
                    SetModeCell(
                        row,
                        ProfileModeSelection.Automatic);
                }

                row.Cells[2].Value = ToAccessSelection(decision);
            }

            RefreshEmptyState();
            RefreshButtons();
            RebindApplicationPicker(choice.Key);
        }
        finally
        {
            _loading = wasLoading;
        }
    }

    private Control CreateCurrentApplicationCard()
    {
        var card = new SettingsCard
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, UiSpacing.Small),
            Padding = new Padding(UiSpacing.Normal),
            BackColor = UiColors.Surface
        };
        card.ColumnStyles.Clear();
        card.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _currentIcon.Size = new Size(40, 40);
        _currentIcon.SizeMode = PictureBoxSizeMode.CenterImage;
        _currentIcon.Anchor = AnchorStyles.Left;
        _currentIcon.Margin =
            new Padding(0, 0, UiSpacing.Information, 0);
        _currentIcon.TabStop = false;
        card.Controls.Add(_currentIcon, 0, 0);

        var applicationInfo = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Margin = Padding.Empty
        };
        applicationInfo.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100F));
        applicationInfo.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        applicationInfo.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        applicationInfo.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        applicationInfo.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        applicationInfo.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var detectedTitle = new Label
        {
            AutoSize = true,
            Text = "Обнаруженные приложения",
            ForeColor = UiColors.DialogText,
            Margin = new Padding(0, 0, 0, UiSpacing.Small)
        };
        UiControlFactory.SetOwnedFont(detectedTitle, new Font(Font.FontFamily, 13F, FontStyle.Bold));
        applicationInfo.Controls.Add(detectedTitle);

        _applicationPicker.Dock = DockStyle.Fill;
        _applicationPicker.AccessibleName = "Обнаруженные приложения";
        _applicationPicker.DropDownStyle = ComboBoxStyle.DropDownList;
        _applicationPicker.IntegralHeight = false;
        _applicationPicker.MaxDropDownItems = 14;
        _applicationPicker.TabIndex = 0;
        _applicationPicker.Margin = Padding.Empty;
        _applicationPicker.DropDown += (_, _) =>
            ApplicationChoicesRefreshRequested?.Invoke();
        _applicationPicker.SelectedIndexChanged += (_, _) =>
        {
            if (!_loadingApplicationPicker)
            {
                SelectApplication(
                    _applicationPicker.SelectedItem as ApplicationChoice);
                UpdatePendingNotice();
            }
        };
        applicationInfo.Controls.Add(_applicationPicker);

        ConfigureEllipsizedLabel(_currentProcessName);
        _currentProcessName.SizeChanged +=
            (_, _) => UpdateCurrentApplicationToolTips();
        _currentProcessName.ForeColor = UiColors.SecondaryText;
        _currentProcessName.Margin = new Padding(0, 2, 0, 0);
        applicationInfo.Controls.Add(_currentProcessName);

        _currentMode.AutoSize = true;
        _currentMode.Dock = DockStyle.Fill;
        _currentMode.Margin = new Padding(0, 4, 0, 0);
        applicationInfo.Controls.Add(_currentMode);

        _currentAccessState.AutoSize = true;
        _currentAccessState.Dock = DockStyle.Fill;
        _currentAccessState.ForeColor = UiColors.SecondaryText;
        _currentAccessState.Margin = new Padding(0, 4, 0, 0);
        applicationInfo.Controls.Add(_currentAccessState);
        card.Controls.Add(applicationInfo, 1, 0);

        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, UiSpacing.Normal, 0, 0)
        };
        _addButton.Margin =
            new Padding(0, 0, UiSpacing.Small, 0);
        _deleteButton.Margin = Padding.Empty;
        actions.Controls.Add(_addButton);
        actions.Controls.Add(_deleteButton);
        card.Controls.Add(actions, 0, 1);
        card.SetColumnSpan(actions, 2);
        return card;
    }

    private Control CreateProfilesCard()
    {
        var card = new SettingsCard(fill: true) { RowCount = 2, Margin = Padding.Empty };
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        var toolbar = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, UiSpacing.Small)
        };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));
        toolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var filters = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            WrapContents = true,
            Margin = Padding.Empty
        };

        _profileSearch.PlaceholderText = "Поиск по профилям…";
        _profileSearch.AccessibleName = "Поиск по профилям приложений";
        _profileSearch.Dock = DockStyle.Fill;
        _profileSearch.Margin = new Padding(0, 0, UiSpacing.Small, 0);
        _profileSearch.TextChanged += (_, _) => RefreshProfileFilter();
        _accessFilter.AccessibleName = "Фильтр доступа";
        _accessFilter.DropDownStyle = ComboBoxStyle.DropDownList;
        _accessFilter.Items.AddRange(["Все приложения", "Спрашивать", "Разрешено", "Заблокировано"]);
        _accessFilter.Width = 180;
        _accessFilter.SelectedIndex = 0;
        _accessFilter.Margin = new Padding(0, 0, UiSpacing.Small, 0);
        _accessFilter.SelectedIndexChanged += (_, _) => RefreshProfileFilter();
        _profileCount.AutoSize = true;
        _profileCount.Anchor = AnchorStyles.Left;
        _profileCount.ForeColor = UiColors.SecondaryText;
        _profileCount.Margin = new Padding(0, 0, UiSpacing.Small, 0);
        filters.Controls.Add(_accessFilter);
        filters.Controls.Add(_profileCount);
        var searchFrame = SettingsCard.FrameInput(_profileSearch);
        searchFrame.Dock = DockStyle.Fill;
        toolbar.Controls.Add(searchFrame, 0, 0);
        toolbar.Controls.Add(filters, 1, 0);
        var stacked = false;
        toolbar.SizeChanged += (_, _) => UpdateToolbarLayout();
        _profileSearch.FontChanged += (_, _) => UpdateToolbarLayout();
        filters.Layout += (_, _) => UpdateToolbarLayout();
        card.Controls.Add(toolbar, 0, 0);
        _grid.Margin = Padding.Empty;
        card.Controls.Add(_grid, 0, 1);
        return card;

        void UpdateToolbarLayout()
        {
            if (toolbar.ClientSize.Width <= 0)
                return;
            var searchWidth = TextRenderer.MeasureText(
                _profileSearch.PlaceholderText, _profileSearch.Font).Width +
                _profileSearch.Margin.Horizontal + UiSpacing.Normal;
            var filtersWidth = filters.Controls.Cast<Control>().Sum(control =>
                Math.Max(control.Width, control.GetPreferredSize(Size.Empty).Width) + control.Margin.Horizontal);
            var needsStack = searchWidth + filtersWidth > toolbar.ClientSize.Width;
            var filterColumnWidth = needsStack ? 0 : filtersWidth;
            if (stacked == needsStack && toolbar.ColumnStyles[1].Width == filterColumnWidth)
                return;
            stacked = needsStack;
            toolbar.SuspendLayout();
            toolbar.ColumnStyles[1].Width = filterColumnWidth;
            toolbar.SetColumnSpan(searchFrame, stacked ? 2 : 1);
            toolbar.SetCellPosition(filters, new TableLayoutPanelCellPosition(stacked ? 0 : 1, stacked ? 1 : 0));
            toolbar.SetColumnSpan(filters, stacked ? 2 : 1);
            toolbar.RowCount = stacked ? 2 : 1;
            toolbar.ResumeLayout(performLayout: true);
        }
    }

    private void ConfigureGrid()
    {
        UiControlFactory.ConfigureDialogGrid(_grid);
        _grid.ReadOnly = false;
        _grid.TabIndex = 3;
        _grid.EditMode = DataGridViewEditMode.EditProgrammatically;
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Приложение",
            ReadOnly = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 48F,
            SortMode = DataGridViewColumnSortMode.Automatic,
            DefaultCellStyle = new DataGridViewCellStyle
            {
                WrapMode = DataGridViewTriState.True,
                Padding = new Padding(4)
            }
        });
        _grid.Columns.Add(new DataGridViewComboBoxColumn
        {
            HeaderText = "Режим",
            ReadOnly = false,
            DataSource = ModeOptions,
            DisplayMember = nameof(ModeOption.Text),
            ValueMember = nameof(ModeOption.Value),
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 30F,
            FlatStyle = FlatStyle.Flat,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        _grid.Columns.Add(new DataGridViewComboBoxColumn
        {
            HeaderText = "Доступ к полям",
            ToolTipText = "Доступ к полям, безопасность которых Windows не определила",
            ReadOnly = false,
            DataSource = AccessOptions,
            DisplayMember = nameof(AccessOption.Text),
            ValueMember = nameof(AccessOption.Value),
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 22F,
            FlatStyle = FlatStyle.Flat,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });

        _grid.SelectionChanged += (_, _) => RefreshButtons();
        _grid.CellBeginEdit += (_, eventArgs) =>
        {
            if (eventArgs.ColumnIndex == 2 &&
                eventArgs.RowIndex >= 0 &&
                _grid.Rows[eventArgs.RowIndex].Cells[2].Value is
                    AccessSelection selection)
            {
                _accessBeforeEdit = selection;
            }
        };
        _grid.CellClick += (_, eventArgs) =>
        {
            if (eventArgs.ColumnIndex is 1 or 2 &&
                eventArgs.RowIndex >= 0)
            {
                OpenComboEditor(
                    eventArgs.RowIndex,
                    eventArgs.ColumnIndex);
            }
        };
        _grid.CellValueChanged += (_, eventArgs) =>
        {
            if (!_loading && eventArgs.ColumnIndex is 1 or 2 &&
                eventArgs.RowIndex >= 0 && eventArgs.RowIndex < _grid.Rows.Count &&
                _grid.Rows[eventArgs.RowIndex].Tag is ApplicationRowState)
            {
                if (eventArgs.ColumnIndex == 1 &&
                    eventArgs.RowIndex >= 0 &&
                    eventArgs.RowIndex < _grid.Rows.Count &&
                    _grid.Rows[eventArgs.RowIndex].Tag is
                        ApplicationRowState modeState &&
                    _grid.Rows[eventArgs.RowIndex].Cells[1].Value is
                        ProfileModeSelection modeSelection)
                {
                    modeState.HasProfile = true;
                }

                if (eventArgs.ColumnIndex == 2 &&
                    eventArgs.RowIndex >= 0 &&
                    eventArgs.RowIndex < _grid.Rows.Count &&
                    _grid.Rows[eventArgs.RowIndex].Tag is
                        ApplicationRowState accessState &&
                    _grid.Rows[eventArgs.RowIndex].Cells[2].Value is
                        AccessSelection.Allow &&
                    _accessBeforeEdit != AccessSelection.Allow)
                {
                    var executablePath = accessState.ExecutablePath ??
                        (string.Equals(CurrentApplication, accessState.ProcessName, StringComparison.OrdinalIgnoreCase)
                            ? CurrentExecutablePath
                            : null);
                    using var dialog = new UnverifiedInputDialog(
                        $"{accessState.ProcessName}.exe",
                        executablePath);
                    if (ConfirmAccess is { } confirm) confirm(dialog);
                    else dialog.ShowDialog(FindForm());
                    var replacement = dialog.Choice switch
                    {
                        UnverifiedInputChoice.Allow =>
                            AccessSelection.Allow,
                        UnverifiedInputChoice.Block =>
                            AccessSelection.Block,
                        _ => _accessBeforeEdit
                    };
                    if (replacement == AccessSelection.Allow)
                    {
                        accessState.ExecutablePath = executablePath;
                        _grid.Rows[eventArgs.RowIndex].Cells[0].ToolTipText = executablePath ?? string.Empty;
                    }
                    else
                    {
                        _loading = true;
                        try
                        {
                            _grid.Rows[eventArgs.RowIndex]
                                .Cells[2].Value = replacement;
                        }
                        finally
                        {
                            _loading = false;
                        }
                    }
                }

                if (eventArgs.ColumnIndex == 2)
                {
                    if (IsHandleCreated)
                    {
                        BeginInvoke(RefreshProfileFilter);
                    }
                    else
                    {
                        RefreshProfileFilter();
                    }
                }

                Changed?.Invoke();
            }
        };
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty)
            {
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
                _grid.EndEdit();
            }
        };
        _grid.DataError += (_, eventArgs) =>
            eventArgs.ThrowException = false;
        _grid.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode is Keys.Enter or Keys.Space or Keys.F4 &&
                _grid.CurrentCell?.ColumnIndex is 1 or 2 &&
                _grid.CurrentCell.RowIndex >= 0)
            {
                OpenComboEditor(
                    _grid.CurrentCell.RowIndex,
                    _grid.CurrentCell.ColumnIndex);
                eventArgs.Handled = true;
                eventArgs.SuppressKeyPress = true;
                return;
            }

            if (eventArgs.KeyCode == Keys.Delete &&
                _deleteButton.Enabled)
            {
                RemoveSelectedApplicationSettings();
                eventArgs.Handled = true;
                eventArgs.SuppressKeyPress = true;
            }
        };
        UiControlFactory.ConfigureEmptyGridState(
            _grid,
            "Для приложений пока не созданы отдельные настройки.");
    }

    private void OpenComboEditor(int rowIndex, int columnIndex)
    {
        if (rowIndex < 0 || rowIndex >= _grid.Rows.Count)
        {
            return;
        }

        if (_grid.Rows[rowIndex].Cells[columnIndex] is not
            DataGridViewComboBoxCell)
        {
            return;
        }

        _grid.CurrentCell = _grid.Rows[rowIndex].Cells[columnIndex];
        if (!_grid.BeginEdit(selectAll: false))
        {
            return;
        }

        if (_grid.EditingControl is ComboBox editor)
        {
            editor.DroppedDown = true;
        }
    }

    private int AddProfileRow(
        string processName,
        ApplicationCorrectionMode mode,
        string? executablePath = null) =>
        AddApplicationRow(
            processName,
            executablePath,
            hasProfile: true,
            mode,
            AccessSelection.Ask);

    private int AddApplicationRow(
        string processName,
        string? executablePath,
        bool hasProfile,
        ApplicationCorrectionMode? mode,
        AccessSelection access)
    {
        var normalized =
            LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                processName);
        var executableName = $"{normalized}.exe";
        var displayName =
            ApplicationPresentation.GetDisplayName(
                normalized,
                executablePath);
        var displayText = string.Equals(
                displayName,
                executableName,
                StringComparison.OrdinalIgnoreCase)
            ? executableName
            : $"{displayName}{Environment.NewLine}{executableName}";

        var index = _grid.Rows.Add();
        var row = _grid.Rows[index];
        row.Cells[0].Value = displayText;
        row.Cells[2].Value = access;
        row.Tag = new ApplicationRowState(
            normalized,
            LanguageSwitcherSettingsSnapshot.NormalizeExecutablePath(
                executablePath),
            hasProfile);
        row.Cells[0].ToolTipText =
            ((ApplicationRowState)row.Tag).ExecutablePath ?? string.Empty;
        if (hasProfile && mode.HasValue)
        {
            SetModeCell(row, ToProfileModeSelection(mode.Value));
        }
        else
        {
            SetModeCell(row, ProfileModeSelection.Automatic);
            ((ApplicationRowState)row.Tag).HasProfile = true;
        }

        return index;
    }

    private static void SetModeCell(
        DataGridViewRow row,
        ProfileModeSelection selection)
    {
        var cell = new DataGridViewComboBoxCell
        {
            DataSource = ModeOptions,
            DisplayMember = nameof(ModeOption.Text),
            ValueMember = nameof(ModeOption.Value),
            FlatStyle = FlatStyle.Flat,
            Value = selection
        };
        row.Cells[1] = cell;
    }

    private static ProfileModeSelection ToProfileModeSelection(
        ApplicationCorrectionMode mode) =>
        mode switch
        {
            ApplicationCorrectionMode.Automatic =>
                ProfileModeSelection.Automatic,
            ApplicationCorrectionMode.ManualOnly =>
                ProfileModeSelection.ManualOnly,
            ApplicationCorrectionMode.Disabled =>
                ProfileModeSelection.Disabled,
            _ => throw new ArgumentException(
                "Профиль приложения содержит несовместимые параметры.")
        };

    private static ApplicationProfile ToApplicationProfile(
        string processName,
        ProfileModeSelection selection) =>
        selection switch
        {
            ProfileModeSelection.Automatic =>
                new ApplicationProfile(
                    processName,
                    ApplicationCorrectionMode.Automatic),
            ProfileModeSelection.ManualOnly =>
                new ApplicationProfile(
                    processName,
                    ApplicationCorrectionMode.ManualOnly),
            ProfileModeSelection.Disabled =>
                new ApplicationProfile(
                    processName,
                    ApplicationCorrectionMode.Disabled),
            _ => throw new ArgumentOutOfRangeException(
                nameof(selection),
                selection,
                "Неизвестный режим профиля.")
        };

    private static AccessSelection ToAccessSelection(
        UnverifiedInputDecision decision) =>
        decision switch
        {
            UnverifiedInputDecision.Allowed => AccessSelection.Allow,
            UnverifiedInputDecision.Blocked => AccessSelection.Block,
            _ => throw new ArgumentOutOfRangeException(
                nameof(decision),
                decision,
                "Неизвестное решение для неопределённых полей.")
        };

    private ApplicationChoice UpsertApplicationChoice(
        ForegroundApplicationIdentity application,
        bool requiresDecision)
    {
        var normalized = new ForegroundApplicationIdentity(
            application.ProcessId,
            LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                application.ProcessName),
            LanguageSwitcherSettingsSnapshot.NormalizeExecutablePath(
                application.ExecutablePath));
        var key = GetApplicationKey(normalized);
        var choice = _applicationChoices.FirstOrDefault(existing =>
            string.Equals(
                existing.Key,
                key,
                StringComparison.OrdinalIgnoreCase) ||
            (existing.Application.ExecutablePath is null ||
             normalized.ExecutablePath is null) &&
            string.Equals(
                existing.Application.ProcessName,
                normalized.ProcessName,
                StringComparison.OrdinalIgnoreCase));
        if (choice is null)
        {
            choice = new ApplicationChoice(normalized, requiresDecision);
            _applicationChoices.Add(choice);
        }
        else
        {
            choice.Application = normalized;
            choice.RequiresDecision |= requiresDecision;
        }

        return choice;
    }

    private void RebindApplicationPicker(string? selectedKey)
    {
        if (_applicationPicker.IsDisposed)
        {
            return;
        }

        selectedKey ??= CurrentApplicationIdentity is null
            ? null
            : GetApplicationKey(CurrentApplicationIdentity);
        var ordered = _applicationChoices
            .OrderByDescending(choice => choice.RequiresDecision)
            .ThenBy(
                choice => choice.DisplayText,
                StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        var selected = selectedKey is null
            ? ordered.FirstOrDefault()
            : ordered.FirstOrDefault(choice =>
                string.Equals(
                    choice.Key,
                    selectedKey,
                    StringComparison.OrdinalIgnoreCase)) ??
              ordered.FirstOrDefault();

        _loadingApplicationPicker = true;
        _applicationPicker.BeginUpdate();
        try
        {
            _applicationPicker.Items.Clear();
            if (ordered.Length == 0)
            {
                _applicationPicker.Items.Add("Запущенные приложения не найдены");
                _applicationPicker.SelectedIndex = 0;
            }
            else
            {
                _applicationPicker.Items.AddRange(ordered);
                _applicationPicker.SelectedItem = selected;
            }
        }
        finally
        {
            _applicationPicker.EndUpdate();
            _loadingApplicationPicker = false;
        }

        SelectApplication(selected);
        UpdatePendingNotice();
    }

    private Control CreatePendingNotice()
    {
        _pendingNotice.AutoSize = true;
        _pendingNotice.Dock = DockStyle.Fill;
        _pendingNotice.ColumnCount = 2;
        _pendingNotice.RowCount = 1;
        _pendingNotice.Padding = new Padding(UiSpacing.Information);
        _pendingNotice.Margin = new Padding(
            0,
            UiSpacing.Small,
            0,
            UiSpacing.Normal);
        _pendingNotice.BackColor = UiColors.InformationSurface;
        _pendingNotice.Visible = false;
        _pendingNotice.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100F));
        _pendingNotice.ColumnStyles.Add(
            new ColumnStyle(SizeType.AutoSize));
        _pendingNotice.RowStyles.Add(
            new RowStyle(SizeType.AutoSize));

        var text = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty
        };
        _pendingNoticeTitle.AutoSize = true;
        _pendingNoticeTitle.Dock = DockStyle.Fill;
        _pendingNoticeTitle.Font = UiFonts.CreateEmphasis(
            SystemFonts.MessageBoxFont);
        _pendingNoticeTitle.ForeColor = UiColors.DialogText;
        _pendingNoticeTitle.Margin = Padding.Empty;
        text.Controls.Add(_pendingNoticeTitle);
        _pendingNoticeTarget.AutoSize = true;
        _pendingNoticeTarget.Dock = DockStyle.Fill;
        _pendingNoticeTarget.ForeColor = UiColors.DialogText;
        _pendingNoticeTarget.Margin = new Padding(0, UiSpacing.Small, 0, 0);
        text.Controls.Add(_pendingNoticeTarget);

        _resolvePendingButton.Anchor = AnchorStyles.Right;
        _resolvePendingButton.TabIndex = 0;
        _resolvePendingButton.Margin = new Padding(
            UiSpacing.Normal,
            0,
            0,
            0);
        _resolvePendingButton.Click += (_, _) => ResolveFirstPending();
        _pendingNotice.Controls.Add(text, 0, 0);
        _pendingNotice.Controls.Add(_resolvePendingButton, 1, 0);
        return _pendingNotice;
    }

    private void UpdatePendingNotice()
    {
        var count = PendingApplicationCount;
        var visible = count > 0;
        _pendingNotice.Visible = visible;
        _pendingNoticeTitle.Text = count > 0
            ? $"Требуется решение для {count} " +
              GetApplicationWord(count) + "."
            : string.Empty;
        _pendingNoticeTarget.Text = GetPendingTarget() is { } target
            ? $"Исправление заблокировано. Запрос для {target.Application.ProcessName}.exe."
            : string.Empty;
        if (_lastPendingApplicationCount == count)
        {
            return;
        }

        _lastPendingApplicationCount = count;
        PendingApplicationCountChanged?.Invoke(count);
    }

    private void ResolveFirstPending()
    {
        var target = GetPendingTarget();
        if (target is null)
        {
            return;
        }

        RebindApplicationPicker(target.Key);
        AccessRequested?.Invoke(target.Application);
    }

    private ApplicationChoice? GetPendingTarget()
    {
        var pending = _applicationChoices
            .Where(choice => choice.RequiresDecision)
            .ToArray();
        var currentKey = CurrentApplicationIdentity is null
            ? null
            : GetApplicationKey(CurrentApplicationIdentity);
        var target = currentKey is null
            ? null
            : pending.FirstOrDefault(choice => string.Equals(
                choice.Key,
                currentKey,
                StringComparison.OrdinalIgnoreCase));
        target ??= pending
            .OrderBy(
                choice => choice.DisplayText,
                StringComparer.CurrentCultureIgnoreCase)
            .FirstOrDefault();
        return target;
    }

    private static string GetApplicationWord(int count)
    {
        var lastTwo = count % 100;
        if (lastTwo is >= 11 and <= 14)
        {
            return "приложений";
        }

        return (count % 10) switch
        {
            1 => "приложения",
            2 or 3 or 4 => "приложений",
            _ => "приложений"
        };
    }

    private static string GetApplicationKey(
        ForegroundApplicationIdentity application) =>
        string.IsNullOrWhiteSpace(application.ExecutablePath)
            ? LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                application.ProcessName)
            : application.ExecutablePath;

    private void RemoveSelectedApplicationSettings()
    {
        if (_grid.SelectedRows.Count == 0)
        {
            return;
        }

        var row = _grid.SelectedRows[0];
        if (!HasSavedApplicationSettings(row) || ConfirmRemoval?.Invoke() == false)
        {
            return;
        }

        _grid.Rows.RemoveAt(row.Index);
        _grid.ClearSelection();
        _grid.CurrentCell = null;

        RefreshEmptyState();
        RefreshButtons();
        Changed?.Invoke();
    }

    private void RefreshButtons()
    {
        _deleteButton.Enabled =
            _grid.SelectedRows.Count > 0 &&
            HasSavedApplicationSettings(_grid.SelectedRows[0]);
        _addButton.Enabled =
            CurrentApplication is not null &&
            !ContainsProfile(CurrentApplication);
    }

    private static bool HasSavedApplicationSettings(DataGridViewRow row) =>
        row.Tag is ApplicationRowState state &&
        (state.HasProfile ||
         row.Cells[2].Value is AccessSelection.Block or
             AccessSelection.Allow);

    private bool ContainsProfile(string processName) =>
        _grid.Rows
            .Cast<DataGridViewRow>()
            .Any(row =>
                row.Tag is ApplicationRowState
                {
                    HasProfile: true
                } state &&
                string.Equals(
                    state.ProcessName,
                    processName,
                    StringComparison.OrdinalIgnoreCase));

    private DataGridViewRow? FindRow(string processName) =>
        _grid.Rows
            .Cast<DataGridViewRow>()
            .FirstOrDefault(row =>
                row.Tag is ApplicationRowState state &&
                string.Equals(
                    state.ProcessName,
                    processName,
                    StringComparison.OrdinalIgnoreCase));

    private void RefreshEmptyState() => RefreshProfileFilter();

    private void RefreshProfileFilter()
    {
        if (_filteringProfiles || IsDisposed)
        {
            return;
        }

        _filteringProfiles = true;
        try
        {
            var query = _profileSearch.Text.Trim();
            var filter = _accessFilter.SelectedIndex switch
            {
                1 => AccessSelection.Ask,
                2 => AccessSelection.Allow,
                3 => AccessSelection.Block,
                _ => (AccessSelection?)null
            };

            if (_grid.CurrentRow is { } current && !Matches(current))
            {
                _grid.CurrentCell = null;
            }

            var visibleCount = 0;
            foreach (DataGridViewRow row in _grid.Rows)
            {
                var visible = Matches(row);
                if (!visible)
                {
                    row.Selected = false;
                }
                if (row.Visible != visible)
                {
                    row.Visible = visible;
                }
                visibleCount += visible ? 1 : 0;
            }

            _profileCount.Text = $"{visibleCount} из {_grid.Rows.Count}";
            _profileCount.AccessibleName = $"Показано приложений: {_profileCount.Text}";

            bool Matches(DataGridViewRow row)
            {
                if (filter is { } access && !Equals(row.Cells[2].Value, access))
                {
                    return false;
                }

                return query.Length == 0 ||
                    (Convert.ToString(row.Cells[0].Value)?.Contains(
                        query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (row.Tag is ApplicationRowState state &&
                     (state.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                      state.ExecutablePath?.Contains(query, StringComparison.OrdinalIgnoreCase) == true));
            }
        }
        finally
        {
            _filteringProfiles = false;
        }

        RefreshButtons();
        _grid.Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            var image = _currentIcon.Image;
            _currentIcon.Image = null;
            image?.Dispose();
            _toolTip.Dispose();
        }

        base.Dispose(disposing);
    }

    private static void ConfigureEllipsizedLabel(Label label)
    {
        label.AutoSize = false;
        label.AutoEllipsis = true;
        label.Dock = DockStyle.Fill;
        label.FontChanged += (_, _) => UpdateHeight();
        label.DpiChangedAfterParent += (_, _) => UpdateHeight();
        UpdateHeight();

        void UpdateHeight()
        {
            var height = TextRenderer.MeasureText("Ag", label.Font).Height;
            label.MinimumSize = new Size(0, height);
            label.Height = height;
        }
    }

    private void SetCurrentIcon(Image image)
    {
        var previous = _currentIcon.Image;
        _currentIcon.Image = image;
        previous?.Dispose();
    }

    private void SetCurrentApplicationIcon(string? executablePath)
    {
        if (_hasCurrentIcon && string.Equals(
                _currentIconSource,
                executablePath,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _hasCurrentIcon = true;
        _currentIconSource = executablePath;
        SetCurrentIcon(
            ApplicationPresentation.CreateApplicationIcon(
                executablePath));
    }

    private void UpdateCurrentApplicationToolTips()
    {
        UpdateToolTip(_currentProcessName);
        _toolTip.SetToolTip(
            _applicationPicker,
            CurrentExecutablePath ?? string.Empty);
    }

    private void UpdateToolTip(Label label)
    {
        var preferredWidth = TextRenderer.MeasureText(
            label.Text,
            label.Font).Width;
        var isTruncated =
            label.ClientSize.Width > 0 &&
            preferredWidth > label.ClientSize.Width;
        _toolTip.SetToolTip(
            label,
            isTruncated ? label.Text : string.Empty);
    }

    private enum ProfileModeSelection
    {
        Automatic,
        ManualOnly,
        Disabled
    }

    private enum AccessSelection
    {
        Ask,
        Block,
        Allow
    }

    private sealed record ModeOption(
        ProfileModeSelection Value,
        string Text);

    private sealed record AccessOption(
        AccessSelection Value,
        string Text);

    private sealed class ApplicationChoice
    {
        private ForegroundApplicationIdentity _application;
        private string _baseDisplayText;

        public ApplicationChoice(
            ForegroundApplicationIdentity application,
            bool requiresDecision)
        {
            _application = application;
            _baseDisplayText = CreateBaseDisplayText(application);
            RequiresDecision = requiresDecision;
        }

        public ForegroundApplicationIdentity Application
        {
            get => _application;
            set
            {
                if (_application == value)
                {
                    return;
                }

                _application = value;
                _baseDisplayText = CreateBaseDisplayText(value);
            }
        }

        public bool RequiresDecision { get; set; }

        public string Key => GetApplicationKey(Application);

        public string DisplayText
        {
            get
            {
                return RequiresDecision
                    ? $"{_baseDisplayText} (требуется решение)"
                    : _baseDisplayText;
            }
        }

        public override string ToString() => DisplayText;

        private static string CreateBaseDisplayText(
            ForegroundApplicationIdentity application)
        {
            var processName =
                LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                    application.ProcessName);
            var executableName = $"{processName}.exe";
            var displayName = ApplicationPresentation.GetDisplayName(
                processName,
                application.ExecutablePath);
            return string.Equals(
                    displayName,
                    executableName,
                    StringComparison.OrdinalIgnoreCase)
                ? executableName
                : $"{displayName} — {executableName}";
        }
    }

    private sealed class ApplicationRowState(
        string processName,
        string? executablePath,
        bool hasProfile)
    {
        public string ProcessName { get; } = processName;

        public string? ExecutablePath { get; set; } = executablePath;

        public bool HasProfile { get; set; } = hasProfile;
    }

}
