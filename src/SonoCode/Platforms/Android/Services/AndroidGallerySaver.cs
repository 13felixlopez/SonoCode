using Android.Content;
using Android.OS;
using Android.Provider;
using SonoCode.Core.Interfaces;
using AndroidEnv = Android.OS.Environment;

namespace SonoCode.Platforms.Android.Services;

public sealed class AndroidGallerySaver : IGallerySaver
{
    public async Task<string> SavePngToGalleryAsync(byte[] pngBytes, string fileName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        var safeName = string.IsNullOrWhiteSpace(fileName) ? $"SonoCode_{DateTime.Now:yyyyMMdd_HHmmss}.png" : fileName;
        if (!safeName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            safeName += ".png";

        var context = global::Android.App.Application.Context;
        var resolver = context.ContentResolver
            ?? throw new InvalidOperationException("No se pudo acceder al almacenamiento multimedia de Android.");

        if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
        {
            using var values = new ContentValues();
            values.Put(MediaStore.IMediaColumns.DisplayName, safeName);
            values.Put(MediaStore.IMediaColumns.MimeType, "image/png");
            values.Put(MediaStore.IMediaColumns.RelativePath, $"{AndroidEnv.DirectoryPictures}/SonoCode");
            values.Put(MediaStore.IMediaColumns.IsPending, 1);

            var uri = resolver.Insert(MediaStore.Images.Media.ExternalContentUri!, values)
                ?? throw new IOException("No se pudo crear el archivo PNG en la galería.");

            try
            {
                using (var stream = resolver.OpenOutputStream(uri) ?? throw new IOException("No se pudo abrir flujo de escritura."))
                {
                    await stream.WriteAsync(pngBytes, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                }

                values.Clear();
                values.Put(MediaStore.IMediaColumns.IsPending, 0);
                resolver.Update(uri, values, null, null);
                return $"Pictures/SonoCode/{safeName}";
            }
            catch
            {
                resolver.Delete(uri, null, null);
                throw;
            }
        }
        else
        {
            var picturesDir = AndroidEnv.GetExternalStoragePublicDirectory(AndroidEnv.DirectoryPictures)?.AbsolutePath
                ?? FileSystem.AppDataDirectory;
            var folder = Path.Combine(picturesDir, "SonoCode");
            Directory.CreateDirectory(folder);
            var fullPath = Path.Combine(folder, safeName);
            await File.WriteAllBytesAsync(fullPath, pngBytes, cancellationToken);
            return fullPath;
        }
    }
}
