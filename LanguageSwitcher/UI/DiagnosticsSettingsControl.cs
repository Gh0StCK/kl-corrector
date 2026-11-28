namespace LanguageSwitcher.UI;

internal sealed class DiagnosticsSettingsControl : UserControl
{
    public DiagnosticsSettingsControl()
    {
        Dock = DockStyle.Fill;
        AutoScroll = true;
        Margin = Padding.Empty;
        UiControlFactory.SetOwnedFont(this, UiFonts.CreateBody());

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
#if BETA_DIAGNOSTICS
        AddCard("Журнал распознавания", DialogGlyphs.Document,
            "Отметьте недавнюю ошибочную замену или включите локальную запись примеров.",
            "Открыть журнал…", () => RecognitionJournalRequested?.Invoke());
        AddCard("Статистика работы", DialogGlyphs.Statistics,
            "Локальные счётчики без слов, названий приложений и содержимого полей.",
            "Посмотреть статистику…", () => StatisticsRequested?.Invoke());
#endif
        AddCard("Отчёты о сбоях", DialogGlyphs.Folder,
            "Технические отчёты сохраняются локально без введённого текста, названий окон и приложений.",
            "Открыть отчёты о сбоях…", () => CrashReportsRequested?.Invoke());
        Controls.Add(layout);

        void AddCard(string title, string glyph, string description, string buttonText, Action open)
        {
            var card = new SettingsCard(title, glyph: glyph);
            var help = UiControlFactory.CreateHelpLabel(description);
            help.Margin = new Padding(0, 0, 0, UiSpacing.Small);
            card.Controls.Add(help);
            var button = new SettingsButton(buttonText, glyph: glyph) { Margin = Padding.Empty };
            button.Click += (_, _) => open();
            card.Controls.Add(button);
            layout.Controls.Add(card);
        }
    }

#if BETA_DIAGNOSTICS
    public event Action? StatisticsRequested;
    public event Action? RecognitionJournalRequested;
#endif
    public event Action? CrashReportsRequested;
}
