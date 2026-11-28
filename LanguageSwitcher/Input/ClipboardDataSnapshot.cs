using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;

namespace LanguageSwitcher.Input;

/// <summary>
/// Materializes the clipboard before Language Switcher temporarily owns it.
/// Native formats are copied without requesting auto-converted variants.
/// </summary>
internal sealed class ClipboardDataSnapshot : IDisposable
{
    private readonly List<IDisposable> _ownedData = [];

    private ClipboardDataSnapshot(IDataObject? dataObject)
    {
        DataObject = dataObject;
    }

    public IDataObject? DataObject { get; }

    public static ClipboardDataSnapshot Capture(IDataObject? source)
    {
        if (source is null)
        {
            return new ClipboardDataSnapshot(dataObject: null);
        }

        var snapshot = new DataObject();
        var result = new ClipboardDataSnapshot(snapshot);
        try
        {
            var capturedFormats = new HashSet<string>(
                StringComparer.Ordinal);
            foreach (var format in GetFormatsSafely(
                         source,
                         autoConvert: false))
            {
                if (result.TryCaptureFormat(
                        source,
                        snapshot,
                        format,
                        autoConvert: false))
                {
                    capturedFormats.Add(format);
                }
            }

            // Some Windows clipboard owners advertise a native format but
            // expose it only through IDataObject auto-conversion. A screen
            // capture is a common example. Preserve that representation when
            // the native read was unavailable instead of aborting text input.
            foreach (var format in GetFormatsSafely(
                         source,
                         autoConvert: true))
            {
                if (!capturedFormats.Contains(format) &&
                    result.TryCaptureFormat(
                        source,
                        snapshot,
                        format,
                        autoConvert: true))
                {
                    capturedFormats.Add(format);
                }
            }

            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var item in _ownedData)
        {
            item.Dispose();
        }

        _ownedData.Clear();
    }

    private static IEnumerable<string> GetFormatsSafely(
        IDataObject source,
        bool autoConvert)
    {
        try
        {
            return source
                .GetFormats(autoConvert)
                .Where(format => !string.IsNullOrWhiteSpace(format))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception exception) when (
            IsUnavailableClipboardFormat(exception))
        {
            return [];
        }
    }

    private bool TryCaptureFormat(
        IDataObject source,
        DataObject snapshot,
        string format,
        bool autoConvert)
    {
        try
        {
            var data = source.GetData(format, autoConvert);
            if (data is null)
            {
                return false;
            }

            snapshot.SetData(
                format,
                autoConvert: false,
                CloneClipboardData(data));
            return true;
        }
        catch (Exception exception) when (
            IsUnavailableClipboardFormat(exception))
        {
            return false;
        }
    }

    private static bool IsUnavailableClipboardFormat(Exception exception) =>
        exception is ExternalException or InvalidOperationException or
            NotSupportedException or IOException;

    private object CloneClipboardData(object data)
    {
        switch (data)
        {
            case Stream stream:
                {
                    var position = stream.CanSeek ? stream.Position : 0;
                    var copy = new MemoryStream();
                    try
                    {
                        if (stream.CanSeek)
                        {
                            stream.Position = 0;
                        }

                        stream.CopyTo(copy);
                        copy.Position = 0;
                    }
                    finally
                    {
                        if (stream.CanSeek)
                        {
                            stream.Position = position;
                        }
                    }

                    _ownedData.Add(copy);
                    return copy;
                }
            case Image image:
                {
                    var copy = (Image)image.Clone();
                    _ownedData.Add(copy);
                    return copy;
                }
            case Array array:
                return array.Clone();
            case ICloneable cloneable:
                return cloneable.Clone();
            default:
                // Clipboard.SetDataObject(copy: true) materializes standard
                // immutable and COM-backed values during restoration.
                return data;
        }
    }
}
