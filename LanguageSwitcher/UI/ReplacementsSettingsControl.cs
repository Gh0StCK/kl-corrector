using LanguageSwitcher.Core.Rules;

namespace LanguageSwitcher.UI;

internal sealed class ReplacementsSettingsControl : UserControl
{
    private readonly TextBox _sourceInput = new();
    private readonly TextBox _replacementInput = new();
    private readonly SettingsButton _addButton = new("Добавить замену", primary: true, glyph: DialogGlyphs.Add);
    private readonly Label _validationMessage = new();
    private readonly DataGridView _grid = new();
    private readonly SettingsButton _editButton = new("Обновить строку", glyph: DialogGlyphs.Correction);
    private readonly Button _deleteButton =
        new SettingsButton("Удалить", glyph: DialogGlyphs.Delete);
    private bool _loading;

    public ReplacementsSettingsControl()
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        UiControlFactory.SetOwnedFont(this, new Font("Segoe UI", 11F));

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        layout.Controls.Add(UiControlFactory.CreateHelpLabel(
            "Точные пользовательские замены имеют приоритет над автоматическим распознаванием."));
        var editor = CreateEditor();
        layout.Controls.Add(editor);

        _validationMessage.AutoSize = true;
        _validationMessage.ForeColor = UiColors.Error;
        _validationMessage.Margin =
            new Padding(0, 4, 0, UiSpacing.Small);
        _validationMessage.Visible = false;
        editor.Controls.Add(_validationMessage);

