using LanguageSwitcher.Core.Recognition;

namespace LanguageSwitcher.Tests;

internal sealed record TestRunOptions(
    bool Quick,
    bool Timings,
    bool ListOnly,
    bool ShowHelp,
    string? ProbeToken,
    DetectedLanguage ProbeContext,
    IReadOnlyList<string> Filters,
    IReadOnlyList<string> Groups)
{
    public static TestRunOptions Parse(string[] args)
    {
        var quick = false;
        var timings = false;
        var listOnly = false;
        var showHelp = false;
        string? probeToken = null;
        var probeContext = DetectedLanguage.Unknown;
        var filters = new List<string>();
        var groups = new List<string>();

        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--quick":
                    quick = true;
                    break;
                case "--timings":
                    timings = true;
                    break;
                case "--list":
                    listOnly = true;
                    break;
                case "--help":
                case "-h":
                    showHelp = true;
                    break;
                case "--filter":
                    filters.Add(ReadValue(args, ref index, "--filter"));
                    break;
                case "--group":
                    groups.Add(ReadValue(args, ref index, "--group"));
                    break;
                case "--probe":
                    probeToken = ReadValue(args, ref index, "--probe");
                    break;
                case "--context":
                    probeContext = ParseLanguage(
                        ReadValue(args, ref index, "--context"));
                    break;
                default:
                    throw new ArgumentException(
                        $"Unknown test option: {args[index]}");
            }
        }

        if (probeToken is null && probeContext != DetectedLanguage.Unknown)
        {
            throw new ArgumentException(
                "--context can be used only together with --probe.");
        }

        foreach (var group in groups)
        {
            if (!TestGroups.All.Contains(group))
            {
                throw new ArgumentException(
                    $"Unknown test group: {group}. " +
                    $"Available groups: {string.Join(", ", TestGroups.All)}");
            }
        }

        return new TestRunOptions(
            quick,
            timings,
            listOnly,
            showHelp,
            probeToken,
            probeContext,
            filters.AsReadOnly(),
            groups.AsReadOnly());
    }

    public bool Matches(string testName)
    {
        if (Quick && TestGroups.IsQuickExcluded(testName))
        {
            return false;
        }

        if (Filters.Count > 0 &&
            !Filters.Any(filter => testName.Contains(
                filter,
                StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return Groups.Count == 0 ||
               Groups.Any(group => TestGroups.Matches(testName, group));
    }

    public static void WriteHelp()
    {
        Console.WriteLine("LanguageSwitcher.Tests options:");
        Console.WriteLine(
            "  --quick                 Skip long analyzers and slow UI integration.");
        Console.WriteLine("  --timings               Show individual test durations.");
        Console.WriteLine("  --filter <text>         Run tests whose names contain text.");
        Console.WriteLine("  --group <name>          Run one test group.");
        Console.WriteLine("  --list                  List selected tests without running them.");
        Console.WriteLine("  --probe <token>         Inspect one recognition decision.");
        Console.WriteLine("  --context <ru|en|none>  Optional language hint for --probe.");
        Console.WriteLine("  --help                  Show this help.");
        Console.WriteLine("  --live-input            Opt-in real keyboard test in its own editor; close LanguageSwitcher first.");
        Console.WriteLine("  --live-dpi              Opt-in round trip across monitors without changing the app's layout DPI.");
        Console.WriteLine();
        Console.WriteLine("Groups: " + string.Join(", ", TestGroups.All));
        Console.WriteLine("No options still runs the authoritative full suite.");
    }

    private static string ReadValue(
        IReadOnlyList<string> args,
        ref int index,
        string option)
    {
        if (index + 1 >= args.Count ||
            args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"{option} requires a value.");
        }

        index++;
        return args[index];
    }

    private static DetectedLanguage ParseLanguage(string value) =>
        value.ToLowerInvariant() switch
        {
            "ru" or "russian" => DetectedLanguage.Russian,
            "en" or "english" => DetectedLanguage.English,
            "none" => DetectedLanguage.Unknown,
            _ => throw new ArgumentException(
                "--context must be ru, en, or none.")
        };
}
