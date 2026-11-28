namespace LanguageSwitcher.UI;

internal sealed class SuggestionsSettingsControl : UserControl
{
    private readonly Label _active = new();
    private readonly Label _pending = new() { AccessibleName = "Требуют решения" };

    public SuggestionsSettingsControl()
    {
        Dock = DockStyle.Fill;
        AutoScroll = true;
        Margin = Padding.Empty;
        UiControlFactory.SetOwnedFont(this, UiFonts.CreateBody());

        var card = new SettingsCard("Предложения по исправлению", glyph: DialogGlyphs.Person)
        {
            Dock = DockStyle.Top
        };
        var counts = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, UiSpacing.Small)
        };
        var pending = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0, 0, UiSpacing.Small, 0)
        };
        pending.Controls.Add(new Label
        {
            AutoSize = true,
            Text = "Требуют решения:",
            ForeColor = UiColors.SecondaryText,
            Margin = new Padding(0, 0, 3, 0)
        });
        _pending.AutoSize = true;
        _pending.Margin = Padding.Empty;
        pending.Controls.Add(_pending);
        counts.Controls.Add(pending);

        _active.AutoSize = true;
        _active.ForeColor = UiColors.SecondaryText;
        _active.Margin = Padding.Empty;
        counts.Controls.Add(_active);
        card.Controls.Add(counts);

        var open = new SettingsButton("Открыть предложения…", glyph: DialogGlyphs.Person)
        {
            Margin = new Padding(0, 0, 0, UiSpacing.Small)
        };
        open.Click += (_, _) => OpenRequested?.Invoke();
        card.Controls.Add(open);
        card.Controls.Add(UiControlFactory.CreateHelpLabel(
            "Программа сохраняет примеры ручных исправлений и отмен на этом компьютере. " +
            "Предложенное правило начинает действовать только после подтверждения."));
        Controls.Add(card);
        SetCounts(active: 0, pending: 0);
    }

    public event Action? OpenRequested;

    public void SetCounts(int active, int pending)
    {
        _active.Text = $"Активных правил: {active}";
        _pending.Text = pending.ToString();
        _pending.ForeColor = pending > 0 ? UiColors.Error : UiColors.SecondaryText;
    }
}
