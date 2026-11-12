using Microsoft.Maui.ApplicationModel.DataTransfer;
using RunWise.Models;

namespace RunWise.Services;

// Share button flow: asks how to share, then opens the system share sheet with an image card or text
public static class RunSharer
{
    private const string WithMap = "Image with route map";
    private const string WithoutMap = "Image without map";
    private const string ImageOnly = "Image";
    private const string TextOnly = "Text only";

    public static ShareCardData ToCardData(RunSession run, bool includeRoute, int? avgHeartRate = null) => new(
        run.DistanceKm,
        run.Duration,
        RunSession.FormatPace(run.DistanceKm, run.Duration),
        run.Calories,
        avgHeartRate ?? run.AvgHeartRate,
        run.ElevationGainMeters,
        run.LocalStartTime,
        includeRoute ? run.RoutePoints.Select(p => (p.Latitude, p.Longitude)).ToList() : null);

    // avgHeartRate: pass one when the page has a fresher value from Health Connect than the saved run
    public static async Task ShareAsync(Page page, RunSession run, int? avgHeartRate = null)
    {
        try
        {
            // The map shows where the run started and ended, often home, so it's a choice
            var options = run.RoutePoints.Count >= 2
                ? new[] { WithMap, WithoutMap, TextOnly }
                : new[] { ImageOnly, TextOnly };
            var choice = await page.DisplayActionSheetAsync("Share run", "Cancel", null, options);
            if (choice is null || !options.Contains(choice)) return;

            var data = ToCardData(run, includeRoute: choice == WithMap, avgHeartRate);
            var caption = RunShareCard.Caption(data);

            if (choice == TextOnly)
            {
                await Share.RequestAsync(new ShareTextRequest { Title = "Share run", Text = caption });
                return;
            }

            var png = await Task.Run(() => RunShareCard.RenderPng(data));
            var path = Path.Combine(FileSystem.CacheDirectory, $"RunWise_{run.LocalStartTime:yyyyMMdd_HHmm}.png");
            await File.WriteAllBytesAsync(path, png);
            await Share.RequestAsync(new ShareFileRequest { Title = caption, File = new ShareFile(path, "image/png") });
        }
        catch (Exception ex)
        {
            await page.DisplayAlertAsync("Couldn't share run", ex.Message, "OK");
        }
    }
}
