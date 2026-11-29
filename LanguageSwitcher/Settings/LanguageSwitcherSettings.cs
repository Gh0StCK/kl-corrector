using System.IO;
using LanguageSwitcher.Core.Rules;
using LanguageSwitcher.Input;

namespace LanguageSwitcher.Settings;

public enum ApplicationCorrectionMode
{
    Automatic,
    ManualOnly,
    Disabled
}

public sealed record ApplicationProfile(
    string ProcessName,
    ApplicationCorrectionMode Mode);

public enum UnverifiedInputDecision
{
    Allowed,
    Blocked
}

public sealed record UnverifiedInputApplication(
    string ProcessName,
    string? ExecutablePath,
    UnverifiedInputDecision Decision);

public sealed record HotkeyGesture(
    uint VirtualKeyCode,
    KeyboardModifiers Modifiers)
{
    public static HotkeyGesture DefaultManual { get; } =
        new(0x13, KeyboardModifiers.None);

    public static HotkeyGesture DefaultSelection { get; } =
        new(0x13, KeyboardModifiers.Shift);

    public bool Matches(uint virtualKeyCode, KeyboardModifiers modifiers)
    {
        var normalizedExpected = NormalizeVirtualKey(VirtualKeyCode);
        var normalizedActual = NormalizeVirtualKey(virtualKeyCode);
        return normalizedExpected == normalizedActual &&
               Modifiers == modifiers;
    }

    private static uint NormalizeVirtualKey(uint virtualKeyCode) =>
        virtualKeyCode is 0x03 or 0x13
            ? 0x13
            : virtualKeyCode;
}

public sealed class LanguageSwitcherSettings
{
    public int SchemaVersion { get; set; } = 7;

    // Поле версии 0.7 сохраняется только для миграции старых файлов.
    public List<string> ExcludedApplications { get; set; } = [];

    public ApplicationCorrectionMode DefaultMode { get; set; } =
        ApplicationCorrectionMode.Automatic;

    public bool StartMinimizedToTray { get; set; }

    public bool ShowAccessRequestNotifications { get; set; } = true;

    public bool PlayBlockedHotkeySound { get; set; } = true;

    public bool EnableShortPhraseCorrection { get; set; } = true;

    public bool UseDarkTheme { get; set; }
    public bool CheckForUpdatesOnStartup { get; set; }
    public bool AutoInstallUpdates { get; set; }

    public List<ApplicationProfile> ApplicationProfiles { get; set; } = [];

    public List<UnverifiedInputApplication> UnverifiedInputApplications
    {
        get;
        set;
    } = [];

    public HotkeyGesture ManualCorrectionHotkey { get; set; } =
        HotkeyGesture.DefaultManual;

    public HotkeyGesture SelectionCorrectionHotkey { get; set; } =
        HotkeyGesture.DefaultSelection;

    public List<string> ExcludedWords { get; set; } = [];

    public List<UserCorrectionRule> UserRules { get; set; } = [];
}

public sealed class LanguageSwitcherSettingsSnapshot
{
    private readonly Dictionary<string, ApplicationCorrectionMode>
        _applicationModes = new(StringComparer.OrdinalIgnoreCase);

