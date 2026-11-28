namespace LanguageSwitcher.Tests;

internal static class TestGroups
{
    private static readonly string[] ClassificationOrder =
        ["input", "settings", "ui", "personalization", "diagnostics"];

    public static IReadOnlySet<string> All { get; } =
        new HashSet<string>(
            [
                "recognition",
                "recognition-core",
                "recognition-analysis",
                "input",
                "settings",
                "ui",
                "personalization",
                "diagnostics"
            ],
            StringComparer.OrdinalIgnoreCase);

    public static bool Matches(string testName, string group) =>
        group.ToLowerInvariant() switch
        {
            "recognition" => IsRecognition(testName),
            "recognition-core" =>
                IsRecognition(testName) && !IsLongRunning(testName),
            "recognition-analysis" => IsLongRunning(testName),
            "input" => ContainsAny(
                testName,
                "input ", "privacy", "password", "pointer", "injection",
                "clipboard",
                "selection", "hotkey", "soft line", "manual correction cycle",
                "token boundaries",
                "foreground application cache", "focus identity",
                "undo service", "exact-application decision",
                "non-editable UI", "transient UI automation"),
            "settings" => ContainsAny(
                testName,
                "settings", "profile", "schema", "auto-start", "startup",
                "import", "application mode", "access decision",
                "unknown-field access", "pending access",
                "access notification", "resolve action",
                "second instance"),
            "ui" => ContainsAny(
                testName,
                "window", "layout", "form", "dropdown", "rows", "picker",
                "prompt", "dialog", "capture", "DPI", "polished"),
            "personalization" => ContainsAny(
                testName,
                "learning", "learned", "personalization",
                "manual correction signals"),
            "diagnostics" => ContainsAny(
                testName,
                "diagnostic", "statistics", "crash", "build identifier"),
            _ => false
        };

    public static string Classify(string testName)
    {
        if (IsRecognition(testName))
        {
            return "recognition";
        }

        foreach (var group in ClassificationOrder)
        {
            if (Matches(testName, group))
            {
                return group;
            }
        }

        return "other";
    }

    public static bool IsLongRunning(string testName) => ContainsAny(
        testName,
        "Recognition benchmark",
        "performance budget",
        "Frequency evidence analyzer",
        "Extended n-gram candidates",
        "Threshold analyzer",
        "Recognition failure analysis");

    public static bool IsQuickExcluded(string testName) =>
        IsLongRunning(testName) || ContainsAny(
            testName,
            "Settings layout remains usable",
            "Minimize hides the settings window",
            "Usage statistics window",
            "Personalization window",
            "Startup preference controls",
            "Polished settings layout",
            "Settings actions stay inside");

    private static bool IsRecognition(string testName) => ContainsAny(
        testName,
        "English to Russian",
        "Russian to English",
        "First letter case",
        "Upper case",
        "Reverse first letter case",
        "Spaces and punctuation",
        "Punctuation-only text",
        "Digits are preserved",
        "Empty text is unchanged",
        "Explicit conversion round trip",
        "Layout map identifies",
        "Word buffer",
        "Backspace reopens",
        "Analysis token buffer",
        "Short phrase",
        "Classifier excludes",
        "Embedded recognition data",
        "Frequency lexicon",
        "Recognition ",
        "Frequency evidence analyzer",
        "Extended n-gram candidates",
        "Threshold analyzer",
        "Manual correction resolves",
        "Embedded n-gram",
        "Excluded tokens",
        "User excluded words suppress",
        "User rules override automatic recognition",
        "User rules can correct short words",
        "User exclusions take precedence",
        "Correction preserves surrounding punctuation");

    private static bool ContainsAny(
        string value,
        params string[] fragments) =>
        fragments.Any(fragment => value.Contains(
            fragment,
            StringComparison.OrdinalIgnoreCase));
}
