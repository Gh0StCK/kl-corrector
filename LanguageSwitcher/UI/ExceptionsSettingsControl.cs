namespace LanguageSwitcher.UI;

internal sealed class ExceptionsSettingsControl : UserControl
{
    private readonly TextBox _wordInput = new();
    private readonly Button _addButton =
        new SettingsButton("Добавить", primary: true, glyph: DialogGlyphs.Add);
    private readonly Label _validationMessage = new();
    private readonly DataGridView _grid = new();
    private readonly Button _deleteButton =
        new SettingsButton("Удалить", glyph: DialogGlyphs.Delete);

    public ExceptionsSettingsControl()
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        UiControlFactory.SetOwnedFont(this, UiFonts.CreateBody());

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
            "Исключения действуют только на автоисправление."));

        var inputLayout = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Top,
            ColumnCount = 3,
            RowCount = 2,
            Margin = Padding.Empty
        };
        inputLayout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100F));
        inputLayout.ColumnStyles.Add(
            new ColumnStyle(SizeType.AutoSize));
        inputLayout.ColumnStyles.Add(
            new ColumnStyle(SizeType.AutoSize));

        _wordInput.Anchor =
            AnchorStyles.Left | AnchorStyles.Right;
        _wordInput.PlaceholderText = "Введите слово";
        _wordInput.TabIndex = 0;
        _wordInput.Margin = new Padding(0, 0, UiSpacing.Small, 0);
        _wordInput.TextChanged += (_, _) => ClearValidationMessage();
        _wordInput.KeyDown += OnWordInputKeyDown;
        var wordLabel = UiControlFactory.CreateFieldLabel(
            "&Слово",
            _wordInput);
        inputLayout.Controls.Add(wordLabel, 0, 0);
        inputLayout.SetColumnSpan(wordLabel, 3);
        var wordFrame = SettingsCard.FrameInput(_wordInput);
        wordFrame.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        wordFrame.Dock = DockStyle.None;
        inputLayout.Controls.Add(wordFrame, 0, 1);

        _addButton.TabIndex = 1;
        _addButton.Anchor = AnchorStyles.Left;
        _addButton.Margin =
            new Padding(0, 0, UiSpacing.Small, 0);
        _addButton.Click += (_, _) => AddWord();
        inputLayout.Controls.Add(_addButton, 1, 1);

        _deleteButton.Enabled = false;
        _deleteButton.TabIndex = 2;
        _deleteButton.Anchor = AnchorStyles.Left;
        _deleteButton.Margin = Padding.Empty;
        _deleteButton.Click += (_, _) => RemoveSelectedWord();
        inputLayout.Controls.Add(_deleteButton, 2, 1);
        var editor = SettingsCard.Wrap(inputLayout);
        layout.Controls.Add(editor);

        _validationMessage.AutoSize = true;
        _validationMessage.ForeColor = UiColors.Error;
        _validationMessage.Margin =
            new Padding(0, 4, 0, UiSpacing.Small);
        _validationMessage.Visible = false;
        editor.Controls.Add(_validationMessage);

        var caseHint = new Label
        {
            AutoSize = true,
            Text = "Регистр букв не учитывается.",
            ForeColor = UiColors.SecondaryText,
            Margin = new Padding(0, 0, 0, UiSpacing.Small)
        };
        editor.Controls.Add(caseHint);

        ConfigureGrid();
        layout.Controls.Add(SettingsCard.Wrap(_grid, fill: true));

        UiControlFactory.FillScrollablePage(this, layout, minimumHeight: 280);
        RefreshState();
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<IReadOnlyList<string>, string?>? Commit { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<bool>? ConfirmRemoval { get; set; }

    public IReadOnlyList<string> Words =>
        _grid.Rows
            .Cast<DataGridViewRow>()
            .Select(row => Convert.ToString(row.Cells[0].Value))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .ToArray();

    internal bool HasPendingDraft() => _wordInput.TextLength != 0;

    public void LoadWords(IEnumerable<string> words)
    {
        _grid.Rows.Clear();
        foreach (var word in words)
        {
            _grid.Rows.Add(word);
        }

        _wordInput.Clear();
        _grid.ClearSelection();
        _grid.CurrentCell = null;
        ClearValidationMessage();
        RefreshState();
    }

    private void ConfigureGrid()
    {
        UiControlFactory.ConfigureDialogGrid(_grid);
        _grid.TabIndex = 3;
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Исключённое слово",
            ReadOnly = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            SortMode = DataGridViewColumnSortMode.Automatic
        });
        _grid.SelectionChanged += (_, _) => RefreshState();
        _grid.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Delete &&
                _deleteButton.Enabled)
            {
                RemoveSelectedWord();
                eventArgs.Handled = true;
                eventArgs.SuppressKeyPress = true;
            }
        };
        UiControlFactory.ConfigureEmptyGridState(
            _grid,
            "Список исключений пуст.", DialogGlyphs.Shield);
    }

    private void OnWordInputKeyDown(
        object? sender,
        KeyEventArgs eventArgs)
    {
        if (eventArgs.KeyCode != Keys.Enter)
        {
            return;
        }

        AddWord();
        eventArgs.Handled = true;
        eventArgs.SuppressKeyPress = true;
    }

    private void AddWord()
    {
        var word = _wordInput.Text.Trim();
        if (word.Length == 0)
        {
            ShowValidationMessage("Введите слово.");
            return;
        }

        if (word.Any(char.IsWhiteSpace))
        {
            ShowValidationMessage(
                "Исключение должно быть одним словом без пробелов.");
            return;
        }

        if (Words.Contains(word, StringComparer.OrdinalIgnoreCase))
        {
            ShowValidationMessage(
                "Это слово уже находится в списке исключений.");
            return;
        }

        if (!TryCommit(Words.Append(word).ToArray())) return;

        var index = _grid.Rows.Add(word);
        var addedRow = _grid.Rows[index];
        _grid.ClearSelection();
        addedRow.Selected = true;
        _grid.CurrentCell = addedRow.Cells[0];
        if (_grid.DisplayedRowCount(includePartialRow: true) > 0)
        {
            _grid.FirstDisplayedScrollingRowIndex = addedRow.Index;
        }
        _wordInput.Clear();
        ClearValidationMessage();
        RefreshState();
        _wordInput.Focus();
    }

    private void RemoveSelectedWord()
    {
        if (_grid.SelectedRows.Count == 0)
        {
            return;
        }

        var index = _grid.SelectedRows[0].Index;
        if (ConfirmRemoval?.Invoke() == false ||
            !TryCommit(Words.Where((_, position) => position != index).ToArray())) return;

        _grid.Rows.RemoveAt(index);
        _grid.ClearSelection();
        _grid.CurrentCell = null;
        ClearValidationMessage();
        RefreshState();
    }

    private bool TryCommit(IReadOnlyList<string> words)
    {
        var error = Commit?.Invoke(words);
        if (error is null) return true;
        ShowValidationMessage(error);
        return false;
    }

    private void RefreshState()
    {
        _deleteButton.Enabled = _grid.SelectedRows.Count > 0;
        _grid.Invalidate();
    }

    private void ShowValidationMessage(string message)
    {
        _wordInput.BackColor = UiColors.ErrorSurface;
        _validationMessage.Text = message;
        _validationMessage.Visible = true;
    }

    private void ClearValidationMessage()
    {
        _wordInput.BackColor = UiColors.Surface;
        _validationMessage.Text = string.Empty;
        _validationMessage.Visible = false;
    }
}
