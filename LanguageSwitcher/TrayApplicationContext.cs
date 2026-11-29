using System.Diagnostics;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using LanguageSwitcher.Diagnostics;
using LanguageSwitcher.Input;
using LanguageSwitcher.Input.Privacy;
using LanguageSwitcher.Notifications;
using LanguageSwitcher.Personalization;
using LanguageSwitcher.Settings;
using LanguageSwitcher.Statistics;
using LanguageSwitcher.UI;

namespace LanguageSwitcher;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly DiagnosticLog _diagnosticLog = new();
    private readonly UsageStatisticsStore _usageStatisticsStore;
    private readonly CrashReportCollector _crashReportCollector;
    private readonly UserSettingsStore _userSettingsStore;
    private readonly PendingAccessRequestStore _pendingAccessRequests;
    private readonly ForegroundApplicationService
        _foregroundApplicationService = new();
    private readonly ForegroundApplicationTracker _applicationTracker;
    private readonly GlobalInputController _globalInputController;
    private readonly AutoStartService _autoStartService = new();
    private readonly MainForm _mainForm;
    private readonly ContextMenuStrip _trayMenu = new();
    private readonly NotifyIcon _notifyIcon = new();
    private readonly System.Windows.Forms.Timer _accessReminderTimer = new()
    {
        Interval = 30 * 60 * 1000
    };
    private readonly System.Windows.Forms.Timer
        _focusLossNotificationTimer = new()
        {
            Interval = 350
        };
    private readonly DeferredAccessNotificationQueue
        _deferredAccessNotifications = new();
    private readonly SessionDiagnosticDeduplicator
        _sessionDiagnosticDeduplicator = new();
    private readonly ToolStripMenuItem _statusItem = new();
    private readonly ToolStripMenuItem _openSettingsItem = new();
    private readonly ToolStripMenuItem _pauseItem = new();
    private readonly ToolStripMenuItem _automaticCorrectionItem = new();
    private readonly ToolStripMenuItem _lastCorrectionItem = new();
    private readonly ToolStripMenuItem _autoStartItem = new();
    private readonly ToolStripMenuItem _aboutItem = new();
    private readonly ToolStripMenuItem _exitItem = new();

    private bool _hasError;
    private bool _exitRequested;
    private bool _resourcesDisposed;
    private bool _trayHintShown;
    private bool _personalizationBalloonActive;
    private BalloonPurpose _activeBalloonPurpose;
    private string? _pendingStartupUpdate;
    private Updates.VerifiedUpdateInstaller? _pendingInstaller;
    private UnverifiedInputContext? _accessNotificationContext;

    internal TrayApplicationContext(
        CrashReportCollector crashReportCollector,
        bool skipAutomaticUpdate = false)
    {
        _crashReportCollector = crashReportCollector
            ?? throw new ArgumentNullException(
                nameof(crashReportCollector));
        _usageStatisticsStore = new UsageStatisticsStore(
            runtimeSampler: CaptureUsageRuntimeSample);
        _userSettingsStore = new UserSettingsStore(_diagnosticLog);
        _pendingAccessRequests = new PendingAccessRequestStore(
            _diagnosticLog,
            _userSettingsStore.SettingsDirectory);
        _applicationTracker = new ForegroundApplicationTracker(
            _foregroundApplicationService);
        _applicationTracker.Start();
        _globalInputController = new GlobalInputController(
            _diagnosticLog,
            _userSettingsStore,
            _applicationTracker,
            new WindowsInputPrivacyGuard(),
            foregroundApplicationService:
                _foregroundApplicationService);
        _mainForm = new MainForm(
            _diagnosticLog,
            _globalInputController,
            _userSettingsStore,
            _autoStartService,
            _applicationTracker,
            _usageStatisticsStore,
            _crashReportCollector.ReportDirectory);
        _mainForm.RegisterPendingAccessRequests(
            _pendingAccessRequests.Current);

        ConfigureTrayMenu();
        ConfigureNotifyIcon();
        SubscribeToEvents();
        WriteApplicationStartedEvent();

        var startsHidden =
            _userSettingsStore.Current.StartMinimizedToTray;
        InitializeMainWindowVisibility(
            this,
            _mainForm,
            startsHidden);
        if (startsHidden)
        {
            _diagnosticLog.Info("MainWindowStartedHiddenToTray");
        }
        StartGlobalInput();
        RefreshTrayState();
        _accessReminderTimer.Start();
        if (_mainForm.IsHandleCreated)
        {
            _mainForm.BeginInvoke(() =>
            {
                CheckPendingAccessReminders();
                ShowPendingPersonalizationSuggestion();
                _ = _mainForm.CheckForStartupUpdateAsync(skipAutomaticUpdate);
            });
        }
    }

    protected override void ExitThreadCore()
    {
        DisposeResources();
        base.ExitThreadCore();
    }

    public void HandleExternalActivation()
    {
        RunOnUiThread(() =>
        {
            _mainForm.ShowFromTray();
            _diagnosticLog.Info("MainWindowShownFromSecondaryLaunch");
        });
    }

    internal static void InitializeMainWindowVisibility(
        ApplicationContext context,
        Form mainWindow,
        bool startMinimizedToTray)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(mainWindow);

        if (startMinimizedToTray)
        {
            _ = mainWindow.Handle;
            mainWindow.BeginInvoke(() =>
                context.MainForm = mainWindow);
            return;
        }

        context.MainForm = mainWindow;
        mainWindow.Show();
    }

    private void ConfigureTrayMenu()
    {
        _statusItem.Enabled = false;

        _openSettingsItem.Text = "Настройки";
        _openSettingsItem.Font = new Font(
            _openSettingsItem.Font,
            FontStyle.Bold);
        _openSettingsItem.Click += (_, _) => OpenSettings();

        _pauseItem.Click += (_, _) => TogglePause(fromSettings: false);

        _automaticCorrectionItem.Text = "Автоматическое исправление";
        _automaticCorrectionItem.Click += (_, _) =>
            ToggleAutomaticCorrection();

        _lastCorrectionItem.Text = "Последнее исправление: нет";
        _lastCorrectionItem.Enabled = false;

        _autoStartItem.Text = "Запускать вместе с Windows";
        _autoStartItem.Click += (_, _) => ToggleAutoStart();

        _aboutItem.Text = "О программе";
        _aboutItem.Click += (_, _) => _mainForm.ShowUpdateSettings();

        _exitItem.Text = "Выход";
        _exitItem.Click += (_, _) => ExitApplication();

        _trayMenu.Items.AddRange(
        [
            _statusItem,
            new ToolStripSeparator(),
            _openSettingsItem,
            _pauseItem,
            _automaticCorrectionItem,
            _lastCorrectionItem,
            new ToolStripSeparator(),
            _autoStartItem,
            _aboutItem,
            new ToolStripSeparator(),
            _exitItem
        ]);

        _trayMenu.Opening += (_, _) =>
        {
            RefreshTrayState();
            UiAppearance.Apply(_trayMenu);
        };
    }

    private void ConfigureNotifyIcon()
    {
        _notifyIcon.ContextMenuStrip = _trayMenu;
        _notifyIcon.Icon = AppIconProvider.ForTray;
        _notifyIcon.Text = "KL Corrector";
        _notifyIcon.Visible = true;
        _notifyIcon.DoubleClick += (_, _) => OpenSettings();
        _notifyIcon.BalloonTipClicked += (_, _) =>
        {
            var purpose = _activeBalloonPurpose;
            _activeBalloonPurpose = BalloonPurpose.None;
            if (purpose == BalloonPurpose.AccessRequest)
            {
                OpenAccessRequestFromNotification();
            }
            else if (purpose == BalloonPurpose.AccessSummary)
            {
                _mainForm.ShowPendingAccessRequests(
                    _pendingAccessRequests.Current);
            }
            else if (purpose == BalloonPurpose.Personalization &&
                     _personalizationBalloonActive)
            {
                _personalizationBalloonActive = false;
                OpenPersonalizationManagement();
            }
            else if (purpose == BalloonPurpose.Update)
            {
                _mainForm.ShowUpdateSettings();
            }
            QueuePendingUpdateNotification();
        };
        _notifyIcon.BalloonTipClosed += (_, _) => QueuePendingUpdateNotification(_activeBalloonPurpose);
    }

    private void SubscribeToEvents()
    {
        _mainForm.HiddenToTray += OnMainFormHiddenToTray;
        _mainForm.PauseToggleRequested += OnMainFormPauseToggleRequested;
        _mainForm.StartupUpdateAvailable += OnStartupUpdateAvailable;
        _mainForm.VerifiedUpdateReady += InstallVerifiedUpdate;
        _mainForm.UnverifiedInputChoiceCompleted +=
            OnUnverifiedInputChoiceCompleted;
        _userSettingsStore.SettingsChanged += OnUserSettingsChanged;
        _accessReminderTimer.Tick += OnAccessReminderTimerTick;
        _focusLossNotificationTimer.Tick +=
            OnFocusLossNotificationTimerTick;
        _globalInputController.StatusChanged += OnControllerStatusChanged;
        _globalInputController.LastCorrectionChanged += OnLastCorrectionChanged;
        _globalInputController.UnverifiedInputContextBlocked +=
            OnUnverifiedInputContextBlocked;
        if (BetaDiagnostics.Enabled)
        {
            _globalInputController.AnalysisCompleted +=
                _usageStatisticsStore.RecordAnalysis;
            _diagnosticLog.EventWritten +=
                _usageStatisticsStore.RecordDiagnosticEvent;
        }
        _diagnosticLog.EventWritten +=
            _crashReportCollector.ObserveDiagnosticEvent;
        _globalInputController.LearningSignals.SuggestionCreated +=
            OnPersonalizationSuggestionCreated;
        _globalInputController.LearningSignals.ReplacementSuggestionCreated +=
            OnReplacementSuggestionCreated;
    }

    private void WriteApplicationStartedEvent()
    {
        _diagnosticLog.Info("ApplicationStarted", new
        {
            Version = AppVersionInfo.Current,
            Framework = RuntimeInformation.FrameworkDescription,
            OperatingSystem = RuntimeInformation.OSDescription,
            ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            DiagnosticLogAvailable = _diagnosticLog.IsAvailable,
            DevelopmentTextLogging = _diagnosticLog.IncludesUserText,
            TrayMode = true
        });
    }

    private UsageRuntimeSample CaptureUsageRuntimeSample()
    {
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        return new UsageRuntimeSample(
            process.WorkingSet64,
            process.PrivateMemorySize64,
            process.Threads.Count,
            process.HandleCount,
            _diagnosticLog.DroppedEntryCount +
                _diagnosticLog.RecognitionJournal.DroppedEntries,
            _diagnosticLog.LastWriteError is not null ||
                _diagnosticLog.RecognitionJournal.WriteErrors > 0);
    }

    private void StartGlobalInput()
    {
        try
        {
            _globalInputController.Start();
            _hasError = false;
        }
        catch (Exception exception)
        {
            _hasError = true;
            _diagnosticLog.Error("KeyboardHookStartFailed", exception);
            _mainForm.ShowGlobalStatus(
                $"Глобальный ввод недоступен: {exception.Message}");

            _personalizationBalloonActive = false;
            _activeBalloonPurpose = BalloonPurpose.None;
            _notifyIcon.ShowBalloonTip(
                4000,
                "KL Corrector",
                "Не удалось запустить глобальный ввод. Откройте настройки.",
                ToolTipIcon.Error);
        }
    }

    private void OnMainFormPauseToggleRequested() => TogglePause(fromSettings: true);

    private void TogglePause(bool fromSettings)
    {
        try
        {
            if (_globalInputController.IsRunning)
            {
                _globalInputController.Stop();
                _hasError = false;
                _diagnosticLog.Info(fromSettings ? "ApplicationPausedFromSettings" : "ApplicationPausedFromTray");
            }
            else
            {
                _globalInputController.Start();
                _hasError = false;
                _diagnosticLog.Info(fromSettings ? "ApplicationResumedFromSettings" : "ApplicationResumedFromTray");
            }
        }
        catch (Exception exception)
        {
            _hasError = true;
            _diagnosticLog.Error(fromSettings ? "SettingsPauseToggleFailed" : "TrayPauseToggleFailed", exception);
            _mainForm.ShowGlobalStatus(
                $"Не удалось изменить состояние: {exception.Message}");
        }

        RefreshTrayState();
    }

    private void ToggleAutomaticCorrection()
    {
        var enabled = !_globalInputController.AutomaticCorrectionsEnabled;
        _mainForm.SetAutomaticCorrectionsEnabled(enabled);
        _diagnosticLog.Info("AutomaticCorrectionChangedFromTray", new
        {
            Enabled = enabled
        });
        RefreshTrayState();
    }

    private void ToggleAutoStart()
    {
        try
        {
            var enabled = !_autoStartService.IsEnabled();
            _autoStartService.SetEnabled(enabled);
            _diagnosticLog.Info("AutoStartChanged", new
            {
                Enabled = enabled
            });
        }
        catch (Exception exception)
        {
            _hasError = true;
            _diagnosticLog.Error("AutoStartChangeFailed", exception);

            MessageBox.Show(
                _mainForm,
                $"Не удалось изменить автозапуск:\n{exception.Message}",
                "KL Corrector",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }

        RefreshTrayState();
    }

    private void OpenSettings()
    {
        _mainForm.ShowFromTray();
        _diagnosticLog.Info("MainWindowShownFromTray");
    }

    private void OpenPersonalizationManagement()
    {
        OpenSettings();
        _mainForm.ShowPersonalizationManagement();
    }

    private void OnPersonalizationSuggestionCreated(
        LearnedSuppressionDecision suggestion) =>
        RunOnUiThread(() =>
            ShowPersonalizationSuggestion(suggestion));

    private void OnReplacementSuggestionCreated(
        LearnedReplacementDecision suggestion) =>
        RunOnUiThread(() =>
            ShowPersonalizationSuggestion(suggestion));

    private void OnUnverifiedInputContextBlocked(
        UnverifiedInputContext context) =>
        RunOnUiThread(() =>
        {
            _mainForm.RegisterUnverifiedInputContext(context);
            var now = DateTimeOffset.UtcNow;
            _pendingAccessRequests.Register(
                context.Application,
                now);
            var application =
                LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                    context.Application.ProcessName);

            if (context.IsExplicitCommand &&
                _userSettingsStore.Current.PlayBlockedHotkeySound)
            {
                PlayBlockedHotkeySound();
            }

            var notificationsEnabled =
                _userSettingsStore.Current.ShowAccessRequestNotifications;
            if (notificationsEnabled &&
                _deferredAccessNotifications.Schedule(context))
            {
                _focusLossNotificationTimer.Start();
                _diagnosticLog.Info("UnverifiedInputNotificationScheduled", new
                {
                    Application = application,
                    Trigger = context.IsExplicitCommand
                        ? "ExplicitCommand"
                        : "AutomaticInput",
                    Condition = "ApplicationFocusLost"
                });
            }
            else if (_sessionDiagnosticDeduplicator.TryRegister(
                         "UnverifiedInputNotificationDeferred",
                         string.Concat(
                             application,
                             '|',
                             context.Application.ExecutablePath,
                             '|',
                             notificationsEnabled,
                             '|',
                             context.IsExplicitCommand)))
            {
                _diagnosticLog.Info("UnverifiedInputNotificationDeferred", new
                {
                    Application = application,
                    NotificationsEnabled = notificationsEnabled,
                    context.IsExplicitCommand
                });
            }
        });

    private void ShowAccessRequestNotification(
        UnverifiedInputContext context)
    {
        _personalizationBalloonActive = false;
        _accessNotificationContext = context;
        _activeBalloonPurpose = BalloonPurpose.AccessRequest;
        var processName =
            LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                context.Application.ProcessName);
        var displayName =
            ApplicationPresentation.GetDisplayName(
                processName,
                context.Application.ExecutablePath);
        var title = TruncateNotificationText(
            $"Исправление в {displayName} заблокировано",
            63);
        const string message =
            "Не удалось проверить безопасность поля. Нажмите, чтобы " +
            "разрешить или запретить работу KL Corrector в этом приложении.";
        _activeBalloonPurpose = BalloonPurpose.AccessRequest;
        _notifyIcon.ShowBalloonTip(
            8000,
            title,
            message,
            ToolTipIcon.Warning);
    }

    private PendingAccessRequest? FindPendingAccessRequest(
        string? processName,
        string? executablePath)
    {
        var normalizedPath =
            LanguageSwitcherSettingsSnapshot.NormalizeExecutablePath(
                executablePath);
        if (normalizedPath is not null)
        {
            return _pendingAccessRequests.Current.FirstOrDefault(request =>
                string.Equals(
                    request.ExecutablePath,
                    normalizedPath,
                    StringComparison.OrdinalIgnoreCase));
        }

        var normalizedProcess =
            LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                processName);
        return _pendingAccessRequests.Current.FirstOrDefault(request =>
            string.Equals(
                request.ProcessName,
                normalizedProcess,
                StringComparison.OrdinalIgnoreCase));
    }

    private void OpenAccessRequestFromNotification()
    {
        var context = _accessNotificationContext;
        _accessNotificationContext = null;
        if (context is null)
        {
            _mainForm.ShowPendingAccessRequests(
                _pendingAccessRequests.Current);
            return;
        }

        _diagnosticLog.Info("UnverifiedInputNotificationOpened");
        _mainForm.ShowUnverifiedInputPrompt(context, showSettings: true);
    }

    private void OnUnverifiedInputChoiceCompleted(
        ForegroundApplicationIdentity application,
        UnverifiedInputChoice choice)
    {
        _deferredAccessNotifications.Remove(application);
        if (choice == UnverifiedInputChoice.Later)
        {
            _pendingAccessRequests.Snooze(
                application,
                DateTimeOffset.UtcNow);
        }
        else
        {
            _pendingAccessRequests.Remove(application);
        }

        _mainForm.SetPendingAccessRequests(
            _pendingAccessRequests.Current);
        ShowPendingPersonalizationSuggestion();
    }

    private void OnUserSettingsChanged(
        LanguageSwitcherSettingsSnapshot settings)
    {
        _pendingAccessRequests.RemoveResolved(settings);
        if (settings.ShowAccessRequestNotifications)
        {
            _deferredAccessNotifications.RemoveResolved(settings);
        }
        else
        {
            _deferredAccessNotifications.Clear();
        }
        if (!_deferredAccessNotifications.HasPending)
        {
            _focusLossNotificationTimer.Stop();
        }

        _mainForm.SetPendingAccessRequests(
            _pendingAccessRequests.Current);
    }

    private void OnFocusLossNotificationTimerTick(
        object? sender,
        EventArgs eventArgs)
    {
        var foregroundApplication =
            _applicationTracker.GetForegroundApplicationIdentity();
        var context = _deferredAccessNotifications
            .TakeAfterFocusLoss(foregroundApplication);
        if (context is null)
        {
            if (!_deferredAccessNotifications.HasPending)
            {
                _focusLossNotificationTimer.Stop();
            }

            return;
        }

        ShowAccessRequestNotification(context);
        var request = FindPendingAccessRequest(
            context.Application.ProcessName,
            context.Application.ExecutablePath);
        if (request is not null)
        {
            _pendingAccessRequests.MarkNotified(
                request,
                DateTimeOffset.UtcNow);
        }

        _diagnosticLog.Info("UnverifiedInputNotificationShown", new
        {
            Application =
                LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                    context.Application.ProcessName),
            Trigger = "ApplicationFocusLost",
            Channel = "TrayBalloon"
        });

        if (!_deferredAccessNotifications.HasPending)
        {
            _focusLossNotificationTimer.Stop();
        }
    }

    private void OnAccessReminderTimerTick(
        object? sender,
        EventArgs eventArgs)
    {
        CheckPendingAccessReminders();
    }

    private void CheckPendingAccessReminders()
    {
        if (!_userSettingsStore.Current.ShowAccessRequestNotifications)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var due = _pendingAccessRequests.Current
            .Where(request =>
                PendingAccessRequestStore.ShouldNotify(
                    request,
                    isExplicitCommand: false,
                    now) &&
                IsApplicationRunning(request))
            .ToArray();
        if (due.Length == 0)
        {
            return;
        }

        if (due.Length == 1)
        {
            var request = due[0];
            ShowAccessRequestNotification(new UnverifiedInputContext(
                request.ToApplicationIdentity(),
                "PeriodicReminder"));
        }
        else
        {
            _personalizationBalloonActive = false;
            _accessNotificationContext = null;
            var title = $"Нерешённых запросов: {due.Length}";
            const string message =
                "KL Corrector не может исправлять текст в некоторых " +
                "приложениях. Нажмите, чтобы открыть список.";
            _activeBalloonPurpose = BalloonPurpose.AccessSummary;
            _notifyIcon.ShowBalloonTip(
                8000,
                title,
                message,
                ToolTipIcon.Warning);
        }

        foreach (var request in due)
        {
            _pendingAccessRequests.MarkNotified(request, now);
        }

        _diagnosticLog.Info("PendingAccessReminderShown", new
        {
            Count = due.Length
        });
    }

    private static bool IsApplicationRunning(PendingAccessRequest request)
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(request.ProcessName);
        }
        catch
        {
            return false;
        }

        try
        {
            foreach (var process in processes)
            {
                if (request.ExecutablePath is null)
                {
                    return true;
                }

                try
                {
                    if (string.Equals(
                            process.MainModule?.FileName,
                            request.ExecutablePath,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch (Exception exception) when (
                    exception is InvalidOperationException or
                    System.ComponentModel.Win32Exception or
                    NotSupportedException)
                {
                    return true;
                }
            }

            return false;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static string TruncateNotificationText(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        return string.Concat(text.AsSpan(0, maxLength - 1), "…");
    }

    private void PlayBlockedHotkeySound()
    {
        try
        {
            SystemSounds.Exclamation.Play();
            _diagnosticLog.Info("BlockedHotkeySoundPlayed");
        }
        catch (Exception exception)
        {
            _diagnosticLog.Error("BlockedHotkeySoundFailed", exception);
        }
    }

    private void ShowPendingPersonalizationSuggestion()
    {
        var suggestion = _globalInputController.LearningSignals
            .Current
            .LearnedDecisions
            .FirstOrDefault(decision =>
                decision.State == LearnedDecisionState.Proposed &&
                decision.NotificationPending);
        if (suggestion is not null)
        {
            ShowPersonalizationSuggestion(suggestion);
            return;
        }

        var replacementSuggestion = _globalInputController.LearningSignals
            .Current
            .LearnedReplacementDecisions
            .FirstOrDefault(decision =>
                decision.State == LearnedDecisionState.Proposed &&
                decision.NotificationPending);
        if (replacementSuggestion is not null)
        {
            ShowPersonalizationSuggestion(replacementSuggestion);
        }
    }

    private void ShowPersonalizationSuggestion(
        LearnedSuppressionDecision suggestion)
    {
        if (suggestion.State != LearnedDecisionState.Proposed ||
            !suggestion.NotificationPending)
        {
            return;
        }

        _personalizationBalloonActive = true;
        _activeBalloonPurpose = BalloonPurpose.Personalization;
        _notifyIcon.ShowBalloonTip(
            6000,
            "Предложение персонализации",
            $"Вы несколько раз отменяли исправление «{suggestion.Token}» " +
            $"в {suggestion.Application}. Нажмите, чтобы решить, " +
            "нужно ли его запомнить.",
            ToolTipIcon.Info);
        _globalInputController.LearningSignals
            .MarkSuggestionNotified(suggestion);
    }

    private void ShowPersonalizationSuggestion(
        LearnedReplacementDecision suggestion)
    {
        if (suggestion.State != LearnedDecisionState.Proposed ||
            !suggestion.NotificationPending)
        {
            return;
        }

        _personalizationBalloonActive = true;
        _activeBalloonPurpose = BalloonPurpose.Personalization;
        _notifyIcon.ShowBalloonTip(
            6000,
            "Предложение персонализации",
            $"Вы несколько раз вручную исправляли " +
            $"«{suggestion.InputToken}» на " +
            $"«{suggestion.ReplacementToken}» в " +
            $"{suggestion.Application}. Нажмите, чтобы решить, " +
            "нужно ли применять эту замену автоматически.",
            ToolTipIcon.Info);
        _globalInputController.LearningSignals
            .MarkSuggestionNotified(suggestion);
    }

    private void OnMainFormHiddenToTray()
    {
        _diagnosticLog.Info("MainWindowHiddenToTray");

        if (_trayHintShown || _pendingAccessRequests.Current.Count > 0)
        {
            return;
        }

        _trayHintShown = true;
        _personalizationBalloonActive = false;
        _activeBalloonPurpose = BalloonPurpose.None;
        _notifyIcon.ShowBalloonTip(
            3000,
            "KL Corrector продолжает работу",
            "Для настроек или выхода используйте значок в системном трее.",
            ToolTipIcon.Info);
    }

    private void OnControllerStatusChanged(string status)
    {
        RunOnUiThread(() =>
        {
            if (status.Contains("активен", StringComparison.OrdinalIgnoreCase))
            {
                _hasError = false;
            }
            else if (status.Contains("не удалось", StringComparison.OrdinalIgnoreCase) ||
                     status.Contains("недоступен", StringComparison.OrdinalIgnoreCase) ||
                     status.Contains("остановлен:", StringComparison.OrdinalIgnoreCase))
            {
                _hasError = true;
            }

            RefreshTrayState();
        });
    }

    private void OnLastCorrectionChanged(string summary)
    {
        RunOnUiThread(() =>
        {
            var singleLine = summary
                .Replace('\r', ' ')
                .Replace('\n', ' ');

            if (singleLine.Length > 48)
            {
                singleLine = string.Concat(singleLine.AsSpan(0, 45), "…");
            }

            _lastCorrectionItem.Text = $"Последнее: {singleLine}";
        });
    }

    private void RefreshTrayState()
    {
        if (_resourcesDisposed)
        {
            return;
        }

        var running = _globalInputController.IsRunning;
        var stateText = _hasError
            ? "ошибка"
            : running
                ? "включён"
                : "приостановлен";

        _statusItem.Text = $"KL Corrector — {stateText}";
        _pauseItem.Text = running ? "Приостановить" : "Возобновить";
        _automaticCorrectionItem.Checked =
            _globalInputController.AutomaticCorrectionsEnabled;

        try
        {
            _autoStartItem.Checked = _autoStartService.IsEnabled();
        }
        catch (Exception exception)
        {
            _autoStartItem.Checked = false;
            _diagnosticLog.Error("AutoStartStateReadFailed", exception);
        }

        _notifyIcon.Text = $"KL Corrector — {stateText}";
        _notifyIcon.Icon = AppIconProvider.ForTray;
    }

    private void ExitApplication()
    {
        if (_exitRequested)
        {
            return;
        }

        _exitRequested = true;
        if (!_mainForm.PrepareForApplicationExit())
        {
            _exitRequested = false;
            return;
        }

        _diagnosticLog.Info("ExitRequestedFromTray");
        _notifyIcon.Visible = false;
        _mainForm.Close();
    }

    private bool InstallVerifiedUpdate(Updates.VerifiedUpdateInstaller installer)
    {
        if (_exitRequested || !(installer.IsAutomatic ? _mainForm.PrepareForAutomaticUpdate() : _mainForm.PrepareForApplicationExit()))
            return false;

        _exitRequested = true;
        _pendingInstaller = installer;
        _notifyIcon.Visible = false;
        _mainForm.Close();
        return true;
    }

    internal Updates.VerifiedUpdateInstaller? TakePendingInstaller()
    {
        var installer = _pendingInstaller;
        _pendingInstaller = null;
        return installer;
    }

    private void RunOnUiThread(Action action)
    {
        if (_resourcesDisposed || _mainForm.IsDisposed)
        {
            return;
        }

        try
        {
            if (_mainForm.InvokeRequired)
            {
                if (_mainForm.IsHandleCreated)
                {
                    _mainForm.BeginInvoke(action);
                }
            }
            else
            {
                action();
            }
        }
        catch (InvalidOperationException)
        {
            // Окно уже закрывается.
        }
    }

    private void OnStartupUpdateAvailable(string version)
    {
        _pendingStartupUpdate = version;
        ShowPendingUpdateNotification();
    }

    private void QueuePendingUpdateNotification(BalloonPurpose? closed = null)
    {
        if (_resourcesDisposed || !_mainForm.IsHandleCreated) return;
        // Let any click belonging to the old notification run before showing a new one.
        _mainForm.BeginInvoke(() =>
        {
            if (_resourcesDisposed) return;
            if (closed == _activeBalloonPurpose) _activeBalloonPurpose = BalloonPurpose.None;
            ShowPendingUpdateNotification();
        });
    }

    private void ShowPendingUpdateNotification()
    {
        if (_resourcesDisposed || _activeBalloonPurpose != BalloonPurpose.None ||
            _pendingStartupUpdate is not { } version) return;

        _pendingStartupUpdate = null;
        if (!_userSettingsStore.Current.CheckForUpdatesOnStartup) return;
        _activeBalloonPurpose = BalloonPurpose.Update;
        _notifyIcon.ShowBalloonTip(5000, "KL Corrector", $"Доступна версия {version}.", ToolTipIcon.Info);
    }

    private void DisposeResources()
    {
        if (_resourcesDisposed)
        {
            return;
        }

        _resourcesDisposed = true;
        _diagnosticLog.Info("ApplicationClosing");
        _crashReportCollector.CompleteSession();
        _mainForm.HiddenToTray -= OnMainFormHiddenToTray;
        _mainForm.StartupUpdateAvailable -= OnStartupUpdateAvailable;
        _mainForm.VerifiedUpdateReady -= InstallVerifiedUpdate;
        _mainForm.PauseToggleRequested -= OnMainFormPauseToggleRequested;
        _mainForm.UnverifiedInputChoiceCompleted -=
            OnUnverifiedInputChoiceCompleted;
        _userSettingsStore.SettingsChanged -= OnUserSettingsChanged;
        _accessReminderTimer.Tick -= OnAccessReminderTimerTick;
        _focusLossNotificationTimer.Tick -=
            OnFocusLossNotificationTimerTick;
        _globalInputController.StatusChanged -= OnControllerStatusChanged;
        _globalInputController.LastCorrectionChanged -= OnLastCorrectionChanged;
        _globalInputController.UnverifiedInputContextBlocked -=
            OnUnverifiedInputContextBlocked;
        _globalInputController.AnalysisCompleted -=
            _usageStatisticsStore.RecordAnalysis;
        _globalInputController.LearningSignals.SuggestionCreated -=
            OnPersonalizationSuggestionCreated;
        _globalInputController.LearningSignals.ReplacementSuggestionCreated -=
            OnReplacementSuggestionCreated;

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _accessReminderTimer.Stop();
        _accessReminderTimer.Dispose();
        _focusLossNotificationTimer.Stop();
        _focusLossNotificationTimer.Dispose();
        _trayMenu.Dispose();

        _diagnosticLog.EventWritten -=
            _usageStatisticsStore.RecordDiagnosticEvent;
        _diagnosticLog.EventWritten -=
            _crashReportCollector.ObserveDiagnosticEvent;
        _globalInputController.Dispose();
        _applicationTracker.Dispose();
        _usageStatisticsStore.Dispose();
        _diagnosticLog.Dispose();
    }

    private enum BalloonPurpose
    {
        None,
        AccessRequest,
        AccessSummary,
        Personalization,
        Update
    }
}
