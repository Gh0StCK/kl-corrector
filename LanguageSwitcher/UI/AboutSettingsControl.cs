using LanguageSwitcher.Diagnostics;

namespace LanguageSwitcher.UI;

internal sealed class AboutSettingsControl : UserControl
{
    private readonly Image _applicationImage;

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
        var version = new SettingsCard("Информация о версии", glyph: DialogGlyphs.List);
        version.Controls.Add(CreateInformationLabel(
            $"Версия: {AppVersionInfo.ProductVersion}"));
        version.Controls.Add(CreateInformationLabel(
            $"Сборка: {AppVersionInfo.BuildLabel}"));
        version.Controls.Add(CreateInformationLabel(
            "Статус: тестовая версия"));
        var privacy = new SettingsCard("Конфиденциальность", glyph: DialogGlyphs.Shield)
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
            RowCount = 2,
            Margin = Padding.Empty
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var banner = SettingsCard.Wrap(layout);
        banner.BackColor = UiColors.InformationSurface;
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
        UiControlFactory.FillScrollablePage(this, page, minimumHeight: 0,
            minimumContentHeight: () => banner.Height + banner.Margin.Vertical +
                details.Height + details.Margin.Vertical);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _applicationImage.Dispose();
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
}
