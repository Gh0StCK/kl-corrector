namespace LanguageSwitcher.UI;

internal sealed class UnsavedChangesDialog : Form
{
    public UnsavedChangesDialog(string prompt)
    {
        Text = "Незавершённое правило — KL Corrector";
        Icon = AppIconProvider.ForWindow;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(460, 145);
        Font = UiFonts.CreateBody();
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

        var message = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Text = prompt,
            Margin = Padding.Empty
        };
        layout.Controls.Add(message, 0, 0);

        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = Padding.Empty
        };
        var discardButton = new SettingsButton("Выйти без правила", danger: true)
        {
            DialogResult = DialogResult.No
        };
        var cancelButton = new SettingsButton("Отмена");
        cancelButton.DialogResult = DialogResult.Cancel;

        actions.Controls.Add(cancelButton);
        actions.Controls.Add(discardButton);
        AcceptButton = cancelButton;
        layout.Controls.Add(actions, 0, 1);
        Controls.Add(layout);

        CancelButton = cancelButton;
        UiAppearance.Apply(this);
    }

}
