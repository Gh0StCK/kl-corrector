namespace LanguageSwitcher.Tests;

internal static class LiveClipboardFixture
{
    public static void VerifyFromAnotherSta(string kind)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { Verify(kind); }
            catch (Exception exception) { failure = exception; }
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(3)))
            throw new TimeoutException("The clipboard fixture cannot be read from another STA.");
        if (failure is not null)
            throw new InvalidOperationException("The clipboard fixture is not transferable between STA threads.", failure);
    }

    public static void Publish(string kind)
    {
        using var image = new Bitmap(3, 2);
        image.SetPixel(1, 1, Color.Red);
        var data = new DataObject();
        data.SetData(DataFormats.Bitmap, true, image);
        using var binary = new System.IO.MemoryStream([1, 2, 3, 4]);
        if (kind == "composite")
        {
            data.SetData(DataFormats.UnicodeText, false, "composite clipboard fixture");
            data.SetData(DataFormats.Html, false, "<html><body>fixture</body></html>");
            data.SetData(DataFormats.FileDrop, false, new[] { @"C:\LanguageSwitcher-Test\fixture.txt" });
            data.SetData("LanguageSwitcher.Test.Binary", false, binary);
        }
        Clipboard.SetDataObject(data, copy: true);
    }

    public static void Verify(string kind)
    {
        using var image = Clipboard.GetImage();
        if (image is null || image.Width != 3 || image.Height != 2)
            throw new InvalidOperationException("Clipboard image is missing or has changed size; formats=" +
                string.Join(',', Clipboard.GetDataObject()?.GetFormats(false) ?? []));
        using var bitmap = new Bitmap(image);
        if (bitmap.GetPixel(1, 1).ToArgb() != Color.Red.ToArgb())
            throw new InvalidOperationException("Clipboard image pixels were changed.");
        if (kind != "composite") return;
        var data = Clipboard.GetDataObject() ?? throw new InvalidOperationException("Clipboard is empty.");
        if (data.GetData(DataFormats.UnicodeText, false) as string != "composite clipboard fixture" ||
            data.GetData(DataFormats.Html, false) as string != "<html><body>fixture</body></html>")
            throw new InvalidOperationException("Composite clipboard text/HTML was changed.");
        if (data.GetData(DataFormats.FileDrop, false) is not string[] { Length: 1 } files ||
            files[0] != @"C:\LanguageSwitcher-Test\fixture.txt")
            throw new InvalidOperationException("Clipboard file list was changed.");
        if (data.GetData("LanguageSwitcher.Test.Binary", false) is not System.IO.Stream stream)
            throw new InvalidOperationException("Custom clipboard format was lost.");
        using var bytes = new System.IO.MemoryStream();
        stream.CopyTo(bytes);
        if (!bytes.ToArray().SequenceEqual(new byte[] { 1, 2, 3, 4 }))
            throw new InvalidOperationException("Custom clipboard data was changed.");
    }
}
