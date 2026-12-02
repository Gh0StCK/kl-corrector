using System.Globalization;
using LanguageSwitcher.Statistics;

namespace LanguageSwitcher.UI;

internal sealed class UsageStatisticsForm : Form
{
    private readonly UsageStatisticsStore _store;
    private readonly ComboBox _period = new();
    private readonly CheckBox _collectionEnabled = new();
    private readonly Label _updatedAt = new();
    private readonly TabControl _metricTabs = new MetricTabControl();
    private readonly DataGridView _grid = new();
    private readonly Label _metricExplanation = UiControlFactory.CreateHelpLabel(string.Empty);
    private readonly SettingsButton _clear = new("Очистить статистику…", danger: true, glyph: DialogGlyphs.Delete);
    private readonly SettingsButton _close = UiControlFactory.CreateCloseButton();
    private readonly Label _sessionsValue = new() { AccessibleName = "Запусков программы" };
    private readonly Label _runtimeValue = new() { AccessibleName = "Накопленное время работы" };
    private readonly Label _analyzedValue = new() { AccessibleName = "Проанализировано слов" };
    private readonly Label _decisionsValue = new() { AccessibleName = "Решений исправить" };
    private UsageStatisticsSummary? _summary;
    private bool _loading;

    public UsageStatisticsForm(UsageStatisticsStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));

        Text = "KL Corrector — статистика работы";
        Icon = AppIconProvider.ForWindow;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(980, 740);
        MinimumSize = new Size(620, 470);
        Font = UiFonts.CreateBody();
        BackColor = UiColors.DialogCanvas;
        ForeColor = UiColors.DialogText;
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;

        BuildInterface();
        RefreshStatistics();
        UiAppearance.Apply(this);
    }

    private void BuildInterface()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Padding = new Padding(UiSpacing.Large, UiSpacing.Normal, UiSpacing.Large, UiSpacing.Normal),
            ColumnCount = 1,
            RowCount = 5,
            Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var header = UiControlFactory.CreateDialogHeader("Статистика работы",
            "Только локальные счётчики, без текста и названий приложений.", DialogGlyphs.Statistics);
        layout.Controls.Add(header, 0, 0);

        layout.Controls.Add(CreateFilterRow(), 0, 1);
        layout.Controls.Add(CreateSummaryRow(), 0, 2);
        layout.Controls.Add(CreateMetricTabs(), 0, 3);

        var interpretation = new SettingsCard("Как читать показатели", glyph: DialogGlyphs.Info)
        {
            BackColor = UiColors.InformationSurface
        };
        _metricExplanation.Margin = Padding.Empty;
        _metricExplanation.ForeColor = UiColors.DialogText;
        interpretation.Controls.Add(_metricExplanation);
        UpdateMetricExplanation();
        layout.Controls.Add(interpretation, 0, 4);

        var scroll = new Panel { Dock = DockStyle.Fill };
        UiControlFactory.FillScrollablePage(scroll, layout, minimumHeight: 0,
            minimumContentHeight: () => layout.Padding.Vertical +
                layout.Controls.Cast<Control>().Where(control => control != _metricTabs)
                    .Sum(control => control.Height + control.Margin.Vertical) +
                (_metricTabs.SelectedTab is { } metricPage
                    ? _metricTabs.Height - metricPage.ClientSize.Height + metricPage.Padding.Vertical
                    : _metricTabs.ItemSize.Height + 16 * DeviceDpi / 96) +
                _metricTabs.Margin.Vertical + 2 * DeviceDpi / 96 + _grid.ColumnHeadersHeight +
                (_grid.Rows.Count >= 4 ? _grid.Rows.Cast<DataGridViewRow>().Take(4).Sum(row => row.Height)
                    : 4 * (Font.Height + _grid.DefaultCellStyle.Padding.Vertical + 4)));
        var actions = CreateActions();
        actions.Dock = DockStyle.Bottom;
        actions.Padding = new Padding(UiSpacing.Large, UiSpacing.Small, UiSpacing.Large, UiSpacing.Normal);
        CancelButton = _close;
        Controls.AddRange([scroll, actions]);
    }

    private Control CreateSummaryRow()
    {
        var row = new TableLayoutPanel
        {
            Height = 112,
            Dock = DockStyle.Top,
            ColumnCount = 7,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, UiSpacing.Small)
        };
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        for (var column = 0; column < row.ColumnCount; column++)
        {
            row.ColumnStyles.Add(column % 2 == 0
                ? new ColumnStyle(SizeType.Percent, 25F)
                : new ColumnStyle(SizeType.Absolute, UiSpacing.Small));
        }

        AddSummary("Запусков", _sessionsValue, 0, DialogGlyphs.Play);
        AddSummary("Время работы", _runtimeValue, 2, DialogGlyphs.Clock, points: 17F);
        AddSummary("Проверено слов", _analyzedValue, 4, DialogGlyphs.Document);
        AddSummary("Решений исправить", _decisionsValue, 6, DialogGlyphs.Correction);
        return row;

        void AddSummary(string title, Label value, int column, string glyph, float points = 20F)
        {
            var card = new SettingsCard(fill: true)
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                ForeColor = UiColors.DialogText,
                Padding = new Padding(UiSpacing.Small, 6, UiSpacing.Small, 6),
                Margin = Padding.Empty
            };
            card.ColumnStyles.Clear();
            card.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 44F));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 56F));

            var icon = DialogGlyphs.CreateLabel(glyph, points: 14F);
            icon.Anchor = AnchorStyles.Left;
            icon.ForeColor = UiColors.DialogAccent;
            icon.BackColor = UiColors.InformationSurface;
            icon.Padding = new Padding(3);
            icon.Margin = new Padding(0, 0, 6, 0);
            card.Controls.Add(icon, 0, 0);

            var caption = new Label
            {
                Text = title,
                ForeColor = UiColors.DialogMuted,
                AutoSize = false,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = Padding.Empty
            };
            UiControlFactory.SetOwnedFont(caption, new Font(Font.FontFamily, 11F));
            card.Controls.Add(caption, 1, 0);
            bool? compactCaption = null;
            card.Layout += (_, _) =>
            {
                var longestWord = title.Split(' ').Max(word => TextRenderer.MeasureText(
                    word, caption.Font, Size.Empty, TextFormatFlags.SingleLine).Width);
                var compact = card.ClientSize.Width - card.Padding.Horizontal -
                    icon.GetPreferredSize(Size.Empty).Width - icon.Margin.Horizontal < longestWord;
                if (compactCaption == compact) return;
                compactCaption = compact;
                icon.Visible = !compact;
                card.SetCellPosition(caption, new TableLayoutPanelCellPosition(compact ? 0 : 1, 0));
                card.SetColumnSpan(caption, compact ? 2 : 1);
            };

            value.AutoSize = false;
            value.AutoEllipsis = true;
            value.Dock = DockStyle.Fill;
            value.TextAlign = ContentAlignment.MiddleCenter;
            value.Margin = new Padding(0, 2, 0, 0);
            var fonts = new[] { points, points - 2, points - 4, 13F, 11F, 10F }
                .Distinct().OrderDescending()
                .Select(size => new Font(Font.FontFamily, size, FontStyle.Bold)).ToArray();
            value.Font = fonts[0];
            var fitQueued = false;
            value.Disposed += (_, _) =>
            {
                foreach (var font in fonts)
                {
                    font.Dispose();
                }
            };
            value.SizeChanged += (_, _) => QueueFit();
            value.TextChanged += (_, _) => QueueFit();
            value.DpiChangedAfterParent += (_, _) => QueueFit();
            value.HandleCreated += (_, _) => QueueFit();
            card.Controls.Add(value, 0, 1);
            card.SetColumnSpan(value, 2);
            row.Controls.Add(card, column, 0);

            void QueueFit()
            {
                if (fitQueued || !value.IsHandleCreated || value.IsDisposed)
                {
                    return;
                }
                fitQueued = true;
                value.BeginInvoke((Action)(() =>
                {
                    fitQueued = false;
                    if (!value.IsDisposed)
                    {
                        FitValue();
                    }
                }));
            }

            void FitValue()
            {
                if (value.ClientSize.Width <= 0)
                {
                    return;
                }

                var fitted = fonts.FirstOrDefault(font => font.Height <= value.ClientSize.Height &&
                    TextRenderer.MeasureText(value.Text, font, Size.Empty,
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width <= value.ClientSize.Width)
                    ?? fonts[^1];
                if (!ReferenceEquals(value.Font, fitted))
                {
                    value.Font = fitted;
                }
            }
        }
    }

    private Control CreateFilterRow()
    {
        var row = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            WrapContents = true,
            TabStop = false,
            Margin = new Padding(0, 0, 0, UiSpacing.Small)
        };
        var periodField = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, UiSpacing.Large, 3)
        };
        periodField.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        periodField.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var periodLabel = UiControlFactory.CreateFieldLabel("&Период:", _period);
        periodLabel.Anchor = AnchorStyles.Left;
        periodLabel.Margin = new Padding(0, 0, UiSpacing.Small, 0);
        periodField.Controls.Add(periodLabel, 0, 0);

        _period.DropDownStyle = ComboBoxStyle.DropDownList;
        _period.Width = 190;
        _period.TabIndex = 0;
        _period.Margin = Padding.Empty;
        _period.Items.AddRange(
        [
            new StatisticsPeriodItem("Последние 7 дней", 7),
            new StatisticsPeriodItem("Последние 30 дней", 30),
            new StatisticsPeriodItem("Всё время", null)
        ]);
        _period.SelectedIndex = 1;
        _period.SelectedIndexChanged += (_, _) => RefreshStatistics();
        periodField.Controls.Add(_period, 1, 0);
        row.Controls.Add(periodField);

        _collectionEnabled.AutoSize = true;
        _collectionEnabled.Text = "Собирать статистику (применяется сразу)";
        _collectionEnabled.TabIndex = 1;
        _collectionEnabled.Anchor = AnchorStyles.Left;
        _collectionEnabled.Margin = new Padding(0, 0, UiSpacing.Large, 3);
        _collectionEnabled.CheckedChanged += (_, _) =>
        {
            if (_loading)
            {
                return;
            }

            _store.SetCollectionEnabled(
                _collectionEnabled.Checked);
            RefreshStatistics();
        };
        row.Controls.Add(_collectionEnabled);

        _updatedAt.AutoSize = true;
        _updatedAt.Anchor = AnchorStyles.Left;
        _updatedAt.ForeColor = UiColors.DialogMuted;
        _updatedAt.Margin = new Padding(0, 0, 0, 3);
        row.Controls.Add(_updatedAt);
        return row;
    }

    private Control CreateMetricTabs()
    {
        _metricTabs.Dock = DockStyle.Fill;
        _metricTabs.Margin = new Padding(0, 0, 0, UiSpacing.Small);
        _metricTabs.SizeMode = TabSizeMode.Fixed;
        _metricTabs.TabIndex = 2;
        _metricTabs.AccessibleName = "Показатели за период";
        if (!SystemInformation.HighContrast)
        {
            _metricTabs.DrawMode = TabDrawMode.OwnerDrawFixed;
            _metricTabs.DrawItem += DrawMetricTab;
        }

        _metricTabs.TabPages.Add(new TabPage("Основные показатели") { BackColor = UiColors.Surface });
        _metricTabs.TabPages.Add(new TabPage("Технические показатели") { BackColor = UiColors.Surface });
        _metricTabs.SelectedIndex = 0;
        _metricTabs.FontChanged += (_, _) => SizeMetricTabs();
        _metricTabs.HandleCreated += (_, _) => SizeMetricTabs();
        _metricTabs.DpiChangedAfterParent += (_, _) => SizeMetricTabs();
        SizeMetricTabs();
        ConfigureGrid();
        _metricTabs.TabPages[0].Controls.Add(_grid);
        _metricTabs.SelectedIndexChanged += (_, _) =>
        {
            if (_metricTabs.SelectedTab is { } page)
            {
                page.Controls.Add(_grid);
                PopulateMetricRows();
                UpdateMetricExplanation();
            }
        };
        return _metricTabs;
    }

    private void UpdateMetricExplanation()
    {
        _metricExplanation.Text = _metricTabs.SelectedIndex == 1
            ? "Память, потоки и дескрипторы показывают нагрузку, ошибки — технические сбои."
            : "Доля отмен указывает на возможные лишние исправления, ручные исправления — на пропуски.";
    }

    private void SizeMetricTabs()
    {
        var dpi = _metricTabs.DeviceDpi;
        var textWidth = _metricTabs.TabPages.Cast<TabPage>().Max(page => TextRenderer.MeasureText(
            page.Text, _metricTabs.Font, Size.Empty, TextFormatFlags.SingleLine).Width);
        _metricTabs.ItemSize = new Size(Math.Max(208 * dpi / 96, textWidth + 24 * dpi / 96), 31 * dpi / 96);
    }

    private void DrawMetricTab(object? sender, DrawItemEventArgs e)
    {
        var selected = (e.State & DrawItemState.Selected) != 0;
        using var background = new SolidBrush(selected ? UiColors.Surface : UiColors.DialogCanvas);
        e.Graphics.FillRectangle(background, e.Bounds);
        var foreground = selected ? UiColors.DialogAccent : UiColors.DialogText;
        TextRenderer.DrawText(e.Graphics, _metricTabs.TabPages[e.Index].Text, _metricTabs.Font,
            Rectangle.Inflate(e.Bounds, -10 * _metricTabs.DeviceDpi / 96, -2), foreground,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        if (selected)
        {
            using var accent = new SolidBrush(foreground);
            var line = Math.Max(2, 2 * DeviceDpi / 96);
            e.Graphics.FillRectangle(accent, e.Bounds.Left, e.Bounds.Bottom - line, e.Bounds.Width, line);
        }

        e.DrawFocusRectangle();
    }

    private sealed class MetricTabControl : TabControl
    {
        protected override void WndProc(ref Message message)
        {
            const int wmPaint = 0x000F;
            const int wmPrint = 0x0317;
            const long printClient = 0x00000004;
            base.WndProc(ref message);
            if (message.Msg != wmPaint && (message.Msg != wmPrint || (message.LParam.ToInt64() & printClient) == 0))
                return;
            if (!UiAppearance.UseDarkTheme || SystemInformation.HighContrast || !IsHandleCreated || TabCount == 0)
                return;

            var client = ClientRectangle;
            var right = client.Left;
            for (var index = 0; index < TabCount; index++)
            {
                var tab = GetTabRect(index);
                // Leave native scrolling buttons alone if the tabs overflow.
                if (!client.Contains(tab)) return;
                right = Math.Max(right, tab.Right);
            }

            var bottom = Math.Min(DisplayRectangle.Top, client.Bottom);
            if (right >= client.Right || bottom <= client.Top) return;

            // OwnerDrawFixed draws individual tabs; Windows still paints this unused band.
            using var graphics = message.WParam == nint.Zero ? CreateGraphics() : Graphics.FromHdc(message.WParam);
            using var background = new SolidBrush(UiColors.DialogCanvas);
            graphics.FillRectangle(background, Rectangle.FromLTRB(right, client.Top, client.Right, bottom));
        }
    }

    private void ConfigureGrid()
    {
        UiControlFactory.ConfigureDialogGrid(_grid);
        _grid.DefaultCellStyle.Padding = new Padding(8, 2, 8, 2);
        _grid.AccessibleName = "Таблица показателей за период";
        _grid.TabIndex = 0;
        _grid.StandardTab = true;
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Показатель",
            ReadOnly = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 70F
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Значение",
            ReadOnly = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 30F,
            DefaultCellStyle =
            {
                Alignment =
                    DataGridViewContentAlignment.MiddleRight
            }
        });
    }

    private Control CreateActions()
    {
        var actions = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        actions.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100F));
        actions.ColumnStyles.Add(
            new ColumnStyle(SizeType.AutoSize));

        _clear.TabIndex = 3;
        _clear.Margin = Padding.Empty;
        _clear.Anchor = AnchorStyles.Left;
        _clear.Click += (_, _) => ClearStatistics();
        actions.Controls.Add(_clear, 0, 0);

        _close.TabIndex = 4;
        actions.Controls.Add(_close, 1, 0);
        return actions;
    }

    private void RefreshStatistics()
    {
        if (!IsHandleCreated && _period.SelectedItem is null)
        {
            return;
        }

        var snapshot = _store.Current;
        var days = (_period.SelectedItem as StatisticsPeriodItem)?.Days;
        var firstDay = days.HasValue
            ? DateOnly.FromDateTime(DateTime.Today)
                .AddDays(-(days.Value - 1))
            : (DateOnly?)null;
        var summary = _summary = snapshot.Summarize(firstDay);
        _sessionsValue.Text = summary[UsageMetric.SessionsStarted].ToString("N0", CultureInfo.CurrentCulture);
        _runtimeValue.Text = FormatRuntime(summary[UsageMetric.RuntimeSeconds]);
        _analyzedValue.Text = summary[UsageMetric.AnalyzedTokens].ToString("N0", CultureInfo.CurrentCulture);
        _decisionsValue.Text = summary[UsageMetric.ConvertDecisions].ToString("N0", CultureInfo.CurrentCulture);

        _loading = true;
        try
        {
            _collectionEnabled.Checked =
                snapshot.CollectionEnabled;
        }
        finally
        {
            _loading = false;
        }

        PopulateMetricRows();

        _updatedAt.Text = _store.LastError is not null
            ? "Не удалось прочитать или сохранить файл статистики."
            : snapshot.LastUpdatedAt is { } updated
                ? $"Последнее обновление: " +
                  $"{updated.ToLocalTime():dd.MM.yyyy HH:mm}"
                : "Данных пока нет.";
        _updatedAt.ForeColor = _store.LastError is null
            ? UiColors.DialogMuted
            : UiColors.Error;
        _clear.Enabled = snapshot.Days.Count > 0;
    }

    private void PopulateMetricRows()
    {
        _grid.Rows.Clear();
        if (_summary is not { } summary)
        {
            return;
        }

        if (_metricTabs.SelectedIndex == 0)
        {
            AddPrimaryMetrics(summary);
        }
        else
        {
            AddTechnicalMetrics(summary);
        }

        _grid.ClearSelection();
        _grid.CurrentCell = null;
    }

    private void AddPrimaryMetrics(UsageStatisticsSummary summary)
    {
        AddRow("Запусков программы", summary[UsageMetric.SessionsStarted]);
        AddRow(
            "Накопленное время работы",
            FormatRuntime(summary[UsageMetric.RuntimeSeconds]));
        AddRow("Проанализировано слов", summary[UsageMetric.AnalyzedTokens]);
        AddRow(
            "Решений исправить",
            summary[UsageMetric.ConvertDecisions]);
        AddRow(
            "Автоматических исправлений",
            summary[UsageMetric.AutomaticCorrections]);
        AddRow(
            "Отмен автоисправлений",
            summary[UsageMetric.AutomaticUndos]);
        AddRow(
            "Доля отмен",
            summary[UsageMetric.AutomaticCorrections] == 0
                ? "—"
                : summary.UndoRate.ToString(
                    "P1",
                    CultureInfo.CurrentCulture));
        AddRow(
            "Ручных исправлений",
            summary[UsageMetric.ManualCorrections]);
        AddRow(
            "Неудачных ручных запросов",
            summary[UsageMetric.ManualCorrectionMisses]);
        AddRow(
            "Исправлений выделения",
            summary[UsageMetric.SelectionCorrections]);
        AddRow(
            "Неудачных запросов выделения",
            summary[UsageMetric.SelectionCorrectionMisses]);
        AddRow(
            "Оставлено без изменения",
            summary[UsageMetric.KeepDecisions]);
        AddRow(
            "Неоднозначных решений",
            summary[UsageMetric.AmbiguousDecisions]);
        AddRow(
            "Отсечено защитными фильтрами",
            summary[UsageMetric.ExcludedTokens]);
    }

    private void AddTechnicalMetrics(UsageStatisticsSummary summary)
    {
        AddRow(
            "Пик рабочей памяти",
            $"{summary[UsageMetric.PeakWorkingSetMiB]:N0} МБ");
        AddRow(
            "Пик частной памяти",
            $"{summary[UsageMetric.PeakPrivateMemoryMiB]:N0} МБ");
        AddRow(
            "Пик потоков",
            summary[UsageMetric.PeakThreadCount]);
        AddRow(
            "Пик дескрипторов",
            summary[UsageMetric.PeakHandleCount]);
        AddRow(
            "Заблокированных контекстов",
            summary[UsageMetric.BlockedContexts]);
        AddRow(
            "Ошибок операций",
            summary[UsageMetric.OperationErrors]);
        AddRow(
            "Отброшенных записей журнала",
            summary[UsageMetric.DiagnosticDroppedEntries]);
        AddRow(
            "Сбоев записи журнала",
            summary[UsageMetric.DiagnosticWriteErrors]);
    }

    private void AddRow(string name, long value) =>
        AddRow(
            name,
            value.ToString("N0", CultureInfo.CurrentCulture));

    private void AddRow(string name, string value) =>
        _grid.Rows.Add(name, value);

    private static string FormatRuntime(long seconds)
    {
        if (seconds <= 0)
        {
            return "—";
        }

        var hours = seconds / 3_600;
        var minutes = seconds % 3_600 / 60;
        return hours > 0
            ? $"{hours:N0} ч {minutes:N0} мин"
            : $"{minutes:N0} мин";
    }

    private void ClearStatistics()
    {
        if (MessageBox.Show(
                this,
                "Удалить всю накопленную локальную статистику?",
                "Очистить статистику",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        _store.Clear();
        RefreshStatistics();
    }

    private sealed record StatisticsPeriodItem(
        string Text,
        int? Days)
    {
        public override string ToString() => Text;
    }
}
