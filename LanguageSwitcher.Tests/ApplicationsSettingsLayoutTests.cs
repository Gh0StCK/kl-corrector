using LanguageSwitcher.UI;

namespace LanguageSwitcher.Tests;

internal static class ApplicationsSettingsLayoutTests
{
    public static void ActionsFitAfterScalingAndResizing(string? captureDirectory = null)
    {
        foreach (var scale in new[] { 1F, 1.25F, 1.5F, 2F })
        {
            using var font = new Font("Segoe UI", 9.5F);
            using var form = new Form
            {
                AutoScaleMode = AutoScaleMode.None,
                ClientSize = new Size(790, 1000),
                Font = font,
                ShowInTaskbar = false,
                Opacity = 0
            };
            using var applications = new ApplicationsSettingsControl();
            form.Controls.Add(applications);
            form.Show();
            Application.DoEvents();
            form.Scale(new SizeF(scale, scale));
            using var scaledFont = new Font("Segoe UI", 9.5F * scale);
            form.Font = scaledFont;
            var buttons = Descendants(applications).OfType<Button>()
                .Where(button => button.Text is "Добавить профиль" or "Удалить настройки")
                .ToArray();
            if (buttons.Length != 2)
                throw new InvalidOperationException("Application profile actions are missing.");
            var searchFrame = Descendants(applications).OfType<TextBox>()
                .Single(control => control.AccessibleName == "Поиск по профилям приложений").Parent!;
            var filter = Descendants(applications).OfType<ComboBox>()
                .Single(control => control.AccessibleName == "Фильтр доступа");

            foreach (var width in new[] { 790, 520, 900, 520 })
            {
                form.ClientSize = new Size(width, 1000);
                Layout(form);
                Application.DoEvents();
                Layout(form);
                var bounds = buttons.Select(button => new Rectangle(
                    form.PointToClient(button.PointToScreen(Point.Empty)), button.Size)).ToArray();
                for (var index = 0; index < buttons.Length; index++)
                {
                    var button = buttons[index];
                    var card = button.Parent!.Parent!;
                    var inCard = new Rectangle(card.PointToClient(button.PointToScreen(Point.Empty)), button.Size);
                    if (!form.ClientRectangle.Contains(bounds[index]) || !card.ClientRectangle.Contains(inCard))
                        throw new InvalidOperationException(
                            $"scale={scale}, width={width}: '{button.Text}' outside the application card " +
                            $"(button={bounds[index]}, inCard={inCard}, card={card.ClientRectangle}).");
                    if (!button.Parent.ClientRectangle.Contains(button.Bounds))
                        throw new InvalidOperationException($"scale={scale}: action is clipped by its row.");
                    var textWidth = TextRenderer.MeasureText(button.Text, button.Font, Size.Empty,
                        TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                    if (button.ClientSize.Width - button.Padding.Horizontal < textWidth)
                        throw new InvalidOperationException($"scale={scale}: action text is clipped.");
                }
                if (bounds[0].IntersectsWith(bounds[1]))
                    throw new InvalidOperationException($"scale={scale}, width={width}: application actions overlap.");
                if (width == 900 && bounds[0].Top != bounds[1].Top)
                    throw new InvalidOperationException($"scale={scale}: application actions did not return to one row.");
                if (width == 900)
                {
                    var searchCenter = form.PointToClient(searchFrame.PointToScreen(new Point(0, searchFrame.Height / 2)));
                    var filterCenter = form.PointToClient(filter.PointToScreen(new Point(0, filter.Height / 2)));
                    if (Math.Abs(searchCenter.Y - filterCenter.Y) > 1)
                        throw new InvalidOperationException($"scale={scale}: search and filter centers are not aligned ({searchCenter.Y} vs {filterCenter.Y}).");
                }
                var fields = Descendants(applications)
                    .Where(control => control.Visible && (control is TextBox or ComboBox ||
                        control.AccessibleName == "Обновить обнаруженные приложения"))
                    .ToArray();
                foreach (var field in fields)
                {
                    var inForm = new Rectangle(form.PointToClient(field.PointToScreen(Point.Empty)), field.Size);
                    if (inForm.Left < 0 || inForm.Right > form.ClientSize.Width ||
                        !field.Parent!.ClientRectangle.Contains(field.Bounds) || field.Width < 80)
                        throw new InvalidOperationException(
                            $"scale={scale}, width={width}: '{field.AccessibleName}' is clipped ({inForm}).");
                    for (var ancestor = field.Parent; ancestor is not null && ancestor != applications;
                         ancestor = ancestor.Parent)
                    {
                        var inAncestor = new Rectangle(
                            ancestor.PointToClient(field.PointToScreen(Point.Empty)), field.Size);
                        if (!ancestor.ClientRectangle.Contains(inAncestor))
                            throw new InvalidOperationException(
                                $"scale={scale}, width={width}: '{field.AccessibleName}' is clipped by " +
                                $"{ancestor.GetType().Name} ({inAncestor} outside {ancestor.ClientRectangle}).");
                    }
                }
            }
            if (captureDirectory is not null)
            {
                System.IO.Directory.CreateDirectory(captureDirectory);
                using var bitmap = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                bitmap.Save(System.IO.Path.Combine(captureDirectory, $"applications-{scale * 100:0}-narrow.png"),
                    System.Drawing.Imaging.ImageFormat.Png);
            }
            form.ClientSize = new Size(450, 226);
            Layout(form);
            Application.DoEvents();
            Layout(form);
            var grid = Descendants(applications).OfType<DataGridView>().Single();
            if (grid.Height < 80 || grid.Bottom > grid.Parent!.ClientSize.Height - grid.Parent.Padding.Bottom)
                throw new InvalidOperationException($"scale={scale}: application table collapsed or was clipped in a short window.");
        }
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void Layout(Control control)
    {
        control.PerformLayout();
        foreach (Control child in control.Controls) Layout(child);
    }
}
