using LanguageSwitcher.Core.Input;
using LanguageSwitcher.Core.Layout;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Core.Rules;
using LanguageSwitcher.Diagnostics;
using LanguageSwitcher.Input;
using LanguageSwitcher.Input.Privacy;
using LanguageSwitcher.Layout;
using LanguageSwitcher.Personalization;
using LanguageSwitcher.Settings;
using System.Text.Json;

namespace LanguageSwitcher.Tests;

internal static class InputScenarioMatrix
{
    private const string EnglishUnshifted =
        "`1234567890-=qwertyuiop[]\\asdfghjkl;'zxcvbnm,./";
    private const string EnglishShifted =
        "~!@#$%^&*()_+QWERTYUIOP{}|ASDFGHJKL:\"ZXCVBNM<>?";
    private const string RussianUnshifted =
        "ё1234567890-=йцукенгшщзхъ\\фывапролджэячсмитьбю.";
    private const string RussianShifted =
        "Ё!\"№;%:?*()_+ЙЦУКЕНГШЩЗХЪ/ФЫВАПРОЛДЖЭЯЧСМИТЬБЮ,";

    private static readonly uint[] PhysicalKeys =
    [
        0xC0,
        0x31, 0x32, 0x33, 0x34, 0x35,
        0x36, 0x37, 0x38, 0x39, 0x30,
        0xBD, 0xBB,
        0x51, 0x57, 0x45, 0x52, 0x54,
        0x59, 0x55, 0x49, 0x4F, 0x50,
        0xDB, 0xDD, 0xDC,
        0x41, 0x53, 0x44, 0x46, 0x47,
        0x48, 0x4A, 0x4B, 0x4C,
        0xBA, 0xDE,
        0x5A, 0x58, 0x43, 0x56, 0x42,
        0x4E, 0x4D,
        0xBC, 0xBE, 0xBF
    ];

    public static void ValidateKeyboardMatrix()
    {
        ValidateLayout(
            keyboardLayout: (nint)0x0409,
            EnglishUnshifted,
            EnglishShifted);
        ValidateLayout(
            keyboardLayout: (nint)0x0415,
            EnglishUnshifted,
            EnglishShifted);
        ValidateLayout(
            keyboardLayout: (nint)0x0419,
            RussianUnshifted,
            RussianShifted);

        Require(
            KeyboardLayoutService.GetLanguageFromLayout((nint)0x0409) ==
                KeyboardLanguage.Latin,
            "US English was not classified as a Latin layout");
        Require(
            KeyboardLayoutService.GetLanguageFromLayout((nint)0x0415) ==
                KeyboardLanguage.Latin,
            "Polish was not classified as a Latin layout");
        Require(
            KeyboardLayoutService.GetLanguageFromLayout((nint)0x0419) ==
                KeyboardLanguage.Russian,
            "Russian layout classification changed");

        foreach (var virtualKey in new uint[]
                 {
                     0x08, 0x09, 0x0D, 0x1B,
                     0x25, 0x26, 0x27, 0x28,
                     0x70, 0x71, 0x72
                 })
        {
            Require(
                !KeyboardCharacterTranslator.IsTextKey(virtualKey),
                $"control key 0x{virtualKey:X} was classified as text");
        }
    }

    public static void ValidateNumericKeypad()
    {
        for (uint virtualKey = 0x60; virtualKey <= 0x69; virtualKey++)
        {
            var keyboardEvent = CreateEvent(
                virtualKey,
                keyboardLayout: (nint)0x0415);
            Require(
                KeyboardCharacterTranslator.IsTextKey(virtualKey),
                $"numpad key 0x{virtualKey:X} was rejected");
            Require(
                KeyboardCharacterTranslator.TryTranslate(
                    keyboardEvent,
                    out var digit),
                $"numpad key 0x{virtualKey:X} was not translated");
            Require(
                digit == '0' + virtualKey - 0x60,
                $"numpad key 0x{virtualKey:X} produced '{digit}'");
        }

        var polishDecimal = CreateEvent(
            virtualKey: 0x6E,
            keyboardLayout: (nint)0x0415);
        Require(
            KeyboardCharacterTranslator.TryTranslateWithAlternative(
                polishDecimal,
                out var comma,
                out var combinedPeriod,
                out var combinedDirection) &&
            comma == ',' &&
            combinedPeriod == '.',
            "Polish numpad decimal was not translated in one pass");
        Require(
            combinedDirection == LayoutConversionDirection.None,
            "decimal one-pass translation requested a language switch");
        Require(
            KeyboardCharacterTranslator.TryTranslate(
                polishDecimal,
                out comma) && comma == ',',
            "Polish numpad decimal did not produce a comma");
        Require(
            KeyboardCharacterTranslator.TryTranslateAlternative(
                polishDecimal,
                out var period,
                out var decimalDirection) && period == '.',
            "Polish numpad decimal did not preserve its period alternative");
        Require(
            decimalDirection == LayoutConversionDirection.None,
            "decimal punctuation unexpectedly requested a language switch");

        var englishDecimal = CreateEvent(
            virtualKey: 0x6E,
            keyboardLayout: (nint)0x0409);
        Require(
            KeyboardCharacterTranslator.TryTranslate(
                englishDecimal,
                out var englishPeriod) && englishPeriod == '.',
            "US numpad decimal did not produce a period");
        Require(
            KeyboardCharacterTranslator.TryTranslateAlternative(
                englishDecimal,
                out var englishComma,
                out _) && englishComma == ',',
            "US numpad decimal did not preserve its comma alternative");

        var polishLetter = CreateEvent(
            virtualKey: 0x47,
            keyboardLayout: (nint)0x0415);
        Require(
            KeyboardCharacterTranslator.TryTranslate(
                polishLetter,
                out var latinLetter) && latinLetter == 'g',
            "Polish QWERTY letter was not handled as Latin input");
        Require(
            KeyboardCharacterTranslator.TryTranslateAlternative(
                polishLetter,
                out var russianLetter,
                out var letterDirection) && russianLetter == 'п',
            "Polish QWERTY key lost its Russian physical alternative");
        Require(
            letterDirection == LayoutConversionDirection.EnglishToRussian,
            "Polish QWERTY key has the wrong conversion direction");

        var service = new KeyboardLayoutService();
        service.GetLanguage((nint)0x0415);
        Require(
            service.LastLatinLayout == (nint)0x0415,
            "the last compatible Latin layout was not remembered");
        Require(
            KeyboardLayoutService.SelectLatinLayout(
                (nint)0x0415,
                [(nint)0x0409, (nint)0x0419]) == (nint)0x0415,
            "the observed Polish layout lost priority to US English");
        Require(
            KeyboardLayoutService.SelectLatinLayout(
                nint.Zero,
                [(nint)0x0419, (nint)0x0415]) == (nint)0x0415,
            "an available Polish layout was not selected as Latin fallback");
        Require(
            KeyboardLayoutService.GetLoadedLayouts().Count > 0,
            "Windows returned no loaded keyboard layouts");
    }

