using Android.Content;
using Android.OS;
using Android.Print;
using Android.Provider;
using Android.Runtime;

namespace RunWise.Services;

public static partial class ReportFileService
{
    private static async Task<string> SaveToDownloadsCoreAsync(string path, string fileName)
    {
        // Android 10+: scoped storage, so go through MediaStore (no permission needed)
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            var resolver = Platform.AppContext.ContentResolver
                ?? throw new InvalidOperationException("Storage isn't available right now.");

            var values = new ContentValues();
            values.Put(MediaStore.IMediaColumns.DisplayName, fileName);
            values.Put(MediaStore.IMediaColumns.MimeType, "application/pdf");
            values.Put(MediaStore.IMediaColumns.RelativePath, Android.OS.Environment.DirectoryDownloads);
            values.Put(MediaStore.IMediaColumns.IsPending, 1);

            var uri = resolver.Insert(MediaStore.Downloads.ExternalContentUri, values)
                ?? throw new IOException("Couldn't create the file in Downloads.");
            try
            {
                await using (var output = resolver.OpenOutputStream(uri) ?? throw new IOException("Couldn't write to Downloads."))
                await using (var input = File.OpenRead(path))
                    await input.CopyToAsync(output);

                // Done writing: make it visible to other apps
                values.Clear();
                values.Put(MediaStore.IMediaColumns.IsPending, 0);
                resolver.Update(uri, values, null, null);
            }
            catch
            {
                resolver.Delete(uri, null, null);
                throw;
            }
            return $"Downloads/{fileName}";
        }

        // Android 8-9: write straight to the public folder (WRITE_EXTERNAL_STORAGE, maxSdk 29 in the manifest)
        if (await Permissions.RequestAsync<Permissions.StorageWrite>() != PermissionStatus.Granted)
            throw new UnauthorizedAccessException("Storage permission is needed to save to Downloads.");

        var dir = Android.OS.Environment.GetExternalStoragePublicDirectory(Android.OS.Environment.DirectoryDownloads)?.AbsolutePath
            ?? throw new IOException("Couldn't find the Downloads folder.");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, fileName);
        File.Copy(path, target, overwrite: true);
        return target;
    }

    private static Task PrintCoreAsync(string path, string jobName)
    {
        var activity = Platform.CurrentActivity
            ?? throw new InvalidOperationException("The app isn't in the foreground.");
        var manager = activity.GetSystemService(Context.PrintService)?.JavaCast<PrintManager>()
            ?? throw new InvalidOperationException("Printing isn't available on this device.");

        // Opens the system print dialog: pick a printer or "Save as PDF"
        manager.Print(jobName, new PdfFilePrintAdapter(path, Path.GetFileName(path)), null);
        return Task.CompletedTask;
    }

    // Hands an already-built PDF to the print framework as-is
    private sealed class PdfFilePrintAdapter : PrintDocumentAdapter
    {
        private readonly string _path;
        private readonly string _name;

        public PdfFilePrintAdapter(string path, string name)
        {
            _path = path;
            _name = name;
        }

        public override void OnLayout(PrintAttributes? oldAttributes, PrintAttributes? newAttributes,
            CancellationSignal? cancellationSignal, LayoutResultCallback? callback, Bundle? extras)
        {
            if (cancellationSignal?.IsCanceled == true)
            {
                callback?.OnLayoutCancelled();
                return;
            }

            var info = new PrintDocumentInfo.Builder(_name)
                .SetContentType(PrintContentType.Document)
                .SetPageCount(PrintDocumentInfo.PageCountUnknown)
                .Build();
            callback?.OnLayoutFinished(info, true);
        }

        public override void OnWrite(PageRange[]? pages, ParcelFileDescriptor? destination,
            CancellationSignal? cancellationSignal, WriteResultCallback? callback)
        {
            try
            {
                if (destination?.FileDescriptor == null) throw new IOException("No print destination.");
                using var output = new Java.IO.FileOutputStream(destination.FileDescriptor);
                output.Write(File.ReadAllBytes(_path));
                output.Flush();

                if (cancellationSignal?.IsCanceled == true) callback?.OnWriteCancelled();
                else callback?.OnWriteFinished(new[] { PageRange.AllPages! });
            }
            catch (Exception ex)
            {
                callback?.OnWriteFailed(ex.Message);
            }
        }
    }
}
