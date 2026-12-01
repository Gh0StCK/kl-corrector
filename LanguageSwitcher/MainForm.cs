using System.Diagnostics;
using System.IO;
using System.Text.Json;
using LanguageSwitcher.Core.Rules;
using LanguageSwitcher.Diagnostics;
using LanguageSwitcher.Input;
using LanguageSwitcher.Personalization;
using LanguageSwitcher.Settings;
using LanguageSwitcher.Statistics;
using LanguageSwitcher.UI;
using LanguageSwitcher.Updates;

namespace LanguageSwitcher;

public sealed class MainForm : Form
{
    private const int WsClipChildren = 0x02000000;

    private readonly int _uiThreadId = Environment.CurrentManagedThreadId;
    private readonly DiagnosticLog _diagnosticLog;
    private readonly GlobalInputController _globalInputController;
    private readonly UserSettingsStore _settingsStore;
    private readonly AutoStartService _autoStartService;
    private readonly ForegroundApplicationTracker _applicationTracker;
    private readonly LearningSignalStore _learningSignalStore;
    private readonly UsageStatisticsStore _usageStatisticsStore;
    private readonly bool _ownsUsageStatisticsStore;
    private readonly string _crashReportDirectory;
    private readonly UpdateCheckService _updateCheckService;
    private readonly Func<string?> _getUpdateInstallDirectory;
    private readonly Func<string, bool> _confirmManualUpdate;
    private CancellationTokenSource? _updateCheckCancellation = new();
    private UpdateCheckResult _availableUpdate;
    private bool _checkingForUpdates;
    private bool _startupUpdateCheckStarted;

    private readonly HeaderPanel _header = new();
    private readonly GeneralSettingsControl _generalSettings = new();
    private readonly ApplicationsSettingsControl _applicationsSettings = new();
    private readonly ExceptionsSettingsControl _exceptionsSettings = new();
    private readonly ReplacementsSettingsControl _replacementsSettings = new();
    private readonly SuggestionsSettingsControl _suggestionsSettings = new();
    private readonly HotkeysSettingsControl _hotkeysSettings = new();
    private readonly DiagnosticsSettingsControl _diagnosticsSettings = new();
    private readonly AboutSettingsControl _aboutSettings = new();
    private readonly SettingsFooterControl _footer = new();
    private readonly SettingsNavigationControl _navigation = new();

    private bool _allowApplicationExit;
    private bool _controllerHasError;
    private bool _loading;
    private bool _dirty;

    public MainForm(
        DiagnosticLog diagnosticLog,
        GlobalInputController globalInputController,
        UserSettingsStore settingsStore,
        AutoStartService autoStartService,
        ForegroundApplicationTracker applicationTracker)
        : this(
            diagnosticLog,
            globalInputController,
            settingsStore,
            autoStartService,
            applicationTracker,
            usageStatisticsStore: null)
    {
    }

    internal MainForm(
        DiagnosticLog diagnosticLog,
        GlobalInputController globalInputController,
        UserSettingsStore settingsStore,
        AutoStartService autoStartService,
        ForegroundApplicationTracker applicationTracker,
        UsageStatisticsStore? usageStatisticsStore = null,
        string? crashReportDirectory = null,
        UpdateCheckService? updateCheckService = null,
        Func<string?>? getUpdateInstallDirectory = null,
        Func<string, bool>? confirmManualUpdate = null)
    {
        _diagnosticLog = diagnosticLog
            ?? throw new ArgumentNullException(nameof(diagnosticLog));
        _globalInputController = globalInputController
            ?? throw new ArgumentNullException(nameof(globalInputController));
        _settingsStore = settingsStore
            ?? throw new ArgumentNullException(nameof(settingsStore));
        _autoStartService = autoStartService
            ?? throw new ArgumentNullException(nameof(autoStartService));
        _applicationTracker = applicationTracker
            ?? throw new ArgumentNullException(nameof(applicationTracker));
        _learningSignalStore = _globalInputController.LearningSignals;
        _ownsUsageStatisticsStore = usageStatisticsStore is null;
        _usageStatisticsStore = usageStatisticsStore ??
            new UsageStatisticsStore(_settingsStore.SettingsDirectory);
        _crashReportDirectory = crashReportDirectory ?? Path.Combine(
            _settingsStore.SettingsDirectory,
            "crashes");
        _updateCheckService = updateCheckService ?? UpdateCheckService.Default;
        _getUpdateInstallDirectory = getUpdateInstallDirectory ??
            (() => VerifiedUpdateInstaller.FindRegisteredInstallation(Application.ExecutablePath));
        _confirmManualUpdate = confirmManualUpdate ?? ConfirmManualUpdate;

        Text = "KL Corrector — настройки";
        Icon = AppIconProvider.ForWindow;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1050, 720);
        MinimumSize = new Size(720, 500);
        Font = UiFonts.CreateBody();
        BackColor = UiColors.Canvas;
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        KeyPreview = true;

