using System.ComponentModel;
using System.Reflection;
using LanguageSwitcher.Core.Recognition;
using LanguageSwitcher.Diagnostics;
using LanguageSwitcher.Personalization;
using LanguageSwitcher.UI;

namespace LanguageSwitcher.Tests;

internal static class PersonalizationInteractionTests
{
    internal static void KeepsSortAndSelectionOnRefresh() => WithForm((form, store) =>
    {
        var grid = Descendants(form).OfType<DataGridView>().Single();
        Require(grid.MultiSelect, "Personalization does not allow selecting multiple rows.");
        grid.Sort(grid.Columns[0], ListSortDirection.Descending);
        grid.ClearSelection();
        grid.CurrentCell = grid.Rows[0].Cells[0];
        grid.Rows[0].Selected = true;
        grid.Rows[2].Selected = true;
        var selected = SelectedInputs(grid);
        store.RecordManualCorrection("пщщв", "good", DetectedLanguage.Russian,
            DetectedLanguage.English, "notepad", DateTimeOffset.UtcNow.AddHours(1));
        Require(grid.SortedColumn == grid.Columns[0] && grid.SortOrder == SortOrder.Descending,
            "Refreshing store reset the selected sort column/direction.");
        Require(SelectedInputs(grid).SequenceEqual(selected), "Refreshing store lost the multiple-row selection.");
        var search = Descendants(form).OfType<TextBox>().Single();
        search.Text = "notepad";
        Require(grid.SortOrder == SortOrder.Descending && SelectedInputs(grid).SequenceEqual(selected),
            "Filtering reset sorting or the visible selected rows.");
        var ordered = grid.Rows.Cast<DataGridViewRow>().Select(row => (string)row.Cells[0].Value!).ToArray();
        Require(ordered.SequenceEqual(ordered.OrderByDescending(value => value, StringComparer.CurrentCulture)),
            "Displayed rows do not follow their sort indicator.");
    });

    internal static void DeletesOnlySelectedRowsInOneUpdate() => WithForm((form, store) =>
    {
        var grid = Descendants(form).OfType<DataGridView>().Single();
        Require(grid.MultiSelect, "Multiple-row deletion is unavailable.");
        grid.Sort(grid.Columns[0], ListSortDirection.Ascending);
        grid.CurrentCell = grid.Rows[0].Cells[0];
        grid.ClearSelection();
        grid.Rows[0].Selected = true;
        grid.Rows[2].Selected = true;
        var removed = SelectedInputs(grid);
        var updates = 0;
        store.Changed += _ => updates++;
        var button = Descendants(form).OfType<Button>().Single(item => item.Text.StartsWith("Удалить", StringComparison.Ordinal));
        Require(button.Enabled, "Delete button is disabled for several selected rows.");
        button.PerformClick();
        Require(store.Current.ManualCorrectionSignals.Count == 2 &&
                store.Current.ManualCorrectionSignals.All(item => !removed.Contains(item.InputToken)),
            "Bulk delete did not remove exactly the selected rows.");
        Require(updates == 1, "Bulk deletion published one update per row instead of one update per command.");
        Require(grid.SortOrder == SortOrder.Ascending, "Delete reset sorting.");
    });

    internal static void AppliesSelectedProposalsWithoutTogglingEnabledRows() => WithForm((form, store) =>
    {
        var grid = Descendants(form).OfType<DataGridView>().Single();
        Require(grid.MultiSelect, "Multiple-row actions are unavailable.");
        grid.CurrentCell = grid.Rows[0].Cells[0];
        grid.ClearSelection();
        grid.Rows[0].Selected = true;
        grid.Rows[1].Selected = true;
        var selected = SelectedInputs(grid);
        var updates = 0;
        store.Changed += _ => updates++;
        var apply = Descendants(form).OfType<Button>().Single(item => item.Text == "Применить");
        apply.PerformClick();
        Require(store.Current.LearnedReplacementDecisions.Count(item => item.State == LearnedDecisionState.Enabled) == 2 &&
                store.Current.LearnedReplacementDecisions.Where(item => selected.Contains(item.InputToken))
                    .All(item => item.State == LearnedDecisionState.Enabled),
            "Bulk apply did not enable exactly the selected proposals.");
        Require(updates == 1 && SelectedInputs(grid).SequenceEqual(selected),
            "Bulk apply refreshed repeatedly or lost selection.");
        var disable = Descendants(form).OfType<Button>().Single(item => item.Text == "Отключить");
        disable.PerformClick();
        Require(store.Current.LearnedReplacementDecisions.Count(item => item.State == LearnedDecisionState.Disabled) == 2,
            "Bulk disable did not affect all selected enabled decisions.");
    });