    public static void ValidateSentenceKeys()
    {
        foreach (var (layout, keys, expected) in new[]
        {
            (0x0415, "ghbdtn/", "привет."), (0x0415, "ghbdtn?", "привет,"),
            (0x0415, "ghbdtn&", "привет?"), (0x0415, "ghbdtn!", "привет!"),
            (0x0419, "hello.", "hello."), (0x0419, "hello,", "hello,"),
            (0x0419, "hello?", "hello?"), (0x0419, "hello!", "hello!"),
            (0x0415, "hello/", ""), (0x0415, "src/ghbdtn/", ""),
            (0x0415, "ghbdtn/&", ""), (0x0415, "bye.", ""), (0x0419, "k.,k.", "")
        })
        {
            using var fixture = new ControllerFixture(call => SafeResult("sentence", call));
            var decisions = new List<CorrectionDecision>();
            fixture.Controller.AnalysisCompleted += decisions.Add;
            foreach (var character in keys)
            {
                var (key, shift) = KeyFor(character);
                fixture.Send(key, shift, layout);
            }
            fixture.Send(0x20, layout: layout);
            var decision = decisions.Single();
            var token = layout == 0x0419 ? new LayoutMapper().ConvertToRussian(keys) : keys;
            var actual = decision.ShouldCorrect
                ? LanguageSwitcher.Core.Correction.CorrectionTextComposer.ReplaceCore(
                    token, decision.Original, decision.Replacement) : "";
            Require(actual == expected, $"{keys}: expected '{expected}', got '{actual}'");
        }
    }

    public static void ValidateNumpadPunctuationRecognition()
    {
        foreach (var (prefix, finalKey, shift, backspace, expected) in
                 new (string, uint, bool, bool, string?)[]
                 {
                     ("k.,k", 0xBE, false, false, "люблю"),
                     ("K><K", 0xBE, true, false, "ЛЮБЛЮ"),
                     ("k.,k", 0x6E, false, false, null),
                     ("k.", 0x6E, false, false, null),
                     ("ghbdtn", 0x6E, false, false, "привет."),
                     ("k.,k", 0x6E, false, true, "люблю")
                 })
        {
            using var fixture = new ControllerFixture(call => SafeResult("numpad-field", call));
            var decisions = new List<CorrectionDecision>();
            fixture.Controller.AnalysisCompleted += decisions.Add;

            foreach (var character in prefix)
            {
                var (key, shifted) = KeyFor(character);
                fixture.Send(key, shift: shifted);
            }
            fixture.Send(finalKey, shift: shift);
            if (backspace)
            {
                fixture.Send(0x08);
                fixture.Send(0xBE);
            }
            var token = prefix + (shift ? '>' : '.');
            fixture.Send(0x20);

            var decision = decisions.Single();
            var actual = decision.ShouldCorrect
                ? LanguageSwitcher.Core.Correction.CorrectionTextComposer.ReplaceCore(
                    token, decision.Original, decision.Replacement)
                : null;
            Require(actual == expected,
                $"'{token}' with final key 0x{finalKey:X}: expected '{expected}', got '{actual}'");

            foreach (var key in KeysFor("k.,k.")) fixture.Send(key);
            fixture.Send(0x20);
            Require(decisions.Count == 2 && decisions[1].ShouldCorrect &&
                    decisions[1].Replacement == "люблю",
                "the previous keypad symbol changed the interpretation of the next word");
        }

        using var reopened = new ControllerFixture(call => SafeResult("numpad-field", call));
        var reopenedDecisions = new List<CorrectionDecision>();
        reopened.Controller.AnalysisCompleted += reopenedDecisions.Add;
        foreach (var key in KeysFor("k.,k")) reopened.Send(key);
        reopened.Send(0x6E);
        reopened.Send(0x20);
        reopened.Send(0x08);
        reopened.Send(0x20);
        Require(reopenedDecisions.Count == 2 && reopenedDecisions.All(decision => !decision.ShouldCorrect),
            "removing the trailing space lost the keypad origin of the decimal key");

        foreach (var exclude in new[] { false, true })
        {
            using var rules = new ControllerFixture(
                call => SafeResult("numpad-field", call),
                configureSettings: settings =>
                {
                    settings.UserRules.Add(new UserCorrectionRule("k.,k.", "test rule"));
                    if (exclude) settings.ExcludedWords.Add("k.,k.");
                });
            var ruleDecisions = new List<CorrectionDecision>();
            rules.Controller.AnalysisCompleted += ruleDecisions.Add;
            foreach (var key in KeysFor("k.,k")) rules.Send(key);
            rules.Send(0x6E);
            rules.Send(0x20);
            var decision = ruleDecisions.Single();
            Require(exclude
                    ? !decision.ShouldCorrect && decision.Classification.Kind == TokenKind.UserExcludedWord
                    : decision.ShouldCorrect && decision.Replacement == "test rule",
                "the keypad guard overrode an explicit exclusion or replacement");
        }
    }

    public static void ValidatePolishAndNumpadBuffer()
    {
        using (var polishFixture = new ControllerFixture(
                   call => SafeResult("polish-field", call)))
        {
            foreach (var virtualKey in KeysFor("ghbdtn"))
            {
                polishFixture.Send(
                    virtualKey,
                    layout: (nint)0x0415);
            }

            Require(
                polishFixture.Controller.CurrentBufferedWord == "ghbdtn",
                "Polish QWERTY input was not retained as a Latin token");
            Require(
                polishFixture.Controller.CurrentAnalysisToken == "ghbdtn",
                "Polish QWERTY input did not reach automatic recognition");
        }

        using (var numpadFixture = new ControllerFixture(
                   call => SafeResult("numpad-field", call)))
        {
            numpadFixture.Send(0x61, layout: (nint)0x0415);
            numpadFixture.Send(0x62, layout: (nint)0x0415);
            numpadFixture.Send(0x6E, layout: (nint)0x0415);
            numpadFixture.Send(0x65, layout: (nint)0x0415);

            var candidate = numpadFixture.Controller
                .CurrentCorrectionCandidate ??
                throw new InvalidOperationException(
                    "numpad correction candidate was not created");
            Require(candidate.Text == "12,5", "numpad token was split");
            Require(
                candidate.PhysicalAlternative == "12.5",
                "numpad decimal alternative was not retained");
            Require(
                candidate.PhysicalAlternativeDirection ==
                    LayoutConversionDirection.None,
                "numpad decimal unexpectedly requested a layout switch");

            numpadFixture.Send(0x08, layout: (nint)0x0415);
            candidate = numpadFixture.Controller.CurrentCorrectionCandidate ??
                throw new InvalidOperationException(
                    "numpad candidate was lost after Backspace");
            Require(
                candidate.Text == "12," &&
                candidate.PhysicalAlternative == "12.",
                "Backspace desynchronized the numpad alternative");
        }

        using var altGrFixture = new ControllerFixture(
            call => SafeResult("altgr-field", call));
        altGrFixture.Send(0x41, layout: (nint)0x0415);
        altGrFixture.SendWithModifiers(
            0x45,
            KeyboardModifiers.Control | KeyboardModifiers.Alt,
            (nint)0x0415);
        Require(
            altGrFixture.Controller.CurrentBufferedWord.Length == 0,
            "AltGr input was merged into an English recognition token");
    }

    public static void ValidateLayoutLetterTokenBoundaries()
    {
        var layoutLetters = EnglishUnshifted
            .Concat(EnglishShifted)
            .Distinct()
            .Where(LayoutMap.IsEnglishKeyForRussianLetter);

        foreach (var layoutLetter in layoutLetters)
        {
            using var fixture = new ControllerFixture(
                call => SafeResult("prompt-textarea", call));
            fixture.Send(0x41); // a
            var (virtualKey, shift) = KeyFor(layoutLetter);
            fixture.Send(virtualKey, shift);
            fixture.Send(0x42); // b

            Require(
                fixture.Controller.CurrentBufferedWord ==
                    $"a{layoutLetter}b",
                $"layout letter '{layoutLetter}' split the word");
        }
    }

