using System.Diagnostics;
using System.IO;
using LanguageSwitcher.Diagnostics;

namespace LanguageSwitcher.UI;

internal sealed class RecognitionJournalForm : Form
{
    private readonly RecognitionJournal _journal;
    private readonly CheckBox _enabled = new();
    private readonly Label _recordingState = new();
    private readonly Label _status = new();
    private readonly Button _reportLastFailure;
    private readonly DataGridView _operations = new();
    private readonly ComboBox _incidentKind = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 2000 };
    private bool _loading;

    public RecognitionJournalForm(RecognitionJournal journal)
    {
        _journal = journal;
        Text = "KL Corrector — журнал распознавания";
        Icon = AppIconProvider.ForWindow;
        Font = UiFonts.CreateBody();
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        BackColor = UiColors.DialogCanvas;
        ForeColor = UiColors.DialogText;
        ClientSize = new Size(1000, 780);
        MinimumSize = new Size(600, 350);

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Padding = new Padding(UiSpacing.Normal),
            ColumnCount = 1,
            RowCount = 5
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        for (var row = 0; row < 4; row++)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        var header = UiControlFactory.CreateDialogHeader(
            "Журнал распознавания", "Конкретные примеры для локальной проверки качества.", DialogGlyphs.Document);
        header.Margin = new Padding(0, 0, 0, UiSpacing.Information);
        layout.Controls.Add(header);

        var notes = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, UiSpacing.Small)
        };
        var recorded = UiControlFactory.CreateDialogNote("Что сохраняется",
            "Исправления вручную, отмены, сбои, смешанные слова и отдельные сомнительные решения. " +
            "Обычные успешные слова и предложения не записываются.", DialogGlyphs.List,
            UiColors.InformationSurface);
        var privacy = UiControlFactory.CreateDialogNote("Конфиденциальность",
            "В журнал могут попасть личные слова из переписки. Парольные и запрещённые " +
            "поля не записываются. Ничего не отправляется наружу.", DialogGlyphs.Shield,
            UiColors.SuccessSurface);
        var storage = UiControlFactory.CreateDialogNote("Хранение",
            "До 45 дней и 128 МБ. При достижении лимита удаляются самые старые записи. " +
            "Счётчики статистики хранятся отдельно.", DialogGlyphs.Storage, UiColors.DialogLavender);
        var cards = new[] { recorded, privacy, storage };
        foreach (var note in cards)
        {
            notes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3));
            note.AutoSize = false;
            note.Dock = DockStyle.Fill;
            note.Margin = new Padding(0, 0, note == storage ? 0 : UiSpacing.Small, 0);
            note.Padding = new Padding(UiSpacing.Information, UiSpacing.Small,
                UiSpacing.Information, UiSpacing.Small);
            notes.Controls.Add(note);
        }
        notes.ClientSizeChanged += (_, _) => FitNotes();
        notes.DpiChangedAfterParent += (_, _) => FitNotes();
        layout.Controls.Add(notes);

        var consent = new SettingsCard
        {
            Padding = new Padding(UiSpacing.Information, UiSpacing.Small,
                UiSpacing.Information, UiSpacing.Small)
        };
        _enabled.AutoSize = true;
        _enabled.Text = "Записывать слова для локальной диагностики (применяется сразу)";
        _enabled.Margin = Padding.Empty;
        _enabled.CheckedChanged += (_, _) =>
        {
            if (!_loading)
            {
                _journal.SetEnabled(_enabled.Checked);
                RefreshStatus();
            }
        };
        consent.Controls.Add(_enabled);
        layout.Controls.Add(consent);

        _status.AutoSize = true;
        _status.Dock = DockStyle.Fill;
        _status.Margin = Padding.Empty;
        _status.UseMnemonic = false;
        var statusStrip = new SettingsCard
        {
            BackColor = UiColors.InformationSurface,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(UiSpacing.Information, UiSpacing.Small, UiSpacing.Information, UiSpacing.Small)
        };
        statusStrip.ColumnStyles.Clear();
        statusStrip.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        statusStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        _recordingState.AutoSize = true;
        _recordingState.Anchor = AnchorStyles.Left;
        _recordingState.Margin = new Padding(0, 0, UiSpacing.Normal, 0);
        UiControlFactory.SetOwnedFont(_recordingState, UiFonts.CreateEmphasis(Font));
        statusStrip.Controls.Add(_recordingState, 0, 0);
        statusStrip.Controls.Add(_status, 1, 0);
        layout.Controls.Add(statusStrip);

        var incident = UiControlFactory.CreateDialogNote("Последние автозамены (временный список)",
            "Можно выбрать одну из последних пяти автозамен за пять минут. " +
            "До отметки этот список хранится только в памяти.", DialogGlyphs.List, UiColors.Surface);
        incident.Dock = DockStyle.Fill;
        incident.RowCount = 4;
        incident.Margin = Padding.Empty;
        incident.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        incident.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        UiControlFactory.ConfigureDialogGrid(_operations);
        _operations.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _operations.AllowUserToResizeColumns = false;
        _operations.ScrollBars = ScrollBars.Vertical;
        _operations.MinimumSize = new Size(0, 158);
        _operations.Margin = new Padding(0, UiSpacing.Small, 0, 0);
        _operations.AccessibleName = "Последние автозамены (временный список)";
        _operations.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Время",
            FillWeight = 24,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        _operations.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Слово",
            FillWeight = 76,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        UiControlFactory.ConfigureEmptyGridState(_operations,
            "Недавних автозамен нет.\nЗдесь появятся операции, которые можно отметить как сбой.",
            DialogGlyphs.Document);
        incident.Controls.Add(_operations);

        var incidentType = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            WrapContents = false,
            Margin = new Padding(0, UiSpacing.Small, 0, 0)
        };
        _incidentKind.Width = 175;
        _incidentKind.Margin = Padding.Empty;
        _incidentKind.AccessibleName = "Вид сбоя";
        _incidentKind.Items.AddRange(["Неверная замена", "Слово исчезло", "Оригинал остался"]);
        _incidentKind.SelectedIndex = 0;
        var incidentLabel = UiControlFactory.CreateFieldLabel("Вид сбоя:", _incidentKind);
        incidentLabel.Anchor = AnchorStyles.Left;
        incidentLabel.Margin = new Padding(0, 0, UiSpacing.Small, 0);
        incidentType.Controls.AddRange([incidentLabel, _incidentKind]);
        incident.Controls.Add(incidentType);
        layout.Controls.Add(incident);
        scroll.Controls.Add(layout);
        scroll.ClientSizeChanged += (_, _) => FitBody();

        _reportLastFailure = new SettingsButton("Отметить сбой", primary: true, glyph: DialogGlyphs.Warning)
        {
            Enabled = false
        };
        _reportLastFailure.Click += (_, _) => ReportLastFailure();
        _operations.CurrentCellChanged += (_, _) => UpdateIncidentActions();
        var actions = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Bottom,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = UiColors.Surface,
            Padding = new Padding(UiSpacing.Normal, UiSpacing.Small, UiSpacing.Normal, UiSpacing.Small),
            Margin = Padding.Empty
        };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var storageActions = CreateActionGroup();
        var open = new SettingsButton("Открыть папку…", glyph: DialogGlyphs.Folder);
        open.Click += (_, _) => OpenDirectory();
        var clear = new SettingsButton("Очистить журнал…", danger: true, glyph: DialogGlyphs.Delete)
        {
            Margin = Padding.Empty
        };
        clear.Click += (_, _) => ClearJournal();
        storageActions.Controls.AddRange([open, clear]);
        actions.Controls.Add(storageActions, 0, 0);

        var dialogActions = CreateActionGroup();
        var close = new SettingsButton("Закрыть") { DialogResult = DialogResult.Cancel, Margin = Padding.Empty };
        dialogActions.Controls.AddRange([_reportLastFailure, close]);
        actions.Controls.Add(dialogActions, 2, 0);
        Controls.AddRange([scroll, actions]);
        AcceptButton = close;
        CancelButton = close;
        _refresh.Tick += (_, _) => RefreshStatus();
        _refresh.Start();
        RefreshStatus();
        UiAppearance.Apply(this);
        FitNotes();
        FitBody();

        static FlowLayoutPanel CreateActionGroup() => new()
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            WrapContents = false,
            Margin = Padding.Empty
        };

        void FitBody()
        {
            // Fill the viewport when possible, but let the whole content scroll at smaller sizes.
            layout.MinimumSize = new Size(0, scroll.ClientSize.Height);
        }

        void FitNotes()
        {
            // Measure the wrapped cards at their actual column width, not the scroll host's preferred size.
            var columnWidth = notes.ClientSize.Width / notes.ColumnCount;
            if (columnWidth <= UiSpacing.Large * 2)
            {
                return;
            }

            notes.Height = cards.Max(card =>
            {
                var textWidth = columnWidth - card.Padding.Horizontal - card.Margin.Horizontal;
                return card.Padding.Vertical + card.Margin.Vertical + card.Controls.Cast<Control>()
                    .Sum(child => child.Margin.Vertical + child.GetPreferredSize(new Size(
                        Math.Max(1, textWidth - child.Margin.Horizontal), 0)).Height);
            });
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _refresh.Dispose();
        }
        base.Dispose(disposing);
    }

    private void RefreshStatus()
    {
        var enabled = _journal.Enabled;
        _loading = true;
        try
        {
            _enabled.Checked = enabled;
            var selectedId = SelectedOperation?.InputId;
            IReadOnlyList<ReportableAutomaticCorrection> recent =
                enabled ? _journal.GetRecentAutomaticCorrections() : [];
            var unchanged = _operations.Rows.Cast<DataGridViewRow>()
                .Select(row => ((ReportableAutomaticCorrection)row.Tag!).InputId)
                .SequenceEqual(recent.Select(item => item.InputId));
            if (!unchanged)
            {
                _operations.Rows.Clear();
                DataGridViewRow? selectedRow = null;
                foreach (var item in recent)
                {
                    var row = _operations.Rows[_operations.Rows.Add($"{item.CompletedAt:HH:mm:ss}", item.Word)];
                    row.Tag = item;
                    if (item.InputId == selectedId)
                    {
                        selectedRow = row;
                    }
                }
                if (recent.Count != 0)
                {
                    _operations.CurrentCell = (selectedRow ?? _operations.Rows[0]).Cells[0];
                }
            }
        }
        finally
        {
            _loading = false;
        }
        UpdateIncidentActions();
        var bytes = _journal.GetStoredBytes();
        _recordingState.Text = enabled ? "● Запись включена" : "○ Запись выключена";
        _recordingState.ForeColor = enabled && !SystemInformation.HighContrast
            ? UiColors.Running : UiColors.DialogText;
        _status.Text =
            $"Сохранено: {bytes / 1048576D:N2} МБ.\n" +
            $"За этот запуск: пропущено записей {_journal.DroppedEntries}; " +
            $"отфильтровано повторных кандидатов " +
            $"{_journal.SampledOutCandidates}; " +
            $"ошибок записи {_journal.WriteErrors}; " +
            $"удалено старых файлов {_journal.PrunedFiles}." +
            (_journal.LastError is null ? string.Empty :
                $"\nОшибка журнала: {_journal.LastError}.");
        _status.ForeColor = _journal.LastError is null
            ? UiColors.DialogMuted : UiColors.Error;
    }

    private ReportableAutomaticCorrection? SelectedOperation =>
        _operations.CurrentRow?.Tag as ReportableAutomaticCorrection;

    private void UpdateIncidentActions()
    {
        if (!_loading)
        {
            var hasSelection = _journal.Enabled && SelectedOperation is not null;
            _incidentKind.Enabled = hasSelection;
            _reportLastFailure.Enabled = hasSelection && _incidentKind.SelectedIndex >= 0;
        }
    }

    private void ReportLastFailure()
    {
        var reported = _journal.Enabled && SelectedOperation is { } selected &&
            _incidentKind.SelectedIndex >= 0 &&
            _journal.ReportAutomaticIncident(selected.InputId,
                (AutomaticIncidentKind)_incidentKind.SelectedIndex);
        RefreshStatus();
        MessageBox.Show(
            this,
            reported
                ? "Выбранная автозамена и вид сбоя сохранены для локального анализа."
                : "Нет недавней автозамены, которую можно отметить.",
            Text,
            MessageBoxButtons.OK,
            reported ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private void ClearJournal()
    {
        if (MessageBox.Show(this,
                "Удалить сохранённые слова и события журнала распознавания? " +
                "Статистика, персонализация и отчёты о сбоях останутся.",
                "Очистить журнал", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
        {
            _journal.Clear();
            RefreshStatus();
        }
    }

    private void OpenDirectory()
    {
        try
        {
            Directory.CreateDirectory(_journal.DirectoryPath);
            Process.Start(new ProcessStartInfo
            {
                FileName = _journal.DirectoryPath,
                UseShellExecute = true
            });
        }
        catch
        {
            MessageBox.Show(this, "Не удалось открыть папку журнала.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
