using OpenBoard.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace OpenBoard.App;

internal readonly record struct ClipboardImageFile(string Path, string FileName, bool Temporary);

internal sealed class ClipboardImagePaste
{
    public List<ClipboardImageFile> Files { get; } = new();
    public bool Unreadable { get; set; }
    public bool HasImage => Files.Count > 0 || Unreadable;

    public void DeleteTemporaries()
    {
        foreach (var file in Files) PickerPath.DeleteTemporary(file.Path, file.Temporary);
    }
}

/// <summary>
/// Reads images on the clipboard: screenshots arrive as a Bitmap stream, while copied image
/// files arrive as StorageItems. Text is handled by the editor before this is called.
/// </summary>
internal static class ClipboardImages
{
    public static async Task<ClipboardImagePaste> ReadAsync(DataPackageView content)
    {
        var paste = new ClipboardImagePaste();
        if (content.Contains(StandardDataFormats.StorageItems))
        {
            IReadOnlyList<IStorageItem> items;
            try { items = await content.GetStorageItemsAsync(); }
            catch
            {
                paste.Unreadable = true;
                return paste;
            }
            var files = items.OfType<StorageFile>().Where(file => NoteImages.IsSupportedImage(file.Name)).ToList();
            if (files.Count > 0)
            {
                foreach (var file in files)
                {
                    try
                    {
                        var local = await PickerPath.LocalAsync(file);
                        if (local is null)
                        {
                            paste.Unreadable = true;
                            continue;
                        }
                        paste.Files.Add(new ClipboardImageFile(local.Value.Path, file.Name, local.Value.Temporary));
                    }
                    catch
                    {
                        paste.Unreadable = true;
                    }
                }
                return paste;
            }
        }
        if (content.Contains(StandardDataFormats.Bitmap))
        {
            var path = Path.Combine(Path.GetTempPath(), $"openboard-paste-{Guid.NewGuid():N}.png");
            try
            {
                var reference = await content.GetBitmapAsync();
                var png = await EncodePngAsync(reference);
                if (png is null)
                {
                    paste.Unreadable = true;
                    return paste;
                }
                await File.WriteAllBytesAsync(path, png);
                paste.Files.Add(new ClipboardImageFile(path, NoteImages.PastedImageName(DateTimeOffset.Now), true));
            }
            catch
            {
                PickerPath.DeleteTemporary(path, true);
                paste.Unreadable = true;
            }
        }
        return paste;
    }

    private static async Task<byte[]?> EncodePngAsync(IRandomAccessStreamReference reference)
    {
        try
        {
            using var input = await reference.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(input);
            using var pixels = await decoder.GetSoftwareBitmapAsync();
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetSoftwareBitmap(pixels);
            await encoder.FlushAsync();
            var size = checked((uint)output.Size);
            var bytes = new byte[size];
            using var reader = new DataReader(output.GetInputStreamAt(0));
            await reader.LoadAsync(size);
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch
        {
            return null;
        }
    }
}