    public static void ValidateInputFenceMatrix()
    {
        var keyboardEvent = CreateEvent(
            virtualKey: 0x41,
            keyboardLayout: (nint)0x0409);

        for (long generation = 1; generation <= 5; generation++)
        {
            for (long sequence = 1; sequence <= 200; sequence++)
            {
                var inputEvent = InputStreamEvent.FromKeyboard(
                    keyboardEvent,
                    generation,
                    sequence);

                Require(
                    GlobalInputController.IsCurrentInputEvent(
                        inputEvent,
                        generation,
                        sequence,
                        acceptInput: true,
                        requireLatestSequence: true),
                    "latest event was rejected");
                Require(
                    !GlobalInputController.IsCurrentInputEvent(
                        inputEvent,
                        generation,
                        sequence + 1,
                        acceptInput: true,
                        requireLatestSequence: true),
                    "stale event remained injectable");
                Require(
                    GlobalInputController.IsCurrentInputEvent(
                        inputEvent,
                        generation,
                        sequence + 1,
                        acceptInput: true,
                        requireLatestSequence: false),
                    "ordered event stopped contributing to the token");
                Require(
                    !GlobalInputController.IsCurrentInputEvent(
                        inputEvent,
                        generation + 1,
                        sequence,
                        acceptInput: true,
                        requireLatestSequence: false),
                    "event crossed a run boundary");
                Require(
                    !GlobalInputController.IsCurrentInputEvent(
                        inputEvent,
                        generation,
                        sequence,
                        acceptInput: false,
                        requireLatestSequence: false),
                    "event survived paused input");
            }
        }
    }

    public static void ValidateReplacementSequenceMatrix()
    {
        var modifierSets = new[]
        {
            KeyboardModifiers.None,
            KeyboardModifiers.Shift,
            KeyboardModifiers.Control,
            KeyboardModifiers.Alt,
            KeyboardModifiers.Control | KeyboardModifiers.Shift,
            KeyboardModifiers.Control | KeyboardModifiers.Alt,
            KeyboardModifiers.Alt | KeyboardModifiers.Shift,
            KeyboardModifiers.Control | KeyboardModifiers.Alt |
                KeyboardModifiers.Shift
        };

        foreach (var modifiers in modifierSets)
        {
            for (var tokenLength = 0; tokenLength <= 64; tokenLength++)
            {
                foreach (var replacementLength in new[] { 0, 1, 7, 32 })
                {
                    var sequence =
                        InputInjector.CreateClipboardPasteSequence(
                            tokenLength,
                            modifiers,
                            replacementLength);
                    var pasteIndex = sequence.FindIndex(step =>
                        step.Action == InputSequenceAction.VirtualKeyDown &&
                        step.Value == 0x56);

                    Require(pasteIndex >= 0, "paste action is missing");
                    Require(
                        sequence.Count(step =>
                            step.Action ==
                                InputSequenceAction.VirtualKeyDown &&
                            step.Value == 0x56) == 1,
                        "replacement contains more than one paste");
                    Require(
                        sequence.Take(pasteIndex).Count(IsBackspaceKeyDown) ==
                            tokenLength,
                        $"replacement deleted only part of a " +
                        $"{tokenLength}-character token");
                    Require(
                        sequence.Skip(pasteIndex + 1)
                            .Count(IsLeftKeyDown) == replacementLength,
                        "replacement selection length differs");

                    AssertModifierReleasedBeforePaste(
                        sequence,
                        pasteIndex,
                        modifiers,
                        KeyboardModifiers.Shift,
                        0x10);
                    AssertModifierReleasedBeforePaste(
                        sequence,
                        pasteIndex,
                        modifiers,
                        KeyboardModifiers.Control,
                        0x11);
                    AssertModifierReleasedBeforePaste(
                        sequence,
                        pasteIndex,
                        modifiers,
                        KeyboardModifiers.Alt,
                        0x12);
                }
            }

        }
    }

    private static bool IsBackspaceKeyDown(InputSequenceStep step) =>
        step.Action == InputSequenceAction.VirtualKeyDown &&
        step.Value == 0x08;

    public static void ValidateClipboardFormatFallback()
    {
        using var original = new System.Drawing.Bitmap(2, 2);
        original.SetPixel(0, 0, System.Drawing.Color.Red);
        var source = new AutoConvertedClipboardDataObject(original);

        using var snapshot = ClipboardDataSnapshot.Capture(source);
        var copiedImage = snapshot.DataObject?.GetData(
                DataFormats.Bitmap,
                autoConvert: false) as System.Drawing.Image ??
            throw new InvalidOperationException(
                "auto-converted bitmap was not preserved");

        Require(
            !ReferenceEquals(original, copiedImage),
            "clipboard bitmap still depends on its original owner");
        original.SetPixel(0, 0, System.Drawing.Color.Blue);
        using var copiedBitmap = new System.Drawing.Bitmap(copiedImage);
        Require(
            copiedBitmap.GetPixel(0, 0).ToArgb() ==
                System.Drawing.Color.Red.ToArgb(),
            "clipboard bitmap snapshot changed with its source");
    }

    public static void ValidateWordBufferStateMachine()
    {
        var random = new Random(0x51A7);
        var actual = new WordBuffer();
        var expected = new ReferenceWordBuffer();

        for (var step = 0; step < 10_000; step++)
        {
            switch (random.Next(5))
            {
                case 0:
                case 1:
                    {
                        var character = (char)('a' + random.Next(26));
                        actual.Append(character);
                        expected.Append(character);
                        break;
                    }
                case 2:
                    actual.Backspace();
                    expected.Backspace();
                    break;
                case 3:
                    {
                        var delimiter = random.Next(2) == 0 ? ' ' : ',';
                        actual.Complete(delimiter);
                        expected.Complete(delimiter);
                        break;
                    }
                default:
                    {
                        var candidate = actual.GetCorrectionCandidate();
                        if (candidate is null)
                        {
                            actual.Reset();
                            expected.Reset();
                        }
                        else
                        {
                            const string replacement = "fixed";
                            actual.ApplyCorrection(candidate, replacement);
                            expected.ApplyCorrection(candidate, replacement);
                        }

                        break;
                    }
            }

            AssertSameState(actual, expected, step);
        }
    }

    public static void ValidateCompleteTokensAcrossFocusRefresh()
    {
        using var fixture = new ControllerFixture(
            call => SafeResult(
                automationId: "prompt-textarea",
                runtimeSeed: call));

        foreach (var virtualKey in KeysFor("dsnzyens["))
        {
            fixture.Send(virtualKey);
        }

        Require(
            fixture.Controller.CurrentBufferedWord == "dsnzyens[",
            $"word buffer was partial: {fixture.Controller.CurrentBufferedWord}");
        Require(
            fixture.Controller.CurrentAnalysisToken == "dsnzyens[",
            $"analysis buffer was partial: " +
            fixture.Controller.CurrentAnalysisToken);

        fixture.Send(0x20);
        var candidate = fixture.Controller.CurrentCorrectionCandidate ??
            throw new InvalidOperationException("completed word disappeared");
        Require(
            candidate.Text == "dsnzyens[" &&
            candidate.TrailingCharacter == ' ',
            $"completed candidate was partial: {candidate}");
    }

