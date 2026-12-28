using System.Text.Json;
using LanguageSwitcher.Layout;

namespace LanguageSwitcher.Tests;

internal static partial class LiveInputCheck
{
    private static bool _releaseRun;

    private static Scenario[] ReleaseCases()
    {
        const string pl = "00000415", ru = "00000419";
        const string stop = "~\u0013";
        var cases = StandardCases().Where(s =>
            s.Name.StartsWith("Safety WordBreak ", StringComparison.Ordinal) ||
            s.Name.StartsWith("Polish overlapping Space ", StringComparison.Ordinal) ||
            s.Name is "Reopen token with Backspace" or "Continue manually corrected current word" or
                "Direct unsupported selection stays intact" or "Correct Russian collision word stays unchanged" or
                "Rapid corrections never corrupt input").ToList();
        cases.AddRange([
            new("Russian slow", pl, "ghbdtn ", "привет ", 100),
            new("Russian period", pl, "ghbdtn/ ", "привет. ", 35),
            new("Russian comma", pl, "ghbdtn? ", "привет, ", 35),
            new("Russian question", pl, "ghbdtn& ", "привет? ", 35),
            new("English period", ru, "hello. ", "hello. ", 35),
            new("English comma", ru, "hello, ", "hello, ", 35),
            new("English question", ru, "hello? ", "hello? ", 35),
            new("English fast", ru, "hello ", "hello ", 8),
            new("English long dictionary word", ru, "automatic ", "automatic ", 30),
            new("English six-letter dictionary word", ru, "bamboo. ", "bamboo. ", 30),
            new("Russian thanks", pl, "cgfcb,j ", "спасибо ", 35),
            new("Short how", pl, "rfr ", "как ", 35),
            new("Short I manual", pl, "z" + stop, "я", 35),
            new("Short yes manual", pl, "lf" + stop, "да", 35),
            new("Short go manual", ru, "go" + stop, "go", 35),
            new("Ambiguous manual", pl, "tot" + stop, "еще", 35),
            new("English unchanged", pl, "hello world here ", "hello world here ", 35),
            new("Sound manual", pl, "pder" + stop, "звук", 35),
            new("First word", pl, "'nj jyj ", "это оно ", 35),
            new("Already all", pl, "e;t dct ", "уже все ", 35),
            new("Leading punctuation", pl, ";le ", "жду ", 35),
            new("Brackets", pl, "[jhjij ", "хорошо ", 35),
            new("Comma and bracket", pl, "j,]trn ", "объект ", 35),
            new("Leading comma", pl, ",elm" + stop, "будь", 35),
            new("Yo letter", pl, "`;br" + stop, "ёжик", 35),
            new("Title Russian", pl, "Ghbdtn ", "Привет ", 35),
            new("Upper Russian", pl, "GHBDTN ", "ПРИВЕТ ", 35),
            new("Title English", ru, "Hello" + stop, "Hello", 35),
            new("Upper English", ru, "HELLO" + stop, "HELLO", 35),
            new("Sentence selection", ru, "~\u0014", "Привет, мир!", 35,
                Seed: "Ghbdtn? vbh!", SelectAll: true, ExpectedSelection: "Привет, мир!"),
            new("Undo automatic", pl, "ghbdtn " + stop, "ghbdtn ", 35),
            new("Undo cycle", pl, "ghbdtn " + stop + stop, "привет ", 35),
            new("Main decimal", pl, "3.0 ", "3.0 ", 35),
            new("NumPad decimal", pl, "\u0017\u0016\u0018 ", "3,0 ", 35),
            new("Decimal selection", pl, "~\u0014", "3.0", 35, Seed: "3,0", SelectAll: true, ExpectedSelection: "3.0"),
            new("Mixed Russian", ru, "ntcn123 ", "тест123 ", 35),
            new("Soft newline", pl, "ghbdtn\u0015", "привет\r\n", 35)
        ]);
        foreach (var (name, literal) in new[] { ("Decimal", "3.14"), ("Time", "12:45"), ("Percent", "50%"),
                     ("Windows", "Windows 11"), ("GPU", "RTX 4090"), ("URL", "https://example.org/ghbdtn"),
                     ("Email", "ghbdtn@example.org"), ("Path", @"C:\test\ghbdtn"), ("Command", "git --help") })
            cases.Add(new($"Literal {name}", pl, literal + " ", literal + " ", 35));
        return cases.ToArray();
    }

    internal static int ListReleaseCases()
    {
        var cases = ReleaseCases();
        if (cases.Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != cases.Length)
            throw new InvalidOperationException("Duplicate release case.");
        Console.WriteLine(JsonSerializer.Serialize(cases));
        return 0;
    }

    internal static int RunRelease()
    {
        Environment.SetEnvironmentVariable("LS_LIVE_LOADED_LAYOUTS_ONLY", "1");
        var loaded = KeyboardLayoutService.GetLoadedLayouts();
        if (!loaded.Any(KeyboardLayoutService.IsPolishLayout) ||
            !loaded.Any(layout => ((long)layout & 0xffff) == 0x419))
        {
            Console.Error.WriteLine("Both Russian and Polish layouts must already be loaded.");
            return 1;
        }
        _releaseRun = true;
        return Run(target: false);
    }

    private static void ReportResult(Scenario scenario, string status, EditorState? actual, string reason)
    {
        Console.WriteLine("RESULT " + JsonSerializer.Serialize(new
        {
            scenario.Name,
            Status = status,
            Reason = reason,
            Actual = actual?.Text,
            Selection = actual?.Selection,
            Copies = actual?.CopyRequests
        }));
    }
}
