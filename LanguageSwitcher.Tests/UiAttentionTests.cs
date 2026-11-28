using LanguageSwitcher.UI;

namespace LanguageSwitcher.Tests;

internal static class UiAttentionTests
{
    internal static void HeaderOnlyShowsCompactStatus() => RunSta(() =>
    {
        foreach (var dark in new[] { false, true })
        {
            UiAppearance.SetDarkTheme(dark);
            using var host = new Form { ClientSize = new Size(900, 180) };
            using var header = new HeaderPanel { Dock = DockStyle.Top };
            host.Controls.Add(header);
            UiAppearance.Apply(host);
            host.Show();
            foreach (var state in new[] { HeaderState.Running, HeaderState.Paused })
            {
                header.SetStatus(state);
                host.PerformLayout();
                Application.DoEvents();
                var labels = Descendants(header).OfType<Label>().ToArray();
                Require(labels.Length == 1 && labels[0].Text is "Работает" or "На паузе",
                    "The settings header still duplicates product/version information.");
                Require(!Descendants(header).OfType<PictureBox>().Any(), "The redundant brand icon is still present.");
                Require(header.Height <= 36 * header.DeviceDpi / 96,
                    "The compact header retained its old empty height.");
            }
        }
    });

    internal static void StatusFollowsBadgeBackground() => RunSta(() =>
    {
        foreach (var dark in new[] { false, true })
            foreach (var scale in new[] { 1F, 2F })
            {
                UiAppearance.SetDarkTheme(dark);
                using var host = new Form { ClientSize = new Size(900, 180), BackColor = UiColors.Canvas };
                using var header = new HeaderPanel { Dock = DockStyle.Top };
                host.Controls.Add(header);
                UiAppearance.Apply(host);
                host.Show();
                if (scale != 1) host.Scale(new SizeF(scale, scale));
                host.PerformLayout();
                foreach (var state in new[] { HeaderState.Running, HeaderState.Paused, HeaderState.Running })
                {
                    header.SetStatus(state);
                    host.PerformLayout();
                    Application.DoEvents();
                    var label = Descendants(header).OfType<Label>().Single(item => item.Text is "Работает" or "На паузе");
                    var dot = Descendants(header).OfType<StatusIndicator>().Single();
                    Require(label.BackColor.A == 0 || label.BackColor.ToArgb() == label.Parent!.BackColor.ToArgb(),
                        $"Status text has a stale opaque background: dark={dark}, state={state}.");
                    Require(label.Parent!.ClientRectangle.Contains(label.Bounds) && label.Size == label.PreferredSize,
                        "Status text is clipped by its badge.");
                    Require(Math.Abs(dot.Top * 2 + dot.Height - label.Top * 2 - label.Height) <= 1,
                        "Status text and dot are not vertically centered.");
                }
                var output = Path.Combine(Path.GetTempPath(), "attention-review");
                Directory.CreateDirectory(output);
                Require(header.Width > 0 && header.Height > 0, $"Header has no drawable area: {header.Size}.");
                using var picture = new Bitmap(header.Width, header.Height);
                header.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size));
                picture.Save(Path.Combine(output, $"status-{(dark ? "dark" : "light")}-{scale:0}.png"));
            }
    });

    internal static void PendingCountUsesAttentionOnlyAboveZero() => RunSta(() =>
    {
        foreach (var scale in new[] { 1F, 2F })
        {
            using var host = new Form { ClientSize = new Size(900, 750), Font = new Font("Segoe UI", 10F) };
            using var suggestions = new SuggestionsSettingsControl();
            host.Controls.Add(suggestions);
            host.Show();
            if (scale != 1) host.Scale(new SizeF(scale, scale));
            foreach (var dark in new[] { false, true })
            {
                UiAppearance.SetDarkTheme(dark);
                UiAppearance.Apply(host);
                foreach (var count in new[] { 3, 0, 12 })
                {
                    suggestions.SetCounts(active: 2, pending: count);
                    host.PerformLayout();
                    Application.DoEvents();
                    var value = Descendants(suggestions).OfType<Label>().SingleOrDefault(item => item.AccessibleName == "Требуют решения");
                    Require(value is not null, "Pending decisions have no independently styled count.");
                    Require(value!.Text == count.ToString(), "Pending count does not match its actual value.");
                    Require(value.ForeColor.ToArgb() == (count > 0 ? UiColors.Error : UiColors.SecondaryText).ToArgb(),
                        "Pending count attention does not follow zero/non-zero state.");
                    var prefix = Descendants(suggestions).OfType<Label>().Single(item => item.Text == "Требуют решения:");
                    Require(prefix.ForeColor.ToArgb() != UiColors.Error.ToArgb(), "Attention colored the whole label instead of only the count.");
                    Require(value.Parent!.ClientRectangle.Contains(value.Bounds), "Pending count is clipped.");
                    Require(value.Parent.Parent!.ClientRectangle.Contains(value.Parent.Bounds) &&
                            value.Parent.Parent.Parent!.ClientRectangle.Contains(value.Parent.Parent.Bounds),
                        "The pending-count panel extends outside its row/card.");
                    Require(value.Font.Size == prefix.Font.Size && value.Font.FontFamily.Name == prefix.Font.FontFamily.Name,
                        "The number no longer uses the same font metrics as its caption.");
                }
                var output = Path.Combine(Path.GetTempPath(), "attention-review");
                Directory.CreateDirectory(output);
                using var picture = new Bitmap(host.Width, host.Height);
                host.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size));
                picture.Save(Path.Combine(output, $"pending-{(dark ? "dark" : "light")}-{scale:0}.png"));
            }
        }
    });

    private static IEnumerable<Control> Descendants(Control control) => control.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(Descendants(child)));

    private static void RunSta(Action check)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { check(); }
            catch (Exception exception) { failure = exception; }
            finally { UiAppearance.SetDarkTheme(false); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException(failure.Message, failure);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