    public static void ValidateShortPhraseUserExclusions()
    {
        foreach (var (excludedWord, tokens, expectedPrefixWords) in new[]
                 {
                     ("z", new[] { "z", "yt", "pyf." }, 0),
                     ("YT", new[] { "z", "yt", "pyf." }, 0),
                     ("b", new[] { "z", "b", "yt", "pyf." }, 0),
                     ("pyf.", new[] { "z", "yt", "pyf." }, 0),
                     ("unrelated", new[] { "z", "yt", "pyf." }, 2),
                     ("", new[] { "z", "yt", "pyf." }, 2)
                 })
        {
            using var fixture = new ControllerFixture(
                call => SafeResult("field-a", call),
                configureSettings: settings =>
                {
                    if (excludedWord.Length > 0)
                    {
                        settings.ExcludedWords.Add(excludedWord);
                    }
                });
            fixture.Journal.SetEnabled(true);
            var decisions = new List<CorrectionDecision>();
            fixture.Controller.AnalysisCompleted += decisions.Add;

            foreach (var token in tokens.Concat(new[] { "vs", "ds", "ghbdtn" }))
            {
                foreach (var key in KeysFor(token)) fixture.Send(key);
                fixture.Send(0x20);
            }

            fixture.Journal.FlushAsync().GetAwaiter().GetResult();
            var analyses = RecognitionJournalTests.Read(fixture.Journal.DirectoryPath)
                .Where(entry => entry.GetProperty("event").GetString() == "Analysis")
                .Select(entry => entry.GetProperty("details"))
                .ToArray();
            var anchor = decisions[tokens.Length - 1];
            if (excludedWord == "pyf.")
            {
                Require(!anchor.ShouldCorrect &&
                    anchor.Classification.Kind == TokenKind.UserExcludedWord,
                    "excluded anchor was automatically corrected");
            }
            else
            {
                Require(anchor.ShouldCorrect && anchor.Replacement == "знаю",
                    "prefix policy suppressed the ordinary anchor correction");
                var anchorAnalysis = analyses.Single(details =>
                    details.TryGetProperty("token", out var token) &&
                    token.GetString() == "pyf.");
                Require(anchorAnalysis.GetProperty("shortPrefixWordCount").GetInt32() ==
                    expectedPrefixWords,
                    $"excluded '{excludedWord}' left a usable short phrase prefix");
            }

            var nextAnchorAnalysis = analyses.Single(details =>
                details.TryGetProperty("token", out var token) &&
                token.GetString() == "ghbdtn");
            Require(nextAnchorAnalysis.GetProperty("shortPrefixWordCount").GetInt32() == 2 &&
                decisions[^1].ShouldCorrect && decisions[^1].Replacement == "привет",
                $"excluded '{excludedWord}' blocked the next independent phrase");
        }
    }

    public static void ValidateRepeatedBoundaryReset()
    {
        foreach (var repeated in new[] { true, false })
            ValidateUnsafeBoundary(repeated);
    }

    private static void ValidateUnsafeBoundary(bool repeated)
    {
        using var fixture = new ControllerFixture(call => SafeResult("field-a", call));
        var decisions = new List<CorrectionDecision>();
        fixture.Controller.AnalysisCompleted += decisions.Add;
        foreach (var key in KeysFor("ghbdtn")) fixture.Send(key);
        fixture.Controller.ProcessEventAsync(CreateEvent(0x20, (nint)0x0409) with
        {
            IsRepeatedBoundary = repeated,
            IsSpaceRollover = !repeated
        }).GetAwaiter().GetResult();
        Require(decisions.Count == 0 && fixture.Controller.CurrentAnalysisToken.Length == 0 &&
            fixture.Controller.CurrentCorrectionCandidate is null,
            $"unsafe separator retained or corrected an ambiguous token (repeat={repeated})");
        var events = new List<string>();
        fixture.ObserveEvents(events.Add);
        fixture.Controller.ProcessEventAsync(CreateEvent(0x13, (nint)0x0409) with
        {
            HotkeyCommand = HotkeyCommand.ManualCorrection
        }).GetAwaiter().GetResult();
        Require(events.Contains("ManualCorrectionSkipped") && !events.Contains("ManualCorrectionCompleted"),
            "Break used stale text without a readable caret");
        foreach (var key in KeysFor("ghbdtn")) fixture.Send(key);
        fixture.Send(0x20);
        Require(decisions.Count == 1 && decisions[0].ShouldCorrect &&
            decisions[0].Replacement == "привет", "repeat blocked the next independent word");
    }

    public static void ValidateBackspaceWithinToken()
    {
        using var fixture = new ControllerFixture(
            call => SafeResult(
                automationId: "prompt-textarea",
                runtimeSeed: call));

        foreach (var virtualKey in KeysFor("ghbdto"))
        {
            fixture.Send(virtualKey);
        }

        fixture.Send(0x08); // Backspace removes the mistyped final letter.
        fixture.Send(0x4E); // n

        Require(
            fixture.Controller.CurrentBufferedWord == "ghbdtn",
            "Backspace discarded the word instead of editing it: " +
            fixture.Controller.CurrentBufferedWord);
        Require(
            fixture.Controller.CurrentAnalysisToken == "ghbdtn",
            "Backspace discarded the analysis token instead of editing it: " +
            fixture.Controller.CurrentAnalysisToken);

        fixture.Send(0x20);
        var candidate = fixture.Controller.CurrentCorrectionCandidate ??
            throw new InvalidOperationException(
                "edited word did not become a correction candidate");
        Require(
            candidate.Text == "ghbdtn" &&
            candidate.TrailingCharacter == ' ',
            $"edited candidate was incorrect: {candidate}");
    }

    public static void ValidateBackspaceReopensAnalysis()
    {
        using var fixture = new ControllerFixture(call => SafeResult("field-a", call));
        foreach (var key in KeysFor("ama")) fixture.Send(key, layout: (nint)0x0419);
        fixture.Send(0x20);
        fixture.Send(0x08);
        Require(fixture.Controller.CurrentAnalysisToken == "фьф",
            "deleting a separator lost the prefix from automatic analysis");
        foreach (var key in KeysFor("zing")) fixture.Send(key, layout: (nint)0x0419);
        Require(fixture.Controller.CurrentAnalysisToken == "фьфяштп",
            "automatic analysis contains only the appended suffix");
        fixture.Send(0x20);
        fixture.Send(0x20);
        fixture.Send(0x08);
        Require(fixture.Controller.CurrentAnalysisToken.Length == 0,
            "two separators incorrectly resurrected an old word");
    }

    public static void ValidateLockKeysKeepWholeToken()
    {
        using var fixture = new ControllerFixture(call => SafeResult("field-a", call));
        foreach (var key in KeysFor("amaz")) fixture.Send(key, layout: (nint)0x0419);
        fixture.Send(0x14); // Caps Lock changes case, not the caret position.
        foreach (var key in KeysFor("ing")) fixture.Send(key, layout: (nint)0x0419);
        Require(fixture.Controller.CurrentAnalysisToken == "фьфяштп",
            "Caps Lock discarded the beginning of a word");
    }

