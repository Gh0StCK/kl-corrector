using System.ComponentModel;
using LanguageSwitcher.Diagnostics;

namespace LanguageSwitcher.UI;

internal sealed class AboutSettingsControl : UserControl
{
    private readonly Image _applicationImage;
    private readonly RadioButton _notifyUpdates = new() { Text = "Сообщать о новой версии", AutoSize = true, Checked = true };
    private readonly RadioButton _automaticUpdates = new() { Text = "Устанавливать автоматически", AutoSize = true };
    private readonly ToolTip _updateModeTips = new();
    private readonly SettingsButton _checkUpdate = new("Проверить сейчас", glyph: DialogGlyphs.Refresh);
    private readonly SettingsButton _openRelease = new("Открыть выпуск") { Visible = false };
    private readonly Label _updateStatus = CreateInformationLabel("Проверка ещё не выполнялась.");

    public AboutSettingsControl()
    {
        Dock = DockStyle.Fill;
        AutoScroll = true;
        Margin = Padding.Empty;
        UiControlFactory.SetOwnedFont(this, UiFonts.CreateBody());

        _applicationImage = AppIconProvider.ForAbout.ToBitmap();

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100F));

        var icon = new PictureBox
        {
            Image = _applicationImage,
            Size = new Size(72, 72),
            SizeMode = PictureBoxSizeMode.CenterImage,
            Margin = new Padding(0, 0, UiSpacing.Normal, 0),
            TabStop = false
        };
        layout.Controls.Add(icon, 0, 0);

        var information = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            ColumnCount = 1,
            RowCount = 7,
            Margin = Padding.Empty
        };
        for (var row = 0; row < information.RowCount; row++)
        {
            information.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        information.Controls.Add(new Label
        {
            AutoSize = true,
            Text = "KL Corrector",
            Font = UiFonts.CreateProductTitle(SystemFonts.MessageBoxFont),
            Margin = new Padding(0, 0, 0, UiSpacing.Small)
        });
        information.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(600, 0),
            Text = "Локальное исправление текста, набранного " +
                   "в неправильной русской или английской раскладке.",
            Margin = new Padding(0, 0, 0, UiSpacing.Normal)
        });
        var version = new SettingsCard("Информация о версии", glyph: DialogGlyphs.List, spacious: false);
        version.Controls.Add(CreateInformationLabel(
            $"Версия: {AppVersionInfo.ProductVersion}"));
        version.Controls.Add(CreateInformationLabel(
            $"Сборка: {AppVersionInfo.BuildLabel}"));
        version.Controls.Add(CreateInformationLabel(
            "Статус: тестовая версия"));
        var privacy = new SettingsCard("Конфиденциальность", glyph: DialogGlyphs.Shield, spacious: false)
        {
            BackColor = UiColors.SuccessSurface
        };
        privacy.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(600, 0),
            Text = "Обработка выполняется на этом компьютере. " +
                   "Введённый текст не отправляется во внешние сервисы.",
            ForeColor = UiColors.SecondaryText,
            Margin = Padding.Empty
        });

        layout.Controls.Add(information, 1, 0);
        var page = new TableLayoutPanel
        {
            AutoSize = false,
            Dock = DockStyle.Top,
            ColumnCount = 1,
            RowCount = 3,
            Margin = Padding.Empty
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var banner = SettingsCard.Wrap(layout);
        banner.BackColor = UiColors.InformationSurface;
        banner.Padding = new Padding(UiSpacing.Information);
        banner.Margin = new Padding(0, 0, 0, UiSpacing.Small);
        page.Controls.Add(banner);
        var details = new Panel
        {
            AutoSize = false,
            Dock = DockStyle.Top,
            Margin = Padding.Empty
        };
        version.AutoSize = false;
        privacy.AutoSize = false;
        version.Dock = DockStyle.None;
        privacy.Dock = DockStyle.None;
        version.Margin = Padding.Empty;
        privacy.Margin = Padding.Empty;
        details.Controls.AddRange([version, privacy]);
        var arranging = false;
        details.Layout += (_, _) =>
        {
            if (arranging) return;
            arranging = true;
            try
            {
                var gap = UiSpacing.Small * DeviceDpi / 96;
                var width = Math.Max(1, (details.ClientSize.Width - gap) / 2);
                version.SetBounds(0, 0, width, version.Height);
                privacy.SetBounds(width + gap, 0, Math.Max(1, details.ClientSize.Width - width - gap), privacy.Height);
                foreach (var card in new[] { version, privacy })
                {
                    card.PerformLayout();
                    card.Height = card.Padding.Vertical + card.Controls.Cast<Control>()
                        .Sum(content => content.Height + content.Margin.Vertical);
                }
                details.Height = Math.Max(version.Height, privacy.Height);
            }
            finally { arranging = false; }
        };
        page.Controls.Add(details);
        var updates = new SettingsCard("Обновления", glyph: DialogGlyphs.Refresh, spacious: false)
        {
            Margin = new Padding(0, UiSpacing.Small, 0, 0)
        };
        updates.Controls.Add(CreateUpdateRow(_notifyUpdates, _automaticUpdates));
        _notifyUpdates.AccessibleDescription = "На старте только уведомляет. По кнопке установка требует подтверждения.";
        _automaticUpdates.AccessibleDescription = "Скачивает и устанавливает проверенное обновление без подтверждения.";
        _updateModeTips.SetToolTip(_notifyUpdates, _notifyUpdates.AccessibleDescription);
        _updateModeTips.SetToolTip(_automaticUpdates, _automaticUpdates.AccessibleDescription);
        var explanation = CreateInformationLabel("Наличие новой версии проверяется при запуске.");
        explanation.Dock = DockStyle.Top;
        explanation.ForeColor = UiColors.SecondaryText;
        updates.Controls.Add(explanation);
        _updateStatus.Anchor = AnchorStyles.Left;
        updates.Controls.Add(CreateUpdateRow(_checkUpdate, _openRelease, _updateStatus));
        page.Controls.Add(updates);

        _automaticUpdates.CheckedChanged += (_, _) => UpdateModeChanged?.Invoke();
        _checkUpdate.Click += (_, _) => UpdateCheckRequested?.Invoke();
        _openRelease.Click += (_, _) => ReleasePageRequested?.Invoke();
        UiControlFactory.FillScrollablePage(this, page, minimumHeight: 0,
            minimumContentHeight: () => banner.Height + banner.Margin.Vertical +
                details.Height + details.Margin.Vertical + updates.Height + updates.Margin.Vertical);
    }

    internal event Action? UpdateModeChanged;
    internal event Action? UpdateCheckRequested;
    internal event Action? ReleasePageRequested;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool AutoInstallUpdates => _automaticUpdates.Checked;

    internal void LoadUpdateMode(bool automatic, bool supportsAutomatic)
    {
        _automaticUpdates.Enabled = supportsAutomatic;
        (automatic ? _automaticUpdates : _notifyUpdates).Checked = true;
    }

    internal void ShowUpdateStatus(string text, bool checking = false, bool hasRelease = false)
    {
        _updateStatus.Text = text;
        _checkUpdate.Enabled = !checking;
        _openRelease.Visible = hasRelease;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _applicationImage.Dispose();
            _updateModeTips.Dispose();
        }

        base.Dispose(disposing);
    }

    private static Label CreateInformationLabel(string text) =>
        new()
        {
            AutoSize = true,
            Text = text,
            Margin = new Padding(0, 0, 0, 4)
        };

    private static FlowLayoutPanel CreateUpdateRow(params Control[] controls)
    {
        var row = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = Padding.Empty
        };
        row.Controls.AddRange(controls);
        return row;
    }
}
