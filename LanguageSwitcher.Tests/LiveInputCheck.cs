using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LanguageSwitcher.Diagnostics;
using LanguageSwitcher.Input;
using LanguageSwitcher.Input.Privacy;
using LanguageSwitcher.Layout;
using LanguageSwitcher.Settings;
using LanguageSwitcher.Core.Layout;

namespace LanguageSwitcher.Tests;

// Explicit opt-in only: uses a separate test editor process and the production
// hook/controller/injector. Never reads or types into another application.
internal static partial class LiveInputCheck
{
    public static int Run(bool target, string? pipeName = null)
    {
        var exitCode = 1;
        var thread = new Thread(() =>
        {
            try
            {
                Application.EnableVisualStyles();
                if (target) RunEditor(pipeName!);
                else RunChecks();
                exitCode = 0;
            }
            catch (Exception exception) { Console.Error.WriteLine(exception); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static void RunEditor(string pipeName)
    {
        using var form = new Form
        {
            Text = "Language Switcher — автоматическая проверка ввода",
            Width = 700,
            Height = 260,
            StartPosition = FormStartPosition.CenterScreen
        };
        var editor = new DelayedPasteTextBox
        {
            Multiline = true,
            AcceptsReturn = true,
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 12F)
        };
        form.Controls.Add(editor);
        using var alternate = new DelayedPasteTextBox { Dock = DockStyle.Bottom };
        form.Controls.Add(alternate);
        var kReleases = 0;
        editor.KeyUp += (_, args) => { if (args.KeyCode == Keys.K) kReleases++; };
        alternate.KeyUp += (_, args) => { if (args.KeyCode == Keys.K) kReleases++; };
        form.Shown += (_, _) => _ = Task.Run(async () =>
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
                await pipe.ConnectAsync(10000);
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                while (await reader.ReadLineAsync() is { } line)
                {
                    var command = JsonSerializer.Deserialize<EditorCommand>(line)!;
                    if (command.Operation == "Quit")
                    {
                        form.BeginInvoke(form.Close);
                        break;
                    }
                    var response = (EditorState)form.Invoke(() =>
                    {
                        if (command.Operation == "Reset")
                        {
                            alternate.Clear();
                            kReleases = 0;
                            editor.CopyRequests = alternate.CopyRequests = 0;
                            editor.CopyDelayMilliseconds = command.CopyDelayMilliseconds;
                            editor.Text = command.Seed ?? string.Empty;
                            editor.SelectionStart = editor.TextLength;
                            if (command.SelectAll) editor.SelectAll();
                            editor.PasteDelayMilliseconds =
                                command.PasteDelayMilliseconds;
                            if (command.Layout is { } layout) SelectTestLayout(layout);
                            form.Activate();
                            editor.Focus();
                        }
                        if (command.Operation == "ChangeField") alternate.Focus();
                        if (command.Operation == "Layout") SelectTestLayout(command.Layout!);
                        if (command.Operation == "SetClipboardFixture") LiveClipboardFixture.Publish(command.Layout!);
                        if (command.Operation == "VerifyClipboardFixture") LiveClipboardFixture.Verify(command.Layout!);
                        if (command.Operation == "SelectFixture")
                        {
                            Clipboard.SetText("preserved fixture");
                            editor.Text = "source fixture";
                            editor.SelectAll();
                            alternate.Text = "other fixture";
                            alternate.SelectAll();
                            form.Activate();
                            editor.Focus();
                        }
                        return new EditorState(form.Handle.ToInt64(), editor.Text,
                            command.Operation == "Clipboard" ? Clipboard.GetText() : editor.SelectedText,
                            alternate.Text, kReleases, editor.CopyRequests, alternate.CopyRequests);
                    });
                    await writer.WriteLineAsync(JsonSerializer.Serialize(response));
                }
            }
            catch (Exception exception) { Console.Error.WriteLine(exception); }
            finally
            {
                if (!form.IsDisposed && form.IsHandleCreated)
                {
                    try { form.BeginInvoke(form.Close); }
                    catch (InvalidOperationException) { }
                }
            }
        });
        Application.Run(form);
    }

    private static void RunChecks()
    {
        var currentProcessName = typeof(MainForm).Assembly.GetName().Name ?? "KL-Corrector";
        if (Process.GetProcessesByName(currentProcessName).Length != 0 ||
            Process.GetProcessesByName("LanguageSwitcher").Length != 0)
            throw new InvalidOperationException("Close KL Corrector (including legacy Language Switcher) before live input checks.");
        if (new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(key => GetAsyncKeyState(key) < 0))
            throw new InvalidOperationException("Release keyboard modifiers before live checks.");

        using var originalClipboard = ClipboardDataSnapshot.Capture(Clipboard.GetDataObject());
        var originalCapsLock = (GetKeyState(0x14) & 1) != 0;

        using var dispatcher = new Control();
        dispatcher.CreateControl();
        using var pump = new ApplicationContext();
        Exception? failure = null;
        var run = Task.Run(async () =>
        {
            try { await CheckScenarios(dispatcher); }
            catch (Exception exception) { failure = exception; }
            finally { dispatcher.BeginInvoke(pump.ExitThread); }
        });
        try
        {
            Application.Run(pump);
            run.GetAwaiter().GetResult();
            if (failure is not null) throw new InvalidOperationException("Live input check failed", failure);
        }
        finally
        {
            SetCapsLock(originalCapsLock);
            if (originalClipboard.DataObject is { } data)
                Clipboard.SetDataObject(data, copy: true, retryTimes: 5, retryDelay: 50);
            else
                Clipboard.Clear();
        }
    }

    private static Scenario[] StandardCases() => new[]
    {
        new Scenario("Automatic whole Russian word", "00000409", "ghbdtn ", "привет ", 35),
        new Scenario("Context-free Russian pronoun", "00000409", "vyt ", "мне ", 35),
        new Scenario("Context-free Russian conversational word", "00000409", "kflyj ", "ладно ", 35),
        new Scenario("Context-free Russian verb", "00000409", "pyftim ", "знаешь ", 35),
        new Scenario("Context-free Russian imperative", "00000409", "yfgbib ", "напиши ", 35),
        new Scenario("Fast continuation after pronoun", "00000409", "vyt ghbdtn ", "мне привет ", 5, DelayAfterSpaceMilliseconds: 2),
        new Scenario("Fast continuation after conversational word", "00000409", "kflyj ghbdtn ", "ладно привет ", 5, DelayAfterSpaceMilliseconds: 2),
        new Scenario("Fast continuation after verb", "00000409", "pyftim ghbdtn ", "знаешь привет ", 5, DelayAfterSpaceMilliseconds: 2),
        new Scenario("Fast continuation after imperative", "00000409", "yfgbib ghbdtn ", "напиши привет ", 5, DelayAfterSpaceMilliseconds: 2),
        new Scenario("Polish overlapping Space keeps both words", "00000415", "e;t dct ", "уже все ", 32,
            OverlapSpaceWithNextKey: true),
        new Scenario("Polish overlapping Space skips expired handoff", "00000415", "e;t d", "e;t d", 32,
            OverlapSpaceWithNextKey: true, AnalysisDelayMilliseconds: 70),
        new Scenario("Polish overlapping Space respects a late Shift", "00000415", "e;t D", "e;t D", 32,
            OverlapSpaceWithNextKey: true),
#if EXPERIMENTAL_DIRECT_INPUT
        new Scenario("Polish overlapping Space never writes into another field", "00000415", "e;t d", "e;t ", 32,
            OverlapSpaceWithNextKey: true, ChangeFieldBeforeDispatch: true),
        new Scenario("Polish overlapping Space drops a key after virtual focus changes", "00000415", "e;t d", "e;t ", 32,
            OverlapSpaceWithNextKey: true, ChangeVirtualFieldBeforeDispatch: true),
        new Scenario("Polish overlapping Space drops an expired key after virtual focus changes", "00000415", "e;t d", "e;t ", 32,
            OverlapSpaceWithNextKey: true, ChangeVirtualFieldBeforeDispatch: true, AnalysisDelayMilliseconds: 70),
#endif
        new Scenario("Correct English and collision words stay unchanged", "00000409", "apple hello here ", "apple hello here ", 35),
        new Scenario("Correct Russian collision word stays unchanged", "00000419", "here ", "руку ", 35),
        new Scenario("Automatic whole English word", "00000419", "amazing ", "amazing ", 35),
        new Scenario("English replacement never keeps a Russian prefix", "00000419", "table ", "table ", 35),
        new Scenario("Russian replacement never keeps a Latin prefix", "00000409", "yfghbvth ", "например ", 35),
        new Scenario(
            "Delayed paste cannot receive previous clipboard text",
            "00000419",
            "table ",
            "table ",
            35,
            PasteDelayMilliseconds: 250,
            PreviousClipboard: "j,hfnysq обратный"),
        new Scenario(
            "Premature clipboard reader cannot confirm target paste",
            "00000419",
            "table ",
            "table ",
            35,
            PasteDelayMilliseconds: 250,
            PreviousClipboard: "observer-old",
            PrematureClipboardRead: true),
        new Scenario(
            "Post-dispatch reader cannot consume target paste",
            "00000419",
            "table ",
            "table ",
            35,
            PasteDelayMilliseconds: 250,
            PreviousClipboard: "observer-late",
            PrematureClipboardRead: true,
            ClipboardReadDelayMilliseconds: 80),
        new Scenario("Rapid corrections never corrupt input", "00000419", "table table table table ", null, 5),
        new Scenario("Reopen token with Backspace", "00000419", "ama \bzing ", "amazing ", 35),
        new Scenario("Known Russian phrase", "00000409", "[fyf ye ds b leiybks ", "хана ну вы и душнилы ", 35),
        new Scenario("User clarified Russian phrase", "00000409", "[fyf ds leiybks ", "хана вы душнилы ", 35),
        new Scenario("Fast word", "00000419", "amazing ", "amazing ", 5),
        new Scenario("Kept word releases next input after 2 ms", "00000409", "amazing test ", "amazing test ", 35, DelayAfterSpaceMilliseconds: 2),
        new Scenario("Next word after 2 ms", "00000409", "ghbdtn ghbdtn ", "привет привет ", 35, DelayAfterSpaceMilliseconds: 2),
        new Scenario("Next word after 5 ms", "00000409", "ghbdtn ghbdtn ", "привет привет ", 35, DelayAfterSpaceMilliseconds: 5),
        new Scenario("Next word after 10 ms", "00000409", "ghbdtn ghbdtn ", "привет привет ", 35, DelayAfterSpaceMilliseconds: 10),
        new Scenario("Next word after 20 ms", "00000409", "ghbdtn ghbdtn ", "привет привет ", 35, DelayAfterSpaceMilliseconds: 20),
        new Scenario("Next word after 35 ms", "00000409", "ghbdtn ghbdtn ", "привет привет ", 35, DelayAfterSpaceMilliseconds: 35),
        new Scenario("Enter keeps previous line", "00000409", "hello \rghbdtn ", "hello \r\nпривет ", 35),
        new Scenario("Safety WordBreak missing prefix", "00000419", "hom~\u0013", "whom", 35,
            Seed: "ц", ExpectedSelection: "", PreviousClipboard: "fixture"),
        new Scenario("Safety WordBreak late clipboard", "00000419", "hom~\u0013", "whom", 35,
            Seed: "ц", ExpectedSelection: "", PreviousClipboard: "fixture", CopyDelayMilliseconds: 125),
        new Scenario("Safety WordBreak slow copy", "00000419", "hom~\u0013", "whom", 35,
            Seed: "ц", ExpectedSelection: "", PreviousClipboard: "fixture", CopyDelayMilliseconds: 220),
        new Scenario("Safety WordBreak cycle", "00000419", "whom~\u0013~\u0013", "црщь", 35,
            ExpectedSelection: "", PreviousClipboard: "fixture"),
        new Scenario("Safety WordBreak previous word", "00000419", "whom~\u0013", "test whom", 35,
            Seed: "test ", PreviousClipboard: "fixture"),
        new Scenario("Safety WordBreak selection", "00000419", "~\u0014", "hello world", 35,
            Seed: "руддщ цщкдв", SelectAll: true, ExpectedSelection: "hello world"),
        new Scenario("Safety WordBreak trailing space", "00000419", "tot ~\u0013", "tot ", 35,
            PreviousClipboard: "fixture"),
        new Scenario("Break reverses automatic correction", "00000409", "ghbdtn ~\u0013", "ghbdtn ", 35),
        new Scenario("Break still cycles", "00000409", "ghbdtn ~\u0013~\u0013", "привет ", 35),
        new Scenario("Manual correction keeps analysis in sync", "00000419", "ama~\u0013", "ama", 35, "ama"),
        new Scenario("Continue manually corrected current word", "00000419", "ama~\u0013zing ", "amazing ", 35),
        new Scenario("Very fast phrase preserves every character", "00000409", "[fyf ye ds b leiybks ", null, 5),
        new Scenario("Rapid phrase preserves every character", "00000409", "[fyf ye ds b leiybks ", null, 15),
        new Scenario("Safety ambiguous Latin stays unchanged", "00000409", "tot ", "tot ", 35),
        new Scenario("Safety uppercase Latin stays unchanged", "00000409", "TOT ", "TOT ", 35),
        new Scenario("Safety focus churn preserves the whole word", "00000419", "pder ", "звук ", 35,
            ChangeVirtualFocusAfterFirstCharacter: true),
        new Scenario("Safety focus churn recovers after a boundary", "00000419", "pder ghbdtn ", "звук привет ", 35,
            ChangeVirtualFocusAfterFirstCharacter: true),
        new Scenario("Safety focus churn still permits explicit Break", "00000419", "pder~\u0013", "pder", 35,
            ChangeVirtualFocusAfterFirstCharacter: true),
        new Scenario("Safety held Space preserves every separator", "00000409", "ghbdtn ", "ghbdtn   ", 35,
            BoundaryDownCount: 3),
        new Scenario("Safety held Space recovers for the next word", "00000409", "ghbdtn ghbdtn ", "ghbdtn   привет ", 35,
            BoundaryDownCount: 3),
        new Scenario("Safety held Enter preserves the previous word", "00000409", "ghbdtn\r", "ghbdtn\r\n\r\n\r\n", 35,
            BoundaryDownCount: 3),
        new Scenario("Safety held Tab never edits the previous field", "00000409", "ghbdtn\t", "ghbdtn", 35,
            BoundaryDownCount: 3),
        new Scenario("Safety Break converts ambiguous Latin", "00000409", "tot~\u0013", "еще", 35),
        new Scenario("Safety image clipboard survives replacement", "00000409", "ghbdtn ", "привет ", 35,
            ClipboardFixture: "image"),
        new Scenario("Safety composite clipboard survives replacement", "00000409", "ghbdtn ", "привет ", 35,
            ClipboardFixture: "composite"),
#if EXPERIMENTAL_DIRECT_INPUT
        new Scenario("Safety external copy survives direct replacement", "00000409", "ghbdtn ", "привет ", 35,
            ExternalCopyBeforeDispatch: true),
        new Scenario("Safety unavailable clipboard does not prevent direct replacement", "00000409", "ghbdtn ", "привет ", 35,
            PreviousClipboard: "locked clipboard fixture", LockBeforeBoundaryMilliseconds: 500),
        new Scenario("Safety clipboard contention leaves direct replacement intact", "00000409", "ghbdtn ", "привет ", 35,
            PreviousClipboard: "restore contention fixture", LockBeforeBoundaryMilliseconds: 1000, SettleMilliseconds: 1900),
        new Scenario("Direct selection converts and stays selected", "00000419", "~\u0014", "hello world", 35,
            Seed: "руддщ цщкдв", SelectAll: true, ExpectedSelection: "hello world"),
        new Scenario("Direct selection cycles literal dead key", "00000419", "~\u0014~\u0014", "Ёа", 35,
            Seed: "Ёа", SelectAll: true, ExpectedSelection: "Ёа"),
        new Scenario("Direct Polish selection cycles literal dead key", "00000415", "~\u0014~\u0014", "Ёа", 35,
            Seed: "Ёа", SelectAll: true, ExpectedSelection: "Ёа"),
        new Scenario("Direct CapsLock keeps lowercase replacement", "00000409", "ghbdtn ", "привет ", 35,
            CapsLock: true),
        new Scenario("Direct CapsLock keeps uppercase replacement", "00000409", "GHBDTN ", "ПРИВЕТ ", 35,
            CapsLock: true),
        new Scenario("Direct unsupported selection stays intact", "00000419", "~\u0014", "руддщ🙂", 35,
            Seed: "руддщ🙂", SelectAll: true, ExpectedSelection: "руддщ🙂"),
        new Scenario("Direct focus change never edits another field", "00000409", "ghbdtn ", "ghbdtn ", 35,
            ChangeFieldBeforeDispatch: true),
#else
        new Scenario("Safety external copy cancels undispatched replacement", "00000409", "ghbdtn ", "ghbdtn ", 35,
            ExternalCopyBeforeDispatch: true),
        new Scenario("Safety unavailable clipboard never deletes input", "00000409", "ghbdtn ", "ghbdtn ", 35,
            PreviousClipboard: "locked clipboard fixture", LockBeforeBoundaryMilliseconds: 500),
        new Scenario("Safety restore survives clipboard contention", "00000409", "ghbdtn ", "привет ", 35,
            PreviousClipboard: "restore contention fixture", LockRestoreMilliseconds: 600, SettleMilliseconds: 1900),
#endif
        new Scenario("Shift Enter preserves line", "00000409", "ghbdtn\u0015", "привет\r\n", 35),
        new Scenario("Safety delayed paste never receives old clipboard", "00000409", "ghbdtn ", "привет ", 35,
            PreviousClipboard: "old clipboard fixture", PasteDelayMilliseconds: 1000, SettleMilliseconds: 1600)
    };

    private static async Task CheckScenarios(Control dispatcher)
    {
        var name = "LanguageSwitcher.LiveTest." + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var assembly = typeof(LiveInputCheck).Assembly.Location;
        using var process = Process.Start(new ProcessStartInfo("dotnet")
        {
            ArgumentList = { assembly, "--live-input-target", name },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        }) ?? throw new InvalidOperationException("Test editor did not start.");
        Console.WriteLine(
            $"Live controller PID {Environment.ProcessId}; " +
            $"target editor PID {process.Id}");
        try
        {
            await pipe.WaitForConnectionAsync()
                .WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (TimeoutException exception)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }

            var childError = await process.StandardError.ReadToEndAsync();
            throw new InvalidOperationException(
                $"Test editor did not connect. Exit={process.ExitCode}; " +
                $"error={childError.Trim()}",
                exception);
        }
        using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        async Task<EditorState> Request(string operation, string? layout = null)
        {
            await writer.WriteLineAsync(JsonSerializer.Serialize(
                new EditorCommand(operation, layout, 0)));
            var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            return JsonSerializer.Deserialize<EditorState>(line!)!;
        }

        var directory = Path.Combine(Path.GetTempPath(), "LanguageSwitcher.Tests", name);
        var failures = new List<string>();
        var checkedScenarios = 0;
        var liveFilter = Environment.GetEnvironmentVariable("LS_LIVE_FILTER");
        try
        {
            foreach (var scenario in _releaseRun ? ReleaseCases() : StandardCases()
             .Where(scenario => scenario.Layout != "00000415" ||
                               KeyboardLayoutService.GetLoadedLayouts().Any(KeyboardLayoutService.IsPolishLayout))
             .Where(scenario => string.IsNullOrEmpty(liveFilter) ||
                scenario.Name.Contains(liveFilter, StringComparison.OrdinalIgnoreCase)))
            {
                checkedScenarios++;
                if (_releaseRun && scenario.Keys.Contains('\u0016') && (GetKeyState(0x90) & 1) == 0)
                {
                    failures.Add(scenario.Name + ": NumLock is off");
                    ReportResult(scenario, "SKIP", null, "NumLockOff");
                    continue;
                }
                EditorState? observed = null;
                await writer.WriteLineAsync(JsonSerializer.Serialize(
                    new EditorCommand(
                        "Reset",
                        scenario.Layout,
                        scenario.PasteDelayMilliseconds, scenario.Seed, scenario.SelectAll, scenario.CopyDelayMilliseconds)));
                var initial = JsonSerializer.Deserialize<EditorState>(
                    (await reader.ReadLineAsync()
                        .WaitAsync(TimeSpan.FromSeconds(5)))!)!;
                SetForegroundWindow((nint)initial.Window);
                var focusDeadline = Stopwatch.StartNew();
                while (GetForegroundWindow().ToInt64() != initial.Window &&
                       focusDeadline.Elapsed < TimeSpan.FromSeconds(15))
                    await Task.Delay(100);
                await Task.Delay(100);
                if (GetForegroundWindow().ToInt64() != initial.Window)
                    throw new InvalidOperationException("Test editor did not acquire focus.");
                dispatcher.Invoke(() => SetCapsLock(scenario.CapsLock));
                await Task.Delay(100);
                if (_releaseRun)
                {
                    // Activation can restore the previous field's input language after Reset.
                    var languageId = Convert.ToInt32(scenario.Layout, 16) & 0xffff;
                    if (((long)KeyboardLayoutService.GetActiveContext().KeyboardLayout & 0xffff) != languageId)
                    {
                        Console.WriteLine($"Restoring test layout after activation: {scenario.Name}");
                        await Request("Layout", scenario.Layout);
                        await Task.Delay(100);
                    }
                    var active = KeyboardLayoutService.GetActiveContext();
                    if (active.ForegroundWindow.ToInt64() != initial.Window ||
                        ((long)active.KeyboardLayout & 0xffff) != languageId)
                        throw new InvalidOperationException($"Unexpected starting field or layout: {scenario.Name}");
                }
                if (scenario.PreviousClipboard is { } previousClipboard)
                {
                    dispatcher.Invoke(() =>
                        Clipboard.SetText(previousClipboard));
                }
                if (scenario.ClipboardFixture is { } fixture)
                    dispatcher.Invoke(() =>
                    {
                        LiveClipboardFixture.Publish(fixture);
                        LiveClipboardFixture.Verify(fixture);
                    });
                if (scenario.ClipboardFixture is { } transferableFixture)
                    LiveClipboardFixture.VerifyFromAnotherSta(transferableFixture);
                using var log = new DiagnosticLog(Path.Combine(directory, scenario.Name, "logs"));
                log.RecognitionJournal.SetEnabled(!_releaseRun);
                using var tracker = new ForegroundApplicationTracker();
                var settings = new UserSettingsStore(log, Path.Combine(directory, scenario.Name));
                if (scenario.Name.StartsWith("Safety WordBreak ", StringComparison.Ordinal))
                    settings.Save(new LanguageSwitcherSettings { DefaultMode = ApplicationCorrectionMode.ManualOnly });
                GlobalInputController? controller = null;
                using var clipboardPublished =
                    scenario.PrematureClipboardRead || scenario.LockRestoreMilliseconds > 0
                        ? new ManualResetEventSlim()
                        : null;
                dispatcher.Invoke(() =>
                {
                    if (scenario.ChangeVirtualFieldBeforeDispatch)
                    {
                        var guard = new SwitchableVirtualFocusGuard();
                        controller = new GlobalInputController(log, settings, tracker, guard);
                        controller.AnalysisCompleted += _ => guard.SwitchField();
                    }
                    else
                    {
                        controller = scenario.ChangeVirtualFocusAfterFirstCharacter
                            ? new GlobalInputController(log, settings, tracker, new FirstCharacterFocusChurnGuard())
                            : new GlobalInputController(log, settings, tracker);
                    }
                    if (scenario.ChangeFieldBeforeDispatch)
                        controller.AnalysisCompleted += _ => Request("ChangeField").GetAwaiter().GetResult();
                    if (scenario.AnalysisDelayMilliseconds > 0)
                        controller.AnalysisCompleted += _ => Thread.Sleep(scenario.AnalysisDelayMilliseconds);
                    if (clipboardPublished is not null)
                    {
#if EXPERIMENTAL_DIRECT_INPUT
                        controller.AnalysisCompleted += _ => clipboardPublished.Set();
#else
                        controller.ClipboardPublished +=
                            clipboardPublished.Set;
#endif
                    }
                    if (scenario.ExternalCopyBeforeDispatch)
#if EXPERIMENTAL_DIRECT_INPUT
                        controller.AnalysisCompleted += _ => dispatcher.Invoke(() => Clipboard.SetText("external copy fixture"));
#else
                        controller.ClipboardPublished += () => Clipboard.SetText("external copy fixture");
#endif
                    controller.Start();
                });
                try
                {
                    var clipboardLock = scenario.LockRestoreMilliseconds > 0
                        ? HoldClipboardAsync(clipboardPublished, 600, scenario.LockRestoreMilliseconds)
                        : Task.CompletedTask;
                    var prematureRead = scenario.PrematureClipboardRead
                        ? ReadNextClipboardTextFromAnotherThread(
                            clipboardPublished!,
                            scenario.ClipboardReadDelayMilliseconds)
                        : Task.CompletedTask;
                    var repeatedBoundarySent = false;
                    var layoutSwitchedAfterChurn = false;
                    for (var index = 0; index < scenario.Keys.Length; index++)
                    {
                        var character = scenario.Keys[index];
                        if (character == '~')
                        {
                            await Task.Delay(700);
                            if (scenario.Name == "Safety WordBreak cycle" && index > 4 &&
                                (await Request("Read")).Text != "whom")
                                throw new InvalidOperationException("First Break did not convert the word.");
                            continue;
                        }
                        if (GetForegroundWindow().ToInt64() != initial.Window)
                            throw new OperationCanceledException("Focus left the test editor; input stopped.");
                        var key = character switch
                        {
                            ' ' => (byte)0x20,
                            '[' => (byte)0xDB,
                            ';' => (byte)0xBA,
                            '\'' => (byte)0xDE,
                            '`' => (byte)0xC0,
                            ',' => (byte)0xBC,
                            '.' => (byte)0xBE,
                            ']' => (byte)0xDD,
                            '/' => (byte)0xBF,
                            '?' => (byte)0xBF,
                            '&' => (byte)0x37,
                            '\\' => (byte)0xDC,
                            '-' => (byte)0xBD,
                            ':' => (byte)0xBA,
                            '@' => (byte)0x32,
                            '!' => (byte)0x31,
                            '%' => (byte)0x35,
                            '\u0016' => (byte)0x6E,
                            '\u0017' => (byte)0x63,
                            '\u0018' => (byte)0x60,
                            '\b' => (byte)0x08,
                            '\r' => (byte)0x0D,
                            '\t' => (byte)0x09,
                            '\u0013' => (byte)0x13,
                            '\u0014' => (byte)0x13,
                            '\u0015' => (byte)0x0D,
                            _ => (byte)char.ToUpperInvariant(character)
                        };
                        if (scenario.OverlapSpaceWithNextKey && character == ' ' && index + 1 < scenario.Keys.Length)
                        {
                            var nextCharacter = scenario.Keys[++index];
                            var next = (byte)char.ToUpperInvariant(nextCharacter);
                            var shifted = char.IsUpper(nextCharacter) != scenario.CapsLock;
                            SendKey(key, up: false);
                            var releasedSpace = false;
                            var pressedNext = false;
                            var pressedShift = false;
                            try
                            {
                                await Task.Delay(24);
                                if (GetForegroundWindow().ToInt64() != initial.Window)
                                    throw new InvalidOperationException("Focus left the test editor; input stopped.");
                                if (shifted)
                                {
                                    SendKey(0x10, up: false);
                                    pressedShift = true;
                                }
                                SendKey(next, up: false);
                                pressedNext = true;
                                SendKey(key, up: true);
                                releasedSpace = true;
                            }
                            finally
                            {
                                // Release keys if the focused test window disappears mid-case.
                                if (!releasedSpace) SendKey(key, up: true);
                                if (pressedNext) SendKey(next, up: true);
                                if (pressedShift) SendKey(0x10, up: true);
                            }
                            await Task.Delay(scenario.Delay);
                            continue;
                        }
                        if (character == ' ' && scenario.LockBeforeBoundaryMilliseconds > 0)
                            clipboardLock = HoldClipboardAsync(null, 0, scenario.LockBeforeBoundaryMilliseconds);
                        var shift = (char.IsLetter(character) && (char.IsUpper(character) != scenario.CapsLock)) ||
                                    character is '\u0014' or '\u0015' or ':' or '@' or '!' or '%' or '?' or '&';
                        if (shift) KeybdEvent(0x10, (byte)MapVirtualKey(0x10, 0), 0, 0x4C535445);
                        var downCount = !repeatedBoundarySent && character is ' ' or '\r' or '\t'
                            ? scenario.BoundaryDownCount : 1;
                        if (downCount > 1) repeatedBoundarySent = true;
                        for (var down = 0; down < downCount; down++)
                            KeybdEvent(key, (byte)MapVirtualKey(key, 0), 0, 0x4C535445);
                        KeybdEvent(key, (byte)MapVirtualKey(key, 0), 2, 0x4C535445);
                        if (shift) KeybdEvent(0x10, (byte)MapVirtualKey(0x10, 0), 2, 0x4C535445);
                        var delay = character == ' ' &&
                                    scenario.DelayAfterSpaceMilliseconds
                                        is { } boundaryDelay
                            ? boundaryDelay
                            : scenario.Delay;
                        await Task.Delay(delay);
                        if (scenario.ChangeVirtualFocusAfterFirstCharacter && character == ' ' && !layoutSwitchedAfterChurn)
                        {
                            await Task.Delay(200);
                            await Request("Layout", "00000409");
                            layoutSwitchedAfterChurn = true;
                        }
                    }
                    await prematureRead.WaitAsync(TimeSpan.FromSeconds(2));
                    await clipboardLock.WaitAsync(TimeSpan.FromSeconds(4));
                    await Task.Delay(scenario.SettleMilliseconds);
                    var actual = await Request("Read");
                    observed = actual;
                    if (scenario.Name.StartsWith("Safety WordBreak ", StringComparison.Ordinal))
                        Console.WriteLine($"{scenario.Name}: copy requests = {actual.CopyRequests}");
                    if (scenario.CopyDelayMilliseconds > 0 && actual.CopyRequests != 1)
                        throw new InvalidOperationException($"{scenario.Name}: expected exactly one delayed copy.");
                    var matches = scenario.Expected is { } expected
                        ? actual.Text == expected
                        : new LayoutMapper().ConvertToEnglish(actual.Text) == scenario.Keys;
                    if (!matches)
                        throw new InvalidOperationException($"{scenario.Name}: expected {JsonSerializer.Serialize(scenario.Expected)}, actual {JsonSerializer.Serialize(actual.Text)}; logs: {directory}");
                    if (scenario.ExpectedSelection is { } selection && actual.Selection != selection)
                        throw new InvalidOperationException($"{scenario.Name}: selection was not preserved: {JsonSerializer.Serialize(actual.Selection)}.");
                    if (scenario.ChangeFieldBeforeDispatch && actual.OtherText.Trim().Length != 0)
                        throw new InvalidOperationException("Replacement text reached another field.");
                    if (scenario.PreviousClipboard is { } expectedClipboard)
                    {
                        var actualClipboard = (string)dispatcher.Invoke(
                            Clipboard.GetText);
                        if (actualClipboard != expectedClipboard)
                        {
                            throw new InvalidOperationException(
                                $"{scenario.Name}: clipboard was not preserved.");
                        }
                    }
                    if (scenario.ExpectedAnalysis is { } analysis && controller!.CurrentAnalysisToken != analysis)
                        throw new InvalidOperationException($"{scenario.Name}: analysis buffer lost the corrected prefix.");
                    if (scenario.ClipboardFixture is { } expectedFixture)
                        dispatcher.Invoke(() => LiveClipboardFixture.Verify(expectedFixture));
                    if (scenario.ExternalCopyBeforeDispatch &&
                        (string)dispatcher.Invoke(Clipboard.GetText) != "external copy fixture")
                        throw new InvalidOperationException("The newer external copy was overwritten.");
                    Console.WriteLine("PASS live  " + scenario.Name);
                    if (_releaseRun) ReportResult(scenario, "PASS", actual, "");
                }
                catch (Exception exception) when (exception is not OperationCanceledException &&
                    (_releaseRun || scenario.Name.StartsWith("Safety ", StringComparison.Ordinal)))
                {
                    if (_releaseRun) ReportResult(scenario, "FAIL", observed, exception.GetType().Name);
                    failures.Add($"{scenario.Name}: {exception.Message}");
                    Console.WriteLine("FAIL live  " + failures[^1]);
                }
                finally { dispatcher.Invoke(() => controller?.Dispose()); }
            }
            foreach (var replayCase in new[] { "same", "change", "shift-before", "shift-held",
                "ctrl-before", "ctrl-held", "repeat", "release", "expiry", "rejected",
                "selection", "copy", "shift-tab" })
            {
                var replayName = "Safety deferred replay " + replayCase;
                if (_releaseRun || !string.IsNullOrEmpty(liveFilter) &&
                    !replayName.Contains(liveFilter, StringComparison.OrdinalIgnoreCase))
                    continue;
                checkedScenarios++;
                try
                {
                    await CheckDeferredReplayAsync(replayCase, Request);
                    Console.WriteLine("PASS live  " + replayName);
                }
                catch (Exception exception)
                {
                    failures.Add($"{replayName}: {exception.Message}");
                    Console.WriteLine("FAIL live  " + failures[^1]);
                }
            }

            foreach (var releaseCase in new[] { "same virtual field", "changed virtual field", "confirmed promotion" })
            {
                var rolloverName = "Safety rollover release " + releaseCase;
                if (_releaseRun || !string.IsNullOrEmpty(liveFilter) &&
                    !rolloverName.Contains(liveFilter, StringComparison.OrdinalIgnoreCase)) continue;
                checkedScenarios++;
                try
                {
                    await CheckRolloverReleaseAsync(releaseCase, Request);
                    Console.WriteLine("PASS live  " + rolloverName);
                }
                catch (Exception exception)
                {
                    failures.Add($"{rolloverName}: {exception.Message}");
                    Console.WriteLine("FAIL live  " + failures[^1]);
                }
            }

            foreach (var copyCase in new[] { "same", "change", "cancel", "image", "composite", "foreign" })
            {
                var copyName = "Safety clipboard selection " + copyCase;
                if (_releaseRun || !string.IsNullOrEmpty(liveFilter) &&
                    !copyName.Contains(liveFilter, StringComparison.OrdinalIgnoreCase)) continue;
                checkedScenarios++;
                try
                {
                    await CheckClipboardSelectionFenceAsync(copyCase, Request, dispatcher);
                    Console.WriteLine("PASS live  " + copyName);
                }
                catch (Exception exception)
                {
                    failures.Add($"{copyName}: {exception.Message}");
                    Console.WriteLine("FAIL live  " + failures[^1]);
                }
            }

            if (checkedScenarios == 0)
                throw new InvalidOperationException("No live scenarios matched the selected filter.");
            if (failures.Count > 0)
                throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
            Console.WriteLine($"Live input checks passed: {checkedScenarios}. Synthetic logs: " + directory);
        }
        finally
        {
            if (!process.HasExited)
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(
                    new EditorCommand("Quit", null, 0)));
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
    }