    public static void ValidateRecognitionJournalInput()
    {
        using (var fixture = new ControllerFixture(call => SafeResult("field-a", call)))
        {
            fixture.Journal.SetEnabled(true);
            foreach (var token in new[] { "[fyf", "ye", "ds", "b", "leiybks", "ghbdtn" })
            {
                foreach (var key in KeysFor(token)) fixture.Send(key);
                fixture.Send(0x20);
            }
            foreach (var key in KeysFor("ama")) fixture.Send(key, layout: (nint)0x0419);
            foreach (var key in KeysFor("zing")) fixture.Send(key);
            fixture.Send(0x20);
            foreach (var key in KeysFor("abc")) fixture.Send(key);
            fixture.Send(0x25);
            fixture.Journal.FlushAsync().GetAwaiter().GetResult();
            var entries = RecognitionJournalTests.Read(fixture.Journal.DirectoryPath);
            var analyses = entries.Where(item =>
                item.GetProperty("event").GetString() == "Analysis").ToArray();
            Require(analyses.Length == 7, "controller lost completed diagnostic words");
            Require(analyses[^1].GetProperty("details").GetProperty("token").GetString() ==
                "фьфzing", "mixed text was not traced through the controller");
            Require(analyses[4].GetProperty("details").GetProperty("shortPrefixWordCount").GetInt32() ==
                3, "short prefix metadata was lost from the decision trace");
            Require(analyses.All(item => !item.GetProperty("details").TryGetProperty("shortPrefix", out _)),
                "short phrase text leaked into the word journal");
            var skipped = entries.Last(item =>
                item.GetProperty("event").GetString() == "AutomaticCorrectionSkipped");
            Require(skipped.GetProperty("inputId").GetInt64() ==
                analyses[5].GetProperty("inputId").GetInt64(),
                "analysis and skipped operation have unrelated identifiers");
            Require(!entries.Any(item =>
                    item.GetProperty("event").GetString() == "BufferReset"),
                "routine navigation reset polluted the problem journal");
        }

        foreach (var password in new[] { false, true })
        {
            using var fixture = new ControllerFixture(call => password
                ? new InputPrivacyResult(InputPrivacyState.Password,
                    CreateIdentity("password", call), "GeneratedPassword")
                : InputPrivacyResult.Unknown("GeneratedUnknown"));
            fixture.Journal.SetEnabled(true);
            foreach (var key in KeysFor("secret")) fixture.Send(key);
            fixture.Send(0x20);
            fixture.Journal.FlushAsync().GetAwaiter().GetResult();
            var entries = RecognitionJournalTests.Read(fixture.Journal.DirectoryPath);
            Require(entries.All(item => item.GetProperty("event").GetString() is not
                ("Analysis" or "ReplacementPlanned")), "blocked field text was journaled");
        }
    }

    public static void ValidateFocusChurnCannotAnalyzeWordSuffix()
    {
        foreach (var prefixLength in new[] { 1, 2, 3 })
        {
            using var fixture = new ControllerFixture(call => SafeResult("", call <= prefixLength ? 1 : 2));
            var analyses = new List<CorrectionDecision>();
            fixture.Controller.AnalysisCompleted += analyses.Add;
            foreach (var key in KeysFor("pder")) fixture.Send(key, layout: (nint)0x0419);
            Require(fixture.Controller.CurrentBufferedWord.Length == 0 &&
                    fixture.Controller.CurrentAnalysisToken.Length == 0 && fixture.Controller.IncompleteTokenSuppressed,
                $"Focus churn after {prefixLength} letters accepted a suffix: '{fixture.Controller.CurrentAnalysisToken}'.");
            fixture.Send(0x20);
            Require(analyses.Count == 0 && !fixture.Controller.IncompleteTokenSuppressed,
                "The uncertain word was analyzed or the separator failed to release its fence.");
            foreach (var key in KeysFor("ghbdtn")) fixture.Send(key);
            fixture.Send(0x20);
            Require(analyses.Count == 1 && analyses[0].ShouldCorrect && analyses[0].Replacement == "привет",
                "Ordinary recognition did not recover after the next boundary.");
        }
        using var stable = new ControllerFixture(call => SafeResult("", 1));
        foreach (var key in KeysFor("pder")) stable.Send(key, layout: (nint)0x0419);
        Require(stable.Controller.CurrentAnalysisToken == "звук" && !stable.Controller.IncompleteTokenSuppressed,
            "A stable field lost the beginning of a complete word.");
    }

#if SPACE_TRACE
    public static void ValidateSpaceBoundaryTrace()
    {
        foreach (var denyOnCheck in new[] { 0, 1, 7 })
        {
            using var fixture = new ControllerFixture(check => denyOnCheck != 0 && check >= denyOnCheck
                ? new InputPrivacyResult(InputPrivacyState.Password,
                    CreateIdentity("private-field-fixture", 1), "private-evidence-fixture")
                : SafeResult("private-field-fixture", 1));
            Require(!fixture.Journal.SetEnabled(true), "the diagnostic build can enable its text journal");
            foreach (var key in KeysFor("ghbdtn")) fixture.Send(key);
            fixture.Send(0x20);
            var trace = fixture.ReadSpaceTrace();
            var stages = trace.Select(line => line.GetProperty("details").GetProperty("Stage").GetString()).ToArray();
            string[] expected = denyOnCheck == 0
                ? ["Received", "Processing", "Analyzed", "AutomaticPaused"]
                : [];
            Require(stages.SequenceEqual(expected),
                $"Unexpected space-boundary stages (password check {denyOnCheck}): {string.Join(", ", stages)}");
            foreach (var line in trace)
            {
                var details = line.GetProperty("details");
                Require(details.EnumerateObject().All(property => property.Name is
                    "Sequence" or "Stage" or "HasBoundaryGate" or "TokenLength" or "Action" or
                    "Classification" or "PacketAccepted" or "TransactionPath" or "FailureStage"),
                    "an undeclared field was logged");
                var raw = line.GetRawText();
                Require(!raw.Contains("ghbdtn", StringComparison.Ordinal) &&
                        !raw.Contains("привет", StringComparison.Ordinal) &&
                        !raw.Contains("private-", StringComparison.Ordinal) &&
                        !raw.Contains("test-game", StringComparison.Ordinal), "input or field metadata leaked");
            }
            if (denyOnCheck == 0)
            {
                var details = trace[2].GetProperty("details");
                Require(details.GetProperty("TokenLength").GetInt32() == 6 &&
                        details.GetProperty("Action").GetString() == "Convert",
                    "the trace did not record the actual recognition outcome");
                Require(trace.All(line => line.GetProperty("details").GetProperty("Sequence").GetInt64() == 1),
                    "one space must produce one shared trace sequence");
            }
        }

        using var earlyFixture = new ControllerFixture(_ => SafeResult("private-field-fixture", 1));
        earlyFixture.Send(0x20);
        var summary = earlyFixture.ReadSpaceTrace().Single();
        Require(summary.GetProperty("event").GetString() == "UnverifiedSpaceSummary" &&
                summary.GetProperty("details").GetProperty("Counts").GetProperty("EmptyWord").GetInt32() == 1 &&
                !summary.GetProperty("details").TryGetProperty("Sequence", out _),
            "a context-free space did not produce only an aggregate count");
    }
#endif

    public static void ValidateFocusIdentityPromotionKeepsWord()
    {
        var fallback = SafeResult("", 1);
        var proof = UiAutomationFocusProbe.ConfirmPromotion(
            CreateEvent(0x44, (nint)0x0409), fallback.FocusIdentity!,
            CreateRuntimeKey(null, 1), CreateRuntimeKey("composer", 1), "composer",
            id => id == "composer");
        using var fixture = new ControllerFixture(call =>
            call <= 3 ? fallback : SafeResult("composer", 1) with
            {
                ContinuedFromUiAutomationFocus = proof
            });
        var analyses = new List<CorrectionDecision>();
        fixture.Controller.AnalysisCompleted += analyses.Add;

        foreach (var key in KeysFor("ghbdtn")) fixture.Send(key);
        fixture.Send(0x20);

        Require(analyses.Count == 1 && analyses[0].Original == "ghbdtn" &&
                analyses[0].Replacement == "привет",
            "Arrival of AutomationId discarded or truncated the word in the same field.");
    }

