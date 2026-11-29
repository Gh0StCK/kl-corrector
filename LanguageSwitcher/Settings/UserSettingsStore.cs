using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LanguageSwitcher.Diagnostics;
using LanguageSwitcher.Storage;

namespace LanguageSwitcher.Settings;

public sealed class UserSettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = CreateOptions();

    private readonly DiagnosticLog _diagnosticLog;
    private LanguageSwitcherSettingsSnapshot _current;

    public UserSettingsStore(
        DiagnosticLog diagnosticLog,
        string? settingsDirectory = null)
    {
        _diagnosticLog = diagnosticLog
            ?? throw new ArgumentNullException(nameof(diagnosticLog));
        SettingsDirectory = settingsDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LanguageSwitcher");
        SettingsPath = Path.Combine(SettingsDirectory, "settings.json");
        _current = Load();
    }

    public event Action<LanguageSwitcherSettingsSnapshot>? SettingsChanged;

    public string SettingsDirectory { get; }

    public string SettingsPath { get; }

    public LanguageSwitcherSettingsSnapshot Current =>
        Volatile.Read(ref _current);

    public void Save(LanguageSwitcherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var snapshot = CreateSnapshot(settings);
        WriteSnapshot(SettingsPath, snapshot);
        Publish(snapshot, "UserSettingsSaved");
    }

    public void SetUnverifiedInputDecision(
        string processName,
        string? executablePath,
        UnverifiedInputDecision decision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processName);

        var editable = Current.ToEditable();
        var normalizedProcess =
            LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                processName);
        if (!editable.ApplicationProfiles.Any(profile =>
                string.Equals(
                    LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                        profile.ProcessName),
                    normalizedProcess,
                    StringComparison.OrdinalIgnoreCase)))
        {
            editable.ApplicationProfiles.Add(new ApplicationProfile(
                normalizedProcess,
                ApplicationCorrectionMode.Automatic));
        }

        editable.UnverifiedInputApplications.RemoveAll(application =>
            string.Equals(
                LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                    application.ProcessName),
                normalizedProcess,
                StringComparison.OrdinalIgnoreCase));
        editable.UnverifiedInputApplications.Add(
            new UnverifiedInputApplication(
                normalizedProcess,
                executablePath,
                decision));
        Save(editable);
    }

    public void Export(string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var snapshot = Current;
        WriteSnapshot(destinationPath, snapshot);
        _diagnosticLog.Info("UserSettingsExported", new
        {
            ApplicationProfileCount = snapshot.ApplicationProfiles.Count,
            UnverifiedInputApplicationCount =
                snapshot.UnverifiedInputApplications.Count,
            ExcludedWordCount = snapshot.ExcludedWords.Count,
            UserRuleCount = snapshot.UserRules.Count
        });
    }

    public void Import(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        var imported = ReadSnapshot(sourcePath).ToEditable();
        // Automatic installation is local consent, not an importable preference.
        imported.AutoInstallUpdates = false;
        var snapshot = CreateSnapshot(imported);
        WriteSnapshot(SettingsPath, snapshot);
        Publish(snapshot, "UserSettingsImported");
    }

    private LanguageSwitcherSettingsSnapshot Load()
    {
        if (!File.Exists(SettingsPath))
        {
            return new LanguageSwitcherSettingsSnapshot();
        }

        try
        {
            var snapshot = ReadSnapshot(SettingsPath);

            _diagnosticLog.Info("UserSettingsLoaded", CreateCounts(snapshot));
            return snapshot;
        }
        catch (Exception exception)
        {
            var backup = LocalDataRecovery.PreserveInvalidFile(SettingsPath);
            _diagnosticLog.Error(
                "UserSettingsLoadFailed",
                exception,
                new
                {
                    DefaultsApplied = true,
                    InvalidFileBackup = backup.FileName,
                    BackupErrorType = backup.ErrorType
                });
            return new LanguageSwitcherSettingsSnapshot();
        }
    }

    private void Publish(
        LanguageSwitcherSettingsSnapshot snapshot,
        string eventName)
    {
        Volatile.Write(ref _current, snapshot);
        _diagnosticLog.Info(eventName, CreateCounts(snapshot));
        SettingsChanged?.Invoke(snapshot);
    }

    private static LanguageSwitcherSettingsSnapshot ReadSnapshot(string path)
    {
        var json = File.ReadAllText(path, Encoding.UTF8);
        var settings = JsonSerializer.Deserialize<LanguageSwitcherSettings>(
            json,
            SerializerOptions)
            ?? throw new InvalidDataException(
                "Файл настроек не содержит данных.");
        return CreateSnapshot(settings);
    }

    private static LanguageSwitcherSettingsSnapshot CreateSnapshot(
        LanguageSwitcherSettings settings) =>
        settings.SchemaVersion switch
        {
            1 => new LanguageSwitcherSettingsSnapshot(
                settings.ExcludedApplications,
                settings.ExcludedWords,
                settings.UserRules),
            2 => new LanguageSwitcherSettingsSnapshot(
                excludedWords: settings.ExcludedWords,
                userRules: settings.UserRules,
                defaultMode: settings.DefaultMode,
                applicationProfiles: settings.ApplicationProfiles,
                manualCorrectionHotkey: settings.ManualCorrectionHotkey),
            3 => new LanguageSwitcherSettingsSnapshot(
                excludedWords: settings.ExcludedWords,
                userRules: settings.UserRules,
                defaultMode: settings.DefaultMode,
                applicationProfiles: settings.ApplicationProfiles,
                manualCorrectionHotkey: settings.ManualCorrectionHotkey,
                selectionCorrectionHotkey:
                    settings.SelectionCorrectionHotkey,
                startMinimizedToTray:
                    settings.StartMinimizedToTray),
            4 => new LanguageSwitcherSettingsSnapshot(
                excludedWords: settings.ExcludedWords,
                userRules: settings.UserRules,
                defaultMode: settings.DefaultMode,
                applicationProfiles: AddProfilesForAccessDecisions(settings),
                manualCorrectionHotkey: settings.ManualCorrectionHotkey,
                selectionCorrectionHotkey:
                    settings.SelectionCorrectionHotkey,
                startMinimizedToTray:
                    settings.StartMinimizedToTray,
                unverifiedInputApplications:
                    settings.UnverifiedInputApplications),
            5 => new LanguageSwitcherSettingsSnapshot(
                excludedWords: settings.ExcludedWords,
                userRules: settings.UserRules,
                defaultMode: settings.DefaultMode,
                applicationProfiles: AddProfilesForAccessDecisions(settings),
                manualCorrectionHotkey: settings.ManualCorrectionHotkey,
                selectionCorrectionHotkey:
                    settings.SelectionCorrectionHotkey,
                startMinimizedToTray:
                    settings.StartMinimizedToTray,
                unverifiedInputApplications:
                    settings.UnverifiedInputApplications,
                showAccessRequestNotifications:
                    settings.ShowAccessRequestNotifications,
                playBlockedHotkeySound:
                    settings.PlayBlockedHotkeySound),
            6 => new LanguageSwitcherSettingsSnapshot(
                excludedWords: settings.ExcludedWords,
                userRules: settings.UserRules,
                defaultMode: settings.DefaultMode,
                applicationProfiles: AddProfilesForAccessDecisions(settings),
                manualCorrectionHotkey: settings.ManualCorrectionHotkey,
                selectionCorrectionHotkey:
                    settings.SelectionCorrectionHotkey,
                startMinimizedToTray:
                    settings.StartMinimizedToTray,
                unverifiedInputApplications:
                    settings.UnverifiedInputApplications,
                showAccessRequestNotifications:
                    settings.ShowAccessRequestNotifications,
                playBlockedHotkeySound:
                    settings.PlayBlockedHotkeySound,
                enableShortPhraseCorrection:
                    settings.EnableShortPhraseCorrection),
            7 => new LanguageSwitcherSettingsSnapshot(
                excludedWords: settings.ExcludedWords,
                userRules: settings.UserRules,
                defaultMode: settings.DefaultMode,
                applicationProfiles: AddProfilesForAccessDecisions(settings),
                manualCorrectionHotkey: settings.ManualCorrectionHotkey,
                selectionCorrectionHotkey:
                    settings.SelectionCorrectionHotkey,
                startMinimizedToTray:
                    settings.StartMinimizedToTray,
                unverifiedInputApplications:
                    settings.UnverifiedInputApplications,
                showAccessRequestNotifications:
                    settings.ShowAccessRequestNotifications,
                playBlockedHotkeySound:
                    settings.PlayBlockedHotkeySound,
                enableShortPhraseCorrection:
                    settings.EnableShortPhraseCorrection,
                useDarkTheme: settings.UseDarkTheme,
                checkForUpdatesOnStartup: settings.CheckForUpdatesOnStartup,
                autoInstallUpdates: settings.AutoInstallUpdates),
            _ => throw new InvalidDataException(
                $"Версия настроек {settings.SchemaVersion} не поддерживается.")
        };

    private static IReadOnlyList<ApplicationProfile>
        AddProfilesForAccessDecisions(LanguageSwitcherSettings settings)
    {
        var profiles = new List<ApplicationProfile>(
            settings.ApplicationProfiles ?? []);
        var processNames = new HashSet<string>(
            profiles.Select(profile =>
            {
                ArgumentNullException.ThrowIfNull(profile);
                return LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                    profile.ProcessName);
            }),
            StringComparer.OrdinalIgnoreCase);

        foreach (var application in
                 settings.UnverifiedInputApplications ?? [])
        {
            ArgumentNullException.ThrowIfNull(application);
            var processName =
                LanguageSwitcherSettingsSnapshot.NormalizeApplication(
                    application.ProcessName);
            if (processNames.Add(processName))
            {
                profiles.Add(new ApplicationProfile(
                    processName,
                    ApplicationCorrectionMode.Automatic));
            }
        }

        return profiles;
    }

    private static object CreateCounts(
        LanguageSwitcherSettingsSnapshot snapshot) =>
        new
        {
            ApplicationProfileCount = snapshot.ApplicationProfiles.Count,
            UnverifiedInputApplicationCount =
                snapshot.UnverifiedInputApplications.Count,
            ExcludedApplicationCount =
                snapshot.ExcludedApplications.Count,
            ExcludedWordCount = snapshot.ExcludedWords.Count,
            UserRuleCount = snapshot.UserRules.Count,
            DefaultMode = snapshot.DefaultMode.ToString(),
            snapshot.StartMinimizedToTray,
            snapshot.ShowAccessRequestNotifications,
            snapshot.PlayBlockedHotkeySound,
            snapshot.EnableShortPhraseCorrection
        };

    private static void WriteSnapshot(
        string destinationPath,
        LanguageSwitcherSettingsSnapshot snapshot)
    {
        var directory = Path.GetDirectoryName(destinationPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidDataException(
                "Не удалось определить папку файла настроек.");
        }

        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(
            directory,
            $"settings-{Guid.NewGuid():N}.tmp");
        var json = JsonSerializer.Serialize(
            snapshot.ToEditable(),
            SerializerOptions);

        try
        {
            File.WriteAllText(
                temporaryPath,
                json,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(
                temporaryPath,
                destinationPath,
                overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true
        };
        options.Converters.Add(new JsonStringEnumConverter(
            namingPolicy: null,
            allowIntegerValues: false));
        return options;
    }
}