        BuildInterface();
        SubscribeToEditorEvents();
        LoadSettings();

        _globalInputController.StatusChanged += UpdateGlobalStatus;
        _applicationTracker.CurrentApplicationChanged +=
            OnCurrentApplicationChanged;
        _learningSignalStore.Changed += OnLearningSignalsChanged;
        AcceptButton = _footer.SaveButton;
    }

    public event Action? HiddenToTray;
    internal event Action? PauseToggleRequested;
    internal event Action? RuntimeStatusChanged;
    internal event Action<string>? StartupUpdateAvailable;
    internal event Func<VerifiedUpdateInstaller, bool>? VerifiedUpdateReady;

    internal event Action<ForegroundApplicationIdentity,
        UnverifiedInputChoice>? UnverifiedInputChoiceCompleted;

    internal HeaderState RuntimeStatus { get; private set; } = HeaderState.Paused;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.Style |= WsClipChildren;
            return parameters;
        }
    }

    public void ShowFromTray()
    {
        if (!Visible)
        {
            Show();
        }

        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        RefreshApplicationChoices();
        RefreshHeader();
        Activate();
        BringToFront();
    }

    internal void ShowUpdateSettings()
    {
        ShowFromTray();
        _navigation.SelectPage(_aboutSettings);
    }

    internal Task CheckForStartupUpdateAsync(bool skipAutomaticUpdate = false)
    {
        if (_startupUpdateCheckStarted)
            return Task.CompletedTask;
        _startupUpdateCheckStarted = true;
        return CheckForUpdatesAsync(startup: true, skipAutomaticUpdate: skipAutomaticUpdate);
    }

    private async Task CheckForUpdatesAsync(bool startup, bool skipAutomaticUpdate = false)
    {
        if (_checkingForUpdates || _updateCheckCancellation is null || IsDisposed || Disposing) return;

        var cancellationToken = _updateCheckCancellation.Token;
        _checkingForUpdates = true;
        _availableUpdate = default;
        _aboutSettings.ShowUpdateStatus("Проверяем обновления…", checking: true);
        try
        {
            var result = await _updateCheckService.CheckAsync(AppVersionInfo.ProductVersion, cancellationToken);
            if (cancellationToken.IsCancellationRequested || IsDisposed || Disposing) return;

            _availableUpdate = result;
            ShowUpdateStatus(result.Status switch
            {
                UpdateCheckStatus.Available => $"Доступна версия {result.Version}.",
                UpdateCheckStatus.Current => "Подходящих новых выпусков нет.",
                _ => "Канал обновлений недоступен. Попробуйте позже."
            });
            if (result.Version is not { } version) return;
            if (VerifiedUpdateReady is not null && _updateCheckService.CanInstall(result))
            {
                if (!startup && HasPendingEdits())
                {
                    ShowUpdateStatus("Завершите редактирование, затем проверьте снова.");
                }
                else if (!skipAutomaticUpdate && _settingsStore.Current.AutoInstallUpdates)
                {
                    if (MayInstallAutomatically() && _getUpdateInstallDirectory() is { } directory)
                    {
                        if (await DownloadAndOfferUpdateAsync(result, directory, cancellationToken)) return;
                    }
                    else if (!startup)
                        ShowUpdateStatus("Тихое обновление недоступно для этой копии. Откройте выпуск.");
                }
                else if (!startup)
                {
                    if (_confirmManualUpdate(version))
                    {
                        if (!cancellationToken.IsCancellationRequested && !IsDisposed && !Disposing)
                            await DownloadAndOfferUpdateAsync(result, null, cancellationToken);
                    }
                    else if (!IsDisposed && !Disposing)
                        ShowUpdateStatus("Установка отменена.");
                }
            }
            if (startup && !cancellationToken.IsCancellationRequested && !IsDisposed && !Disposing)
                StartupUpdateAvailable?.Invoke(version);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally { _checkingForUpdates = false; }
    }

    private void OpenUpdateReleasePage()
    {
        if (_availableUpdate.ReleasePage is not { } page) return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowUpdateStatus("Не удалось открыть страницу выпуска.");
        }
    }

    private void ShowUpdateStatus(string message) => _aboutSettings.ShowUpdateStatus(message,
        hasRelease: _availableUpdate.ReleasePage is not null);

    private bool ConfirmManualUpdate(string version) => MessageBox.Show(this,
        $"Скачать с GitHub и установить версию {version}?\n" +
        $"KL-Corrector-{version}-win-x64-setup.exe будет сохранён во временную папку. " +
        "После проверки KL Corrector закроется и откроется установщик.", "Обновление KL Corrector",
        MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private bool HasRuleDraft() => _exceptionsSettings.HasPendingDraft() || _replacementsSettings.HasPendingDraft();

    private bool HasPendingEdits() => _dirty || HasRuleDraft();

    private bool MayInstallAutomatically() => !HasPendingEdits() && _settingsStore.Current.AutoInstallUpdates;

    private async Task<bool> DownloadAndOfferUpdateAsync(UpdateCheckResult release, string? automaticDirectory, CancellationToken token)
    {
        _aboutSettings.ShowUpdateStatus("Скачиваем и проверяем установщик…", checking: true);
        var automatic = automaticDirectory is not null;
        VerifiedUpdateInstaller? installer = null;
        try
        {
            installer = await _updateCheckService.DownloadAsync(release, token, requireSilent: automatic);
            if (token.IsCancellationRequested || IsDisposed || Disposing) return false;
            if (installer is null)
            {
                ShowUpdateStatus(automatic ? "Автоустановка недоступна для этого выпуска." :
                    "Не удалось скачать или проверить установщик. Ничего не запущено.");
                return false;
            }
            if (HasPendingEdits())
            {
                ShowUpdateStatus("Обновление отложено: завершите редактирование.");
                return false;
            }
            if (automaticDirectory is not null)
            {
                if (!MayInstallAutomatically() || !string.Equals(automaticDirectory, _getUpdateInstallDirectory(), StringComparison.OrdinalIgnoreCase) ||
                    !installer.TryUseAutomaticInstall(automaticDirectory))
                {
                    ShowUpdateStatus("Автоматическая установка отложена.");
                    return false;
                }
            }
            if (VerifiedUpdateReady?.Invoke(installer) != true)
            {
                ShowUpdateStatus(automatic ? "Автоматическая установка отложена." : "Установка отменена.");
                return false;
            }
            installer = null; // Ownership transferred to the application context.
            return true;
        }
        finally { installer?.Dispose(); }
    }

    internal bool PrepareForAutomaticUpdate()
    {
        if (!MayInstallAutomatically()) return false;
        _allowApplicationExit = true;
        return true;
    }

    public bool PrepareForApplicationExit()
    {
        if (!ResolveUnsavedChanges(
                "Сохранить изменения перед выходом из программы?"))
        {
            return false;
        }

        _allowApplicationExit = true;
        return true;
    }


    public void SetAutomaticCorrectionsEnabled(bool enabled) =>
        _globalInputController.AutomaticCorrectionsEnabled = enabled;

    public void ShowGlobalStatus(string status) =>
        UpdateGlobalStatus(status);

    internal void RegisterUnverifiedInputContext(
        UnverifiedInputContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _applicationsSettings.AddDetectedApplication(
            context.Application,
            requiresDecision: true,
            select: true);
        RefreshHeader();
    }

    internal UnverifiedInputChoice ShowUnverifiedInputPrompt(
        UnverifiedInputContext context,
        bool showSettings = true)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (showSettings)
        {
            ShowFromTray();
        }

        if (showSettings)
        {
            _navigation.SelectPage(_applicationsSettings);
        }

        _applicationsSettings.AddDetectedApplication(
            context.Application,
            requiresDecision: true,
            select: true);

        var processName =
            LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                context.Application.ProcessName);
        using var dialog = new UnverifiedInputDialog(
            $"{processName}.exe",
            context.Application.ExecutablePath);
        if (showSettings)
        {
            dialog.ShowDialog(this);
        }
        else
        {
            dialog.StartPosition = FormStartPosition.CenterScreen;
            dialog.ShowDialog();
        }

        if (dialog.Choice == UnverifiedInputChoice.Later)
        {
            _diagnosticLog.Info("UnverifiedInputDecisionDeferred", new
            {
                Application = processName
            });
            RefreshHeader();
            UnverifiedInputChoiceCompleted?.Invoke(
                context.Application,
                dialog.Choice);
            return dialog.Choice;
        }

        var decision = dialog.Choice == UnverifiedInputChoice.Allow
            ? UnverifiedInputDecision.Allowed
            : UnverifiedInputDecision.Blocked;
        try
        {
            _settingsStore.SetUnverifiedInputDecision(
                processName,
                context.Application.ExecutablePath,
                decision);
            _applicationsSettings.SetUnverifiedInputDecision(
                processName,
                context.Application.ExecutablePath,
                decision);
            _applicationsSettings.MarkApplicationResolved(
                context.Application);
            RefreshHeader();
            _diagnosticLog.Info("UnverifiedInputDecisionSaved", new
            {
                Application = processName,
                Decision = decision.ToString()
            });
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidDataException or
            UnauthorizedAccessException or IOException)
        {
            RefreshHeader();
            _diagnosticLog.Error(
                "UnverifiedInputDecisionSaveFailed",
                exception);
            MessageBox.Show(
                this,
                "Не удалось сохранить решение для приложения.",
                "KL Corrector",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            UnverifiedInputChoiceCompleted?.Invoke(
                context.Application,
                UnverifiedInputChoice.Later);
            return UnverifiedInputChoice.Later;
        }

        UnverifiedInputChoiceCompleted?.Invoke(
            context.Application,
            dialog.Choice);
        return dialog.Choice;
    }

    internal void ShowPendingAccessRequests(
        IEnumerable<PendingAccessRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ShowFromTray();
        _navigation.SelectPage(_applicationsSettings);
        RegisterPendingAccessRequests(requests, selectFirst: true);
        RefreshHeader();
    }

    internal void RegisterPendingAccessRequests(
        IEnumerable<PendingAccessRequest> requests,
        bool selectFirst = false)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var select = selectFirst;
        foreach (var request in requests)
        {
            _applicationsSettings.AddDetectedApplication(
                request.ToApplicationIdentity(),
                requiresDecision: true,
                select: select);
            select = false;
        }
    }

    internal void SetPendingAccessRequests(
        IEnumerable<PendingAccessRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        _applicationsSettings.SetPendingApplications(
            requests.Select(request => request.ToApplicationIdentity()));
        RefreshHeader();
    }

    protected override void OnFormClosing(FormClosingEventArgs eventArgs)
    {
        base.OnFormClosing(eventArgs);

        if (eventArgs.Cancel || _allowApplicationExit)
        {
            return;
        }

        if (eventArgs.CloseReason == CloseReason.UserClosing && !HasPendingEdits() &&
            !ConfirmApplicationExit())
        {
            eventArgs.Cancel = true;
            return;
        }

        if (!ResolveUnsavedChanges(
                "Сохранить изменения перед выходом из программы?"))
        {
            eventArgs.Cancel = true;
            return;
        }

        if (eventArgs.CloseReason == CloseReason.UserClosing)
        {
            _allowApplicationExit = true;
        }
    }

    protected override void OnResize(EventArgs eventArgs)
    {
        base.OnResize(eventArgs);

        if (WindowState != FormWindowState.Minimized || !Visible)
        {
            return;
        }

        Hide();
        HiddenToTray?.Invoke();
    }

    protected override void OnFormClosed(FormClosedEventArgs eventArgs)
    {
        _globalInputController.StatusChanged -= UpdateGlobalStatus;
        _applicationTracker.CurrentApplicationChanged -=
            OnCurrentApplicationChanged;
        _learningSignalStore.Changed -= OnLearningSignalsChanged;
        base.OnFormClosed(eventArgs);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            var cancellation = _updateCheckCancellation;
            _updateCheckCancellation = null;
            cancellation?.Cancel();
            cancellation?.Dispose();
            if (_ownsUsageStatisticsStore) _usageStatisticsStore.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override bool ProcessCmdKey(
        ref Message message,
        Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.S))
        {
            if (_footer.SaveButton.Enabled)
            {
                SaveSettings();
            }

            return true;
        }

        return base.ProcessCmdKey(ref message, keyData);
    }

    internal LanguageSwitcherSettings CollectSettings()
    {
        var manualHotkey = _hotkeysSettings.ManualHotkey
            ?? throw new InvalidDataException(
                "Укажите сочетание для исправления последнего слова.");
        var selectionHotkey = _hotkeysSettings.SelectionHotkey
            ?? throw new InvalidDataException(
                "Укажите сочетание для исправления выделенного текста.");
        var profiles = _applicationsSettings.Profiles.ToList();
        var unverifiedInputApplications =
            _applicationsSettings.UnverifiedInputApplications.ToList();
        var words = _exceptionsSettings.Words.ToList();
        var rules = _replacementsSettings.Rules.ToList();

        var conflict = rules
            .Select(rule => rule.Source)
            .FirstOrDefault(source =>
                words.Contains(
                    source,
                    StringComparer.OrdinalIgnoreCase));
        if (conflict is not null)
        {
            throw new InvalidDataException(
                $"Слово «{conflict}» одновременно исключено и " +
                "используется как источник замены.");
        }

        return new LanguageSwitcherSettings
        {
            SchemaVersion = 7,
            DefaultMode = _generalSettings.DefaultMode,
            StartMinimizedToTray =
                _generalSettings.StartMinimizedToTray,
            ShowAccessRequestNotifications =
                _generalSettings.ShowAccessRequestNotifications,
            PlayBlockedHotkeySound =
                _generalSettings.PlayBlockedHotkeySound,
            EnableShortPhraseCorrection =
                _generalSettings.EnableShortPhraseCorrection,
            UseDarkTheme = _generalSettings.UseDarkTheme,
            AutoInstallUpdates = _aboutSettings.AutoInstallUpdates,
            ApplicationProfiles = profiles,
            UnverifiedInputApplications =
                unverifiedInputApplications,
            ManualCorrectionHotkey = manualHotkey,
            SelectionCorrectionHotkey = selectionHotkey,
            ExcludedWords = words,
            UserRules = rules
        };
    }

    private void BuildInterface()
    {
        var page = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(UiSpacing.Normal),
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty
        };
        page.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100F));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _navigation.TabIndex = 0;
        _navigation.AddCategory(
            "Основные",
            new SettingsNavigationPage(
                "Общие",
                _generalSettings,
                Symbol: "⚙"),
            new SettingsNavigationPage(
                "Приложения",
                _applicationsSettings,
                Symbol: "▦"));
        _navigation.AddCategory(
            "Правила текста",
            new SettingsNavigationPage(
                "Исключения",
                _exceptionsSettings,
                Symbol: "◇"),
            new SettingsNavigationPage(
                "Замены",
                _replacementsSettings,
                Symbol: "⇄"),
            new SettingsNavigationPage(
                "Предложения",
                _suggestionsSettings,
                Symbol: "✦"));
        _navigation.AddCategory(
            "Управление",
            new SettingsNavigationPage(
                "Горячие клавиши",
                _hotkeysSettings,
                Symbol: "⌨"));
        _navigation.AddCategory(
            "Информация",
            new SettingsNavigationPage(
                "Диагностика",
                _diagnosticsSettings,
                Symbol: "⚒"),
            new SettingsNavigationPage(
                "О программе",
                _aboutSettings,
                Symbol: "ⓘ"));
        _navigation.SetRuntimeStatusControl(_header);
        _navigation.SelectPage(_generalSettings);
        page.Controls.Add(_navigation, 0, 0);

        page.Controls.Add(_footer, 0, 1);
        Controls.Add(page);
    }

    private void SubscribeToEditorEvents()
    {
        _generalSettings.Changed += () =>
        {
            if (UiAppearance.UseDarkTheme != _generalSettings.UseDarkTheme)
                UiAppearance.SetDarkTheme(_generalSettings.UseDarkTheme);
            MarkDirty();
        };
        _header.PauseToggleRequested += () => PauseToggleRequested?.Invoke();
        _suggestionsSettings.OpenRequested += ShowPersonalizationManagement;
#if BETA_DIAGNOSTICS
        _diagnosticsSettings.StatisticsRequested += ShowUsageStatistics;
        _diagnosticsSettings.RecognitionJournalRequested += ShowRecognitionJournal;
#endif
        _diagnosticsSettings.CrashReportsRequested += OpenCrashReports;
        _applicationsSettings.Changed += MarkDirty;
        _applicationsSettings.AddProfileRequested +=
            AddCurrentApplication;
        _applicationsSettings.AccessRequested +=
            ConfigureCurrentApplicationAccess;
        _applicationsSettings.ApplicationChoicesRefreshRequested +=
            RefreshApplicationChoices;
        _applicationsSettings.ApplicationSelectionChanged +=
            RefreshHeader;
        _applicationsSettings.PendingApplicationCountChanged +=
            UpdateApplicationsNavigationTitle;
        _exceptionsSettings.Changed += MarkDirty;
        _replacementsSettings.Changed += MarkDirty;
        _hotkeysSettings.Changed += MarkDirty;
        _aboutSettings.UpdateModeChanged += MarkDirty;
        _aboutSettings.UpdateCheckRequested += async () => await CheckForUpdatesAsync(startup: false);
        _aboutSettings.ReleasePageRequested += OpenUpdateReleasePage;

        _footer.ImportRequested += ImportSettings;
        _footer.ExportRequested += () => ExportSettings(SelectExportPath);
        _footer.CancelChangesRequested += LoadSettings;
        _footer.SaveRequested += () => SaveSettings();
    }

    private void LoadSettings()
    {
        _loading = true;
        try
        {
            var settings = _settingsStore.Current;
            var autoStart = false;
            try
            {
                autoStart = _autoStartService.IsEnabled();
            }
            catch (Exception exception)
            {
                _diagnosticLog.Error(
                    "AutoStartStateReadFailed",
                    exception);
            }

            _generalSettings.LoadValues(
                settings.DefaultMode,
                autoStart,
                settings.StartMinimizedToTray,
                settings.ShowAccessRequestNotifications,
                settings.PlayBlockedHotkeySound,
                settings.EnableShortPhraseCorrection,
                settings.UseDarkTheme);
            UiAppearance.SetDarkTheme(settings.UseDarkTheme);
            _aboutSettings.LoadUpdateMode(settings.AutoInstallUpdates,
                _updateCheckService.HasTrustedKey);
            UiAppearance.Apply(this);
            SetPersonalizationStatus(
                _learningSignalStore.Current);
            _applicationsSettings.LoadApplications(
                settings.ApplicationProfiles,
                settings.UnverifiedInputApplications);
            _applicationsSettings.SetApplicationChoices(
                _applicationTracker.GetApplicationChoices());
            _exceptionsSettings.LoadWords(settings.ExcludedWords);
            _replacementsSettings.LoadRules(settings.UserRules);
            _hotkeysSettings.LoadHotkeys(
                settings.ManualCorrectionHotkey,
                settings.SelectionCorrectionHotkey);
            SetDirty(false);
            RefreshHeader();
        }
        finally
        {
            _loading = false;
        }
    }

    internal void ShowPersonalizationManagement()
    {
        using var dialog = new PersonalizationForm(
            _learningSignalStore,
            _applicationTracker.GetApplicationChoices(),
            prioritizeProposals: true);
        dialog.ShowDialog(this);
        SetPersonalizationStatus(_learningSignalStore.Current);
    }

