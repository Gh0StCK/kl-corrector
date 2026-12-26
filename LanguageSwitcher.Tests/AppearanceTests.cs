using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using LanguageSwitcher.Diagnostics;
using LanguageSwitcher.Input;
using LanguageSwitcher.Personalization;
using LanguageSwitcher.Settings;
using LanguageSwitcher.Statistics;
using LanguageSwitcher.UI;
using LanguageSwitcher.Updates;

namespace LanguageSwitcher.Tests;

internal static class AppearanceTests
{
    // Explicit opt-in: moves only our synthetic settings window, never changes display settings.
    internal static int RunLiveDpi()
    {
        var physicalScaleChanged = false;
        try
        {
            // Use the DPI mode of the compiled app, not the test runner.
            typeof(MainForm).Assembly.GetType("ApplicationConfiguration", throwOnError: true)!
                .GetMethod("Initialize", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, null);

            WithWindow((form, _, _, _) =>
            {
                var screens = Screen.AllScreens;
                Require(screens.Length >= 2, "Two monitors are required for this check.");
                var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
                var applications = Descendants(form).OfType<ApplicationsSettingsControl>().Single();
                form.StartPosition = FormStartPosition.Manual;
                var changes = 0;
                form.DpiChanged += (_, _) => changes++;
                foreach (var page in new Control[] { applications, Descendants(form).OfType<GeneralSettingsControl>().Single() })
                {
                    navigation.SelectPage(page);
                    Application.DoEvents();
                    var initialFrame = Visit(screens[0]);
                    foreach (var screen in screens.Skip(1))
                    {
                        var frame = Visit(screen);
                        physicalScaleChanged |= Math.Abs(frame.Width - initialFrame.Width) > 2 ||
                            Math.Abs(frame.Height - initialFrame.Height) > 2;
                        Visit(screens[0]);
                    }
                }
                if (screens.FirstOrDefault(screen => screen.WorkingArea.Width < form.Width ||
                        screen.WorkingArea.Height < form.Height) is { } smaller)
                {
                    const uint enterSizeMove = 0x0231;
                    const uint exitSizeMove = 0x0232;
                    var originalSize = form.Size;
                    _ = SendMessage(form.Handle, enterSizeMove, 0, 0);
                    Visit(smaller);
                    var unfittedBounds = form.Bounds;
                    _ = SendMessage(form.Handle, exitSizeMove, 0, 0);
                    Application.DoEvents();
                    VerifyFit("after the drag");
                    var fittedSize = form.Size;
                    form.Location = screens[0].WorkingArea.Location + new Size(12, 12);
                    _ = SendMessage(form.Handle, enterSizeMove, 0, 0);
                    _ = SendMessage(form.Handle, exitSizeMove, 0, 0);
                    Require(form.Size == fittedSize, "An already fitting window was resized.");

                    form.Hide();
                    form.Size = originalSize;
                    form.Location = unfittedBounds.Location;
                    form.ShowFromTray();
                    Application.DoEvents();
                    VerifyFit("after tray restore");

                    void VerifyFit(string reason)
                    {
                        var frame = ReadWindowFrame(form.Handle);
                        var work = ReadPhysicalWorkingArea(form.Handle);
                        Require(smaller.WorkingArea.Contains(form.Bounds) && work.Contains(frame),
                            $"Window did not fit {reason}: {frame} outside {work} (physical pixels).");
                        Console.WriteLine($"      Window fitted {reason}: {frame} within {work} (physical pixels).");
                    }
                }
                Console.WriteLine($"      DPI events: {changes}; mode: {Application.HighDpiMode}.");

                Size Visit(Screen screen)
                {
                    var previousDpi = GetDpiForWindow(form.Handle);
                    var previousSize = form.Size;
                    var previousFont = form.Font.Size;
                    var previousCards = CaptureCards();
                    form.Location = new Point(screen.WorkingArea.Left + 12, screen.WorkingArea.Top + 12);
                    var wait = System.Diagnostics.Stopwatch.StartNew();
                    while (wait.ElapsedMilliseconds < 400)
                    {
                        Application.DoEvents();
                        Thread.Sleep(10);
                    }
                    Require(Screen.FromHandle(form.Handle).DeviceName == screen.DeviceName,
                        "Test window did not reach the requested monitor.");
                    var dpi = GetDpiForWindow(form.Handle);
                    var frameSize = ReadWindowFrame(form.Handle).Size;
                    Console.WriteLine($"      {screen.DeviceName}: frame {frameSize.Width}×{frameSize.Height} px; app {form.Size}; DPI {previousDpi}→{dpi}.");
                    Require(dpi == form.DeviceDpi && dpi == previousDpi && form.Size == previousSize &&
                        form.Font.Size == previousFont && changes == 0,
                        "The app resized or changed its layout DPI while moving to another monitor.");
                    var cards = CaptureCards();
                    Require(previousCards.Count > 0 && cards.Count == previousCards.Count && previousCards.All(
                            pair => cards.TryGetValue(pair.Key, out var bounds) && bounds == pair.Value),
                        "The relative positions or sizes of the cards changed when moving the window.");

                    foreach (var button in Descendants(form).OfType<Button>().Where(button => button.Visible))
                    {
                        var bounds = new Rectangle(form.PointToClient(button.PointToScreen(Point.Empty)), button.Size);
                        Require(form.ClientRectangle.Contains(bounds), $"Button outside window after the move: {button.Text}/{bounds}.");
                        for (var parent = button.Parent; parent is not null && parent != form; parent = parent.Parent)
                        {
                            var inParent = new Rectangle(parent.PointToClient(button.PointToScreen(Point.Empty)), button.Size);
                            Require(parent.ClientRectangle.Contains(inParent),
                                $"Button clipped by {parent.GetType().Name} after the move: {button.Text}.");
                        }
                        if (button.Text is "Добавить профиль" or "Удалить настройки")
                        {
                            var textWidth = TextRenderer.MeasureText(button.Text, button.Font, Size.Empty,
                                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
                            Require(textWidth + button.Padding.Horizontal <= button.ClientSize.Width,
                                $"Application action text clipped after the move: {button.Text}.");
                        }
                    }
                    if (navigation.CurrentPageContent != applications) return frameSize;
                    var grid = Descendants(applications).OfType<DataGridView>().Single();
                    var gridBounds = new Rectangle(applications.PointToClient(grid.PointToScreen(Point.Empty)), grid.Size);
                    Require(applications.ClientRectangle.Contains(gridBounds), "Applications table is outside its page after the move.");
                    Require(grid.Parent!.ClientRectangle.Contains(grid.Bounds),
                        "Applications table is clipped by its card after the move.");
                    return frameSize;
                }

                Dictionary<SettingsCard, Rectangle> CaptureCards() => Descendants(navigation.CurrentPageContent!)
                    .OfType<SettingsCard>().Where(card => card.Visible).ToDictionary(card => card, card => card.Bounds);
            });
            Console.WriteLine(physicalScaleChanged ? "PASS  Real monitor round trip without app DPI changes" :
                "SKIP  No physical scale difference observed; moving between different scales was not confirmed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("FAIL  Real monitor round trip: " + exception.Message);
            return 1;
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, uint attribute, out WindowFrame value, int size);

    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    private static Rectangle ReadWindowFrame(nint window)
    {
        const uint extendedFrameBounds = 9;
        Require(DwmGetWindowAttribute(window, extendedFrameBounds, out var frame, Marshal.SizeOf<WindowFrame>()) == 0,
            "Could not read the physical window frame.");
        return frame.ToRectangle();
    }

    private static Rectangle ReadPhysicalWorkingArea(nint window)
    {
        // DWM reports physical coordinates, so request the monitor bounds in the same context.
        var oldContext = SetThreadDpiAwarenessContext(new nint(-4));
        Require(oldContext != nint.Zero, "Could not query the monitor in physical coordinates.");
        try
        {
            var monitor = MonitorFromWindow(window, 2);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            Require(monitor != nint.Zero && GetMonitorInfo(monitor, ref info), "Could not read the monitor work area.");
            return info.WorkingArea.ToRectangle();
        }
        finally
        {
            _ = SetThreadDpiAwarenessContext(oldContext);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public WindowFrame Bounds;
        public WindowFrame WorkingArea;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowFrame
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    internal static void SettingsExposeQuickActionsWithoutSaving() => WithWindow((form, _, _, _) =>
    {
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        var header = Descendants(form).OfType<HeaderPanel>().Single();
        header.SetStatus(HeaderState.Running);
        var pause = Descendants(header).OfType<Button>().SingleOrDefault(button => button.Text == "Пауза");
        Require(pause is { Visible: true, Enabled: true, TabStop: true },
            "The settings heading offers no accessible Pause command.");
        var pauseRequests = 0;
        form.PauseToggleRequested += () => pauseRequests++;
        pause!.PerformClick();
        Require(pauseRequests == 1, "Pause did not reach the application command.");
        Require(!Descendants(form).OfType<Button>().Any(button => button.Text is "Сохранить" or "Отменить изменения"),
            "The footer still asks for manual saving.");
        header.SetStatus(HeaderState.Paused);
        Require(pause.Text == "Продолжить",
            "The heading does not offer resume after pausing.");
        form.ShowGlobalStatus("Глобальный ввод недоступен.");
        Require(pause.Text == "Повторить", "A controller error looks like an ordinary pause.");

        var general = navigation.CurrentPageContent!;
        Require(!Descendants(general).OfType<Button>().Any(button =>
            button.Text.Contains("статистику", StringComparison.OrdinalIgnoreCase) ||
            button.Text.Contains("персонализацией", StringComparison.OrdinalIgnoreCase)),
            "Advanced actions still crowd the General page.");

        void CheckPage(string name, string action)
        {
            var page = navigation.PageButtons.SingleOrDefault(button => button.Text == name);
            Require(page is not null, $"There is no direct route to {name}.");
            page!.PerformClick();
            Require(Descendants(navigation.CurrentPageContent!).OfType<Button>().Any(button =>
                button.Visible && button.Enabled && button.Text.Contains(action, StringComparison.OrdinalIgnoreCase)),
                $"The page {name} doesn't make {action} reachable.");
        }

        CheckPage("Предложения", "открыть предложения");
        CheckPage("Диагностика", "отчёты о сбоях");
        Require(Descendants(navigation.CurrentPageContent!).OfType<Button>()
            .Any(button => button.Visible && button.Text == "Открыть журнал…") == BetaDiagnostics.Enabled,
            "The journal is missing in beta or exposed without beta diagnostics.");
    });

    internal static void NavigationArrowsStartAtFocusedPage() => WithWindow((form, _, _, _) =>
    {
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        var applications = navigation.PageButtons.Single(button => button.Text == "Приложения");
        applications.Select();
        Require(applications.Focused && navigation.SelectedPageTitle == "Общие",
            "The fixture must focus another page without selecting it.");
        var inputKey = typeof(Control).GetMethod("IsInputKey", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Require(inputKey.Invoke(applications, [Keys.Down]) is true, "The Down key must reach the page button.");
        var key = new KeyEventArgs(Keys.Down);
        typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(applications, [key]);
        Require(key.Handled && navigation.SelectedPageTitle == "Исключения" && navigation.SelectedPageButton!.Focused,
            "Down must select and focus the next visible page after the focused button.");
    });

    internal static void OpeningUpdatesRevealsNavigationSelection() => WithWindow((form, _, _, _) =>
    {
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        var toggle = Descendants(navigation).OfType<Button>()
            .Single(button => button.AccessibleName == "Свернуть раздел Информация");
        toggle.PerformClick();
        Require(!navigation.PageButtons.Single(button => button.Text == "О программе").Visible,
            "The category did not collapse.");
        form.ShowUpdateSettings();
        Require(navigation.SelectedPageButton is { Visible: true, Text: "О программе" },
            "Opening updates from outside settings must also reveal its selected navigation item.");
    });

    internal static void ExitingPreservesUnfinishedRuleOnCancel() => WithWindow((form, _, _, _) =>
    {
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        navigation.PageButtons.Single(button => button.Text == "Исключения").PerformClick();
        var input = Descendants(navigation.CurrentPageContent!).OfType<TextBox>().Single();
        input.Text = "черновик";
        var dialogSeen = false;
        var saveOffered = false;
        using var dismiss = new System.Windows.Forms.Timer { Interval = 20 };
        dismiss.Tick += (_, _) =>
        {
            if (Application.OpenForms.OfType<UnsavedChangesDialog>().SingleOrDefault() is not { } dialog) return;
            dialogSeen = true;
            saveOffered = dialog.AcceptButton is not null && dialog.AcceptButton != dialog.CancelButton;
            dialog.CancelButton!.PerformClick();
        };
        dismiss.Start();
        var exited = form.PrepareForApplicationExit();
        Require(dialogSeen && !exited && !saveOffered && input.Text == "черновик",
            "A draft must be protected on exit. Cancel keeps the text; Save cannot silently skip it.");
    });

    internal static void ExportDoesNotApplyPendingChanges() => WithWindow((form, store, _, directory) =>
    {
        Descendants(form).OfType<CheckBox>().Single(item => item.Text == "Тёмная тема").Checked = true;
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        navigation.PageButtons.Single(item => item.Text == "Исключения").PerformClick();
        var input = Descendants(navigation.CurrentPageContent!).OfType<TextBox>().Single();
        input.Text = "черновик";
        form.ExportSettings(() => null);
        var path = Path.Combine(directory, "export.json");
        form.ExportSettings(() => path);
        using var exported = JsonDocument.Parse(File.ReadAllText(path));
        Require(exported.RootElement.GetProperty("UseDarkTheme").GetBoolean() &&
                exported.RootElement.GetProperty("ExcludedWords").GetArrayLength() == 0 &&
                store.Current.ExcludedWords.Count == 0 && input.Text == "черновик",
            "Export must contain applied settings without silently adding or discarding a draft.");
    });

    internal static void RulesSaveOnlyAfterAction() => WithWindow((form, store, log, directory) =>
    {
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        navigation.PageButtons.Single(item => item.Text == "Исключения").PerformClick();
        var exceptions = Descendants(navigation.CurrentPageContent!).ToArray();
        var word = exceptions.OfType<TextBox>().Single();
        word.Text = "sampleword";
        Require(store.Current.ExcludedWords.Count == 0, "Typing an exception modified saved settings.");
        exceptions.OfType<Button>().Single(item => item.Text == "Добавить").PerformClick();
        Require(new UserSettingsStore(log, directory).Current.ExcludedWords.Single() == "sampleword" && word.TextLength == 0,
            "Adding an exception did not persist it.");

        navigation.PageButtons.Single(item => item.Text == "Замены").PerformClick();
        var replacements = Descendants(navigation.CurrentPageContent!).ToArray();
        var fields = replacements.OfType<TextBox>().ToArray();
        var add = replacements.OfType<Button>().Single(item => item.Text == "Добавить замену");
        fields[0].Text = "sampleword";
        fields[1].Text = "replacement";
        add.PerformClick();
        Require(store.Current.UserRules.Count == 0 && fields[0].Text == "sampleword",
            "A conflicting rule was saved or the failed attempt discarded its draft.");
        fields[0].Text = "samplesource";
        add.PerformClick();
        var grid = replacements.OfType<DataGridView>().Single();
        Require(grid.Rows.Count == 1 && new UserSettingsStore(log, directory).Current.UserRules.Single().Replacement == "replacement",
            "Adding a replacement did not persist it.");
        grid.CurrentCell = grid.Rows[0].Cells[0];
        grid.Rows[0].Selected = true;
        fields[1].Text = "changed";
        replacements.OfType<Button>().Single(item => item.Text == "Обновить строку").PerformClick();
        Require(new UserSettingsStore(log, directory).Current.UserRules.Single().Replacement == "changed",
            "Updating a replacement did not persist it.");
        grid.CurrentCell = grid.Rows[0].Cells[0];
        grid.Rows[0].Selected = true;
        var remove = replacements.OfType<Button>().Single(item => item.Text == "Удалить");
        remove.PerformClick();
        Require(store.Current.UserRules.Count == 1 && grid.Rows.Count == 1,
            "Declining deletion did not protect the rule.");
    }, confirmSettingsAction: (_, _) => false);

    internal static void FailedSettingsWriteKeepsPreviousValues() => WithWindow((form, store, _, _) =>
    {
        // A directory at the JSON path blocks atomic replacement without locking any user file.
        Directory.CreateDirectory(store.SettingsPath);
        var dark = Descendants(form).OfType<CheckBox>().Single(item => item.Text == "Тёмная тема");
        var light = form.BackColor;
        dark.Checked = true;
        Require(!dark.Checked && !store.Current.UseDarkTheme && form.BackColor == light,
            "A failed theme write left an unsaved value active.");
        var footer = Descendants(form).OfType<SettingsFooterControl>().Single();
        Require(Descendants(footer).OfType<Label>().Any(label => label.Text.Contains("Не удалось") &&
                    label.ForeColor == UiColors.Error), "A failed write was not surfaced.");
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        navigation.PageButtons.Single(item => item.Text == "Исключения").PerformClick();
        var controls = Descendants(navigation.CurrentPageContent!).ToArray();
        var word = controls.OfType<TextBox>().Single();
        word.Text = "sampleword";
        controls.OfType<Button>().Single(item => item.Text == "Добавить").PerformClick();
        Require(word.Text == "sampleword" && store.Current.ExcludedWords.Count == 0 &&
                controls.OfType<DataGridView>().Single().Rows.Count == 0,
            "A failed rule write lost the draft or showed an uncommitted row.");
    });

    internal static void LeavingHotkeyCaptureClearsTemporaryWarning() => WithWindow((form, _, _, _) =>
    {
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        navigation.PageButtons.Single(button => button.Text == "Горячие клавиши").PerformClick();
        var fields = Descendants(navigation.CurrentPageContent!).OfType<HotkeyCaptureTextBox>().ToArray();
        Require(fields.Length == 2, "The page must expose two capture fields.");
        var previous = fields[0].Text;
        fields[0].Select();
        typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(fields[0], [new KeyEventArgs(Keys.A)]);
        Require(fields[0].BackColor == UiColors.ErrorSurface, "Invalid test key was not shown as a capture warning.");
        fields[1].Select();
        Require(fields[0].Text == previous && fields[0].BackColor == UiColors.Surface,
            "Leaving capture restores the saved gesture and must clear its temporary warning.");

        fields[0].Select();
        var onKeyDown = typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!;
        onKeyDown.Invoke(fields[0], [new KeyEventArgs(Keys.Control | Keys.F8)]);
        onKeyDown.Invoke(fields[0], [new KeyEventArgs(Keys.A)]);
        fields[1].Select();
        Require(fields[0].Gesture is { VirtualKeyCode: 0x77 } && fields[0].BackColor == UiColors.Surface,
            "Leaving a committed valid gesture must clear a later temporary warning too.");
    });

    internal static void OrdinaryEditsDoNotReapplyTheme() => WithWindow((form, store, _, _) =>
    {
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        var general = Descendants(form).OfType<GeneralSettingsControl>().Single();
        var check = Descendants(general).OfType<CheckBox>().Single(item => item.Text.Contains("короткие"));
        var invalidations = 0;
        foreach (var button in navigation.PageButtons) button.Invalidated += (_, _) => invalidations++;
        check.Checked = !check.Checked;
        Application.DoEvents();
        Console.WriteLine($"      Navigation invalidations on ordinary setting edit: {invalidations}");
        Require(invalidations == 0, "An ordinary setting edit reapplied colors to unrelated navigation controls.");
        Require(store.Current.EnableShortPhraseCorrection == check.Checked,
            "Skipping theme refresh lost the edited settings state.");
    });

    internal static void StatusSharesSectionHeadingWithoutTopGap()
    {
        foreach (var scale in new[] { 1F, 2F })
            WithWindow((form, _, _, _) => CheckStatusPlacement(form, scale));
    }

    private static void CheckStatusPlacement(MainForm form, float scale)
    {
        if (scale != 1F) form.Scale(new SizeF(scale, scale));
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        var header = Descendants(form).OfType<HeaderPanel>().Single();
        var dark = Descendants(form).OfType<CheckBox>().Single(item => item.Text == "Тёмная тема");
        var defaultSize = form.Size;
        foreach (var size in new[] { defaultSize, form.MinimumSize })
        {
            form.Size = size;
            foreach (var state in new[] { HeaderState.Running, HeaderState.Paused, HeaderState.Error })
            {
                header.SetStatus(state);
                CheckPages();
            }
        }

        void CheckPages()
        {
            foreach (var enabled in new[] { false, true })
            {
                dark.Checked = enabled;
                foreach (var button in navigation.PageButtons)
                {
                    button.PerformClick();
                    Application.DoEvents();
                    var top = form.PointToClient(navigation.PointToScreen(Point.Empty)).Y;
                    Require(top <= 32 * scale * form.DeviceDpi / 96, $"Navigation still has a dedicated empty top strip: {top}px.");
                    Require(header.Visible, $"Runtime status disappeared on {button.Text}.");
                    var title = Descendants(navigation).OfType<Label>().Single(item => item.Visible && item.Text == button.Text);
                    var statusBounds = new Rectangle(form.PointToClient(header.PointToScreen(Point.Empty)), header.Size);
                    var titleBounds = new Rectangle(form.PointToClient(title.PointToScreen(Point.Empty)), title.Size);
                    var titleCaption = TextRenderer.MeasureText(title.Text, title.Font,
                        new Size(titleBounds.Width, int.MaxValue), TextFormatFlags.WordBreak);
                    var longestWord = title.Text.Split(' ').Max(word =>
                        TextRenderer.MeasureText(word, title.Font, Size.Empty, TextFormatFlags.SingleLine).Width);
                    Require(statusBounds.Top == titleBounds.Top &&
                        header.Height <= 40 * scale * form.DeviceDpi / 96 &&
                        titleBounds.Width >= longestWord && titleBounds.Height >= titleCaption.Height,
                        $"Status does not share a compact heading with {button.Text}: scale={scale}, " +
                        $"status={statusBounds}, title={titleBounds}, caption={titleCaption}.");
                    Require(!statusBounds.IntersectsWith(titleBounds),
                        $"Runtime status overlaps {button.Text}: scale={scale}, status={statusBounds}, title={titleBounds}.");
                    Require(form.ClientRectangle.Contains(statusBounds), "Runtime status falls outside the window.");
                    var action = Descendants(header).OfType<SettingsButton>().Single();
                    var actionBounds = new Rectangle(
                        header.PointToClient(action.PointToScreen(Point.Empty)), action.Size);
                    var caption = TextRenderer.MeasureText(action.Text, action.Font, Size.Empty, TextFormatFlags.SingleLine);
                    Require(action.Visible && header.ClientRectangle.Contains(actionBounds) &&
                        action.Width >= caption.Width + action.Padding.Horizontal &&
                        action.Height >= caption.Height + action.Padding.Vertical,
                        $"The pause/resume action is clipped on {button.Text}: scale={scale}, " +
                        $"action={action.Text} {actionBounds}, caption={caption}, " +
                        $"heading={header.ClientSize}, form={form.Size}.");
                }
            }
        }
    }

    internal static void PolishApplicationsFitAndPathIsReadable() => WithWindow((form, _, _, _) =>
    {
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        var dark = Descendants(form).OfType<CheckBox>().Single(item => item.Text == "Тёмная тема");
        var page = Descendants(form).OfType<ApplicationsSettingsControl>().Single();
        page.LoadApplications(Enumerable.Range(0, 11).Select(index =>
            new ApplicationProfile("test" + index, ApplicationCorrectionMode.Automatic)), []);
        const string path = @"D:\1\testapp.exe";
        page.SetCurrentApplication(new ForegroundApplicationIdentity(0, "test1", path));
        foreach (var enabled in new[] { false, true })
        {
            dark.Checked = enabled;
            navigation.SelectPage(page);
            form.PerformLayout();
            Application.DoEvents();
            var label = Descendants(page).OfType<Label>().Single(item => item.Text == path);
            var textHeight = TextRenderer.MeasureText("Ag", label.Font).Height;
            Require(label.Height >= textHeight, $"Application path clips inherited font: has {label.Height}, needs {textHeight}.");
            var grid = Descendants(page).OfType<DataGridView>().Single();
            var bounds = new Rectangle(page.PointToClient(grid.PointToScreen(Point.Empty)), grid.Size);
            var body = (TableLayoutPanel)page.Controls[0];
            var profileCard = grid.Parent!;
            Require(!page.VerticalScroll.Visible && page.ClientRectangle.Contains(bounds),
                $"Applications adds a redundant outer scrollbar: page={page.ClientSize}, grid={bounds}, body={body.Size}, " +
                $"rows={string.Join(',', body.GetRowHeights())}, cardPadding={profileCard.Padding.Vertical}, " +
                $"toolbar={profileCard.Controls[0].Height}+{profileCard.Controls[0].Margin.Vertical}, header={grid.ColumnHeadersHeight}, template={grid.RowTemplate.Height}, " +
                $"dpi={page.DeviceDpi}, auto={body.AutoSize}, min={body.MinimumSize}, " +
                $"top={string.Join(';', body.Controls.Cast<Control>().Take(3).Select(item => $"{item.GetType().Name}:{item.Visible}:{item.Height}+{item.Margin.Vertical}"))}.");
            CaptureReference(form, enabled ? "polish-apps-dark" : "polish-apps-light");
        }
    });

    internal static void PolishButtonsUseStrongerInkAndInheritSize() => WithWindow((form, _, _, _) =>
    {
        using var host = new Panel { Font = new Font("Segoe UI", 11F), Size = new Size(250, 70) };
        using var button = new SettingsButton("Добавить", primary: true) { Size = new Size(180, 40), AutoSize = false };
        host.Controls.Add(button);
        using var actual = new Bitmap(button.Width, button.Height);
        button.DrawToBitmap(actual, button.ClientRectangle);
        using var regular = new Bitmap(button.Width, button.Height);
        using (var graphics = Graphics.FromImage(regular))
        {
            graphics.Clear(SystemColors.Highlight);
            TextRenderer.DrawText(graphics, button.Text, host.Font,
                Rectangle.Inflate(new Rectangle(0, 0, button.Width - 1, button.Height - 1), -4, -2),
                SystemColors.HighlightText, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.HorizontalCenter | TextFormatFlags.HidePrefix | TextFormatFlags.EndEllipsis);
        }
        static long Ink(Bitmap bitmap)
        {
            long total = 0;
            for (var x = 10; x < bitmap.Width - 10; x++)
                for (var y = 8; y < bitmap.Height - 8; y++) total += bitmap.GetPixel(x, y).R;
            return total;
        }
        Require(Ink(actual) > Ink(regular) * 1.12, "Button text is still as thin as the regular body font.");
        using var larger = new Font("Segoe UI", 15F);
        host.Font = larger;
        Require(button.Font.Size == 15F, "Emphasis locked the button to its original font size.");
    });

    internal static void PolishNavigationUsesCrispDisclosure() => WithWindow((form, _, _, _) =>
    {
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        var toggle = navigation.CategoryButtons[0].Parent!.Controls.OfType<Button>().Single(item => item.Text == "⊟");
        foreach (var collapsed in new[] { false, true })
        {
            if (collapsed) toggle.PerformClick();
            using var picture = new Bitmap(toggle.Width, toggle.Height);
            toggle.DrawToBitmap(picture, toggle.ClientRectangle);
            var size = 11 * toggle.DeviceDpi / 96;
            var left = (toggle.Width - size) / 2;
            var top = (toggle.Height - size) / 2;
            Require(picture.GetPixel(left, top).ToArgb() == toggle.ForeColor.ToArgb() &&
                picture.GetPixel(left + size - 1, top).ToArgb() == toggle.ForeColor.ToArgb(),
                "Disclosure button still uses a tiny antialiased text glyph.");
            Require(navigation.CategoriesExpanded != collapsed, "Disclosure drawing changed expansion behavior.");
        }
    });

    internal static void ReportNavigationTiming() => WithWindow((form, _, _, _) =>
    {
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        var layouts = new Dictionary<Control, int>();
        foreach (var control in Descendants(form).Append(form))
        {
            layouts[control] = 0;
            control.Layout += (_, _) => layouts[control]++;
        }
        for (var pass = 0; pass < 3; pass++)
            foreach (var button in navigation.PageButtons)
            {
                foreach (var control in layouts.Keys) layouts[control] = 0;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                button.PerformClick();
                var switchMilliseconds = watch.Elapsed.TotalMilliseconds;
                Application.DoEvents();
                watch.Stop();
                var top = string.Join(", ", layouts.OrderByDescending(item => item.Value).Take(3)
                    .Select(item => $"{item.Key.GetType().Name}:{item.Value}"));
                Console.WriteLine($"NAV pass={pass} page={button.Text}: {watch.Elapsed.TotalMilliseconds:F1} ms, switch={switchMilliseconds:F1} ms, layouts={layouts.Values.Sum()}, top={top}");
            }
    });

    internal static void GeneralCardsFitAfterHiddenResize() => WithWindow((form, _, _, _) =>
    {
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        var general = Descendants(form).OfType<GeneralSettingsControl>().Single();
        var generalButton = navigation.PageButtons.Single(button => button.Text == "Общие");
        var applicationsButton = navigation.PageButtons.Single(button => button.Text == "Приложения");
        var wideSize = form.Size;
        var appearance = Descendants(general).OfType<CheckBox>().Single(check => check.Text == "Тёмная тема");
        foreach (var dark in new[] { false, true })
            foreach (var size in new[] { form.MinimumSize, wideSize })
            {
                applicationsButton.PerformClick();
                form.Size = size;
                appearance.Checked = dark;
                Application.DoEvents();
                generalButton.PerformClick();
                Application.DoEvents();

                var visibleCards = Descendants(general).OfType<SettingsCard>()
                    .Where(card => card.Visible && card.Parent is not SettingsCard)
                    .ToArray();
                Rectangle BoundsInPage(Control card) =>
                    general.RectangleToClient(card.RectangleToScreen(card.ClientRectangle));
                var cards = visibleCards.Select(BoundsInPage).ToArray();
                Require(cards.Length == 4 &&
                        cards.All(card => card.Width > 0 && card.Left >= 0 && card.Right <= general.ClientSize.Width),
                    $"General cards escaped page bounds after a hidden resize to {size}: page={general.ClientSize}, cards={string.Join(';', cards)}.");
                Require(!general.HorizontalScroll.Visible, "General acquired an unnecessary horizontal scrollbar.");
                var expectedColumns = size == form.MinimumSize ? 1 : 2;
                Require(cards.Select(card => card.Left).Distinct().Count() == expectedColumns,
                    $"Expected {expectedColumns} column(s) after a hidden resize to {size}.");
                if (expectedColumns == 2)
                    Require(cards.GroupBy(card => card.Left).Select(column => column.Min(card => card.Top)).Distinct().Count() == 1,
                        "The wide card columns no longer start at the same height.");
                if (size == form.MinimumSize)
                {
                    Require(general.VerticalScroll.Visible, "Scroll is required to reach the last card at minimum size.");
                    general.AutoScrollPosition = new Point(0, general.VerticalScroll.Maximum);
                    var lastBottom = visibleCards.Max(card => BoundsInPage(card).Bottom);
                    Require(general.AutoScrollPosition.Y < 0 && lastBottom > 0 && lastBottom <= general.ClientSize.Height,
                        "Scrolling did not reach the bottom of the last card.");
                }
                else
                {
                    Require(!general.VerticalScroll.Visible &&
                        cards.All(card => general.ClientRectangle.Contains(card)),
                        "Routine settings still require scrolling at the regular window size.");
                }
            }
    });

    internal static void NavigationDoesNotRebuildGeneralRepeatedly() => WithWindow((form, _, _, _) =>
    {
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        var generalButton = navigation.PageButtons.Single(button => button.Text == "Общие");
        var otherButton = navigation.PageButtons.Single(button => button.Text == "Замены");
        generalButton.PerformClick();
        Application.DoEvents();
        var general = (GeneralSettingsControl)navigation.CurrentPageContent!;
        var count = 0;
        general.Layout += (_, _) => count++;
        for (var iteration = 0; iteration < 3; iteration++)
        {
            otherButton.PerformClick();
            Application.DoEvents();
            count = 0;
            generalButton.PerformClick();
            Application.DoEvents();
            Require(count <= 12, $"Returning to General caused {count} repeated top-level layouts.");
            Require(navigation.CurrentPageContent == general && general.Visible,
                "Layout batching failed to display the selected page.");
        }
    });

    internal static void AboutCardsAlignAndKeepUpdatesReachable() => WithWindow((form, _, _, _) =>
    {
        form.Scale(new SizeF(1.25F, 1.25F));
        form.Size = new Size(1366, 718);
        form.ShowUpdateSettings();
        var page = Descendants(form).OfType<AboutSettingsControl>().Single();
        var version = FindCard("Информация о версии");
        var privacy = FindCard("Конфиденциальность");
        var updates = FindCard("Обновления");
        var dark = Descendants(form).OfType<CheckBox>().Single(item => item.Text == "Тёмная тема");
        foreach (var enabled in new[] { false, true })
        {
            dark.Checked = enabled;
            Application.DoEvents();
            Require(version.Top == privacy.Top && version.Bottom == privacy.Bottom,
                $"About cards have different borders: version={version.Bounds}; privacy={privacy.Bounds}.");
            Require(!page.VerticalScroll.Visible,
                $"The compact About page should fit at 1366x718 and simulated 125%: page={page.ClientSize}; " +
                string.Join("; ", Descendants(page).Where(control => control.Visible && control is Panel or Label)
                    .Select(control => $"{control.GetType().Name}/{control.Text}={control.Bounds}, pref={control.PreferredSize}")));
            CaptureReference(form, $"about-125-{(enabled ? "dark" : "light")}");
        }

        form.Size = form.MinimumSize;
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        navigation.PageButtons.Single(button => button.Text == "Общие").PerformClick();
        const string longStatus = "Тихое обновление недоступно для этой копии. Откройте выпуск.";
        page.ShowUpdateStatus(longStatus, hasRelease: true);
        form.ShowUpdateSettings();
        Application.DoEvents();
        var actions = Descendants(updates).OfType<Button>().Where(button => button.Visible).ToArray();
        Require(page.VerticalScroll.Visible, "At minimum size updates must remain reachable by scrolling.");
        Require(actions.Length == 2, "Both update actions must remain visible after a release is found.");
        var status = Descendants(updates).OfType<Label>().Single(label => label.Text == longStatus);
        foreach (var action in actions.Cast<Control>().Append(status))
        {
            page.ScrollControlIntoView(action);
            var bounds = page.RectangleToClient(action.RectangleToScreen(action.ClientRectangle));
            Require(page.ClientRectangle.Contains(bounds), $"Scrolling must fully reveal '{action.Text}'.");
            Require(action.Parent!.ClientRectangle.Contains(action.Bounds) &&
                updates.ClientRectangle.Contains(updates.RectangleToClient(action.RectangleToScreen(action.ClientRectangle))),
                $"The update card must not clip '{action.Text}' after wrapping.");
        }
        var cardBounds = page.RectangleToClient(updates.RectangleToScreen(updates.ClientRectangle));
        Require(page.ClientSize.Width - cardBounds.Right >= UiSpacing.Small,
            "The card must leave a gap beside the scrollbar.");

        SettingsCard FindCard(string title) => Descendants(page).OfType<Label>()
            .Single(label => label.Text == title).Parent!.Parent as SettingsCard ??
                throw new InvalidOperationException("Missing card: " + title);
    });

    internal static void AboutCopiesTheFullBuild() => WithWindow((form, _, _, _) =>
    {
        string? copied = null;
        using var host = new Form { ClientSize = new Size(900, 600) };
        using var page = new AboutSettingsControl(text => copied = text);
        host.Controls.Add(page);
        host.Show(form);
        Application.DoEvents();
        Require(Descendants(page).OfType<Label>().Any(label => label.Text == $"Сборка: {AppVersionInfo.ShortBuildLabel}"),
            "The card must display the compact build label.");
        var copy = Descendants(page).OfType<Button>().Single(button => button.Text == "Копировать сборку");
        Require(copy.Visible && copy.TabStop, "Copy must be accessible by keyboard.");
        copy.PerformClick();
        Require(copied == AppVersionInfo.BuildLabel && copied != AppVersionInfo.ShortBuildLabel,
            "Copy must include the complete build data, including the suffix.");
    });

    internal static void ReferenceStyleReachesEveryPage() => WithWindow((form, _, _, _) =>
    {
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        var dark = Descendants(form).OfType<CheckBox>().Single(item => item.Text == "Тёмная тема");
        foreach (var enabled in new[] { false, true })
        {
            dark.Checked = enabled;
            var index = 0;
            foreach (var button in navigation.PageButtons)
            {
                button.PerformClick();
                form.PerformLayout();
                Application.DoEvents();
                var page = navigation.CurrentPageContent!;
                Require(page.Font.Size >= 10.9F, $"{button.Text}: page body is smaller than the reference.");
                CheckReferenceFields(page);
                var captureName = page switch
                {
                    SuggestionsSettingsControl => "10",
                    DiagnosticsSettingsControl => "11",
                    _ => $"{++index:00}"
                };
                CaptureReference(form, $"{captureName}-{(enabled ? "dark" : "light")}");
                if (page is AboutSettingsControl)
                {
                    var modes = Descendants(page).OfType<RadioButton>().ToArray();
                    Require(modes.Length == 2 && modes.Any(mode => mode.Text == "Сообщать о новой версии" && mode.Checked && mode.Enabled),
                        "Update settings must default to notifications and offer just two modes.");
                    Require(modes.All(mode => !string.IsNullOrWhiteSpace(mode.AccessibleDescription)),
                        "Each update mode must explain its action without a permanent block of text.");
                    Require(!Descendants(page).OfType<Button>().Any(button => button.Text == "Скачать и установить…"),
                        "Checking and installing must use the same button.");
                    Require(Descendants(page).OfType<Button>().Any(button => button.Text == "Проверить сейчас" && button.Enabled), "Manual update check must be available.");
                    Require(!((UserControl)page).VerticalScroll.Visible, "About page has a stale oversized content area: " +
                        $"page={page.ClientSize}; " + string.Join("; ", Descendants(page).OfType<TableLayoutPanel>()
                            .Select(item => $"{item.GetType().Name}={item.Bounds}, pref={item.GetPreferredSize(new Size(page.ClientSize.Width, 0))}, margin={item.Margin}")));
                    foreach (var card in Descendants(page).OfType<SettingsCard>())
                        foreach (var label in Descendants(card).OfType<Label>())
                        {
                            var bounds = new Rectangle(card.PointToClient(label.PointToScreen(Point.Empty)), label.Size);
                            Require(card.ClientRectangle.Contains(bounds), $"About card clips its text: {label.Text}.");
                        }
                }
            }
        }
    });

    internal static void StatisticsTabsKeepTheirAccent() => WithWindow((_, _, _, directory) =>
    {
        using var usage = new UsageStatisticsStore(directory, startFlushTimer: false);
        foreach (var dark in new[] { false, true })
        {
            UiAppearance.SetDarkTheme(dark);
            using var form = new UsageStatisticsForm(usage);
            form.Show();
            Application.DoEvents();
            var tabs = Descendants(form).OfType<TabControl>().Single();
            foreach (var index in new[] { 0, 1 })
            {
                tabs.SelectedIndex = index;
                Application.DoEvents();
                using var picture = new Bitmap(tabs.Width, tabs.Height);
                using var graphics = Graphics.FromImage(picture);
                var bounds = new Rectangle(0, 0, tabs.ItemSize.Width, tabs.ItemSize.Height);
                using var args = new DrawItemEventArgs(graphics, tabs.Font, bounds, index, DrawItemState.Selected);
                typeof(TabControl).GetMethod("OnDrawItem", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tabs, [args]);
                Require(picture.GetPixel(bounds.Left + 12, bounds.Bottom - 1).ToArgb() == UiColors.DialogAccent.ToArgb(),
                    "Theme application overwrites the selected statistics tab accent.");
            }
            if (dark && !SystemInformation.HighContrast)
            {
                var lastTab = tabs.GetTabRect(tabs.TabCount - 1);
                var sample = new Point(lastTab.Right + 16, lastTab.Top + lastTab.Height / 2);
                Require(tabs.ClientRectangle.Contains(sample), "The test needs space beside the tabs.");
                using var picture = new Bitmap(tabs.Width, tabs.Height);
                tabs.DrawToBitmap(picture, tabs.ClientRectangle);
                Require(picture.GetPixel(sample.X, sample.Y).ToArgb() == UiColors.DialogCanvas.ToArgb(),
                    "The unused statistics tab strip has the wrong background in dark mode.");
            }
        }
    });

    internal static void ReferenceStyleReachesAuxiliaryWindows() => WithDirectory(directory =>
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Application.EnableVisualStyles();
                using var log = new DiagnosticLog(Path.Combine(directory, "logs"));
                var learning = new LearningSignalStore(log, directory);
                using var usage = new UsageStatisticsStore(directory, startFlushTimer: false);
                using var journal = new RecognitionJournal(Path.Combine(directory, "journal"));
                foreach (var dark in new[] { false, true })
                {
                    UiAppearance.SetDarkTheme(dark);
                    using var personal = new PersonalizationForm(learning);
                    using var stats = new UsageStatisticsForm(usage);
#if BETA_DIAGNOSTICS
                    using var records = new RecognitionJournalForm(journal);
                    Form[] dialogs = [personal, stats, records];
#else
                    Form[] dialogs = [personal, stats];
#endif
                    for (var index = 0; index < dialogs.Length; index++)
                    {
                        var dialog = dialogs[index];
                        Require(dialog.Font.Size >= 10.9F, $"{dialog.Text}: body is smaller than the reference.");
                        dialog.Show();
                        Application.DoEvents();
                        CheckReferenceFields(dialog);
                        Require(dialog.FormBorderStyle == FormBorderStyle.FixedDialog && !dialog.MaximizeBox,
                            "Auxiliary windows must remain fixed-size.");
                        var close = dialog.CancelButton as SettingsButton;
                        Require(close is { Visible: true, Text: "Закрыть" } && dialog.AcceptButton is null,
                            $"{dialog.Text}: Escape closes the window, but Enter must not close it by default.");
                        var bounds = dialog.RectangleToClient(close!.RectangleToScreen(close.ClientRectangle));
                        Require(dialog.ClientSize.Height - bounds.Bottom <= UiSpacing.Large + 4,
                            $"{dialog.Text}: Close drifts away from the bottom of the window.");
                        CaptureReference(dialog, $"{index + 7:00}-{(dark ? "dark" : "light")}");
                        dialog.Hide();
                    }
                }
            }
            catch (Exception exception) { failure = exception; }
            finally { UiAppearance.SetDarkTheme(false); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException(failure.Message, failure);
    });

    private static void CheckReferenceFields(Control root)
    {
        foreach (var toggle in Descendants(root).OfType<CheckBox>().Where(item => item.Visible && item.Text.Length > 35))
        {
            var size = TextRenderer.MeasureText(toggle.Text, toggle.Font,
                new Size(Math.Max(1, toggle.Width - 20), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            Require(toggle.Height >= size.Height, $"{root.GetType().Name}: long option is clipped: {toggle.Text}.");
        }
        foreach (var field in Descendants(root).OfType<TextBox>().Where(item => item.Visible))
        {
            Require(field.BorderStyle == BorderStyle.None && field.Parent is SettingsCard,
                $"{root.GetType().Name}: a field still has the old native border.");
            Require(field.Parent!.ClientRectangle.Contains(field.Bounds) && field.Parent.Height >= 32,
                $"{root.GetType().Name}: framed input is clipped.");
        }
        foreach (var button in Descendants(root).OfType<SettingsButton>().Where(item => item.Visible))
        {
            Require(button.Height >= 34, $"{root.GetType().Name}: '{button.Text}' is too small.");
            Require(button.Parent!.ClientRectangle.Contains(button.Bounds),
                $"{root.GetType().Name}: '{button.Text}' is clipped by its row.");
        }
        foreach (var grid in Descendants(root).OfType<DataGridView>().Where(item => item.Visible))
        {
            Require(grid.ColumnHeadersDefaultCellStyle.Font!.Size >= 10.9F,
                $"{root.GetType().Name}: table headings retained their old small font.");
            Require(grid.Height >= grid.ColumnHeadersHeight + 45,
                $"{root.GetType().Name}: the table has no useful space for rows.");
        }
    }

    private static void CaptureReference(Form form, string name)
    {
        var output = Path.Combine(Path.GetTempPath(), "ui-status-inline");
        Directory.CreateDirectory(output);
        using var picture = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size));
        picture.Save(Path.Combine(output, name + ".png"));
    }

    internal static void ReplacementReferenceInMainWindow() => WithWindow((form, _, _, _) =>
    {
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        var dark = Descendants(form).OfType<CheckBox>().Single(item => item.Text == "Тёмная тема");
        foreach (var enabled in new[] { false, true })
        {
            dark.Checked = enabled;
            navigation.PageButtons.Single(item => item.Text == "Замены").PerformClick();
            form.PerformLayout();
            Application.DoEvents();
            var page = (ReplacementsSettingsControl)navigation.CurrentPageContent!;
            var grid = Descendants(page).OfType<DataGridView>().Single();
            var output = Path.Combine(Path.GetTempPath(), "replacements-reference-final");
            Directory.CreateDirectory(output);
            using var picture = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size));
            picture.Save(Path.Combine(output, enabled ? "main-dark.png" : "main-light.png"));
            Require(grid.Height >= 100, $"Replacement list lost its useful area in the actual main window: page={page.Size}, grid={grid.Size}.");
            Require(!page.VerticalScroll.Visible, "Reference page requires unnecessary scrolling at the normal window size: " +
                $"page={page.ClientSize}, body={page.Controls[0].Size}; " + string.Join("; ",
                    Descendants(page).OfType<SettingsCard>().Select(card => $"card={card.Size}, pref={card.PreferredSize}, pad={card.Padding}, margin={card.Margin}")));
        }
    });

    internal static void ThemeRoundTripsWithLegacyDefaults() => WithDirectory(directory =>
    {
        using var log = new DiagnosticLog(Path.Combine(directory, "logs"));
        var settingsPath = Path.Combine(directory, "settings.json");
        File.WriteAllText(settingsPath, "{\"SchemaVersion\":7,\"UseDarkTheme\":true}");
        var store = new UserSettingsStore(log, directory);
        Require(ReadDark(store.Current), "Loading saved dark appearance was ignored.");
        store.Save(store.Current.ToEditable());
        Require(ReadDark(new UserSettingsStore(log, directory).Current), "Saving/editing lost the dark appearance.");
        using var json = JsonDocument.Parse(File.ReadAllText(settingsPath));
        Require(json.RootElement.EnumerateObject().Any(item =>
            item.Name.Equals("UseDarkTheme", StringComparison.OrdinalIgnoreCase) && item.Value.GetBoolean()),
            "Saved settings contain no dark appearance preference.");
        File.WriteAllText(settingsPath, "{\"SchemaVersion\":7}");
        Require(!ReadDark(new UserSettingsStore(log, directory).Current), "Legacy settings no longer default to light appearance.");
    });

    internal static void ThemeRepaintsNativeCaptionImmediately()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Application.EnableVisualStyles();
                using var form = new CaptionPaintForm
                {
                    Text = "Language Switcher — проверка смены темы",
                    Size = new Size(520, 180)
                };
                UiAppearance.Apply(form);
                form.Show();
                Application.DoEvents();
                var handle = form.Handle;
                var bounds = form.Bounds;
                var foreground = GetForegroundWindow();
                foreach (var dark in new[] { true, false, true, false })
                {
                    form.CaptionPaints = 0;
                    UiAppearance.SetDarkTheme(dark);
                    Require(form.CaptionPaints > 0,
                        $"Switching to {(dark ? "dark" : "light")} did not repaint the native caption immediately.");
                    Require(form.Handle == handle && form.Bounds == bounds && GetForegroundWindow() == foreground,
                        "Refreshing the caption recreated, moved or activated the window.");
                    if (Environment.GetEnvironmentVariable("LS_THEME_REVIEW") == "1")
                    {
                        Console.WriteLine($"      Caption review: {(dark ? "dark" : "light")}");
                        var review = System.Diagnostics.Stopwatch.StartNew();
                        while (review.Elapsed < TimeSpan.FromSeconds(12))
                        {
                            Application.DoEvents();
                            Thread.Sleep(25);
                        }
                    }
                }
            }
            catch (Exception exception) { failure = exception; }
            finally { UiAppearance.SetDarkTheme(false); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException(failure.Message, failure);
    }

    private sealed class CaptionPaintForm : Form
    {
        internal int CaptionPaints;
        protected override bool ShowWithoutActivation => true;
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0085) CaptionPaints++; // WM_NCPAINT
            base.WndProc(ref message);
        }
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    internal static void ThemeAppliesAndPersists() => WithWindow((form, store, log, directory) =>
    {
        var dark = Descendants(form).OfType<CheckBox>().SingleOrDefault(item => item.Text == "Тёмная тема");
        Require(dark is not null, "General settings have no dark appearance switch.");
        var lightBackground = form.BackColor;
        dark!.Checked = true;
        Require(form.BackColor.GetBrightness() < .25F, "Dark appearance did not apply immediately.");
        Require(ReadDark(store.Current) && ReadDark(new UserSettingsStore(log, directory).Current),
            "Changing appearance did not persist the dark theme immediately.");
        dark.Checked = false;
        Require(form.BackColor.ToArgb() == lightBackground.ToArgb() && !ReadDark(new UserSettingsStore(log, directory).Current),
            "Switching back to light did not apply and persist.");
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        Require(navigation.SelectedPageButton?.BackColor.ToArgb() == UiColors.Selection.ToArgb() &&
                navigation.SelectedPageButton?.FlatAppearance.MouseOverBackColor.ToArgb() == UiColors.Selection.ToArgb(),
            "Returning to light appearance left stale selection or unreadable navigation hover colors.");
    });

    internal static void ThemeReachesDialogsAndKeepsReadableGrids() => WithWindow((form, _, log, directory) =>
    {
        var dark = Descendants(form).OfType<CheckBox>().SingleOrDefault(item => item.Text == "Тёмная тема");
        Require(dark is not null, "General settings have no dark appearance switch.");
        dark!.Checked = true;
        var learning = new LearningSignalStore(log, directory);
        learning.RecordManualCorrection("руддщ", "hello", LanguageSwitcher.Core.Recognition.DetectedLanguage.Russian,
            LanguageSwitcher.Core.Recognition.DetectedLanguage.English, "testapp", DateTimeOffset.UtcNow);
        using var personal = new PersonalizationForm(learning);
        using var usage = new UsageStatisticsStore(directory, startFlushTimer: false);
        using var stats = new UsageStatisticsForm(usage);
        using var access = new UnverifiedInputDialog("test.exe", Path.Combine(directory, "test.exe"));
        Form[] dialogs = [personal, stats, access];
        foreach (var dialog in dialogs)
        {
            Require(dialog.BackColor.GetBrightness() < .25F && dialog.ForeColor.GetBrightness() > .7F,
                $"Dialog did not inherit dark appearance: {dialog.GetType().Name}");
            foreach (var grid in Descendants(dialog).OfType<DataGridView>())
            {
                Require(grid.BackgroundColor.GetBrightness() < .25F && grid.DefaultCellStyle.ForeColor.GetBrightness() > .7F,
                    "Grid text/background contrast was lost in dark appearance.");
                Require(grid.ColumnHeadersDefaultCellStyle.BackColor.ToArgb() != grid.BackgroundColor.ToArgb(),
                    "Dark grid headers cannot be distinguished from the body.");
            }
        }
        var output = Path.Combine(Path.GetTempPath(), "appearance-review");
        Directory.CreateDirectory(output);
        using (var picture = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size));
            picture.Save(Path.Combine(output, "main-dark.png"));
        }
        personal.Show();
        Application.DoEvents();
        using (var picture = new Bitmap(personal.Width, personal.Height))
        {
            personal.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size));
            picture.Save(Path.Combine(output, "personal-dark.png"));
        }
        dark.Checked = false;
        Require(personal.BackColor.GetBrightness() > .7F, "An open dialog did not follow a switch back to light appearance.");
        using var lightPicture = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(lightPicture, new Rectangle(Point.Empty, lightPicture.Size));
        lightPicture.Save(Path.Combine(output, "main-light.png"));
    });

    internal static void ThemeFollowsDetachedPages() => WithWindow((form, _, _, _) =>
    {
        var dark = Descendants(form).OfType<CheckBox>().Single(item => item.Text == "Тёмная тема");
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        foreach (var enabled in new[] { true, false })
        {
            dark.Checked = enabled;
            for (var page = 0; page < 6; page++)
            {
                navigation.ProcessNavigationKey(Keys.Down);
                Application.DoEvents();
                foreach (var field in Descendants(form).Where(item => item.Visible && item is TextBoxBase or ComboBox))
                    Require(enabled ? field.BackColor.GetBrightness() < .3F : field.BackColor.GetBrightness() > .7F,
                        $"A detached settings page retained the previous appearance: {navigation.SelectedPageTitle}.");
                foreach (var grid in Descendants(form).OfType<DataGridView>().Where(item => item.Visible))
                    Require(enabled ? grid.BackgroundColor.GetBrightness() < .3F : grid.BackgroundColor.GetBrightness() > .7F,
                        "A settings table retained stale appearance.");
                Require(navigation.SelectedPageButton?.BackColor.ToArgb() == UiColors.Selection.ToArgb(),
                    "Navigation lost current selection when changing a page/theme.");
            }
        }
    });

    internal static void ThemeKeepsValidationReadable() => WithWindow((form, _, _, _) =>
    {
        var dark = Descendants(form).OfType<CheckBox>().Single(item => item.Text == "Тёмная тема");
        dark.Checked = true;
        var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
        navigation.ProcessNavigationKey(Keys.Down);
        navigation.ProcessNavigationKey(Keys.Down);
        var input = Descendants(form).OfType<TextBox>().Single(item => item.Visible);
        input.Text = "two words";
        Descendants(form).OfType<Button>().Single(item => item.Visible && item.Text == "Добавить").PerformClick();
        Require(input.BackColor.GetBrightness() < .35F && input.ForeColor.GetBrightness() > .7F,
            "Dark exception validation shows light text on a pale warning background.");
        var marked = input.BackColor.ToArgb();
        dark.Checked = false;
        dark.Checked = true;
        Require(input.BackColor.ToArgb() == marked, "Changing appearance erased validation highlighting.");
        navigation.PageButtons.Single(button => button.Text == "Горячие клавиши").PerformClick();
        var fields = Descendants(form).OfType<TextBox>().Where(item => item.Visible && item.GetType().Name == "HotkeyCaptureTextBox").ToArray();
        foreach (var field in fields)
        {
            field.GetType().GetMethod("OnEnter", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(field, [EventArgs.Empty]);
            field.GetType().GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(field, [new KeyEventArgs(Keys.F8)]);
        }
        Require(fields.Length == 2 && fields.Any(field => field.BackColor.ToArgb() == UiColors.ErrorSurface.ToArgb()) &&
                fields.All(field => field.BackColor.GetBrightness() < .35F && field.ForeColor.GetBrightness() > .7F),
            "Dark hotkey conflict has unreadable validation colors.");
    });

    private static bool ReadDark(object settings)
    {
        var property = settings.GetType().GetProperty("UseDarkTheme");
        Require(property is not null, "Settings do not expose the appearance preference.");
        return (bool)property!.GetValue(settings)!;
    }

    internal static void ClosingWindowIgnoresUiUpdates() => WithWindow((form, _, _, _) =>
    {
        var run = typeof(MainForm).GetMethod("RunOnUiThread", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var updates = 0;
        var disposing = false;
        form.HandleDestroyed += (_, _) =>
        {
            disposing = form.Disposing;
            run.Invoke(form, [(Action)(() => updates++)]);
        };
        form.Dispose();
        Require(disposing, "Main-window fixture did not reach disposal.");
        Require(updates == 0, "Main window ran a UI update during disposal.");
    });

    internal static void WindowWithoutHandleDoesNotRunWorkerUpdates() => WithWindow((form, _, _, _) =>
    {
        var run = typeof(MainForm).GetMethod("RunOnUiThread", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var destroy = typeof(Control).GetMethod("DestroyHandle", BindingFlags.Instance | BindingFlags.NonPublic)!;
        destroy.Invoke(form, null);
        var updates = 0;
        Task.Run(() => run.Invoke(form, [(Action)(() => updates++)])).GetAwaiter().GetResult();
        Require(updates == 0, "A worker updated a window after its handle was destroyed.");
    });

    internal static void UpdateButtonKeepsItsSizeAcrossChecks()
    {
        var requests = 0;
        using var client = UpdateCheckTests.CreateCheckClient(() => requests++);
        WithWindow((form, _, _, _) =>
        {
            form.ShowUpdateSettings();
            Application.DoEvents();
            var check = Descendants(form).OfType<Button>().Single(item => item.Text == "Проверить сейчас");
            var original = check.Size;
            for (var index = 0; index < 6; index++)
            {
                check.PerformClick();
                Require(SpinWait.SpinUntil(() => { Application.DoEvents(); return check.Enabled; }, 3000),
                    "Update check did not finish.");
                Require(check.Size == original, $"Check {index + 1} changed the button from {original} to {check.Size}.");
            }
            Require(requests == 6, "Each click must actually check for an update.");
        }, new UpdateCheckService(client));
    }

    internal static void DetectedApplicationsRefreshOnOpenWithoutAnExtraButton() => WithWindow((_, _, _, _) =>
    {
        using var page = new ApplicationsSettingsControl();
        page.SetApplicationChoices([]);
        var picker = Descendants(page).OfType<ComboBox>().Single(combo => combo.AccessibleName == "Обнаруженные приложения");
        Require(picker.Enabled && picker.Items.Count > 0 && page.CurrentApplicationIdentity is null,
            "The empty list must still open without selecting a real application.");
        var refreshRequests = 0;
        page.ApplicationChoicesRefreshRequested += () =>
        {
            refreshRequests++;
            page.SetApplicationChoices([new ForegroundApplicationIdentity(0, "test1", null)]);
        };
        typeof(ComboBox).GetMethod("OnDropDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(picker, [EventArgs.Empty]);
        Require(refreshRequests == 1 && page.CurrentApplication == "test1" && picker.Items.Count == 1,
            "Opening the empty list must refresh it and show the newly discovered application.");
        page.SetApplicationChoices([new ForegroundApplicationIdentity(1, "test2", null)]);
        Require(picker.Items.Count == 1 && page.CurrentApplication == "test2",
            "Refreshing must not retain previously detected applications.");
        page.LoadApplications([new ApplicationProfile("test2", ApplicationCorrectionMode.ManualOnly)], []);
        page.SetApplicationChoices([new ForegroundApplicationIdentity(1, "test2", @"C:\A\test2.exe")]);
        page.SetApplicationChoices([new ForegroundApplicationIdentity(2, "test2", @"C:\B\test2.exe")]);
        Require(picker.Items.Count == 1 && page.CurrentApplicationIdentity?.ExecutablePath == @"C:\B\test2.exe",
            "A profile by name must not retain an obsolete detected path.");
        Require(!Descendants(page).OfType<Button>().Any(button => button.AccessibleName == "Обновить обнаруженные приложения"),
            "The profile toolbar must not duplicate refreshing the detected applications list.");
    });

    internal static void StartupUpdateChecksEvenForOldManualProfiles()
    {
        var requests = 0;
        using var client = UpdateCheckTests.CreateCheckClient(() => requests++);
        WithWindow((form, store, log, directory) =>
        {
            form.ShowUpdateSettings();
            var release = Descendants(form).OfType<Button>().Single(item => item.Text == "Открыть выпуск");
            var check = Descendants(form).OfType<Button>().Single(item => item.Text == "Проверить сейчас");
            var notifications = 0;
            form.StartupUpdateAvailable += _ => notifications++;

            var startup = form.CheckForStartupUpdateAsync();
            Require(SpinWait.SpinUntil(() => { Application.DoEvents(); return startup.IsCompleted; }, 3000),
                "Default startup check did not finish.");
            startup.GetAwaiter().GetResult();
            form.CheckForStartupUpdateAsync().GetAwaiter().GetResult();
            Require(requests == 1 && release.Visible && notifications == 1 && !File.Exists(store.SettingsPath),
                "Default startup must check once and notify without changing settings.");
            check.PerformClick();
            Require(SpinWait.SpinUntil(() => { Application.DoEvents(); return check.Enabled; }, 3000),
                "Manual check did not finish.");
            Require(requests == 2 && release.Visible && notifications == 1 && !File.Exists(store.SettingsPath),
                "The button must still check on demand without a second startup notification.");

            File.WriteAllText(store.SettingsPath, """
                {"SchemaVersion":7,"CheckForUpdatesOnStartup":false,"AutoInstallUpdates":false,"StartMinimizedToTray":true}
                """);
            var reloaded = new UserSettingsStore(log, directory);
            Require(reloaded.Current.StartMinimizedToTray && !reloaded.Current.AutoInstallUpdates,
                "Load the old manual profile without enabling silent installation.");
            using var tracker = new ForegroundApplicationTracker();
            using var controller = new GlobalInputController(log, reloaded, tracker);
            using var restarted = new MainForm(log, controller, reloaded, new AutoStartService(), tracker,
                updateCheckService: new UpdateCheckService(client));
            restarted.StartupUpdateAvailable += version =>
            {
                Require(version == "9.9.9", "Unexpected release version in notification.");
                notifications++;
            };
            restarted.ShowUpdateSettings();
            var task = restarted.CheckForStartupUpdateAsync();
            Require(SpinWait.SpinUntil(() => { Application.DoEvents(); return task.IsCompleted; }, 3000),
                "Startup check did not finish.");
            task.GetAwaiter().GetResult();
            restarted.CheckForStartupUpdateAsync().GetAwaiter().GetResult();
            var restartedRelease = Descendants(restarted).OfType<Button>().Single(item => item.Text == "Открыть выпуск");
            Require(requests == 3 && notifications == 2 && restartedRelease.Visible,
                "Old manual profiles must check on startup and only notify.");
        }, new UpdateCheckService(client));
    }

    internal static void ClosingCancelsPendingUpdateCheck()
    {
        var started = 0;
        var cancelled = 0;
        using var client = UpdateCheckTests.CreatePendingCheckClient(
            () => Interlocked.Increment(ref started), () => Interlocked.Increment(ref cancelled));
        WithWindow((form, _, _, _) =>
        {
            var notifications = 0;
            form.StartupUpdateAvailable += _ => notifications++;
            var task = form.CheckForStartupUpdateAsync();
            Require(started == 1 && !task.IsCompleted, "The update check should still be waiting for its response.");
            form.Dispose();
            Require(SpinWait.SpinUntil(() => { Application.DoEvents(); return task.IsCompleted; }, 3000),
                "Disposing the form must finish the pending update check.");
            task.GetAwaiter().GetResult();
            Require(cancelled == 1 && notifications == 0, "The pending request was not cancelled cleanly on close.");
        }, new UpdateCheckService(client));
    }

    internal static void StartupAutomaticUpdateUsesOnlySavedConsent()
    {
        using var key = RSA.Create(3072);
        var trusted = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        foreach (var mode in new[] { "notify", "automatic", "button", "restart", "portable", "turned off", "import", "draft", "replacement draft", "declined" })
        {
            var assetRequests = 0;
            using var client = UpdateCheckTests.CreateSilentReleaseClient(key, () => assetRequests++);
            WithWindow((form, store, log, directory) =>
            {
                form.ShowUpdateSettings();
                var auto = Descendants(form).OfType<RadioButton>().Single(item => item.Text == "Устанавливать автоматически");
                var notify = Descendants(form).OfType<RadioButton>().Single(item => item.Text == "Сообщать о новой версии");
                var automatic = mode is not ("notify" or "import" or "declined");
                Require(auto.Enabled && auto.Checked == automatic && notify.Checked == !automatic,
                    "A trusted build must display the mode already loaded from disk.");
                var reopened = new UserSettingsStore(log, directory).Current;
                Require(reopened.AutoInstallUpdates == automatic,
                    "Automatic installation stays opt-in and import must not enable it.");
                if (mode == "turned off")
                {
                    notify.Checked = true;
                    Require(!store.Current.AutoInstallUpdates && !new UserSettingsStore(log, directory).Current.AutoInstallUpdates,
                        "Turning off silent installation must take effect immediately.");
                }
                if (mode == "declined")
                {
                    auto.Checked = true;
                    Require(!store.Current.AutoInstallUpdates && notify.Checked && !auto.Checked,
                        "Declining consent must keep notifications selected.");
                }
                if (mode is "draft" or "replacement draft")
                {
                    var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
                    navigation.PageButtons.Single(button => button.Text == (mode == "draft" ? "Исключения" : "Замены")).PerformClick();
                    var editor = Descendants(navigation.CurrentPageContent!).OfType<TextBox>().First();
                    editor.Text = "черновик";
                }

                var launches = 0;
                var notifications = 0;
                form.StartupUpdateAvailable += _ => notifications++;
                form.VerifiedUpdateReady += installer =>
                {
                    Require(installer.IsAutomatic && form.PrepareForAutomaticUpdate(), "Automatic handoff must not prompt.");
                    Require(VerifiedUpdateInstaller.AutomaticInstallationInProgress(),
                        "Handed off installation must block concurrent normal application startup.");
                    launches++;
                    installer.Dispose();
                    return true;
                };
                var fromButton = mode.StartsWith("button", StringComparison.Ordinal);
                if (fromButton)
                {
                    var check = Descendants(form).OfType<Button>().Single(item => item.Text == "Проверить сейчас");
                    check.PerformClick();
                    Require(SpinWait.SpinUntil(() => { Application.DoEvents(); return launches != 0 || check.Enabled; }, 3000),
                        $"Button update did not finish for {mode}.");
                }
                else
                {
                    var task = form.CheckForStartupUpdateAsync(skipAutomaticUpdate: mode == "restart");
                    Require(SpinWait.SpinUntil(() => { Application.DoEvents(); return task.IsCompleted; }, 3000),
                        $"Startup update did not finish for {mode}.");
                    task.GetAwaiter().GetResult();
                }
                var starts = mode is "automatic" or "button";
                Require(launches == (starts ? 1 : 0) && notifications == (starts || fromButton ? 0 : 1) && assetRequests == (starts ? 2 : 0),
                    $"Incorrect installer download or startup handoff for {mode}.");
                Require(!VerifiedUpdateInstaller.AutomaticInstallationInProgress(), "Cancelled or completed handoff must release the app's guard.");

                if (mode == "notify")
                {
                    auto.Checked = true;
                    Require(auto.Checked && new UserSettingsStore(log, directory).Current.AutoInstallUpdates,
                        "The confirmed automatic mode was not persisted.");
                }
            }, new UpdateCheckService(client, trusted), () => mode == "portable" ? null : @"D:\KL Test\installed",
                prepareSettings: (store, directory) =>
                {
                    var settings = store.Current.ToEditable();
                    Require(!settings.AutoInstallUpdates, "Automatic installation must be off in a fresh profile.");
                    settings.AutoInstallUpdates = mode is not ("notify" or "declined");
                    store.Save(settings);
                    if (mode != "import") return;
                    var file = Path.Combine(directory, "import-auto.json");
                    store.Export(file);
                    store.Import(file);
                }, confirmSettingsAction: (_, _) => mode != "declined");
        }
    }

    internal static void ManualUpdateButtonRequestsConfirmationOnce()
    {
        using var key = RSA.Create(3072);
        var trusted = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        foreach (var (accept, dirty) in new[] { (false, false), (true, false), (true, true) })
        {
            var assetRequests = 0;
            var questions = 0;
            using var client = UpdateCheckTests.CreateSilentReleaseClient(key, () => assetRequests++);
            WithWindow((form, _, _, _) =>
            {
                form.ShowUpdateSettings();
                if (dirty)
                {
                    var navigation = Descendants(form).OfType<SettingsNavigationControl>().Single();
                    navigation.PageButtons.Single(item => item.Text == "Исключения").PerformClick();
                    Descendants(navigation.CurrentPageContent!).OfType<TextBox>().Single().Text = "черновик";
                    form.ShowUpdateSettings();
                }
                var launches = 0;
                form.VerifiedUpdateReady += installer =>
                {
                    Require(!installer.IsAutomatic, "A manual check must not silently install without an opt-in.");
                    launches++;
                    installer.Dispose();
                    return true;
                };
                var check = Descendants(form).OfType<Button>().Single(item => item.Text == "Проверить сейчас");
                check.PerformClick();
                Require(SpinWait.SpinUntil(() => { Application.DoEvents(); return launches != 0 || check.Enabled; }, 3000),
                    "Manual update button did not finish.");
                var installs = accept && !dirty;
                Require(questions == (dirty ? 0 : 1) && assetRequests == (installs ? 2 : 0) && launches == (installs ? 1 : 0),
                    "Offer the release only with clean settings, and only download it after accepting.");
            }, new UpdateCheckService(client, trusted), confirmManualUpdate: version =>
            {
                Require(version == "9.9.9" && assetRequests == 0, "The offer must precede package downloads.");
                questions++;
                return accept;
            });
        }
    }

    private static void WithWindow(Action<MainForm, UserSettingsStore, DiagnosticLog, string> check,
        UpdateCheckService? updateCheckService = null, Func<string?>? getUpdateInstallDirectory = null,
        Func<string, bool>? confirmManualUpdate = null, Action<UserSettingsStore, string>? prepareSettings = null,
        Func<string, string, bool>? confirmSettingsAction = null)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Application.EnableVisualStyles();
                WithDirectory(directory =>
                {
                    using var log = new DiagnosticLog(Path.Combine(directory, "logs"));
                    var store = new UserSettingsStore(log, directory);
                    prepareSettings?.Invoke(store, directory);
                    using var tracker = new ForegroundApplicationTracker();
                    using var controller = new GlobalInputController(log, store, tracker);
                    using var form = new MainForm(log, controller, store, new AutoStartService(), tracker,
                        updateCheckService: updateCheckService, getUpdateInstallDirectory: getUpdateInstallDirectory,
                        confirmManualUpdate: confirmManualUpdate, confirmSettingsAction: confirmSettingsAction);
                    if (Screen.PrimaryScreen is { } primary)
                    {
                        // The layout fixtures start on a known screen instead of following the active monitor.
                        form.StartPosition = FormStartPosition.Manual;
                        form.Location = primary.WorkingArea.Location + new Size(12, 12);
                    }
                    form.Show();
                    Application.DoEvents();
                    try { check(form, store, log, directory); }
                    finally
                    {
                        UiAppearance.SetDarkTheme(false);
                    }
                });
            }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException(failure.Message, failure);
    }

    private static void WithDirectory(Action<string> check)
    {
        var directory = Path.Combine(Path.GetTempPath(), "LanguageSwitcher.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { check(directory); }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static IEnumerable<Control> Descendants(Control control) => control.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(Descendants(child)));

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
