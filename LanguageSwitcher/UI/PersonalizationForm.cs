using System.IO;
using LanguageSwitcher.Input;
using LanguageSwitcher.Personalization;

namespace LanguageSwitcher.UI;

internal sealed class PersonalizationForm : Form
{
    private readonly int _uiThreadId = Environment.CurrentManagedThreadId;
    private readonly LearningSignalStore _store;
    private readonly DataGridView _signals = new();
    private readonly Label _emptyState = new();
    private readonly SearchTextBox _search = new();
    private readonly ComboBox _stateFilter = new();
    private readonly Label _filterSummary = new();
    private readonly SettingsButton _decisionAction = new("Применить", glyph: DialogGlyphs.Accept) { TabIndex = 3 };
    private readonly SettingsButton _dismiss = new("Отклонить", glyph: DialogGlyphs.Cancel) { TabIndex = 4 };
    private readonly SettingsButton _delete = new("Удалить сигнал", glyph: DialogGlyphs.Delete) { TabIndex = 5 };
    private readonly SettingsButton _clear = new("Очистить всё", danger: true, glyph: DialogGlyphs.Delete) { TabIndex = 6 };
    private readonly SettingsButton _close = new("Закрыть") { TabIndex = 7 };
    private readonly Dictionary<string, string> _applicationPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Image> _applicationIcons = new(StringComparer.OrdinalIgnoreCase);
    private LearningDataSnapshot? _projectedSnapshot;
    private SignalRow[] _projectedRows = [];
    private bool _updatingGrid;

    public PersonalizationForm(
        LearningSignalStore store,
        IEnumerable<ForegroundApplicationIdentity>? applications = null,
        bool prioritizeProposals = false)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        foreach (var group in (applications ?? []).GroupBy(app => app.ProcessName, StringComparer.OrdinalIgnoreCase))
        {
            var paths = group.Select(app => app.ExecutablePath)
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(2)
                .ToArray();
            if (paths.Length == 1 && Path.IsPathFullyQualified(paths[0]) &&
                !paths[0].StartsWith(@"\\", StringComparison.Ordinal))
            {
                _applicationPaths.Add(group.Key, paths[0]);
            }
        }

        Text = "KL Corrector — персонализация";
        Icon = AppIconProvider.ForWindow;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(980, 720);
        MinimumSize = new Size(620, 450);
        Font = UiFonts.CreateBody();
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = UiColors.DialogCanvas;
        ForeColor = UiColors.DialogText;
        ShowInTaskbar = false;
        KeyPreview = true;

