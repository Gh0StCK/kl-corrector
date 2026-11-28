namespace LanguageSwitcher.UI;

internal enum UnsavedChangesChoice
{
    Save,
    Discard,
    Cancel
}

internal sealed class UnsavedChangesDialog : Form
{
    public UnsavedChangesDialog(string prompt)
    {
        Text = "KL Corrector";
        Icon = AppIconProvider.ForWindow;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(460, 145);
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
        var saveButton = UiControlFactory.CreateButton("Сохранить");
        saveButton.Click += (_, _) => Complete(
            UnsavedChangesChoice.Save,
            DialogResult.Yes);
        var discardButton =
            UiControlFactory.CreateButton("Не сохранять");
        discardButton.Click += (_, _) => Complete(
            UnsavedChangesChoice.Discard,
            DialogResult.No);
        var cancelButton = UiControlFactory.CreateButton("Отмена");
        cancelButton.DialogResult = DialogResult.Cancel;

        actions.Controls.Add(cancelButton);
        actions.Controls.Add(discardButton);
        actions.Controls.Add(saveButton);
        layout.Controls.Add(actions, 0, 1);
        Controls.Add(layout);

        AcceptButton = saveButton;
        CancelButton = cancelButton;
        UiAppearance.Apply(this);
    }

    public UnsavedChangesChoice Choice { get; private set; } =
        UnsavedChangesChoice.Cancel;

    private void Complete(
        UnsavedChangesChoice choice,
        DialogResult result)
    {
        Choice = choice;
        DialogResult = result;
        Close();
    }
}