#if BETA_DIAGNOSTICS
    private void ShowUsageStatistics()
    {
        using var dialog = new UsageStatisticsForm(
            _usageStatisticsStore);
        dialog.ShowDialog(this);
    }

    private void ShowRecognitionJournal()
    {
        using var dialog = new RecognitionJournalForm(
            _diagnosticLog.RecognitionJournal);
        dialog.ShowDialog(this);
    }
#endif

    private void OpenCrashReports()
    {
        try
        {
            Directory.CreateDirectory(_crashReportDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = _crashReportDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            _diagnosticLog.Error(
                "CrashReportDirectoryOpenFailed",
                exception);
            MessageBox.Show(
                this,
                "Не удалось открыть папку отчётов о сбоях.",
                "KL Corrector",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void OnLearningSignalsChanged(
        LearningDataSnapshot snapshot) =>
        RunOnUiThread(() => SetPersonalizationStatus(snapshot));

    private void SetPersonalizationStatus(
        LearningDataSnapshot snapshot)
    {
        var active = snapshot.LearnedDecisions.Count(decision =>
            decision.State == LearnedDecisionState.Enabled) +
            snapshot.LearnedReplacementDecisions.Count(decision =>
                decision.State == LearnedDecisionState.Enabled);
        var proposed = snapshot.LearnedDecisions.Count(decision =>
            decision.State == LearnedDecisionState.Proposed) +
            snapshot.LearnedReplacementDecisions.Count(decision =>
                decision.State == LearnedDecisionState.Proposed);
        _suggestionsSettings.SetCounts(active, proposed);
    }

    private bool SaveSettings()
    {
        if (!TryValidateEditor(out var validationMessage))
        {
            _footer.SetChangeState(dirty: true, valid: false);
            MessageBox.Show(
                this,
                validationMessage,
                "Исправьте настройки",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            FocusFirstValidationError();
            return false;
        }

        var previousSettings = _settingsStore.Current;
        var settingsWereSaved = false;
        bool? previousAutoStart = null;
        var requestedAutoStart = _generalSettings.AutoStart;

        try
        {
            Validate();
            var settings = CollectSettings();
            previousAutoStart = _autoStartService.IsEnabled(out var needsStartupMigration);

            _settingsStore.Save(settings);
            settingsWereSaved = true;

            if (previousAutoStart.Value != requestedAutoStart || (requestedAutoStart && needsStartupMigration))
            {
                _autoStartService.SetEnabled(requestedAutoStart);
            }

            _diagnosticLog.Info("MainSettingsSaved");
            SetDirty(false);
            RefreshHeader();
            return true;
        }
        catch (Exception exception)
        {
            var rollbackErrors = new List<Exception>();

            if (settingsWereSaved)
            {
                try
                {
                    _settingsStore.Save(previousSettings.ToEditable());
                }
                catch (Exception rollbackException)
                {
                    rollbackErrors.Add(rollbackException);
                }
            }

            if (previousAutoStart.HasValue &&
                previousAutoStart.Value != requestedAutoStart)
            {
                try
                {
                    _autoStartService.SetEnabled(previousAutoStart.Value);
                }
                catch (Exception rollbackException)
                {
                    rollbackErrors.Add(rollbackException);
                }
            }

            _diagnosticLog.Error("MainSettingsSaveFailed", exception, new
            {
                SettingsWereSaved = settingsWereSaved,
                RollbackSucceeded = rollbackErrors.Count == 0,
                RollbackErrorCount = rollbackErrors.Count
            });
            RefreshHeader();

            var message = rollbackErrors.Count == 0
                ? exception.Message
                : $"{exception.Message}\n\n" +
                  "Не удалось полностью вернуть предыдущие настройки. " +
                  "Перезапустите программу и проверьте их ещё раз.";

            MessageBox.Show(
                this,
                message,
                "Не удалось сохранить настройки",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return false;
        }
    }

    private bool TryValidateEditor(out string message)
    {
        try
        {
            var settings = CollectSettings();
            _ = new LanguageSwitcherSettingsSnapshot(
                excludedWords: settings.ExcludedWords,
                userRules: settings.UserRules,
                defaultMode: settings.DefaultMode,
                applicationProfiles: settings.ApplicationProfiles,
                manualCorrectionHotkey:
                    settings.ManualCorrectionHotkey,
                selectionCorrectionHotkey:
                    settings.SelectionCorrectionHotkey,
                unverifiedInputApplications:
                    settings.UnverifiedInputApplications);
            message = string.Empty;
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidDataException)
        {
            message = exception.Message;
            return false;
        }
    }

    private bool ResolveUnsavedChanges(string prompt)
    {
        var hasDraft = HasRuleDraft();
        if (!_dirty && !hasDraft)
        {
            return true;
        }

        using var dialog = new UnsavedChangesDialog(
            hasDraft ? "Есть незавершённое правило. Выйти без сохранения изменений?" : prompt,
            canSave: !hasDraft);
        dialog.ShowDialog(this);
        return dialog.Choice switch
        {
            UnsavedChangesChoice.Save when !hasDraft => SaveSettings(),
            UnsavedChangesChoice.Discard => DiscardChanges(),
            _ => false
        };
    }

    private bool ConfirmApplicationExit()
    {
        var result = MessageBox.Show(
            this,
            "Закрыть KL Corrector?\n\n" +
            "Автоматическое исправление перестанет работать.",
            "Выход из KL Corrector",
            MessageBoxButtons.OKCancel,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button1);
        return result == DialogResult.OK;
    }

    private bool DiscardChanges()
    {
        LoadSettings();
        return true;
    }

    private void AddCurrentApplication()
    {
        if (_applicationsSettings.CurrentApplication is null)
        {
            MessageBox.Show(
                this,
                "Выберите приложение в выпадающем списке.",
                "Приложение не определено",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        _applicationsSettings.AddCurrentProfile();
    }

    private void ConfigureCurrentApplicationAccess(
        ForegroundApplicationIdentity application)
    {
        ShowUnverifiedInputPrompt(new UnverifiedInputContext(
            application,
            "OpenedFromSettings"));
    }

    private void RefreshApplicationChoices() =>
        _applicationsSettings.SetApplicationChoices(
            _applicationTracker.GetApplicationChoices());

    private void ImportSettings()
    {
        if (HasPendingEdits())
        {
            var discard = MessageBox.Show(
                this,
                "Импорт заменит несохранённые изменения. Продолжить?",
                "Импорт настроек",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2);
            if (discard != DialogResult.Yes)
            {
                return;
            }
        }

        using var dialog = new OpenFileDialog
        {
            Title = "Импорт настроек KL Corrector",
            Filter = "JSON-файлы (*.json)|*.json|Все файлы (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            _settingsStore.Import(dialog.FileName);
            LoadSettings();
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidDataException or
            JsonException or UnauthorizedAccessException or IOException)
        {
            MessageBox.Show(
                this,
                exception.Message,
                "Не удалось импортировать настройки",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private string? SelectExportPath()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Экспорт сохранённых настроек KL Corrector",
            Filter = "JSON-файлы (*.json)|*.json",
            DefaultExt = "json",
            AddExtension = true,
            FileName = "kl-corrector-settings.json"
        };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    }

    internal void ExportSettings(Func<string?> selectPath)
    {
        if (selectPath() is not { } path)
        {
            return;
        }

        try
        {
            _settingsStore.Export(path);
        }
        catch (Exception exception) when (
            exception is ArgumentException or UnauthorizedAccessException or
            IOException)
        {
            MessageBox.Show(
                this,
                exception.Message,
                "Не удалось экспортировать настройки",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void OnCurrentApplicationChanged(
        ForegroundApplicationIdentity application)
    {
        RunOnUiThread(() =>
        {
            _applicationsSettings.AddDetectedApplication(
                application,
                requiresDecision: false,
                select: false);
            RefreshHeader();
        });
    }

    private void UpdateGlobalStatus(string status)
    {
        RunOnUiThread(() =>
        {
            if (status.StartsWith(
                    "Глобальный ввод активен",
                    StringComparison.OrdinalIgnoreCase))
            {
                _controllerHasError = false;
            }
            else if (status.Equals(
                         "Глобальный ввод остановлен.",
                         StringComparison.OrdinalIgnoreCase))
            {
                _controllerHasError = false;
            }
            else if (status.StartsWith(
                         "Глобальный ввод недоступен",
                         StringComparison.OrdinalIgnoreCase) ||
                     status.StartsWith(
                         "Не удалось изменить состояние",
                         StringComparison.OrdinalIgnoreCase) ||
                     status.StartsWith(
                         "Глобальный ввод остановлен:",
                         StringComparison.OrdinalIgnoreCase))
            {
                _controllerHasError = true;
            }
            else
            {
                // A single operation can fail while the input controller is still healthy.
                return;
            }

            RefreshHeader();
        });
    }

    private void RefreshHeader()
    {
        _applicationsSettings.SetSavedSettings(_settingsStore.Current);
        var status = _controllerHasError
            ? HeaderState.Error
            : _globalInputController.IsRunning ? HeaderState.Running : HeaderState.Paused;
        _header.SetStatus(status);
        if (RuntimeStatus != status)
        {
            RuntimeStatus = status;
            RuntimeStatusChanged?.Invoke();
        }
    }

    private void UpdateApplicationsNavigationTitle(int pendingCount)
    {
        _navigation.SetPageTitle(
            _applicationsSettings,
            pendingCount > 0
            ? $"Приложения ({pendingCount})"
            : "Приложения");
    }

    private void RunOnUiThread(Action action)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired)
        {
            if (IsHandleCreated)
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (!IsDisposed && !Disposing && IsHandleCreated)
                        {
                            action();
                        }
                    }));
                }
                catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated)
                {
                    // The handle may be destroyed between the check and BeginInvoke.
                }
            }

            return;
        }

        if (Environment.CurrentManagedThreadId == _uiThreadId && !IsDisposed && !Disposing)
        {
            action();
        }
    }

    private void MarkDirty()
    {
        if (_loading)
        {
            return;
        }

        SetDirty(true);
    }

    private void SetDirty(bool dirty)
    {
        _dirty = dirty;
        var valid = !dirty || TryValidateEditor(out _);
        _footer.SetChangeState(dirty, valid);
    }

    private void FocusFirstValidationError()
    {
        if (!_hotkeysSettings.IsValid)
        {
            _navigation.SelectPage(_hotkeysSettings);
            _hotkeysSettings.FocusFirstInvalidField();
            return;
        }

        _navigation.SelectPage(_replacementsSettings);
        _replacementsSettings.FocusFirstInput();
    }
}