    public static void ValidateUnprovenFocusIdentityPromotionResetsWord()
    {
        var reusedRuntimeKey = CreateRuntimeKey("field-b", 1);
        foreach (var (firstAutomationId, firstKey, secondKey, secondTarget, check) in new[]
                 {
                     ("", reusedRuntimeKey, CreateRuntimeKey("field-b", 2), (nint)0x200, "reject-before-read"),
                     ("", reusedRuntimeKey, CreateRuntimeKey("field-b", 1, 50000), (nint)0x200, "reject-before-read"),
                     ("", null, reusedRuntimeKey, (nint)0x200, "reject-before-read"),
                     ("", reusedRuntimeKey, reusedRuntimeKey, (nint)0x300, "reject-before-read"),
                     ("field-a", reusedRuntimeKey, reusedRuntimeKey, (nint)0x200, "different-stable-id"),
                     ("", reusedRuntimeKey, reusedRuntimeKey, (nint)0x200, "old-element-not-focused"),
                     ("", reusedRuntimeKey, reusedRuntimeKey, (nint)0x200, "old-element-removed"),
                     ("", reusedRuntimeKey, reusedRuntimeKey, (nint)0x200, "stale-observation")
                 })
        {
            var first = SafeResult(firstAutomationId, 1);
            var previous = first.FocusIdentity!;
            var proof = UiAutomationFocusProbe.ConfirmPromotion(
                CreateEvent(0x44, (nint)0x0409) with { InputTargetWindow = secondTarget },
                check == "stale-observation" ? previous with { } : previous,
                firstKey, secondKey, "field-b", _ => check switch
                {
                    "reject-before-read" => throw new Exception("Previously rejected focus must not be queried."),
                    "old-element-not-focused" => false,
                    "old-element-removed" => throw new System.Windows.Automation.ElementNotAvailableException(),
                    _ => true
                });
            var second = SafeResult("field-b", 1) with
            {
                FocusIdentity = CreateIdentity("field-b", 1) with { InputTargetWindow = secondTarget },
                ContinuedFromUiAutomationFocus = proof
            };
            using var fixture = new ControllerFixture(call => call <= 3 ? first : second);
            var analyses = new List<CorrectionDecision>();
            fixture.Controller.AnalysisCompleted += analyses.Add;

            foreach (var key in KeysFor("ghb")) fixture.Send(key);
            foreach (var key in KeysFor("dtn")) fixture.Send(key, inputTargetWindow: secondTarget);
            fixture.Send(0x20, inputTargetWindow: secondTarget);
            Require(analyses.Count == 0 && fixture.Controller.CurrentCorrectionCandidate is null,
                $"An unproven field transition ({check}) carried text into another field.");

            foreach (var key in KeysFor("ghbdtn")) fixture.Send(key, inputTargetWindow: secondTarget);
            fixture.Send(0x20, inputTargetWindow: secondTarget);
            Require(analyses.Count == 1 && analyses[0].Replacement == "привет",
                "Recognition did not recover for the next complete word in the new field.");
        }
    }

    private static string? CreateRuntimeKey(string? automationId, int runtimeSeed, int controlTypeId = 50004)
    {
        _ = UiAutomationFocusIdentity.Create(nint.Zero, controlTypeId, automationId,
            [runtimeSeed, runtimeSeed + 1], out var key);
        return key;
    }

    public static void ValidateFocusContinuityDiagnostics()
    {
        if (!BetaDiagnostics.Enabled) return;

        foreach (var sameNativeContext in new[] { true, false })
        {
            var target = (nint)(sameNativeContext ? 0x200 : 0x300);
            const string fieldMarker = "private-fixture-identifier";
            using var fixture = new ControllerFixture(call => call == 1
                ? SafeResult("", 1)
                : new InputPrivacyResult(InputPrivacyState.Safe,
                    CreateIdentity(fieldMarker, 2) with { InputTargetWindow = target },
                    "GeneratedSafeField"));
            fixture.Send(0xDE); // apostrophe, the first key of 'nj
            fixture.Send(0x4E, inputTargetWindow: target);
            Require(fixture.Controller.IncompleteTokenSuppressed,
                "The diagnostic scenario did not reach incomplete-token suppression.");

            var details = fixture.ReadContinuityLossDetails();
            Require(details.TryGetProperty("SameNativeContext", out var same) &&
                    same.GetBoolean() == sameNativeContext,
                "Continuity loss did not distinguish identifier change from native focus change.");
            Require(details.GetProperty("PreviousIdentityKind").GetString() == "UiAutomationRuntimeId" &&
                    details.GetProperty("CurrentIdentityKind").GetString() == "UiAutomationAutomationId",
                "Continuity loss did not record the identity sources.");
            string[] allowedFields = ["Reason", "VirtualKeyCode", "BufferedLength", "AnalysisLength",
                "SameNativeContext", "PreviousIdentityKind", "CurrentIdentityKind"];
            Require(allowedFields.ToHashSet(StringComparer.Ordinal).SetEquals(
                        details.EnumerateObject().Select(property => property.Name)) &&
                    !details.GetRawText().Contains(fieldMarker, StringComparison.Ordinal),
                "Continuity loss exposed more than the intended diagnostic metadata.");
        }
    }

    public static void ValidateFocusChurnAtBoundaryRecovers()
    {
        foreach (var boundary in new uint[] { 0x20, 0x0D, 0x09 })
        {
            using var fixture = new ControllerFixture(call => SafeResult("", call <= 4 ? 1 : 2));
            var analyses = new List<CorrectionDecision>();
            fixture.Controller.AnalysisCompleted += analyses.Add;
            foreach (var key in KeysFor("pder")) fixture.Send(key, layout: (nint)0x0419);
            fixture.Send(boundary);
            Require(analyses.Count == 0 && !fixture.Controller.IncompleteTokenSuppressed,
                $"Boundary 0x{boundary:X} did not discard the old-field word and restore continuity.");
            foreach (var key in KeysFor("ghbdtn")) fixture.Send(key);
            fixture.Send(0x20);
            Require(analyses.Count == 1 && analyses[0].Replacement == "привет",
                "A field transition at a separator suppressed the next complete word.");
        }
    }

    public static void ValidateRealFieldAndPasswordBoundaries()
    {
        using (var fieldFixture = new ControllerFixture(
                   call => SafeResult(
                       automationId: call <= 2
                           ? "field-a"
                           : "field-b",
                       runtimeSeed: call)))
        {
            foreach (var virtualKey in KeysFor("dsnzyens["))
            {
                fieldFixture.Send(virtualKey);
            }

            Require(
                fieldFixture.Controller.CurrentBufferedWord.Length == 0 &&
                fieldFixture.Controller.CurrentAnalysisToken.Length == 0 && fieldFixture.Controller.IncompleteTokenSuppressed,
                "an unannounced field change accepted an unverified suffix as a complete new word");
        }

        using var passwordFixture = new ControllerFixture(
            call => call == 3
                ? new InputPrivacyResult(
                    InputPrivacyState.Password,
                    CreateIdentity("password", call),
                    "GeneratedPassword")
                : SafeResult("field-a", call));
        passwordFixture.Send(0x44); // d
        passwordFixture.Send(0x53); // s
        passwordFixture.Send(0x4E); // n, reported as password input

        Require(
            passwordFixture.Controller.CurrentBufferedWord.Length == 0 &&
            passwordFixture.Controller.CurrentAnalysisToken.Length == 0,
            "password boundary retained preceding input");
    }