        BuildInterface(prioritizeProposals);
        _store.Changed += OnStoreChanged;
        LoadSignals();
        UiAppearance.Apply(this);
    }

    protected override void OnFormClosed(FormClosedEventArgs eventArgs)
    {
        _store.Changed -= OnStoreChanged;
        base.OnFormClosed(eventArgs);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _store.Changed -= OnStoreChanged;
            foreach (var icon in _applicationIcons.Values)
            {
                icon.Dispose();
            }
            _applicationIcons.Clear();
        }
        base.Dispose(disposing);
    }

    private void BuildInterface(bool prioritizeProposals)
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(UiSpacing.Normal),
            ColumnCount = 1,
            RowCount = 6,
            Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var header = UiControlFactory.CreateDialogHeader(
            "Персонализация",
            "Выбирайте строки с Ctrl/Shift; Ctrl+A выделяет все найденные строки.",
            DialogGlyphs.Person);
        layout.Controls.Add(header, 0, 0);

        var help = UiControlFactory.CreateDialogNote(
            "Как это работает",
                "• Учитываются подтверждённые отмены автоисправлений и первые ручные исправления, без повторов по кругу.\n" +
            "• Предложение появится после 3 одинаковых действий минимум в 2 сеансах. Для включения нажмите «Применить».",
            DialogGlyphs.Info);
        help.Padding = new Padding(UiSpacing.Information, UiSpacing.Small, UiSpacing.Information, UiSpacing.Small);
        layout.Controls.Add(help, 0, 1);

        layout.Controls.Add(CreateFilterRow(prioritizeProposals), 0, 2);

        ConfigureGrid();
        var gridHost = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            BackColor = UiColors.Outline,
            Padding = new Padding(1)
        };
        gridHost.Controls.Add(_signals);
        _emptyState.AutoSize = true;
        _emptyState.Text = "Сигналов персонализации пока нет.";
        _emptyState.ForeColor = UiColors.DialogMuted;
        _emptyState.BackColor = UiColors.Surface;
        _emptyState.Anchor = AnchorStyles.None;
        gridHost.Controls.Add(_emptyState);
        gridHost.Resize += (_, _) => CenterEmptyState(gridHost);
        layout.Controls.Add(gridHost, 0, 3);

        layout.Controls.Add(CreateStatusStrip(), 0, 4);

        var actions = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var dataActions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            WrapContents = true,
            Margin = Padding.Empty
        };
        _decisionAction.Click += (_, _) => ApplyOrToggleSelected();
        _dismiss.Click += (_, _) => DismissSelected();
        _delete.Click += (_, _) => DeleteSelected();
        _clear.Margin = new Padding(UiSpacing.Small, 0, 0, 0);
        _clear.Click += (_, _) => ClearAll();
        foreach (var button in new[] { _decisionAction, _dismiss, _delete, _clear, _close })
        {
            button.MinimumSize = new Size(0, 36);
        }
        dataActions.Controls.Add(_decisionAction);
        dataActions.Controls.Add(_dismiss);
        dataActions.Controls.Add(_delete);
        dataActions.Controls.Add(_clear);
        actions.Controls.Add(dataActions, 0, 0);

        _close.DialogResult = DialogResult.Cancel;
        _close.Margin = Padding.Empty;
        actions.Controls.Add(_close, 1, 0);
        layout.Controls.Add(actions, 0, 5);

        CancelButton = _close;
        Controls.Add(layout);
    }

    private Control CreateFilterRow(bool prioritizeProposals)
    {
        var filters = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, UiSpacing.Small)
        };
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        filters.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var searchBox = new SettingsCard(fill: true)
        {
            ColumnCount = 2,
            RowCount = 1,
            Height = 36,
            Padding = new Padding(UiSpacing.Small, 3, UiSpacing.Small, 3),
            Margin = new Padding(0, 0, UiSpacing.Information, 0),
            TabIndex = 0
        };
        searchBox.ColumnStyles.Clear();
        searchBox.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchBox.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        searchBox.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        var searchIcon = DialogGlyphs.CreateLabel(DialogGlyphs.Search);
        searchIcon.Anchor = AnchorStyles.Left;
        searchIcon.ForeColor = UiColors.DialogAccent;
        searchIcon.Click += (_, _) => _search.Focus();
        searchBox.Click += (_, _) => _search.Focus();
        searchBox.Controls.Add(searchIcon, 0, 0);

        _search.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _search.BorderStyle = BorderStyle.None;
        _search.PlaceholderText =
            "Поиск по слову или приложению…";
        _search.AccessibleName = "Поиск по персонализации";
        _search.TabIndex = 0;
        _search.Margin = Padding.Empty;
        _search.TextChanged += (_, _) => LoadSignals();
        searchBox.Controls.Add(_search, 1, 0);
        filters.Controls.Add(searchBox, 0, 0);

        var filterLabel = UiControlFactory.CreateFieldLabel("Состояние:", _stateFilter);
        filterLabel.Anchor = AnchorStyles.Left;
        filterLabel.Margin = new Padding(0, 0, UiSpacing.Small, 0);
        filters.Controls.Add(filterLabel, 1, 0);

        _stateFilter.DropDownStyle = ComboBoxStyle.DropDownList;
        _stateFilter.Anchor = AnchorStyles.Left;
        _stateFilter.Width = 160;
        _stateFilter.TabIndex = 1;
        _stateFilter.Margin =
            new Padding(0, 0, UiSpacing.Normal, 0);
        _stateFilter.AccessibleName =
            "Фильтр состояния персонализации";
        _stateFilter.Items.AddRange(
        [
            new StateFilterItem(
                PersonalizationStateFilter.All,
                "Все состояния"),
            new StateFilterItem(
                PersonalizationStateFilter.Proposed,
                "Требуют решения"),
            new StateFilterItem(
                PersonalizationStateFilter.Enabled,
                "Включённые"),
            new StateFilterItem(
                PersonalizationStateFilter.Disabled,
                "Отключённые"),
            new StateFilterItem(
                PersonalizationStateFilter.Dismissed,
                "Отклонённые"),
            new StateFilterItem(
                PersonalizationStateFilter.Observation,
                "Наблюдения")
        ]);
        var initialFilter = prioritizeProposals
            ? PersonalizationStateFilter.Proposed
            : PersonalizationStateFilter.All;
        _stateFilter.SelectedItem = _stateFilter.Items.OfType<StateFilterItem>()
            .Single(item => item.Value == initialFilter);
        _stateFilter.SelectedIndexChanged += (_, _) => LoadSignals();
        filters.Controls.Add(_stateFilter, 2, 0);

        _filterSummary.AutoSize = true;
        _filterSummary.ForeColor = UiColors.DialogMuted;
        _filterSummary.Anchor = AnchorStyles.Right;
        _filterSummary.Margin = Padding.Empty;
        filters.Controls.Add(_filterSummary, 3, 0);

        return filters;
    }

    private static Control CreateStatusStrip()
    {
        var status = new SettingsCard
        {
            BackColor = UiColors.InformationSurface,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, UiSpacing.Small, 0, UiSpacing.Small),
            Padding = new Padding(UiSpacing.Information, UiSpacing.Small, UiSpacing.Information, UiSpacing.Small)
        };
        status.ColumnStyles.Clear();
        status.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        status.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        var icon = DialogGlyphs.CreateLabel(DialogGlyphs.Info);
        icon.ForeColor = UiColors.DialogAccent;
        icon.Anchor = AnchorStyles.Left;
        var message = UiControlFactory.CreateHelpLabel(
            "Отклонённые и отключённые решения не включаются автоматически. Удаление сигнала разрешает обучение заново. " +
            "Явные исключения и замены всегда имеют приоритет.");
        message.ForeColor = UiColors.DialogText;
        message.Margin = Padding.Empty;
        status.Controls.Add(icon, 0, 0);
        status.Controls.Add(message, 1, 0);
        return status;
    }

    private void ConfigureGrid()
    {
        UiControlFactory.ConfigureDialogGrid(_signals);
        _signals.MultiSelect = true;
        _signals.Margin = Padding.Empty;
        _signals.TabIndex = 2;
        _signals.SelectionChanged += (_, _) =>
        {
            if (!_updatingGrid)
            {
                UpdateActions();
            }
        };
        _signals.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Delete && _delete.Enabled)
            {
                DeleteSelected();
                eventArgs.Handled = true;
            }
        };

        _signals.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Ввод",
            FillWeight = 24F,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
        });
        _signals.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Результат",
            FillWeight = 24F,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
        });
        _signals.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Application",
            HeaderText = "Приложение",
            FillWeight = 23F,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
        });
        _signals.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Основание",
            FillWeight = 17F,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
        });
        _signals.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Сеансы",
            FillWeight = 12F,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
        });
        _signals.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "State",
            HeaderText = "Состояние",
            FillWeight = 25F,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
        });
        UpdateGridIconPadding();
        _signals.DpiChangedAfterParent += (_, _) => UpdateGridIconPadding();
        _signals.CellPainting += PaintGridIcon;
        _signals.SortCompare += (_, args) =>
        {
            if (args.Column.Index == 3)
            {
                var left = (SignalRow)_signals.Rows[args.RowIndex1].Tag!;
                var right = (SignalRow)_signals.Rows[args.RowIndex2].Tag!;
                args.SortResult = left.EvidenceCount.CompareTo(right.EvidenceCount);
                args.Handled = true;
            }
        };
    }

    private void UpdateGridIconPadding()
    {
        var padding = 4 * _signals.DeviceDpi / 96;
        var iconSpace = 18 * _signals.DeviceDpi / 96;
        var cellPadding = new Padding(padding + iconSpace, padding, padding, padding);
        foreach (DataGridViewColumn column in _signals.Columns)
        {
            if (column.Name is "Application" or "State")
            {
                column.DefaultCellStyle.Padding = cellPadding;
                if (column.Name == "State")
                {
                    column.MinimumWidth = cellPadding.Horizontal + TextRenderer.MeasureText(
                        FormatDecisionState(LearnedDecisionState.Proposed), _signals.Font).Width;
                }
            }
        }
    }

    private void PaintGridIcon(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 ||
            _signals.Columns[e.ColumnIndex].Name is not ("Application" or "State") ||
            _signals.Rows[e.RowIndex].Tag is not SignalRow row || e.Graphics is not { } graphics ||
            e.CellStyle is not { } style)
        {
            return;
        }

        e.Paint(e.ClipBounds, e.PaintParts);
        var size = 14 * _signals.DeviceDpi / 96;
        var bounds = new Rectangle(e.CellBounds.Left + 4 * _signals.DeviceDpi / 96,
            e.CellBounds.Top + (e.CellBounds.Height - size) / 2, size, size);
        var color = (e.State & DataGridViewElementStates.Selected) != 0
            ? style.SelectionForeColor
            : SystemInformation.HighContrast ? style.ForeColor : UiColors.DialogAccent;
        var saved = graphics.Save();
        graphics.IntersectClip(Rectangle.Intersect(e.CellBounds, e.ClipBounds));
        if (_signals.Columns[e.ColumnIndex].Name == "Application")
        {
            if (!SystemInformation.HighContrast && _applicationPaths.TryGetValue(row.ApplicationText, out var path))
            {
                if (!_applicationIcons.TryGetValue(path, out var icon))
                {
                    icon = ApplicationPresentation.CreateApplicationIcon(path);
                    _applicationIcons.Add(path, icon);
                }
                graphics.DrawImage(icon, bounds);
            }
            else
            {
                DialogGlyphs.Draw(graphics, DialogGlyphs.Application, bounds, color);
            }
        }
        else
        {
            var glyph = row.DecisionState switch
            {
                LearnedDecisionState.Proposed => DialogGlyphs.Warning,
                LearnedDecisionState.Enabled => DialogGlyphs.Accept,
                LearnedDecisionState.Disabled => DialogGlyphs.Disabled,
                LearnedDecisionState.Dismissed => DialogGlyphs.Cancel,
                _ => DialogGlyphs.Observe
            };
            DialogGlyphs.Draw(graphics, glyph, bounds, color);
        }
        graphics.Restore(saved);
        e.Handled = true;
    }

    private void LoadSignals()
    {
        var selected = SelectedRows;
        var current = _signals.CurrentRow?.Tag as SignalRow;
        var top = _signals.FirstDisplayedScrollingRowIndex >= 0
            ? _signals.Rows[_signals.FirstDisplayedScrollingRowIndex].Tag as SignalRow : null;
        var sortColumn = _signals.SortedColumn;
        var sortDirection = _signals.SortOrder == SortOrder.Descending
            ? System.ComponentModel.ListSortDirection.Descending
            : System.ComponentModel.ListSortDirection.Ascending;
        var snapshot = _store.Current;
        if (!ReferenceEquals(snapshot, _projectedSnapshot))
        {
            _projectedRows = ProjectSignals(snapshot);
            _projectedSnapshot = snapshot;
        }

        var stateFilter = (_stateFilter.SelectedItem as StateFilterItem)?.Value ??
            PersonalizationStateFilter.All;
        var query = _search.Text.Trim();
        var rows = new List<DataGridViewRow>();
        foreach (var signal in _projectedRows)
        {
            if (!MatchesCurrentFilter(signal, stateFilter, query))
            {
                continue;
            }

            var row = new DataGridViewRow { Tag = signal };
            row.CreateCells(_signals, signal.InputText, signal.ResultText, signal.ApplicationText,
                signal.EvidenceText, signal.SessionCount, FormatDecisionState(signal.DecisionState));
            rows.Add(row);
        }

        _updatingGrid = true;
        try
        {
            _signals.Rows.Clear();
            if (rows.Count > 0)
            {
                _signals.Rows.AddRange(rows.ToArray());
            }

            if (sortColumn is not null)
                _signals.Sort(sortColumn, sortDirection);
            var currentRow = rows.FirstOrDefault(row => current is not null && SameRow(current, (SignalRow)row.Tag!));
            if (currentRow is not null) _signals.CurrentCell = currentRow.Cells[0];
            _signals.ClearSelection();
            foreach (var row in rows)
            {
                row.Selected = selected.Any(value => SameRow(value, (SignalRow)row.Tag!));
            }
            var topRow = rows.FirstOrDefault(row => top is not null && SameRow(top, (SignalRow)row.Tag!));
            if (topRow is not null) _signals.FirstDisplayedScrollingRowIndex = topRow.Index;
        }
        finally
        {
            _updatingGrid = false;
        }

        _filterSummary.Text = $"Показано {rows.Count} из {_projectedRows.Length}";
        _emptyState.Text = _projectedRows.Length == 0
            ? "Сигналов персонализации пока нет."
            : "По заданному фильтру ничего не найдено.";
        _emptyState.Visible = rows.Count == 0;
        CenterEmptyState((Control)_emptyState.Parent!);
        UpdateActions();
    }

    private static SignalRow[] ProjectSignals(LearningDataSnapshot snapshot) =>
        snapshot.UndoSignals
            .Select(signal => new SignalRow(
                UndoSignal: signal,
                ManualSignal: null,
                SuppressionDecision:
                    snapshot.LearnedDecisions.FirstOrDefault(
                        candidate => SameSignal(signal, candidate)),
                ReplacementDecision: null))
            .Concat(snapshot.ManualCorrectionSignals.Select(signal =>
                new SignalRow(
                    UndoSignal: null,
                    ManualSignal: signal,
                    SuppressionDecision: null,
                    ReplacementDecision:
                        snapshot.LearnedReplacementDecisions.FirstOrDefault(
                            candidate => SameSignal(signal, candidate)))))
            .OrderByDescending(row => row.LastObservedAt)
            .ToArray();

    private static bool MatchesCurrentFilter(
        SignalRow row, PersonalizationStateFilter stateFilter, string query)
    {
        if (!MatchesState(row.DecisionState, stateFilter))
        {
            return false;
        }

        return query.Length == 0 ||
               row.InputText.Contains(
                   query,
                   StringComparison.CurrentCultureIgnoreCase) ||
               row.ResultText.Contains(
                   query,
                   StringComparison.CurrentCultureIgnoreCase) ||
               row.ApplicationText.Contains(
                   query,
                   StringComparison.CurrentCultureIgnoreCase);
    }

    private static bool MatchesState(
        LearnedDecisionState? state,
        PersonalizationStateFilter filter) =>
        filter switch
        {
            PersonalizationStateFilter.All => true,
            PersonalizationStateFilter.Proposed =>
                state == LearnedDecisionState.Proposed,
            PersonalizationStateFilter.Enabled =>
                state == LearnedDecisionState.Enabled,
            PersonalizationStateFilter.Disabled =>
                state == LearnedDecisionState.Disabled,
            PersonalizationStateFilter.Dismissed =>
                state == LearnedDecisionState.Dismissed,
            PersonalizationStateFilter.Observation =>
                state is null,
            _ => true
        };

    private SignalRow[] SelectedRows => _signals.SelectedRows.Cast<DataGridViewRow>()
        .Select(row => row.Tag).OfType<SignalRow>().ToArray();

    private void DeleteSelected()
    {
        var rows = SelectedRows;
        _store.EditBatch(() =>
        {
            foreach (var row in rows)
            {
                if (row.UndoSignal is not null) _store.RemoveUndoSignal(row.UndoSignal);
                else if (row.ManualSignal is not null) _store.RemoveManualCorrectionSignal(row.ManualSignal);
            }
        });
        ShowPersistenceErrorIfNeeded();
    }

    private void ApplyOrToggleSelected()
    {
        var rows = SelectedRows.Where(row => row.DecisionState is not null).ToArray();
        var enable = rows.Any(row => row.DecisionState != LearnedDecisionState.Enabled);
        _store.EditBatch(() =>
        {
            foreach (var row in rows)
            {
                if (row.SuppressionDecision is { } suppression)
                    _store.SetDecisionEnabled(suppression, enable);
                else if (row.ReplacementDecision is { } replacement)
                    _store.SetDecisionEnabled(replacement, enable);
            }
        });
        ShowPersistenceErrorIfNeeded();
    }

    private void DismissSelected()
    {
        var rows = SelectedRows.Where(row => row.DecisionState == LearnedDecisionState.Proposed).ToArray();
        _store.EditBatch(() =>
        {
            foreach (var row in rows)
            {
                if (row.SuppressionDecision is not null) _store.DismissSuggestion(row.SuppressionDecision);
                else if (row.ReplacementDecision is not null) _store.DismissSuggestion(row.ReplacementDecision);
            }
        });
        ShowPersistenceErrorIfNeeded();
    }

    private void ClearAll()
    {
        if (_store.Current.UndoSignals.Count == 0 &&
            _store.Current.ManualCorrectionSignals.Count == 0)
        {
            return;
        }

        if (MessageBox.Show(
                this,
                "Удалить все сохранённые сигналы персонализации?",
                "Очистить персонализацию",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes)
        {
            _store.Clear();
            ShowPersistenceErrorIfNeeded();
        }
    }

    private void ShowPersistenceErrorIfNeeded()
    {
        if (_store.LastError is null)
        {
            return;
        }

        MessageBox.Show(
            this,
            "Изменение применено только в текущем сеансе, но не сохранено " +
            "на диск.\n\n" +
            _store.LastError,
            "Не удалось сохранить персонализацию",
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning);
    }

    private void UpdateActions()
    {
        var rows = SelectedRows;
        var states = rows.Select(row => row.DecisionState).OfType<LearnedDecisionState>().ToArray();
        LearnedDecisionState? state = states.Length == 0 ? null
            : states.All(value => value == LearnedDecisionState.Enabled) ? LearnedDecisionState.Enabled
            : states.All(value => value == LearnedDecisionState.Disabled) ? LearnedDecisionState.Disabled
            : LearnedDecisionState.Proposed;
        _decisionAction.Enabled = state is not null;
        _decisionAction.SetPrimary(state is not null and not LearnedDecisionState.Enabled);
        _decisionAction.Text = state switch
        {
            LearnedDecisionState.Enabled => "Отключить",
            LearnedDecisionState.Disabled => "Включить",
            _ => "Применить"
        };
        _dismiss.Enabled = states.Contains(LearnedDecisionState.Proposed);
        _delete.Enabled = rows.Length > 0;
        _delete.Text = rows.Length > 1 ? $"Удалить ({rows.Length})" : "Удалить сигнал";
        _filterSummary.Text = $"Показано {_signals.Rows.Count} из {_projectedRows.Length}" +
            (rows.Length > 1 ? $" · Выбрано {rows.Length}" : string.Empty);
        _clear.Enabled =
            _store.Current.UndoSignals.Count > 0 ||
            _store.Current.ManualCorrectionSignals.Count > 0;
    }

    private void OnStoreChanged(LearningDataSnapshot snapshot)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired)
        {
            if (IsHandleCreated)
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (!IsDisposed && !Disposing && IsHandleCreated)
                        {
                            LoadSignals();
                        }
                    }));
                }
                catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated)
                {
                    // The handle may be destroyed between the check and BeginInvoke.
                }
            }

            return;
        }

        if (Environment.CurrentManagedThreadId == _uiThreadId && !IsDisposed && !Disposing)
        {
            LoadSignals();
        }
    }

    protected override bool ProcessCmdKey(
        ref Message message,
        Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F))
        {
            _search.Focus();
            _search.SelectAll();
            return true;
        }
        if (keyData == (Keys.Control | Keys.A) && _signals.ContainsFocus)
        {
            _signals.SelectAll();
            return true;
        }

        return base.ProcessCmdKey(ref message, keyData);
    }

    private static bool SameSignal(
        LearningUndoSignal left,
        LearningUndoSignal right) =>
        string.Equals(left.Token, right.Token, StringComparison.Ordinal) &&
        left.SourceLanguage == right.SourceLanguage &&
        left.TargetLanguage == right.TargetLanguage &&
        string.Equals(
            left.Application,
            right.Application,
            StringComparison.Ordinal);

    private static bool SameSignal(
        LearningUndoSignal signal,
        LearnedSuppressionDecision decision) =>
        string.Equals(
            signal.Token,
            decision.Token,
            StringComparison.Ordinal) &&
        signal.SourceLanguage == decision.SourceLanguage &&
        signal.TargetLanguage == decision.TargetLanguage &&
        string.Equals(
            signal.Application,
            decision.Application,
            StringComparison.Ordinal);

    private static bool SameSignal(
        LearningManualCorrectionSignal left,
        LearningManualCorrectionSignal right) =>
        string.Equals(
            left.InputToken,
            right.InputToken,
            StringComparison.Ordinal) &&
        string.Equals(
            left.ReplacementToken,
            right.ReplacementToken,
            StringComparison.Ordinal) &&
        left.SourceLanguage == right.SourceLanguage &&
        left.TargetLanguage == right.TargetLanguage &&
        string.Equals(
            left.Application,
            right.Application,
            StringComparison.Ordinal);

    private static bool SameSignal(
        LearningManualCorrectionSignal signal,
        LearnedReplacementDecision decision) =>
        string.Equals(
            signal.InputToken,
            decision.InputToken,
            StringComparison.Ordinal) &&
        string.Equals(
            signal.ReplacementToken,
            decision.ReplacementToken,
            StringComparison.Ordinal) &&
        signal.SourceLanguage == decision.SourceLanguage &&
        signal.TargetLanguage == decision.TargetLanguage &&
        string.Equals(
            signal.Application,
            decision.Application,
            StringComparison.Ordinal);

    private static bool SameRow(SignalRow left, SignalRow right) =>
        left.UndoSignal is not null &&
        right.UndoSignal is not null
            ? SameSignal(left.UndoSignal, right.UndoSignal)
            : left.ManualSignal is not null &&
              right.ManualSignal is not null &&
              SameSignal(left.ManualSignal, right.ManualSignal);

    private static string FormatDecisionState(
        LearnedDecisionState? state) =>
        state switch
        {
            LearnedDecisionState.Proposed => "Требует решения",
            LearnedDecisionState.Enabled => "Включено",
            LearnedDecisionState.Disabled => "Отключено",
            LearnedDecisionState.Dismissed => "Отклонено",
            _ => "Наблюдение"
        };

    private void CenterEmptyState(Control host)
    {
        var headerHeight = _signals.ColumnHeadersHeight;
        _emptyState.Location = new Point(
            Math.Max(0, (host.ClientSize.Width - _emptyState.Width) / 2),
            headerHeight + Math.Max(0, (host.ClientSize.Height - headerHeight - _emptyState.Height) / 2));
        _emptyState.BringToFront();
    }

    private sealed record SignalRow(
        LearningUndoSignal? UndoSignal,
        LearningManualCorrectionSignal? ManualSignal,
        LearnedSuppressionDecision? SuppressionDecision,
        LearnedReplacementDecision? ReplacementDecision)
    {
        public DateTimeOffset LastObservedAt =>
            UndoSignal?.LastObservedAt ??
            ManualSignal!.LastObservedAt;

        public LearnedDecisionState? DecisionState =>
            SuppressionDecision?.State ??
            ReplacementDecision?.State;

        public string InputText =>
            UndoSignal?.Token ??
            ManualSignal!.InputToken;

        public string ResultText =>
            UndoSignal is not null
                ? "Не исправлять"
                : ManualSignal!.ReplacementToken;

        public string ApplicationText =>
            UndoSignal?.Application ??
            ManualSignal?.Application ??
            "Не определено";

        public string EvidenceText =>
            UndoSignal is not null
                ? $"{UndoSignal.UndoCount} отмен"
                : $"{ManualSignal!.CorrectionCount} ручных";

        public int EvidenceCount => UndoSignal?.UndoCount ?? ManualSignal!.CorrectionCount;

        public int SessionCount =>
            UndoSignal?.SessionCount ??
            ManualSignal!.SessionCount;
    }

    private enum PersonalizationStateFilter
    {
        All,
        Proposed,
        Enabled,
        Disabled,
        Dismissed,
        Observation
    }

    private sealed record StateFilterItem(
        PersonalizationStateFilter Value,
        string Text)
    {
        public override string ToString() => Text;
    }
}
