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
    private readonly Func<string, string, bool> _confirmSettingsAction;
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
    private bool _autoStartEnabled;
    private bool _restoringApplications;
    private bool _confirmingSettings;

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
        Func<string, bool>? confirmManualUpdate = null,
        Func<string, string, bool>? confirmSettingsAction = null)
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
        _confirmSettingsAction = confirmSettingsAction ?? ShowSettingsConfirmation;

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
        var restoring = !Visible || WindowState == FormWindowState.Minimized;
        if (!Visible)
        {
            Show();
        }

        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        if (restoring) FitToWorkingArea();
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
                    if (DuringConfirmation(() => _confirmManualUpdate(version)))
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

    private bool HasPendingEdits() => _confirmingSettings || HasRuleDraft();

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
        if (!ConfirmDiscardRuleDraft())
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
        _ = DuringConfirmation(() =>
        {
            if (showSettings) return dialog.ShowDialog(this);
            dialog.StartPosition = FormStartPosition.CenterScreen;
            return dialog.ShowDialog();
        });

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

        if (eventArgs.CloseReason == CloseReason.UserClosing && !HasRuleDraft() &&
            !DuringConfirmation(ConfirmApplicationExit))
        {
            eventArgs.Cancel = true;
            return;
        }

        if (!ConfirmDiscardRuleDraft())
        {
            eventArgs.Cancel = true;
            return;
        }

        if (eventArgs.CloseReason == CloseReason.UserClosing)
        {
            _allowApplicationExit = true;
        }
    }

    protected override void OnLoad(EventArgs eventArgs)
    {
        base.OnLoad(eventArgs);
        FitToWorkingArea();
    }

    protected override void OnResizeEnd(EventArgs eventArgs)
    {
        // WinForms raises this after moving as well as after resizing.
        FitToWorkingArea();
        base.OnResizeEnd(eventArgs);
    }

    private void FitToWorkingArea()
    {
        if (!IsHandleCreated || WindowState != FormWindowState.Normal) return;

        var work = Screen.FromHandle(Handle).WorkingArea;
        var current = Bounds;
        if (work.Contains(current)) return;

        var width = Math.Max(MinimumSize.Width, Math.Min(current.Width, work.Width));
        var height = Math.Max(MinimumSize.Height, Math.Min(current.Height, work.Height));
        var left = Math.Clamp(current.Left, work.Left, Math.Max(work.Left, work.Right - width));
        var top = Math.Clamp(current.Top, work.Top, Math.Max(work.Top, work.Bottom - height));
        var fitted = new Rectangle(left, top, width, height);
        if (fitted != current) Bounds = fitted;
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
        _generalSettings.Changed += SaveGeneralSettings;
        _header.PauseToggleRequested += () => PauseToggleRequested?.Invoke();
        _suggestionsSettings.OpenRequested += ShowPersonalizationManagement;
#if BETA_DIAGNOSTICS
        _diagnosticsSettings.StatisticsRequested += ShowUsageStatistics;
        _diagnosticsSettings.RecognitionJournalRequested += ShowRecognitionJournal;
#endif
        _diagnosticsSettings.CrashReportsRequested += OpenCrashReports;
        _applicationsSettings.Changed += SaveApplicationSettings;
        _applicationsSettings.ConfirmRemoval = () => ConfirmSettingsAction(
            "Удалить профиль и настройки доступа выбранного приложения?", "Удаление настроек");
        _applicationsSettings.ConfirmAccess = dialog => DuringConfirmation(() => dialog.ShowDialog(this));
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
        _exceptionsSettings.Commit = SaveExcludedWords;
        _exceptionsSettings.ConfirmRemoval = () => ConfirmSettingsAction(
            "Удалить выбранное исключение?", "Удаление исключения");
        _replacementsSettings.Commit = SaveReplacementRules;
        _replacementsSettings.ConfirmRemoval = () => ConfirmSettingsAction(
            "Удалить выбранную замену?", "Удаление замены");
        _hotkeysSettings.Changed += SaveHotkeys;
        _aboutSettings.UpdateModeChanged += SaveUpdateMode;
        _aboutSettings.UpdateCheckRequested += async () => await CheckForUpdatesAsync(startup: false);
        _aboutSettings.ReleasePageRequested += OpenUpdateReleasePage;

        _footer.ImportRequested += ImportSettings;
        _footer.ExportRequested += () => ExportSettings(SelectExportPath);
    }

    private void LoadSettings()
    {
        _loading = true;
        try
        {
            var settings = _settingsStore.Current;
            try
            {
                _autoStartEnabled = _autoStartService.IsEnabled();
            }
            catch (Exception exception)
            {
                _diagnosticLog.Error("AutoStartStateReadFailed", exception);
            }

            LoadGeneralSettings(settings);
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
            _footer.SetSaveError(null);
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

    private void LoadGeneralSettings(LanguageSwitcherSettingsSnapshot settings) =>
        _generalSettings.LoadValues(
            settings.DefaultMode,
            _autoStartEnabled,
            settings.StartMinimizedToTray,
            settings.ShowAccessRequestNotifications,
            settings.PlayBlockedHotkeySound,
            settings.EnableShortPhraseCorrection,
            settings.UseDarkTheme);

    private void SaveGeneralSettings()
    {
        if (_loading) return;

        if (_generalSettings.AutoStart != _autoStartEnabled)
        {
            try
            {
                _autoStartService.SetEnabled(_generalSettings.AutoStart);
                _autoStartEnabled = _generalSettings.AutoStart;
                _footer.SetSaveError(null);
            }
            catch (Exception exception)
            {
                LoadGeneralSettings(_settingsStore.Current);
                ReportSaveError(exception);
            }

            return;
        }

        if (PersistSettings(settings =>
            {
                settings.DefaultMode = _generalSettings.DefaultMode;
                settings.StartMinimizedToTray = _generalSettings.StartMinimizedToTray;
                settings.ShowAccessRequestNotifications = _generalSettings.ShowAccessRequestNotifications;
                settings.PlayBlockedHotkeySound = _generalSettings.PlayBlockedHotkeySound;
                settings.EnableShortPhraseCorrection = _generalSettings.EnableShortPhraseCorrection;
                settings.UseDarkTheme = _generalSettings.UseDarkTheme;
            }) is not null)
        {
            LoadGeneralSettings(_settingsStore.Current);
        }
        else if (UiAppearance.UseDarkTheme != _settingsStore.Current.UseDarkTheme)
        {
            UiAppearance.SetDarkTheme(_settingsStore.Current.UseDarkTheme);
        }
    }

    private void SaveApplicationSettings()
    {
        if (_loading || _restoringApplications) return;

        if (PersistSettings(settings =>
            {
                settings.ApplicationProfiles = _applicationsSettings.Profiles.ToList();
                settings.UnverifiedInputApplications = _applicationsSettings.UnverifiedInputApplications.ToList();
            }) is null)
        {
            RefreshHeader();
            return;
        }

        // A combo-box commit can be inside a DataGridView event that forbids rebuilding rows.
        _restoringApplications = true;
        void RestoreApplications()
        {
            try
            {
                var current = _settingsStore.Current;
                _applicationsSettings.LoadApplications(current.ApplicationProfiles, current.UnverifiedInputApplications);
                RefreshHeader();
            }
            finally
            {
                _restoringApplications = false;
            }
        }

        if (IsHandleCreated) BeginInvoke(RestoreApplications);
        else RestoreApplications();
    }

    private string? SaveExcludedWords(IReadOnlyList<string> words) =>
        GetRuleConflict(words, _settingsStore.Current.UserRules) ??
        PersistSettings(settings => settings.ExcludedWords = words.ToList());

    private string? SaveReplacementRules(IReadOnlyList<UserCorrectionRule> rules) =>
        GetRuleConflict(_settingsStore.Current.ExcludedWords, rules) ??
        PersistSettings(settings => settings.UserRules = rules.ToList());

    private static string? GetRuleConflict(IEnumerable<string> words, IEnumerable<UserCorrectionRule> rules)
    {
        var excluded = new HashSet<string>(words, StringComparer.OrdinalIgnoreCase);
        var conflict = rules.FirstOrDefault(rule => excluded.Contains(rule.Source));
        return conflict is null
            ? null
            : $"Слово «{conflict.Source}» одновременно исключено и используется как источник замены.";
    }

    private void SaveHotkeys()
    {
        if (_loading || !_hotkeysSettings.IsValid ||
            _hotkeysSettings.ManualHotkey is not { } manual ||
            _hotkeysSettings.SelectionHotkey is not { } selection)
        {
            return;
        }

        if (PersistSettings(settings =>
            {
                settings.ManualCorrectionHotkey = manual;
                settings.SelectionCorrectionHotkey = selection;
            }) is not null)
        {
            var current = _settingsStore.Current;
            _hotkeysSettings.LoadHotkeys(current.ManualCorrectionHotkey, current.SelectionCorrectionHotkey);
        }
    }

    private void SaveUpdateMode()
    {
        if (_loading) return;
        var automatic = _aboutSettings.AutoInstallUpdates;
        if (automatic == _settingsStore.Current.AutoInstallUpdates) return;

        if ((!automatic || ConfirmSettingsAction(
                "Разрешить KL Corrector автоматически скачивать и устанавливать проверенные обновления?",
                "Автоматические обновления")) &&
            PersistSettings(settings => settings.AutoInstallUpdates = automatic) is null)
        {
            return;
        }

        _loading = true;
        try
        {
            _aboutSettings.LoadUpdateMode(_settingsStore.Current.AutoInstallUpdates, _updateCheckService.HasTrustedKey);
        }
        finally
        {
            _loading = false;
        }
    }

    private string? PersistSettings(Action<LanguageSwitcherSettings> edit)
    {
        try
        {
            var settings = _settingsStore.Current.ToEditable();
            edit(settings);
            _settingsStore.Save(settings);
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return ReportSaveError(exception);
        }

        _footer.SetSaveError(null);
        return null;
    }

    private string ReportSaveError(Exception exception)
    {
        _diagnosticLog.Error("MainSettingsSaveFailed", exception);
        const string message = "Не удалось сохранить настройку. Изменение не применено.";
        _footer.SetSaveError(message);
        return message;
    }

    private bool ConfirmDiscardRuleDraft() => !HasRuleDraft() || DuringConfirmation(() =>
    {
        using var dialog = new UnsavedChangesDialog("Есть незавершённое правило. Выйти, не применяя его?");
        return dialog.ShowDialog(this) == DialogResult.No;
    });

    private bool ConfirmSettingsAction(string message, string title) =>
        DuringConfirmation(() => _confirmSettingsAction(message, title));

    private bool ShowSettingsConfirmation(string message, string title) =>
        MessageBox.Show(this, message, title, MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private T DuringConfirmation<T>(Func<T> action)
    {
        var previous = _confirmingSettings;
        _confirmingSettings = true;
        try { return action(); }
        finally { _confirmingSettings = previous; }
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
        if (HasRuleDraft() && !ConfirmSettingsAction(
                "Импорт заменит настройки и сбросит незавершённое правило. Продолжить?", "Импорт настроек"))
        {
            return;
        }

        using var dialog = new OpenFileDialog
        {
            Title = "Импорт настроек KL Corrector",
            Filter = "JSON-файлы (*.json)|*.json|Все файлы (*.*)|*.*"
        };
        if (DuringConfirmation(() => dialog.ShowDialog(this)) != DialogResult.OK)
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
            Title = "Экспорт настроек KL Corrector",
            Filter = "JSON-файлы (*.json)|*.json",
            DefaultExt = "json",
            AddExtension = true,
            FileName = "kl-corrector-settings.json"
        };
        return DuringConfirmation(() => dialog.ShowDialog(this)) == DialogResult.OK ? dialog.FileName : null;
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

}
