using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace RunWise.Services;

// Saves a generated PDF to the phone's Downloads folder or sends it to the system print dialog
public static partial class ReportFileService
{
    // Returns where the file ended up, for the confirmation message
    public static Task<string> SaveToDownloadsAsync(string path, string fileName) => SaveToDownloadsCoreAsync(path, fileName);

    public static Task PrintAsync(string path, string jobName) => PrintCoreAsync(path, jobName);

    private const string DownloadOption = "Download PDF";
    private const string PrintOption = "Print";
    private const string ShareOption = "Share PDF";

    // Asks Download / Print / Share, builds the PDF with writePdf(path) off the UI thread, then does it.
    // Returns false when the user cancelled.
    public static async Task<bool> ExportAsync(Page page, string sheetTitle, string fileName, string jobName, Action<string> writePdf)
    {
        var choice = await page.DisplayActionSheetAsync(sheetTitle, "Cancel", null, DownloadOption, PrintOption, ShareOption);
        if (choice is not (DownloadOption or PrintOption or ShareOption)) return false;

        try
        {
            var path = Path.Combine(FileSystem.CacheDirectory, fileName);
            await Task.Run(() => writePdf(path));

            switch (choice)
            {
                case DownloadOption:
                    var where = await SaveToDownloadsAsync(path, fileName);
                    await page.DisplayAlertAsync("PDF saved", $"Saved to {where}", "OK");
                    break;
                case PrintOption:
                    await PrintAsync(path, jobName);
                    break;
                default:
                    await ShareAsync(path, jobName);
                    break;
            }
        }
        catch (Exception ex)
        {
            await page.DisplayAlertAsync("Export failed", ex.Message, "OK");
        }
        return true;
    }

    public static Task ShareAsync(string path, string title) =>
        Share.Default.RequestAsync(new ShareFileRequest { Title = title, File = new ShareFile(path, "application/pdf") });

#if !ANDROID
    // No Downloads folder or print service wired up here: hand the file to the share sheet instead
    private static async Task<string> SaveToDownloadsCoreAsync(string path, string fileName)
    {
        await ShareAsync(path, fileName);
        return "the location you chose";
    }

    private static Task PrintCoreAsync(string path, string jobName) => ShareAsync(path, jobName);
#endif
}