    private static async Task CheckDeferredReplayAsync(
        string replayCase,
        Func<string, string?, Task<EditorState>> request)
    {
        var initial = await request("Reset", "00000409");
        SetForegroundWindow((nint)initial.Window);
        var deadline = Stopwatch.StartNew();
        while (GetForegroundWindow().ToInt64() != initial.Window &&
            deadline.Elapsed < TimeSpan.FromSeconds(3))
            await Task.Delay(10);
        if (GetForegroundWindow().ToInt64() != initial.Window)
            throw new InvalidOperationException("Test editor did not acquire focus; no input sent.");
        SetCapsLock(false);

        var changeField = replayCase is not ("same" or "selection" or "copy" or "shift-tab");
        var modifier = replayCase is "shift-before" or "shift-held" ? (byte)0x10 :
            replayCase is "ctrl-before" or "ctrl-held" ? (byte)0x11 : (byte)0;
        var preHeld = replayCase.EndsWith("-before", StringComparison.Ordinal);
        var repeatedKey = replayCase == "repeat";
        var gateOnly = replayCase is "release" or "expiry" or "rejected";
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        using var hook = new KeyboardHook();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var expired = new ManualResetEventSlim();
        void Key(byte key, bool up) => KeybdEvent(key, (byte)MapVirtualKey(key, 0),
            (up ? 2U : 0U) | (key == 0x25 ? 1U : 0U), 0);
        hook.Start();
        if (preHeld) Key(modifier, false);
        if (repeatedKey)
        {
            Key(0x4B, false);
            deadline.Restart();
            while ((await request("Read", null)).Text != "k")
            {
                if (deadline.Elapsed > TimeSpan.FromSeconds(2)) throw new TimeoutException("Initial K was not delivered.");
                await Task.Delay(5);
            }
        }
        var gateId = gateOnly ? hook.TryBeginBoundaryDecisionGate() : 0;
        var timer = (System.Threading.Timer)typeof(KeyboardHook)
            .GetField("_boundaryDecisionGateTimer", flags)!.GetValue(hook)!;
        if (gateOnly) timer.Change(Timeout.Infinite, Timeout.Infinite);
        hook.BoundaryDecisionGateFinished += (wasExpired, _) => { if (wasExpired) expired.Set(); };
        var transaction = gateOnly ? Task.FromResult(default(DeferredInputTransactionResult)) :
            Task.Run(() => hook.TryRunWithDeferredPhysicalInput(
                0, () => true, () => true, () =>
                {
                    entered.Set();
                    if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Deferred transaction was not released.");
                }));
        try
        {
            if (!gateOnly && !entered.Wait(TimeSpan.FromSeconds(2)))
                throw new TimeoutException("Deferred transaction did not start.");
            var origin = KeyboardLayoutService.GetActiveContext();
            if (modifier != 0)
            {
                if (!preHeld) Key(modifier, false);
                Key(modifier, true);
            }
            if (repeatedKey) { Key(0x4B, false); Key(0x4B, true); }
            foreach (var key in new byte[] { 0x41, 0x42, 0x43 }) { Key(key, false); Key(key, true); }
            if (replayCase is "selection" or "shift-tab")
            {
                Key(0x10, false);
                var key = replayCase == "selection" ? (byte)0x25 : (byte)0x09;
                Key(key, false); Key(key, true); Key(0x10, true);
            }
            if (replayCase == "copy")
            {
                Key(0x11, false);
                Key(0x41, false); Key(0x41, true);
                Key(0x43, false); Key(0x43, true); Key(0x11, true);
            }
            var expectedCount = 6 + (modifier == 0 ? 0 : preHeld ? 1 : 2) +
                (repeatedKey ? 2 : 0) + (replayCase is "selection" or "shift-tab" ? 4 : replayCase == "copy" ? 6 : 0);
            // Observe actual hook delivery, never fabricate queued events.
            var queued = (System.Collections.IList)typeof(KeyboardHook)
                .GetField("_deferredPhysicalInput", flags)!.GetValue(hook)!;
            var queueLock = typeof(KeyboardHook).GetField("_deferredPhysicalInputLock", flags)!.GetValue(hook)!;
            deadline.Restart();
            while (true)
            {
                lock (queueLock) { if (queued.Count == expectedCount) break; }
                if (deadline.Elapsed > TimeSpan.FromSeconds(2))
                {
                    lock (queueLock) throw new TimeoutException(
                        $"Expected {expectedCount} physical events in hook queue, observed {queued.Count}.");
                }
                await Task.Delay(5);
            }
            var expectedFocus = origin.InputTargetWindow;
            if (changeField)
            {
                await request("ChangeField", null);
                expectedFocus = KeyboardLayoutService.GetActiveContext().InputTargetWindow;
                if (expectedFocus == origin.InputTargetWindow) throw new InvalidOperationException("Fixture did not change the native input field.");
            }
            if (replayCase == "release") hook.ReleaseBoundaryDecisionGate(gateId);
            else if (replayCase == "expiry")
            {
                timer.Change(1, Timeout.Infinite);
                if (!expired.Wait(TimeSpan.FromSeconds(2))) throw new TimeoutException("Gate did not expire.");
            }
            else if (replayCase == "rejected")
                hook.TryRunWithDeferredPhysicalInput(gateId, () => false, () => false,
                    () => throw new InvalidOperationException("Rejected operation ran."));
            release.Set();
            await transaction.WaitAsync(TimeSpan.FromSeconds(2));
            hook.Stop();
            await Task.Delay(100);
            var finalFocus = KeyboardLayoutService.GetActiveContext().InputTargetWindow;
            if (replayCase == "shift-tab" ? finalFocus == origin.InputTargetWindow : finalFocus != expectedFocus)
                throw new InvalidOperationException("Replay changed the input focus.");
            var beforeTyping = await request("Read", null);
            if (replayCase == "selection" && beforeTyping.Selection != "c")
                throw new InvalidOperationException("Shift+Left did not preserve selection semantics.");
            if (replayCase == "copy" && (await request("Clipboard", null)).Selection != "abc")
                throw new InvalidOperationException("Ctrl+C did not preserve copy semantics.");
            Key(0x5A, false); Key(0x5A, true);
            await Task.Delay(100);
            var actual = await request("Read", null);
            var expectedA = changeField ? (repeatedKey ? "k" : "") :
                replayCase == "selection" ? "abz" : replayCase == "copy" ? "z" : replayCase == "shift-tab" ? "abc" : "abcz";
            var expectedB = changeField || replayCase == "shift-tab" ? "z" : "";
            if (actual.Text != expectedA || actual.OtherText != expectedB ||
                repeatedKey && actual.KReleases == 0 || modifier != 0 && GetAsyncKeyState(modifier) < 0)
                throw new InvalidOperationException(
                    $"Expected A='{expectedA}', B='{expectedB}', keys released; actual A='{actual.Text}', B='{actual.OtherText}', K-ups={actual.KReleases}.");
        }
        finally
        {
            release.Set();
            await transaction.WaitAsync(TimeSpan.FromSeconds(2));
            if (modifier != 0) Key(modifier, true);
            if (repeatedKey) Key(0x4B, true);
        }
    }