    public LanguageSwitcherSettingsSnapshot(
        IEnumerable<string>? excludedApplications = null,
        IEnumerable<string>? excludedWords = null,
        IEnumerable<UserCorrectionRule>? userRules = null,
        ApplicationCorrectionMode defaultMode =
            ApplicationCorrectionMode.Automatic,
        IEnumerable<ApplicationProfile>? applicationProfiles = null,
        HotkeyGesture? manualCorrectionHotkey = null,
        HotkeyGesture? selectionCorrectionHotkey = null,
        bool startMinimizedToTray = false,
        IEnumerable<UnverifiedInputApplication>?
            unverifiedInputApplications = null,
        bool showAccessRequestNotifications = true,
        bool playBlockedHotkeySound = true,
        bool enableShortPhraseCorrection = true,
        bool useDarkTheme = false,
        bool checkForUpdatesOnStartup = false,
        bool autoInstallUpdates = false)
    {
        if (!Enum.IsDefined(defaultMode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(defaultMode),
                defaultMode,
                "Неизвестный режим по умолчанию.");
        }

        DefaultMode = defaultMode;
        StartMinimizedToTray = startMinimizedToTray;
        ShowAccessRequestNotifications = showAccessRequestNotifications;
        PlayBlockedHotkeySound = playBlockedHotkeySound;
        EnableShortPhraseCorrection = enableShortPhraseCorrection;
        UseDarkTheme = useDarkTheme;
        CheckForUpdatesOnStartup = checkForUpdatesOnStartup || autoInstallUpdates;
        AutoInstallUpdates = autoInstallUpdates;

        foreach (var application in excludedApplications ?? [])
        {
            var normalized = NormalizeApplication(application);
            if (normalized.Length > 0)
            {
                _applicationModes[normalized] =
                    ApplicationCorrectionMode.Disabled;
            }
        }

        var profileNames = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var profile in applicationProfiles ?? [])
        {
            ArgumentNullException.ThrowIfNull(profile);

            var normalized = NormalizeApplication(profile.ProcessName);
            if (normalized.Length == 0)
            {
                throw new ArgumentException(
                    "Имя приложения в профиле не может быть пустым.",
                    nameof(applicationProfiles));
            }

            if (!profileNames.Add(normalized))
            {
                throw new ArgumentException(
                    $"Профиль приложения «{normalized}» указан несколько раз.",
                    nameof(applicationProfiles));
            }

            if (!Enum.IsDefined(profile.Mode))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(applicationProfiles),
                    profile.Mode,
                    $"Для приложения «{normalized}» указан неизвестный режим.");
            }

            _applicationModes[normalized] = profile.Mode;
        }

        ApplicationProfiles = _applicationModes
            .Select(pair => new ApplicationProfile(
                pair.Key,
                pair.Value))
            .OrderBy(
                profile => profile.ProcessName,
                StringComparer.OrdinalIgnoreCase)
            .ToArray();

        UnverifiedInputApplications = NormalizeUnverifiedInputApplications(
            unverifiedInputApplications);

        ExcludedApplications = ApplicationProfiles
            .Where(profile =>
                profile.Mode == ApplicationCorrectionMode.Disabled)
            .Select(profile => profile.ProcessName)
            .ToArray();

        ExcludedWords = (excludedWords ?? [])
            .Select(word => word?.Trim() ?? string.Empty)
            .Where(word => word.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        UserRules = NormalizeRules(userRules);
        UserPolicy = new UserCorrectionPolicy(ExcludedWords, UserRules);

        ManualCorrectionHotkey =
            manualCorrectionHotkey ?? HotkeyGesture.DefaultManual;
        SelectionCorrectionHotkey =
            selectionCorrectionHotkey ??
            FindAvailableSelectionHotkey(
                ManualCorrectionHotkey);
        ValidateHotkeys(
            ManualCorrectionHotkey,
            SelectionCorrectionHotkey);
    }

    public ApplicationCorrectionMode DefaultMode { get; }

    public bool StartMinimizedToTray { get; }

    public bool ShowAccessRequestNotifications { get; }

    public bool PlayBlockedHotkeySound { get; }

    public bool EnableShortPhraseCorrection { get; }

    public bool UseDarkTheme { get; }
    public bool CheckForUpdatesOnStartup { get; }
    public bool AutoInstallUpdates { get; }

    public IReadOnlyList<ApplicationProfile> ApplicationProfiles { get; }

    public IReadOnlyList<UnverifiedInputApplication>
        UnverifiedInputApplications
    { get; }

    public IReadOnlyList<string> ExcludedApplications { get; }

    public IReadOnlyList<string> ExcludedWords { get; }

    public IReadOnlyList<UserCorrectionRule> UserRules { get; }

    public UserCorrectionPolicy UserPolicy { get; }

    public HotkeyGesture ManualCorrectionHotkey { get; }

    public HotkeyGesture SelectionCorrectionHotkey { get; }

    public ApplicationCorrectionMode GetApplicationMode(
        string? processName)
    {
        if (!string.IsNullOrWhiteSpace(processName) &&
            _applicationModes.TryGetValue(
                NormalizeApplication(processName),
                out var mode))
        {
            return mode;
        }

        return DefaultMode;
    }

    public UnverifiedInputDecision? GetUnverifiedInputDecision(
        string? processName,
        string? executablePath)
    {
        var normalizedProcess = NormalizeApplication(processName);
        if (normalizedProcess.Length == 0)
        {
            return null;
        }

        var entry = UnverifiedInputApplications.FirstOrDefault(candidate =>
            string.Equals(
                candidate.ProcessName,
                normalizedProcess,
                StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            return null;
        }

        if (entry.ExecutablePath is null)
        {
            return entry.Decision == UnverifiedInputDecision.Blocked
                ? entry.Decision
                : null;
        }

        var normalizedPath = NormalizeExecutablePath(executablePath);
        return normalizedPath is not null &&
               string.Equals(
                   entry.ExecutablePath,
                   normalizedPath,
                   StringComparison.OrdinalIgnoreCase)
            ? entry.Decision
            : null;
    }

    public LanguageSwitcherSettings ToEditable() =>
        new()
        {
            SchemaVersion = 7,
            DefaultMode = DefaultMode,
            StartMinimizedToTray = StartMinimizedToTray,
            ShowAccessRequestNotifications =
                ShowAccessRequestNotifications,
            PlayBlockedHotkeySound = PlayBlockedHotkeySound,
            EnableShortPhraseCorrection = EnableShortPhraseCorrection,
            UseDarkTheme = UseDarkTheme,
            CheckForUpdatesOnStartup = CheckForUpdatesOnStartup,
            AutoInstallUpdates = AutoInstallUpdates,
            ApplicationProfiles = [.. ApplicationProfiles],
            UnverifiedInputApplications =
                [.. UnverifiedInputApplications],
            ManualCorrectionHotkey = ManualCorrectionHotkey,
            SelectionCorrectionHotkey =
                SelectionCorrectionHotkey,
            ExcludedWords = [.. ExcludedWords],
            UserRules = [.. UserRules]
        };

    internal static string NormalizeApplication(string? value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }

        return trimmed;
    }

    internal static string? NormalizeExecutablePath(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(trimmed);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or
            PathTooLongException)
        {
            throw new ArgumentException(
                "Путь к приложению имеет неверный формат.",
                nameof(value),
                exception);
        }
    }

    private static IReadOnlyList<UnverifiedInputApplication>
        NormalizeUnverifiedInputApplications(
            IEnumerable<UnverifiedInputApplication>? applications)
    {
        var normalized = new List<UnverifiedInputApplication>();
        var processNames = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var application in applications ?? [])
        {
            ArgumentNullException.ThrowIfNull(application);
            var processName = NormalizeApplication(
                application.ProcessName);
            if (processName.Length == 0)
            {
                throw new ArgumentException(
                    "Имя приложения для проверки поля не может быть пустым.",
                    nameof(applications));
            }

            if (!processNames.Add(processName))
            {
                throw new ArgumentException(
                    $"Решение для приложения «{processName}» указано несколько раз.",
                    nameof(applications));
            }

            if (!Enum.IsDefined(application.Decision))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(applications),
                    application.Decision,
                    $"Для приложения «{processName}» указано неизвестное решение.");
            }

            var executablePath = NormalizeExecutablePath(
                application.ExecutablePath);
            if (application.Decision == UnverifiedInputDecision.Allowed &&
                executablePath is null)
            {
                throw new ArgumentException(
                    $"Для разрешения приложения «{processName}» нужен путь к его файлу.",
                    nameof(applications));
            }

            normalized.Add(new UnverifiedInputApplication(
                processName,
                executablePath,
                application.Decision));
        }

        return normalized
            .OrderBy(
                application => application.ProcessName,
                StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void ValidateHotkeys(
        HotkeyGesture manualCorrectionHotkey,
        HotkeyGesture selectionCorrectionHotkey)
    {
        if (!IsSupportedHotkey(manualCorrectionHotkey) ||
            !IsSupportedHotkey(selectionCorrectionHotkey))
        {
            throw new ArgumentException(
                "Поддерживаются Break/Pause и клавиши F6–F12 с " +
                "модификаторами Ctrl, Alt или Shift.");
        }

        var hotkeys = new[]
        {
            manualCorrectionHotkey,
            selectionCorrectionHotkey
        };
        for (var left = 0; left < hotkeys.Length; left++)
        {
            for (var right = left + 1;
                 right < hotkeys.Length;
                 right++)
            {
                if (hotkeys[left].Matches(
                        hotkeys[right].VirtualKeyCode,
                        hotkeys[right].Modifiers))
                {
                    throw new ArgumentException(
                        "Горячие клавиши двух действий должны отличаться.");
                }
            }
        }
    }

    private static HotkeyGesture FindAvailableSelectionHotkey(
        HotkeyGesture manualCorrectionHotkey)
    {
        HotkeyGesture[] candidates =
        [
            HotkeyGesture.DefaultSelection,
            new(0x13, KeyboardModifiers.Alt),
            new(0x7B, KeyboardModifiers.Shift),
            new(0x7B, KeyboardModifiers.Alt)
        ];

        return candidates.First(candidate =>
            !candidate.Matches(
                manualCorrectionHotkey.VirtualKeyCode,
                manualCorrectionHotkey.Modifiers));
    }

    private static bool IsSupportedHotkey(HotkeyGesture hotkey)
    {
        const KeyboardModifiers allowedModifiers =
            KeyboardModifiers.Control |
            KeyboardModifiers.Alt |
            KeyboardModifiers.Shift;
        var hasUnsupportedModifiers =
            (hotkey.Modifiers & ~allowedModifiers) != 0;
        var supportedKey = hotkey.VirtualKeyCode is 0x03 or 0x13
            or >= 0x75 and <= 0x7B;

        return supportedKey && !hasUnsupportedModifiers;
    }

    private static IReadOnlyList<UserCorrectionRule> NormalizeRules(
        IEnumerable<UserCorrectionRule>? userRules)
    {
        var normalizedRules = new List<UserCorrectionRule>();

        foreach (var rule in userRules ?? [])
        {
            ArgumentNullException.ThrowIfNull(rule);
            ArgumentException.ThrowIfNullOrWhiteSpace(
                rule.Source,
                nameof(userRules));

            var replacement = rule.Replacement?.Trim()
                ?? throw new ArgumentException(
                    "Замена пользовательского правила не может быть пустой.",
                    nameof(userRules));

            normalizedRules.Add(new UserCorrectionRule(
                rule.Source.Trim(),
                replacement));
        }

        return normalizedRules;
    }
}