    public static void ValidateInterruptedTokenIsNotPartiallyBuffered()
    {
        foreach (var interruptedCall in new[] { 1, 3, 6 })
        {
            using var fixture = new ControllerFixture(call =>
                call == interruptedCall
                    ? InputPrivacyResult.Unknown(
                        "GeneratedTransientFailure")
                    : SafeResult("field-a", call));

            foreach (var virtualKey in KeysFor("ghbdtn"))
            {
                fixture.Send(virtualKey);
            }

            Require(
                fixture.Controller.CurrentBufferedWord.Length == 0 &&
                fixture.Controller.CurrentAnalysisToken.Length == 0,
                $"a token interrupted at position {interruptedCall} " +
                "was partially buffered");

            fixture.Send(0x20); // reliable word boundary
            Require(
                !fixture.Controller.IncompleteTokenSuppressed,
                "the token fence stayed active after a reliable boundary");
            var recoveryKeys = KeysFor("ghbdtn").ToArray();
            fixture.Send(recoveryKeys[0]);
            Require(
                fixture.Controller.CurrentBufferedWord == "g",
                "the first character after recovery was not buffered");
            foreach (var virtualKey in recoveryKeys.Skip(1))
            {
                fixture.Send(virtualKey);
            }

            Require(
                fixture.Controller.CurrentBufferedWord == "ghbdtn" &&
                fixture.Controller.CurrentAnalysisToken == "ghbdtn",
                "input did not recover after the next word boundary");
        }
    }

    public static void ValidateExplicitApplicationCompatibility()
    {
        using var fixture = new ControllerFixture(
            call => call switch
            {
                1 => SafeResult("game-chat-a", call),
                2 => InputPrivacyResult.NotEditable(
                    "UiAutomationNotEditable:50032"),
                _ => InputPrivacyResult.Unknown(
                    "UiAutomationFocusIdentityUnavailable")
            },
            allowApplication: true);

        fixture.Send(0x44); // d
        fixture.Send(0x53); // s
        fixture.Send(0x4E); // n

        Require(
            fixture.Controller.CurrentBufferedWord == "dsn" &&
            fixture.Controller.CurrentAnalysisToken == "dsn",
            "explicit application access did not stabilize the native context");

        using var passwordFixture = new ControllerFixture(
            call => call == 2
                ? new InputPrivacyResult(
                    InputPrivacyState.Password,
                    CreateIdentity("password", call),
                    "GeneratedPassword")
                : InputPrivacyResult.Unknown("UnsupportedGameSurface"),
            allowApplication: true);
        passwordFixture.Send(0x44); // d
        passwordFixture.Send(0x53); // s, reported as password input

        Require(
            passwordFixture.Controller.CurrentBufferedWord.Length == 0 &&
            passwordFixture.Controller.CurrentAnalysisToken.Length == 0,
            "explicit application access crossed a confirmed password boundary");
    }

    private static void ValidateLayout(
        nint keyboardLayout,
        string unshifted,
        string shifted)
    {
        Require(
            PhysicalKeys.Length == unshifted.Length &&
            PhysicalKeys.Length == shifted.Length,
            "keyboard matrix dimensions differ");

        for (var index = 0; index < PhysicalKeys.Length; index++)
        {
            var virtualKey = PhysicalKeys[index];
            Require(
                KeyboardCharacterTranslator.IsTextKey(virtualKey),
                $"supported key 0x{virtualKey:X} was rejected");

            foreach (var shift in new[] { false, true })
            {
                foreach (var capsLock in new[] { false, true })
                {
                    var expected = ExpectedCharacter(
                        unshifted[index],
                        shifted[index],
                        shift,
                        capsLock);
                    var keyboardEvent = CreateEvent(
                        virtualKey,
                        keyboardLayout,
                        shift,
                        capsLock);
                    Require(
                        KeyboardCharacterTranslator.TryTranslate(
                            keyboardEvent,
                            out var actual),
                        $"key 0x{virtualKey:X} could not be translated");
                    Require(
                        actual == expected,
                        $"key 0x{virtualKey:X}, layout 0x{keyboardLayout:X}, " +
                        $"shift={shift}, caps={capsLock}: " +
                        $"expected '{expected}', actual '{actual}'");
                }
            }
        }
    }

    private static char ExpectedCharacter(
        char unshifted,
        char shifted,
        bool shift,
        bool capsLock)
    {
        if (!char.IsLetter(unshifted))
        {
            return shift ? shifted : unshifted;
        }

        return shift ^ capsLock
            ? char.ToUpperInvariant(unshifted)
            : char.ToLowerInvariant(unshifted);
    }

    private static IEnumerable<uint> KeysFor(string text)
    {
        foreach (var character in text)
        {
            var index = EnglishUnshifted.IndexOf(character);
            if (index < 0)
            {
                throw new InvalidOperationException(
                    $"No physical key for '{character}'.");
            }

            yield return PhysicalKeys[index];
        }
    }

    private static (uint VirtualKey, bool Shift) KeyFor(char character)
    {
        var index = EnglishUnshifted.IndexOf(character);
        if (index >= 0)
        {
            return (PhysicalKeys[index], false);
        }

        index = EnglishShifted.IndexOf(character);
        if (index >= 0)
        {
            return (PhysicalKeys[index], true);
        }

        throw new InvalidOperationException(
            $"No physical key for '{character}'.");
    }

    private static bool IsLeftKeyDown(InputSequenceStep step) =>
        step.Action == InputSequenceAction.VirtualKeyDown &&
        step.Value == 0x25;

    private static void AssertModifierReleasedBeforePaste(
        IReadOnlyList<InputSequenceStep> sequence,
        int pasteIndex,
        KeyboardModifiers actualModifiers,
        KeyboardModifiers expectedModifier,
        ushort virtualKey)
    {
        if (!actualModifiers.HasFlag(expectedModifier))
        {
            return;
        }

        var releaseIndex = -1;
        for (var index = 0; index < pasteIndex; index++)
        {
            var step = sequence[index];
            if (step.Action == InputSequenceAction.VirtualKeyUp &&
                step.Value == virtualKey)
            {
                releaseIndex = index;
                break;
            }
        }

        Require(
            releaseIndex >= 0,
            $"modifier 0x{virtualKey:X} was not neutralized");
    }

    private static InputPrivacyResult SafeResult(
        string automationId,
        int runtimeSeed) =>
        new(
            InputPrivacyState.Safe,
            CreateIdentity(automationId, runtimeSeed),
            "GeneratedSafeField");

    private static InputFocusIdentity CreateIdentity(
        string automationId,
        int runtimeSeed) =>
        new(
            (nint)0x100,
            (nint)0x200,
            ControllerFixture.ProcessId,
            UiAutomationFocusIdentity.Create(
                nativeWindowHandle: nint.Zero,
                controlTypeId: 50004,
                automationId,
                runtimeId: [runtimeSeed, runtimeSeed + 1])!);

    private static KeyboardEvent CreateEvent(
        uint virtualKey,
        nint keyboardLayout,
        bool shift = false,
        bool capsLock = false) =>
        new(
            virtualKey,
            ScanCode: 0,
            shift ? KeyboardModifiers.Shift : KeyboardModifiers.None,
            capsLock,
            IsExtended: false,
            IsInjected: false,
            ExtraInfo: 0,
            ForegroundWindow: (nint)0x100,
            InputTargetWindow: (nint)0x200,
            keyboardLayout,
            ControllerFixture.ProcessId,
            HotkeyCommand.None);