    private static async Task CheckRolloverReleaseAsync(
        string releaseCase, Func<string, string?, Task<EditorState>> request)
    {
        var initial = await request("Reset", null);
        SetForegroundWindow((nint)initial.Window);
        void CheckFocus()
        {
            if (GetForegroundWindow().ToInt64() != initial.Window)
                throw new InvalidOperationException("Focus left the test editor; input stopped.");
        }

        using var hook = new KeyboardHook();
        var fallbackFocus = new InputFocusIdentity(0, 0, 0, "uia:runtime:fixture");
        var promotedFocus = fallbackFocus with { FocusId = "uia:auto:fixture" };
        var actualFocus = fallbackFocus;
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hook.CaptureSpaceRolloverReplayCheck = key =>
        {
            fallbackFocus = new InputFocusIdentity(key.ForegroundWindow, key.InputTargetWindow, key.ForegroundProcessId, "uia:runtime:fixture");
            promotedFocus = fallbackFocus with { FocusId = "uia:auto:fixture" };
            Volatile.Write(ref actualFocus, fallbackFocus);
            return new SpaceRolloverReplayCheck(fallbackFocus, _ => ValueTask.FromResult(new InputPrivacyResult(
                InputPrivacyState.Safe, Volatile.Read(ref actualFocus), "fixture")));
        };
        hook.BoundaryDecisionGateFinished += (expired, failure) =>
        {
            if (failure is not null) released.TrySetException(failure);
            else if (expired) released.TrySetException(new InvalidOperationException("The timer released the gate instead of the ordinary path."));
            else released.TrySetResult();
        };
        hook.KeyPressed += key =>
        {
            if (!key.IsSpaceRollover) return;
            try
            {
                CheckFocus();
                if (key.BoundaryDecisionGateId == 0)
                    throw new InvalidOperationException("The second key was not held; no replay was tested.");
                // This notification is published only after the following key was held.
                // Change only the virtual identity and leave the native focus in place.
                if (releaseCase != "same virtual field") Volatile.Write(ref actualFocus, promotedFocus);
                if (releaseCase == "confirmed promotion")
                    hook.UpdateSpaceRolloverAfterConfirmedPromotion(key.BoundaryDecisionGateId, fallbackFocus, promotedFocus);
                if (!hook.ReleaseBoundaryDecisionGate(key.BoundaryDecisionGateId))
                    throw new InvalidOperationException("Expiry won before the ordinary release could be tested.");
            }
            catch (Exception exception) { released.TrySetException(exception); }
        };

        hook.Start();
        CheckFocus();
        SendKey(0x20, up: false);
        var digitPressed = false;
        try
        {
            CheckFocus();
            digitPressed = true;
            SendKey(0x31, up: false);
            await released.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            SendKey(0x20, up: true);
            if (digitPressed) SendKey(0x31, up: true);
        }

        CheckFocus();
        SendKey(0x32, up: false);
        SendKey(0x32, up: true);
        var deadline = Stopwatch.StartNew();
        var actual = await request("Read", null);
        while (!actual.Text.EndsWith('2') && deadline.Elapsed < TimeSpan.FromSeconds(2))
        {
            CheckFocus();
            await Task.Delay(10);
            actual = await request("Read", null);
        }
        var expected = releaseCase == "changed virtual field" ? " 2" : " 12";
        if (actual.Text != expected || actual.OtherText.Length != 0)
            throw new InvalidOperationException($"Expected {JsonSerializer.Serialize(expected)}, got {JsonSerializer.Serialize(actual.Text)}.");
    }