    internal static void SortsCountsAndSelectsOnlyVisibleRows() => WithForm((form, store) =>
    {
        var grid = Descendants(form).OfType<DataGridView>().Single();
        var signal = store.Current.ManualCorrectionSignals[0];
        for (var index = 0; index < 9; index++)
            store.RecordManualCorrection(signal.InputToken, signal.ReplacementToken, signal.SourceLanguage,
                signal.TargetLanguage, signal.Application, DateTimeOffset.UtcNow.AddMinutes(10 + index));
        grid.Sort(grid.Columns[3], ListSortDirection.Descending);
        Require((string)grid.Rows[0].Cells[0].Value! == signal.InputToken, "Evidence counts are sorted as text instead of numbers.");
        var search = Descendants(form).OfType<TextBox>().Single();
        search.Text = "no-matching-signal";
        Require(grid.Rows.Count == 0, "Empty filter fixture did not hide every signal.");
        search.Clear();
        Require(grid.SortOrder == SortOrder.Descending && (string)grid.Rows[0].Cells[0].Value! == signal.InputToken,
            "Empty filtering reset numeric sorting.");
        search.Text = signal.InputToken;
        grid.Focus();
        var command = typeof(PersonalizationForm).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object[] args = [Message.Create(form.Handle, 0, 0, 0), Keys.Control | Keys.A];
        command.Invoke(form, args);
        Require(grid.SelectedRows.Count == 1 && store.Current.ManualCorrectionSignals.Count == 4,
            "Select-all included hidden rows or edited source data.");
        search.Clear();
        grid.ClearSelection();
        search.Focus();
        command.Invoke(form, args);
        Require(grid.SelectedRows.Count == 0, "Select-all in the search box unexpectedly selected table rows.");
    });

    private static string[] SelectedInputs(DataGridView grid) => grid.SelectedRows.Cast<DataGridViewRow>()
        .Select(row => (string)row.Cells[0].Value!).Order(StringComparer.Ordinal).ToArray();

    internal static void IgnoresStoreUpdatesDuringDisposal() => WithForm((form, store) =>
    {
        var projected = typeof(PersonalizationForm).GetField("_projectedSnapshot",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var before = projected.GetValue(form);
        var observedDisposal = false;
        var refreshedDuringDisposal = false;
        form.HandleDestroyed += (_, _) =>
        {
            observedDisposal = form.Disposing && !form.IsDisposed;
            store.RecordManualCorrection("пщщв", "good", DetectedLanguage.Russian,
                DetectedLanguage.English, "notepad", DateTimeOffset.UtcNow.AddHours(1));
            refreshedDuringDisposal = !ReferenceEquals(projected.GetValue(form), before);
        };
        form.Dispose();
        Require(observedDisposal, "form handle teardown was not observed");
        Require(!refreshedDuringDisposal,
            "store refreshed the personalization projection during form disposal");
    }, showWindow: false);

    internal static void IgnoresQueuedRefreshAfterClose() => WithForm((form, store) =>
    {
        var projected = typeof(PersonalizationForm).GetField("_projectedSnapshot",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var before = projected.GetValue(form);
        Exception? uiFailure = null;
        ThreadExceptionEventHandler handler = (_, args) => uiFailure = args.Exception;
        Application.ThreadException += handler;
        try
        {
            form.BeginInvoke((Action)form.Dispose);
            Task.Run(() => store.RecordManualCorrection("пщщв", "good", DetectedLanguage.Russian,
                DetectedLanguage.English, "notepad", DateTimeOffset.UtcNow.AddHours(1)))
                .GetAwaiter().GetResult();
            Application.DoEvents();
            Require(form.IsDisposed, "queued close was not processed");
            Require(uiFailure is null && ReferenceEquals(projected.GetValue(form), before),
                "queued store refresh accessed the closed form: " + uiFailure?.Message);
        }
        finally { Application.ThreadException -= handler; }
    }, showWindow: false);

    private static void WithForm(Action<PersonalizationForm, LearningSignalStore> check,
        bool showWindow = true)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "LanguageSwitcher.Tests", Guid.NewGuid().ToString("N"));
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                using var log = new DiagnosticLog(Path.Combine(directory, "logs"));
                var first = new LearningSignalStore(log, directory);
                var samples = new[] { ("руддщ", "hello"), ("цщкдв", "world"), ("рудз", "help"), ("еуые", "test") };
                var now = DateTimeOffset.UtcNow;
                foreach (var (input, result) in samples)
                {
                    first.RecordManualCorrection(input, result, DetectedLanguage.Russian, DetectedLanguage.English, "notepad", now);
                    first.RecordManualCorrection(input, result, DetectedLanguage.Russian, DetectedLanguage.English, "notepad", now.AddMinutes(1));
                }
                var store = new LearningSignalStore(log, directory);
                foreach (var (input, result) in samples)
                    store.RecordManualCorrection(input, result, DetectedLanguage.Russian, DetectedLanguage.English, "notepad", now.AddMinutes(2));
                using var form = new PersonalizationForm(store);
                if (showWindow) form.Show();
                else _ = form.Handle;
                Application.DoEvents();
                check(form, store);
            }
            catch (Exception exception) { failure = exception; }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException("Personalization interaction check failed: " + failure.Message, failure);
    }

    private static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(Descendants(child)));

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
