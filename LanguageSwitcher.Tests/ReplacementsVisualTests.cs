using LanguageSwitcher.Core.Rules;
using LanguageSwitcher.UI;
using System.Reflection;

namespace LanguageSwitcher.Tests;

internal static class ReplacementsVisualTests
{
    internal static void FramedInputsKeepNamesAndFocus() => RunSta(() =>
    {
        using var host = new Form { ClientSize = new Size(800, 590) };
        using var page = new ReplacementsSettingsControl();
        host.Controls.Add(page);
        host.Show();
        Application.DoEvents();
        var inputs = Descendants(page).OfType<TextBox>().ToArray();
        Require(inputs.Length == 2, "The replacement editor must expose both input fields.");
        var problems = new List<string>();
        var names = new[] { "Если введено", "Заменить на" };
        for (var index = 0; index < inputs.Length; index++)
        {
            var input = inputs[index];
            if (input.AccessibilityObject.Name != names[index]) problems.Add("The framed input lost its accessible label.");
            host.ActiveControl = null;
            typeof(Control).GetMethod("OnMouseDown", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(input.Parent, [new MouseEventArgs(MouseButtons.Left, 1, 2, 2, 0)]);
            if (!input.Focused) problems.Add("Clicking the input frame does not focus its editor.");
        }
        Require(problems.Count == 0, string.Join(" ", problems.Distinct()));
    });

    internal static void EditorRemainsComfortableAndContained() => RunSta(() =>
    {
        foreach (var dark in new[] { false, true })
            foreach (var scale in new[] { 1F, 1.25F, 1.5F, 2F })
                foreach (var width in new[] { 800, 480 })
                {
                    UiAppearance.SetDarkTheme(dark);
                    using var host = new Form
                    {
                        ClientSize = new Size(width, 590),
                        Font = new Font("Segoe UI", 10F),
                        BackColor = UiColors.Canvas
                    };
                    using var page = new ReplacementsSettingsControl();
                    host.Controls.Add(page);
                    UiAppearance.Apply(host);
                    host.Show();
                    if (scale != 1) host.Scale(new SizeF(scale, scale));
                    host.PerformLayout();
                    Application.DoEvents();
                    var inputs = Descendants(page).OfType<TextBox>().ToArray();
                    foreach (var input in inputs)
                    {
                        Require(input.Parent!.Height >= 32 * scale && input.Parent is SettingsCard,
                            $"Replacement input still has a cramped native frame: dark={dark}, scale={scale}, width={width}, frame={input.Parent.Size}, input={input.Size}.");
                        Require(input.Parent.ClientRectangle.Contains(input.Bounds), "Replacement input is clipped.");
                        Require(!input.Multiline, "Framing must not change single-line Enter behavior.");
                    }
                    foreach (var button in Descendants(page).OfType<Button>())
                    {
                        Require(button.Height >= 34 * scale, "Replacement action is too small.");
                        Require(button.Parent!.ClientRectangle.Contains(button.Bounds), "Replacement action is clipped.");
                        if (button.Text == "Добавить замену")
                        {
                            using var picture = new Bitmap(host.Width, host.Height);
                            host.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size));
                            var origin = button.PointToScreen(Point.Empty) - (Size)host.Location;
                            var textPixels = 0;
                            for (var x = button.Width / 3; x < button.Width - 5; x++)
                                for (var y = 5; y < button.Height - 5; y++)
                                {
                                    var pixel = picture.GetPixel(origin.X + x, origin.Y + y);
                                    if (pixel.R > 190 && pixel.G > 190 && pixel.B > 190) textPixels++;
                                }
                            Require(textPixels > 50, $"Primary action text disappeared: dark={dark}, scale={scale}, pixels={textPixels}.");
                        }
                    }
                    Save(host, $"{(dark ? "dark" : "light")}-{width}-{scale:0.00}-empty");
                    page.LoadRules([new UserCorrectionRule("ghbdtn", "привет"), new UserCorrectionRule("руддщ", "hello")]);
                    Application.DoEvents();
                    Save(host, $"{(dark ? "dark" : "light")}-{width}-{scale:0.00}-rows");
                }
    });

    private static void Save(Form host, string name)
    {
        var output = Path.Combine(Path.GetTempPath(), "replacements-reference-final");
        Directory.CreateDirectory(output);
        using var picture = new Bitmap(host.Width, host.Height);
        host.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size));
        picture.Save(Path.Combine(output, name + ".png"));
    }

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