    private static async Task CheckClipboardSelectionFenceAsync(
        string copyCase, Func<string, string?, Task<EditorState>> request, Control dispatcher)
    {
        var initial = await request("Reset", null);
        await request("SelectFixture", null);
        if (copyCase is "image" or "composite") await request("SetClipboardFixture", copyCase);
        SetForegroundWindow((nint)initial.Window);
        var focusDeadline = Stopwatch.StartNew();
        while (GetForegroundWindow().ToInt64() != initial.Window &&
            focusDeadline.Elapsed < TimeSpan.FromSeconds(3)) await Task.Delay(10);
        if (GetForegroundWindow().ToInt64() != initial.Window)
            throw new InvalidOperationException("Test editor did not acquire focus; no copy sent.");
        var context = KeyboardLayoutService.GetActiveContext();
        var keyboardEvent = new KeyboardEvent(0x13, 0, KeyboardModifiers.None,
            false, false, false, 0, context.ForegroundWindow, context.InputTargetWindow,
            context.KeyboardLayout, context.ForegroundProcessId, HotkeyCommand.SelectionCorrection);
        var allowed = 1;
        var injector = new InputInjector { CanCommitReplacement = () => Volatile.Read(ref allowed) == 1 };
        var clipboardLock = copyCase == "foreign" ? Task.CompletedTask : HoldClipboardAsync(null, 0, 150);
        var copy = Task.Run(() => injector.ReadSelectedTextUsingClipboard(keyboardEvent, KeyboardModifiers.None));
        const string foreignFixture = "independent clipboard fixture";
        if (copyCase == "foreign")
        {
            EditorState observed;
            do
            {
                if (copy.IsCompleted || GetForegroundWindow().ToInt64() != initial.Window)
                    throw new InvalidOperationException("Copy window closed before the independent clipboard fixture could be published.");
                observed = await request("Read", null);
            }
            while (observed.CopyRequests == 0);

            dispatcher.Invoke(() =>
            {
                if (copy.IsCompleted || GetForegroundWindow().ToInt64() != initial.Window)
                    throw new InvalidOperationException("Copy window closed before the independent clipboard fixture could be published.");
                Clipboard.SetText(foreignFixture);
            });
        }
        else
        {
            await Task.Delay(35);
            if (copyCase == "change") await request("ChangeField", null);
            if (copyCase == "cancel") Volatile.Write(ref allowed, 0);
        }
        await clipboardLock;
        LanguageSwitcher.Input.Privacy.SelectedTextResult selection;
        try { selection = await copy.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { throw new TimeoutException("Selection read did not return after clipboard unlock."); }
        var actual = await request("Read", null);
        if (copyCase == "foreign")
        {
            var foreignPreserved = (string)dispatcher.Invoke(Clipboard.GetText) == foreignFixture;
            if (selection.State == LanguageSwitcher.Input.Privacy.SelectedTextState.Success || !foreignPreserved)
                throw new InvalidOperationException($"Independent clipboard was trusted or overwritten: state={selection.State}, preserved={foreignPreserved}.");
        }
        else if (copyCase is "same" or "image" or "composite")
        {
            if (selection.State != LanguageSwitcher.Input.Privacy.SelectedTextState.Success ||
                selection.Text != "source fixture" || actual.CopyRequests == 0)
                throw new InvalidOperationException("Same-field selection copy failed.");
            if (copyCase is "image" or "composite") await request("VerifyClipboardFixture", copyCase);
        }
        else if (selection.State == LanguageSwitcher.Input.Privacy.SelectedTextState.Success ||
            actual.CopyRequests != 0 || actual.OtherCopyRequests != 0)
            throw new InvalidOperationException(
                $"Stale copy was dispatched: A-copy={actual.CopyRequests}, B-copy={actual.OtherCopyRequests}, state={selection.State}.");
    }

    private sealed record EditorCommand(
        string Operation,
        string? Layout,
        int PasteDelayMilliseconds, string? Seed = null, bool SelectAll = false, int CopyDelayMilliseconds = 0);
    private sealed record EditorState(long Window, string Text, string Selection, string OtherText,
        int KReleases, int CopyRequests, int OtherCopyRequests);
    private sealed record Scenario(string Name, string Layout, string Keys, string? Expected, int Delay,
        string? ExpectedAnalysis = null,
        int PasteDelayMilliseconds = 0,
        string? PreviousClipboard = null,
        bool PrematureClipboardRead = false,
        int ClipboardReadDelayMilliseconds = 0,
        int? DelayAfterSpaceMilliseconds = null,
        string? ClipboardFixture = null,
        bool ExternalCopyBeforeDispatch = false,
        int LockBeforeBoundaryMilliseconds = 0,
        int LockRestoreMilliseconds = 0,
        int SettleMilliseconds = 900,
        string? Seed = null, bool SelectAll = false, string? ExpectedSelection = null,
        bool CapsLock = false, bool ChangeFieldBeforeDispatch = false,
        int BoundaryDownCount = 1,
        bool ChangeVirtualFocusAfterFirstCharacter = false, bool OverlapSpaceWithNextKey = false,
        int AnalysisDelayMilliseconds = 0, bool ChangeVirtualFieldBeforeDispatch = false,
        int CopyDelayMilliseconds = 0);

    private static void SendKey(byte key, bool up) =>
        KeybdEvent(key, (byte)MapVirtualKey(key, 0), up ? 2u : 0u, 0x4C535445);

    private sealed class SwitchableVirtualFocusGuard : IInputPrivacyGuard
    {
        private readonly WindowsInputPrivacyGuard _inner = new();
        private volatile bool _switched;

        public void SwitchField() => _switched = true;

        public async ValueTask<InputPrivacyResult> CheckAsync(KeyboardEvent keyboardEvent, CancellationToken cancellationToken)
        {
            var result = await _inner.CheckAsync(keyboardEvent, cancellationToken);
            return _switched && result.FocusIdentity is { } identity
                ? result with { FocusIdentity = identity with { FocusId = identity.FocusId + ":alternative" } }
                : result;
        }

        public void Dispose() => _inner.Dispose();
    }

    // Keep real native focus/privacy; only model recreation of the virtual field ID.
    private sealed class FirstCharacterFocusChurnGuard : IInputPrivacyGuard
    {
        private readonly WindowsInputPrivacyGuard _inner = new();
        private int _textChecks;

        public async ValueTask<InputPrivacyResult> CheckAsync(KeyboardEvent keyboardEvent, CancellationToken cancellationToken)
        {
            var result = await _inner.CheckAsync(keyboardEvent, cancellationToken);
            if (result.State != InputPrivacyState.Safe || result.FocusIdentity is null) return result;
            if (keyboardEvent.VirtualKeyCode != 0x20 && KeyboardCharacterTranslator.IsTextKey(keyboardEvent.VirtualKeyCode))
                Interlocked.Increment(ref _textChecks);
            return result with
            {
                FocusIdentity = result.FocusIdentity with
                {
                    FocusId = result.FocusIdentity.FocusId + (Volatile.Read(ref _textChecks) <= 1 ? ":fixture-a" : ":fixture-b")
                }
            };
        }

        public void Dispose() => _inner.Dispose();
    }

    private static void SetCapsLock(bool enabled)
    {
        if (((GetKeyState(0x14) & 1) != 0) == enabled) return;
        KeybdEvent(0x14, (byte)MapVirtualKey(0x14, 0), 0, 0x4C535445);
        KeybdEvent(0x14, (byte)MapVirtualKey(0x14, 0), 2, 0x4C535445);
    }

    private static void SelectTestLayout(string layout)
    {
        if (Environment.GetEnvironmentVariable("LS_LIVE_LOADED_LAYOUTS_ONLY") != "1")
        {
            LoadKeyboardLayout(layout, 1);
            return;
        }

        var languageId = Convert.ToInt32(layout, 16) & 0xFFFF;
        var loaded = KeyboardLayoutService.GetLoadedLayouts()
            .FirstOrDefault(candidate => ((long)candidate & 0xFFFF) == languageId);
        if (loaded == nint.Zero || ActivateKeyboardLayout(loaded, 0) == nint.Zero ||
            ((long)GetKeyboardLayout(0) & 0xFFFF) != languageId)
        {
            throw new InvalidOperationException($"Test layout {layout} is not available without loading a new layout.");
        }
    }

    private static Task HoldClipboardAsync(ManualResetEventSlim? signal, int delay, int duration)
    {
        var acquired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = Task.Run(async () =>
        {
            if (signal is not null && !signal.Wait(TimeSpan.FromSeconds(3)))
                throw new TimeoutException("Clipboard publication was not observed.");
            if (delay > 0) await Task.Delay(delay);
            var deadline = Stopwatch.StartNew();
            while (!OpenClipboard(nint.Zero))
            {
                if (deadline.Elapsed > TimeSpan.FromSeconds(2))
                    throw new TimeoutException("Test could not lock the clipboard.");
                await Task.Delay(1);
            }
            acquired.SetResult();
            try { Thread.Sleep(duration); }
            finally { CloseClipboard(); }
        });
        if (signal is null)
            if (!acquired.Task.Wait(TimeSpan.FromSeconds(3)))
                throw new TimeoutException("The test clipboard lock was not acquired.");
        return task;
    }

    private static Task ReadNextClipboardTextFromAnotherThread(
        ManualResetEventSlim clipboardPublished,
        int delayMilliseconds)
    {
        using var started = new ManualResetEventSlim();
        var task = Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
            started.Set();
            if (!clipboardPublished.Wait(TimeSpan.FromSeconds(2)))
            {
                throw new TimeoutException(
                    "Replacement text was not published to the clipboard.");
            }

            if (delayMilliseconds > 0)
            {
                Thread.Sleep(delayMilliseconds);
            }

            var deadline = Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(2))
            {
                if (OpenClipboard(nint.Zero))
                {
                    try
                    {
                        _ = GetClipboardData(13);
                        return;
                    }
                    finally
                    {
                        CloseClipboard();
                    }
                }

                Thread.Sleep(1);
            }

            throw new TimeoutException(
                "The premature clipboard reader did not observe replacement text.");
        }, CancellationToken.None, TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        started.Wait();
        return task;
    }

    private sealed class DelayedPasteTextBox : TextBox
    {
        private const int WmPaste = 0x0302;
        internal int CopyRequests;
        internal int CopyDelayMilliseconds;

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.C))
            {
                CopyRequests++;
                if (CopyDelayMilliseconds > 0) Thread.Sleep(CopyDelayMilliseconds);
            }
            return base.ProcessCmdKey(ref message, keyData);
        }

        [System.ComponentModel.DesignerSerializationVisibility(
            System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal int PasteDelayMilliseconds { get; set; }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WmPaste && PasteDelayMilliseconds > 0)
            {
                Thread.Sleep(PasteDelayMilliseconds);
            }

            base.WndProc(ref message);
        }
    }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint LoadKeyboardLayout(string name, uint flags);
    [DllImport("user32.dll")] private static extern nint ActivateKeyboardLayout(nint layout, uint flags);
    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint threadId);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(nint ownerWindow);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll", EntryPoint = "keybd_event")]
    private static extern void KeybdEvent(byte key, byte scan, uint flags, nuint extraInfo);
}