    private static void AssertSameState(
        WordBuffer actual,
        ReferenceWordBuffer expected,
        int step)
    {
        var actualCandidate = actual.GetCorrectionCandidate();
        var expectedCandidate = expected.GetCorrectionCandidate();
        Require(
            actual.CurrentWord == expected.CurrentWord,
            $"current word differs at step {step}");
        Require(
            actual.CurrentWordLength == expected.CurrentWord.Length,
            $"current length differs at step {step}");
        Require(
            actual.HasContent == expected.HasContent,
            $"content flag differs at step {step}");
        Require(
            actualCandidate?.Text == expectedCandidate?.Text &&
            actualCandidate?.TrailingCharacter ==
            expectedCandidate?.TrailingCharacter,
            $"candidate differs at step {step}");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class ControllerFixture : IDisposable
    {
        internal const uint ProcessId = 424_242;

        private readonly string _directory;
        private readonly DiagnosticLog _diagnosticLog;
        private readonly ForegroundApplicationTracker _applicationTracker;

        public ControllerFixture(
            Func<int, InputPrivacyResult> privacyResult,
            bool allowApplication = false,
            Action<LanguageSwitcherSettings>? configureSettings = null)
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "LanguageSwitcher.Tests",
                Guid.NewGuid().ToString("N"));
            _diagnosticLog = new DiagnosticLog(
                Path.Combine(_directory, "logs"));
            var settingsStore = new UserSettingsStore(
                _diagnosticLog,
                _directory);
            const string processName = "test-game";
            const string executablePath = @"D:\Games\TestGame.exe";
            if (configureSettings is not null)
            {
                var editable = settingsStore.Current.ToEditable();
                configureSettings(editable);
                settingsStore.Save(editable);
            }

            if (allowApplication)
            {
                settingsStore.SetUnverifiedInputDecision(
                    processName,
                    executablePath,
                    UnverifiedInputDecision.Allowed);
            }

            _applicationTracker = new ForegroundApplicationTracker();
            var foregroundApplications = new ForegroundApplicationService(
                _ => processName,
                () => 0,
                _ => executablePath);
            Controller = new GlobalInputController(
                _diagnosticLog,
                settingsStore,
                _applicationTracker,
                new GeneratedPrivacyGuard(privacyResult),
                foregroundApplicationService: foregroundApplications);
            Controller.AutomaticCorrectionsEnabled = false;
        }

        public GlobalInputController Controller { get; }

        public RecognitionJournal Journal => _diagnosticLog.RecognitionJournal;

        public void ObserveEvents(Action<string> handler) => _diagnosticLog.EventWritten += handler;

        public void Send(uint virtualKey, bool shift = false, nint? layout = null, nint? inputTargetWindow = null)
        {
            var keyboardEvent = CreateEvent(virtualKey, layout ?? (nint)0x0409, shift);
            if (inputTargetWindow is { } target)
                keyboardEvent = keyboardEvent with { InputTargetWindow = target };
            Controller.ProcessEventAsync(keyboardEvent)
                .GetAwaiter()
                .GetResult();
        }

        public JsonElement ReadContinuityLossDetails()
        {
            _diagnosticLog.Dispose(); // Drain the test-only log before reading it.
            return Directory.EnumerateFiles(_diagnosticLog.LogDirectory, "*.jsonl")
                .SelectMany(path => File.ReadLines(path))
                .Select(line => JsonSerializer.Deserialize<JsonElement>(line))
                .Single(item => item.GetProperty("event").GetString() == "InputTokenContinuityLost")
                .GetProperty("details");
        }

#if SPACE_TRACE
        public JsonElement[] ReadSpaceTrace()
        {
            _diagnosticLog.Dispose();
            var directory = _diagnosticLog.LogDirectory;
            if (!Directory.Exists(directory)) return [];
            return Directory.EnumerateFiles(directory, "space-boundaries-*.jsonl")
                .SelectMany(File.ReadLines)
                .Select(line => JsonSerializer.Deserialize<JsonElement>(line))
                .ToArray();
        }
#endif

        public void SendWithModifiers(
            uint virtualKey,
            KeyboardModifiers modifiers,
            nint layout)
        {
            var keyboardEvent = CreateEvent(virtualKey, layout) with
            {
                Modifiers = modifiers
            };
            Controller.ProcessEventAsync(keyboardEvent)
                .GetAwaiter()
                .GetResult();
        }

        public void Dispose()
        {
            Controller.Dispose();
            _applicationTracker.Dispose();
            _diagnosticLog.Dispose();
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
    }

    private sealed class GeneratedPrivacyGuard(
        Func<int, InputPrivacyResult> resultFactory)
        : IInputPrivacyGuard
    {
        private int _callCount;

        public ValueTask<InputPrivacyResult> CheckAsync(
            KeyboardEvent keyboardEvent,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(resultFactory(++_callCount));

        public void Dispose()
        {
        }
    }

    private sealed class AutoConvertedClipboardDataObject(
        System.Drawing.Image image) : IDataObject, ITypedDataObject
    {
        public object? GetData(string format, bool autoConvert) =>
            autoConvert && format == DataFormats.Bitmap
                ? image
                : null;

        public object? GetData(string format) =>
            GetData(format, autoConvert: true);

        public object? GetData(Type format) =>
            format == typeof(System.Drawing.Bitmap) ||
            format == typeof(System.Drawing.Image)
                ? image
                : null;

        public bool GetDataPresent(string format, bool autoConvert) =>
            autoConvert && format == DataFormats.Bitmap;

        public bool GetDataPresent(string format) =>
            GetDataPresent(format, autoConvert: true);

        public bool GetDataPresent(Type format) =>
            format == typeof(System.Drawing.Bitmap) ||
            format == typeof(System.Drawing.Image);

        public string[] GetFormats(bool autoConvert) =>
            [DataFormats.Bitmap, "Unavailable.Native"];

        public string[] GetFormats() => GetFormats(autoConvert: true);

        public bool TryGetData<T>(
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)]
            out T? data)
        {
            if (GetData(typeof(T)) is T typedData)
            {
                data = typedData;
                return true;
            }

            data = default;
            return false;
        }

        public bool TryGetData<T>(
            string format,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)]
            out T? data) =>
            TryGetData(format, true, out data);

        public bool TryGetData<T>(
            string format,
            bool autoConvert,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)]
            out T? data)
        {
            if (GetData(format, autoConvert) is T typedData)
            {
                data = typedData;
                return true;
            }

            data = default;
            return false;
        }

        public bool TryGetData<T>(
            string format,
            Func<System.Reflection.Metadata.TypeName, Type?> resolver,
            bool autoConvert,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)]
            out T? data) =>
            TryGetData(format, autoConvert, out data);

        public void SetData(
            string format,
            bool autoConvert,
            object? data) =>
            throw new NotSupportedException();

        public void SetData(string format, object? data) =>
            throw new NotSupportedException();

        public void SetData(Type format, object? data) =>
            throw new NotSupportedException();

        public void SetData(object? data) =>
            throw new NotSupportedException();
    }

    private sealed class ReferenceWordBuffer
    {
        private string _current = string.Empty;
        private CorrectionCandidate? _last;

        public string CurrentWord => _current;

        public bool HasContent => _current.Length > 0 || _last is not null;

        public void Append(char character)
        {
            if (_current.Length == 0)
            {
                _last = null;
            }

            _current += character;
        }

        public void Backspace()
        {
            if (_current.Length > 0)
            {
                _current = _current[..^1];
            }
            else if (_last is not null)
            {
                _current = _last.Text;
                _last = null;
            }
        }

        public void Complete(char delimiter)
        {
            if (_current.Length == 0)
            {
                _last = null;
                return;
            }

            _last = new CorrectionCandidate(_current, delimiter);
            _current = string.Empty;
        }

        public CorrectionCandidate? GetCorrectionCandidate() =>
            _current.Length > 0
                ? new CorrectionCandidate(_current, null)
                : _last;

        public void ApplyCorrection(
            CorrectionCandidate candidate,
            string replacement)
        {
            _current = string.Empty;
            if (candidate.TrailingCharacter.HasValue)
            {
                _last = new CorrectionCandidate(
                    replacement,
                    candidate.TrailingCharacter);
            }
            else
            {
                _last = null;
                _current = replacement;
            }
        }

        public void Reset()
        {
            _current = string.Empty;
            _last = null;
        }
    }
}
