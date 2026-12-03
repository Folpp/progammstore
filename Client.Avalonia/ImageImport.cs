using Avalonia.Platform.Storage;
using SkiaSharp;

namespace ProgramHub.Desktop;

internal static class ImageImport
{
    private const int MaxInputBytes = 5 * 1024 * 1024;
    public static FilePickerFileType Filter { get; } = new("PNG или JPEG") { Patterns = ["*.png", "*.jpg", "*.jpeg"] };

    public static async Task<byte[]> ReadAsync(IStorageFile file, int maxDimension, CancellationToken cancellationToken = default)
    {
        await using var stream = await file.OpenReadAsync();
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) != 0)
        {
            if (buffer.Length + read > MaxInputBytes)
                throw new InvalidDataException("Выберите изображение размером до 5 МиБ.");
            buffer.Write(chunk, 0, read);
        }

        return await Task.Run(() => Normalize(buffer.ToArray(), maxDimension), cancellationToken);
    }

    private static byte[] Normalize(byte[] bytes, int maxDimension)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg)
            || codec.Info.Width is < 1 or > 4096 || codec.Info.Height is < 1 or > 4096)
            throw new InvalidDataException("Выберите PNG или JPEG размером до 4096 × 4096 пикселей.");

        using var source = SKBitmap.Decode(codec);
        if (source is null)
            throw new InvalidDataException("Файл изображения повреждён.");

        var scale = Math.Min(1, (double)maxDimension / Math.Max(source.Width, source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        using var resized = source.Resize(new SKImageInfo(width, height), SKFilterQuality.Medium);
        using var png = resized?.Encode(SKEncodedImageFormat.Png, 100);
        return png?.ToArray() ?? throw new InvalidDataException("Не удалось подготовить изображение.");
    }
}