        ConfigureGrid();
        var list = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty
        };
        list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        list.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        list.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        list.Controls.Add(_grid);
        var note = UiControlFactory.CreateHelpLabel(
            "Точное совпадение заменяется указанным текстом. Изменения применяются после «Сохранить».");
        UiControlFactory.SetOwnedFont(note, new Font(Font.FontFamily, 10F));
        var noteRow = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Top,
            ColumnCount = 2,
            Margin = Padding.Empty
        };
        noteRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        noteRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        noteRow.Controls.Add(DialogGlyphs.CreateLabel(DialogGlyphs.Info, 12F));
        noteRow.Controls.Add(note);
        var noteCard = SettingsCard.Wrap(noteRow);
        note.Margin = Padding.Empty;
        noteCard.Padding = new Padding(UiSpacing.Small);
        noteCard.BackColor = UiColors.InformationSurface;
        note.BackColor = Color.Transparent;
        note.ForeColor = UiColors.DialogMuted;
        noteCard.Margin = new Padding(0, UiSpacing.Small, 0, 0);
        list.Controls.Add(noteCard);
        var listCard = SettingsCard.Wrap(list, "Список замен", fill: true,
            glyph: DialogGlyphs.List, spacious: true);
        listCard.Margin = Padding.Empty;
        layout.Controls.Add(listCard);

        UiControlFactory.FillScrollablePage(this, layout, minimumHeight: 400,
            minimumContentHeight: () => editor.GetPreferredSize(new Size(layout.ClientSize.Width, 0)).Height +
                editor.Margin.Vertical + layout.Controls[0].GetPreferredSize(new Size(layout.ClientSize.Width, 0)).Height +
                layout.Controls[0].Margin.Vertical + listCard.Padding.Vertical + listCard.Margin.Vertical +
                listCard.Controls[0].GetPreferredSize(Size.Empty).Height + listCard.Controls[0].Margin.Vertical +
                noteCard.GetPreferredSize(new Size(Math.Max(1, layout.ClientSize.Width - listCard.Padding.Horizontal), 0)).Height +
                noteCard.Margin.Vertical + Math.Max(100 * DeviceDpi / 96, _grid.ColumnHeadersHeight + 70 * DeviceDpi / 96));
        RefreshState();
    }

    public event Action? Changed;

    public IReadOnlyList<UserCorrectionRule> Rules =>
        _grid.Rows
            .Cast<DataGridViewRow>()
            .Select(row => new UserCorrectionRule(
                Convert.ToString(row.Cells[0].Value)?.Trim() ??
                    string.Empty,
                Convert.ToString(row.Cells[1].Value)?.Trim() ??
                    string.Empty))
            .ToArray();

    public void FocusFirstInput()
    {
        _sourceInput.Focus();
        _sourceInput.SelectAll();
    }

    internal bool HasPendingDraft()
    {
        if (_grid.SelectedRows.Count == 0)
            return _sourceInput.TextLength != 0 || _replacementInput.TextLength != 0;

        var row = _grid.SelectedRows[0];
        return _sourceInput.Text != (Convert.ToString(row.Cells[0].Value) ?? string.Empty) ||
            _replacementInput.Text != (Convert.ToString(row.Cells[1].Value) ?? string.Empty);
    }

    public void LoadRules(IEnumerable<UserCorrectionRule> rules)
    {
        _loading = true;
        try
        {
            _grid.Rows.Clear();
            foreach (var rule in rules)
            {
                _grid.Rows.Add(rule.Source, rule.Replacement);
            }

            _sourceInput.Clear();
            _replacementInput.Clear();
            _grid.ClearSelection();
            _grid.CurrentCell = null;
            ClearValidationMessage();
            RefreshState();
        }
        finally
        {
            _loading = false;
        }
    }

    private SettingsCard CreateEditor()
    {
        var area = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, UiSpacing.Small)
        };
        area.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 50F));
        area.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 50F));

        _sourceInput.Dock = DockStyle.Top;
        _sourceInput.TabIndex = 0;
        _sourceInput.Margin =
            new Padding(0, 0, UiSpacing.Small, UiSpacing.Small);
        _sourceInput.TextChanged += (_, _) => ClearValidationMessage();
        _sourceInput.KeyDown += OnRuleInputKeyDown;

        _replacementInput.Dock = DockStyle.Top;
        _replacementInput.TabIndex = 1;
        _replacementInput.Margin =
            new Padding(UiSpacing.Small, 0, 0, UiSpacing.Small);
        _replacementInput.TextChanged += (_, _) =>
            ClearValidationMessage();
        _replacementInput.KeyDown += OnRuleInputKeyDown;

        var sourceLabel = UiControlFactory.CreateFieldLabel(
            "Если &введено",
            _sourceInput);
        var replacementLabel = UiControlFactory.CreateFieldLabel(
            "&Заменить на",
            _replacementInput);
        sourceLabel.Margin = new Padding(0, 0, UiSpacing.Small, 6);
        replacementLabel.Margin = new Padding(UiSpacing.Small, 0, 0, 6);
        area.Controls.Add(sourceLabel, 0, 0);
        area.Controls.Add(replacementLabel, 1, 0);
        area.Controls.Add(SettingsCard.FrameInput(_sourceInput), 0, 1);
        area.Controls.Add(SettingsCard.FrameInput(_replacementInput), 1, 1);

        _addButton.TabIndex = 2;
        _addButton.Margin =
            new Padding(0, 0, UiSpacing.Normal, 0);
        _addButton.Click += (_, _) => HandleAddRequested();

        _editButton.Enabled = false;
        _editButton.TabIndex = 3;
        _editButton.Click += (_, _) => EditSelectedRule();
        _deleteButton.Enabled = false;
        _deleteButton.TabIndex = 4;
        _deleteButton.Click += (_, _) => RemoveSelectedRule();
        foreach (var button in new[] { _addButton, _editButton, _deleteButton })
        {
            button.Padding = new Padding(30, 3, 14, 3);
            button.MinimumSize = new Size(0, 36);
        }

        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty
        };
        actions.Controls.Add(_addButton);
        actions.Controls.Add(_editButton);
        actions.Controls.Add(_deleteButton);
        var editor = new SettingsCard("Добавление и редактирование замены",
            glyph: DialogGlyphs.Switch, spacious: true);
        editor.Controls.Add(area);
        editor.Controls.Add(actions);
        actions.SizeChanged += (_, _) => UpdateActionWrap();
        actions.FontChanged += (_, _) => UpdateActionWrap();
        _addButton.TextChanged += (_, _) => UpdateActionWrap();
        UpdateActionWrap();
        return editor;

        void UpdateActionWrap()
        {
            var required = actions.Controls.Cast<Control>().Sum(button =>
                button.GetPreferredSize(Size.Empty).Width + button.Margin.Horizontal);
            var wrap = actions.ClientSize.Width > 0 && required > actions.ClientSize.Width;
            if (actions.WrapContents != wrap)
            {
                actions.WrapContents = wrap;
            }
        }
    }

    private void ConfigureGrid()
    {
        _grid.Font = Font;
        UiControlFactory.ConfigureDialogGrid(_grid);
        _grid.Dock = DockStyle.Fill;
        _grid.Margin = Padding.Empty;
        _grid.DefaultCellStyle.Padding = new Padding(10, 7, 10, 7);
        _grid.TabIndex = 5;
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Если введено",
            ReadOnly = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 45F,
            SortMode = DataGridViewColumnSortMode.Automatic
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Заменить на",
            ReadOnly = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 55F,
            SortMode = DataGridViewColumnSortMode.Automatic
        });
        _grid.SelectionChanged += (_, _) =>
        {
            PopulateInputsFromSelection();
            RefreshState();
        };
        _grid.CellDoubleClick += (_, eventArgs) =>
        {
            if (eventArgs.RowIndex >= 0)
            {
                var row = _grid.Rows[eventArgs.RowIndex];
                SelectRow(row);
                PopulateInputsFromSelection();
                _sourceInput.Focus();
                _sourceInput.SelectAll();
            }
        };
        _grid.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Delete &&
                _deleteButton.Enabled)
            {
                RemoveSelectedRule();
                eventArgs.Handled = true;
                eventArgs.SuppressKeyPress = true;
            }
        };
        UiControlFactory.ConfigureEmptyGridState(
            _grid,
            "Пользовательские замены пока не добавлены.", DialogGlyphs.Switch, minimumGlyphHeight: 50);
    }

    private void AddRule()
    {
        var source = _sourceInput.Text.Trim();
        var replacement = _replacementInput.Text.Trim();
        var validation = ValidateRule(source, replacement);
        if (validation is not null)
        {
            ShowValidationMessage(validation);
            return;
        }

        var existing = FindRow(source);
        if (existing is not null)
        {
            ShowValidationMessage(
                "Замена для этого исходного текста уже существует.");
            return;
        }

        var index = _grid.Rows.Add(source, replacement);
        FinishSuccessfulChange(_grid.Rows[index]);

        if (!_loading)
        {
            Changed?.Invoke();
        }
    }

    private void OnRuleInputKeyDown(
        object? sender,
        KeyEventArgs eventArgs)
    {
        if (eventArgs.KeyCode != Keys.Enter)
        {
            return;
        }

        if (_grid.SelectedRows.Count > 0)
        {
            EditSelectedRule();
        }
        else
        {
            AddRule();
        }
        eventArgs.Handled = true;
        eventArgs.SuppressKeyPress = true;
    }

    private void EditSelectedRule()
    {
        if (_grid.SelectedRows.Count == 0)
        {
            return;
        }

        var row = _grid.SelectedRows[0];
        var source = _sourceInput.Text.Trim();
        var replacement = _replacementInput.Text.Trim();
        var validation = ValidateRule(source, replacement);
        if (validation is not null)
        {
            ShowValidationMessage(validation);
            return;
        }

        var duplicate = FindRow(source);
        if (duplicate is not null && duplicate != row)
        {
            ShowValidationMessage(
                "Замена для этого исходного текста уже существует.");
            return;
        }

        var changed =
            !string.Equals(
                Convert.ToString(row.Cells[0].Value),
                source,
                StringComparison.Ordinal) ||
            !string.Equals(
                Convert.ToString(row.Cells[1].Value),
                replacement,
                StringComparison.Ordinal);

        row.Cells[0].Value = source;
        row.Cells[1].Value = replacement;
        FinishSuccessfulChange(row);
        if (changed && !_loading)
        {
            Changed?.Invoke();
        }
    }

    private void RemoveSelectedRule()
    {
        if (_grid.SelectedRows.Count == 0)
        {
            return;
        }

        _grid.Rows.RemoveAt(_grid.SelectedRows[0].Index);
        ClearInputsAndSelection();
        RefreshState();

        if (!_loading)
        {
            Changed?.Invoke();
        }
    }

    private DataGridViewRow? FindRow(string source) =>
        _grid.Rows
            .Cast<DataGridViewRow>()
            .FirstOrDefault(row => string.Equals(
                Convert.ToString(row.Cells[0].Value),
                source,
                StringComparison.OrdinalIgnoreCase));

    private void SelectRow(DataGridViewRow row)
    {
        _grid.ClearSelection();
        row.Selected = true;
        _grid.CurrentCell = row.Cells[0];
    }

    private void RefreshState()
    {
        var hasSelection = _grid.SelectedRows.Count > 0;
        _addButton.Text = hasSelection ? "Новое правило" : "Добавить замену";
        _addButton.SetPrimary(!hasSelection);
        _editButton.SetPrimary(hasSelection);
        _editButton.Enabled = hasSelection;
        _deleteButton.Enabled = hasSelection;
        _grid.Invalidate();
    }

    private void PopulateInputsFromSelection()
    {
        if (_grid.SelectedRows.Count == 0)
        {
            return;
        }

        var row = _grid.SelectedRows[0];
        _sourceInput.Text =
            Convert.ToString(row.Cells[0].Value) ?? string.Empty;
        _replacementInput.Text =
            Convert.ToString(row.Cells[1].Value) ?? string.Empty;
        ClearValidationMessage();
    }

    private void FinishSuccessfulChange(DataGridViewRow row)
    {
        if (row.Index >= 0 && _grid.DisplayedRowCount(includePartialRow: true) > 0)
        {
            _grid.FirstDisplayedScrollingRowIndex = row.Index;
        }

        ClearInputsAndSelection();
        ClearValidationMessage();
        RefreshState();
        _sourceInput.Focus();
    }

    private void HandleAddRequested()
    {
        if (_grid.SelectedRows.Count > 0)
        {
            ClearInputsAndSelection();
            ClearValidationMessage();
            RefreshState();
            _sourceInput.Focus();
            return;
        }

        AddRule();
    }

    private void ClearInputsAndSelection()
    {
        _sourceInput.Clear();
        _replacementInput.Clear();
        _grid.ClearSelection();
        _grid.CurrentCell = null;
    }

    private static string? ValidateRule(
        string source,
        string replacement)
    {
        if (source.Length == 0 || replacement.Length == 0)
        {
            return "Заполните оба поля.";
        }

        if (source.Any(char.IsWhiteSpace))
        {
            return "Исходное значение должно быть одним словом.";
        }

        if (replacement.IndexOfAny(['\r', '\n']) >= 0)
        {
            return "Замена должна находиться на одной строке.";
        }

        return string.Equals(
                source,
                replacement,
                StringComparison.OrdinalIgnoreCase)
            ? "Исходное слово и замена должны отличаться."
            : null;
    }

    private void ShowValidationMessage(string message)
    {
        var source = _sourceInput.Text.Trim();
        var replacement = _replacementInput.Text.Trim();
        _sourceInput.BackColor =
            source.Length == 0 ||
            message.Contains(
                "исходного текста",
                StringComparison.OrdinalIgnoreCase)
                ? UiColors.ErrorSurface
                : UiColors.Surface;
        _replacementInput.BackColor =
            replacement.Length == 0
                ? UiColors.ErrorSurface
                : UiColors.Surface;
        _validationMessage.Text = message;
        _validationMessage.Visible = true;
    }

    private void ClearValidationMessage()
    {
        _sourceInput.BackColor = UiColors.Surface;
        _replacementInput.BackColor = UiColors.Surface;
        _validationMessage.Text = string.Empty;
        _validationMessage.Visible = false;
    }
}
