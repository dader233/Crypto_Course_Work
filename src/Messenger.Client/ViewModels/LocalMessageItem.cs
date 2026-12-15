using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Messenger.Client.LocalStorage;

namespace Messenger.Client.ViewModels;

public sealed class LocalMessageItem
{
    private LocalMessageItem(
        LocalMessageRecord record,
        ImageSource? imagePreview)
    {
        Record = record;
        ImagePreview = imagePreview;
    }

    public LocalMessageRecord Record { get; }

    public ImageSource? ImagePreview { get; }

    public bool HasImage => ImagePreview is not null;

    public bool IsFile => Record.Kind == LocalMessageKind.File;

    public string FileName => Record.FileName ?? "файл";

    public string DisplayText
    {
        get
        {
            string sender = Record.IsOutgoing ? "Вы" : "Собеседник";
            return Record.Kind == LocalMessageKind.Text
                ? $"{sender}: {Record.Text}"
                : Record.IsOutgoing
                    ? $"{sender} отправили файл: {FileName}"
                    : $"{sender} отправил файл: {FileName}";
        }
    }

    public bool CanSave =>
        Record.Kind == LocalMessageKind.File
        && !Record.IsOutgoing
        && !string.IsNullOrWhiteSpace(Record.LocalPath)
        && File.Exists(Record.LocalPath);

    public static LocalMessageItem FromRecord(LocalMessageRecord record)
    {
        ImageSource? preview = null;
        if (record.Kind == LocalMessageKind.File
            && record.ContentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true
            && !string.IsNullOrWhiteSpace(record.LocalPath)
            && File.Exists(record.LocalPath))
        {
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 320;
                bitmap.UriSource = new Uri(record.LocalPath, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                preview = bitmap;
            }
            catch (Exception exception) when (
                exception is IOException
                    or FileFormatException
                    or COMException
                    or ArgumentException
                    or NotSupportedException
                    or UnauthorizedAccessException)
            {
                preview = null;
            }
        }

        return new LocalMessageItem(record, preview);
    }
}
