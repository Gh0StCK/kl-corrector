namespace LanguageSwitcher.UI;

internal enum UnverifiedInputChoice
{
    Block,
    Later,
    Allow
}

internal sealed class UnverifiedInputDialog : Form
{
    public UnverifiedInputDialog(
        string applicationName,
        string? executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationName);
        var canAllow = !string.IsNullOrWhiteSpace(executablePath);

        Text = $"Разрешить работу в {applicationName}?";
        Icon = AppIconProvider.ForWindow;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(620, canAllow ? 245 : 285);
        Font = new Font("Segoe UI", 9.5F);
        Padding = new Padding(UiSpacing.Large);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var message =
            $"KL Corrector не смог определить безопасность активного поля в {applicationName}." +
            Environment.NewLine + Environment.NewLine +
            "После разрешения программа сможет исправлять текст в неопределённых полях " +
            "этого приложения. Поля, распознанные как парольные, останутся защищены." +
            Environment.NewLine + Environment.NewLine +
            (canAllow
                ? $"Файл: {executablePath}"
                : "Файл приложения не определён. Разрешение недоступно; " +
                  "можно заблокировать приложение или отложить решение.");

        layout.Controls.Add(new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Text = message,
            TextAlign = ContentAlignment.TopLeft,
            Margin = Padding.Empty
        });

        var actions = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            Margin = Padding.Empty
        };
        actions.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100F));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var allow = UiControlFactory.CreateButton("Разрешить");
        allow.Enabled = canAllow;
        allow.Click += (_, _) => Complete(
            UnverifiedInputChoice.Allow,
            DialogResult.Yes);
        var block = UiControlFactory.CreateButton("Блокировать");
        block.Click += (_, _) => Complete(
            UnverifiedInputChoice.Block,
            DialogResult.No);
        var later = UiControlFactory.CreateButton("Не сейчас");
        later.DialogResult = DialogResult.Cancel;

        allow.Margin = new Padding(0, 0, UiSpacing.Small, 0);
        block.Margin = new Padding(0, 0, UiSpacing.Small, 0);
        later.Margin = Padding.Empty;
        actions.Controls.Add(allow, 1, 0);
        actions.Controls.Add(block, 2, 0);
        actions.Controls.Add(later, 3, 0);
        layout.Controls.Add(actions, 0, 1);
        Controls.Add(layout);

        AcceptButton = later;
        CancelButton = later;
        UiAppearance.Apply(this);
    }

    public UnverifiedInputChoice Choice { get; private set; } =
        UnverifiedInputChoice.Later;

    private void Complete(
        UnverifiedInputChoice choice,
        DialogResult result)
    {
        Choice = choice;
        DialogResult = result;
        Close();
    }
}
