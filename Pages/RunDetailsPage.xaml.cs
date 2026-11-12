using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Controls;
using PdfSharpCore.Drawing;
using PdfSharpCore.Pdf;
using RunWise.Controls;
using RunWise.Models;
using RunWise.Services;
using SkiaSharp;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace RunWise.Pages;

[QueryProperty(nameof(RunId), "runId")]
public partial class RunDetailsPage : ContentPage
{
    private RunSession? _run;
    private readonly RunTrackerService _runService;
    private readonly HeartRateService _heartRate = new HeartRateService();
    private readonly RunHeartRateChartDrawable _chart = new RunHeartRateChartDrawable();
    private string? _runIdValue;

    public RunDetailsPage()
    {
        InitializeComponent();
        _runService = IPlatformApplication.Current?.Services.GetService<RunTrackerService>() ?? new RunTrackerService();
        HeartRateChart.Drawable = _chart;
        BindingContext = this;
    }

    public string RunId
    {
        set
        {
            _runIdValue = value;
            if (!string.IsNullOrEmpty(value))
                _ = LoadRunAsync(value);
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        // If we have a run id stored, reload the run to reflect any edits
        if (!string.IsNullOrEmpty(_runIdValue))
        {
            await LoadRunAsync(_runIdValue);
        }
    }

    public DateTime StartTime => _run?.StartTime ?? DateTime.Now;
    // Editable bindings
    public DateTime StartDate { get; set; } = DateTime.Now.Date;
    public TimeSpan StartTimeOfDay { get; set; } = DateTime.Now.TimeOfDay;
    // Display distance with two decimal places for the large header (0.00 format)
    public string DistanceFormatted => _run != null ? _run.DistanceFormatted.ToString("0.00") : "0.00";
    public string DurationFormatted => _run?.DurationFormatted ?? "00:00:00";
    public string AveragePaceFormatted => _run?.AveragePaceFormatted ?? "0 km/h";
    public string AveragePaceMinPerKmFormatted => _run?.AveragePaceMinPerKmFormatted ?? "--:-- /km";
    public string CaloriesDisplay => _run != null ? $"{_run.Calories} kcal" : "0 kcal";
    public string StepsDisplay => _run != null ? _run.Steps.ToString() : "0";
    // runs recorded before max speed was saved have no data, so show "--"
    public string MaxSpeedDisplay => _run?.MaxSpeedKmh is double s ? $"{s:0.##} km/h" : "--";
    public string HeaderText => _run != null ? $"DISTANCE · {_run.LocalStartTime:MMM dd, yyyy}".ToUpperInvariant() : "DISTANCE";

    // e.g. "6:12 AM – 6:41 AM"; the end includes any paused time
    public string TimeRangeText
    {
        get
        {
            if (_run == null) return "";
            var start = _run.LocalStartTime;
            var end = _run.EndTime is DateTime e && e > _run.StartTime
                ? ToLocal(e)
                : start + _run.Duration;
            return $"{start:h:mm tt} – {end:h:mm tt}";
        }
    }

    // Heart rate card
    public bool HasHeartRate { get; private set; }
    public bool NoHeartRate => !HasHeartRate;
    public string HeartRateMessage { get; private set; } = "Loading heart rate…";
    public string AvgBpmText { get; private set; } = "--";
    public string MaxBpmText { get; private set; } = "--";
    public string MinBpmText { get; private set; } = "--";

    private async Task LoadRunAsync(string id)
    {
        _run = await _runService.GetRunByIdAsync(id);
        if (_run != null)
        {
            var local = ToLocal(_run.StartTime);
            StartDate = local.Date;
            StartTimeOfDay = local.TimeOfDay;
            OnPropertyChanged(nameof(StartDate));
            OnPropertyChanged(nameof(StartTimeOfDay));
        }
        OnPropertyChanged(nameof(StartTime));
        OnPropertyChanged(nameof(DistanceFormatted));
        OnPropertyChanged(nameof(DurationFormatted));
        OnPropertyChanged(nameof(AveragePaceFormatted));
        OnPropertyChanged(nameof(AveragePaceMinPerKmFormatted));
        OnPropertyChanged(nameof(CaloriesDisplay));
        OnPropertyChanged(nameof(StepsDisplay));
        OnPropertyChanged(nameof(MaxSpeedDisplay));
        OnPropertyChanged(nameof(HeaderText));
        OnPropertyChanged(nameof(TimeRangeText));

        if (_run != null) await LoadHeartRateAsync(_run);
    }

    private async Task LoadHeartRateAsync(RunSession run)
    {
        var readings = new List<HeartRateReading>();
        string message;
        try
        {
            if (!await _heartRate.CanReadAsync())
                message = "Connect Health Connect on the Heart rate page to see your heart rate for this run.";
            else
            {
                readings = await _heartRate.ReadRunHeartRateAsync(run);
                message = "No heart rate was recorded during this run. Wear your watch while running to see it here.";
            }
        }
        catch (Exception ex)
        {
            message = "Couldn't read heart rate: " + ex.Message;
        }

        // Store the stats with the run once Health Connect has them (watches can sync after the run ends)
        if (HeartRateService.ApplyStats(run, readings))
            _ = _runService.SaveHeartRateAsync(run);

        // Without Health Connect access the stats saved with the run still show
        HasHeartRate = readings.Count > 0;
        HeartRateMessage = message;
        AvgBpmText = run.AvgHeartRate?.ToString() ?? "--";
        MaxBpmText = run.MaxHeartRate?.ToString() ?? "--";
        MinBpmText = run.MinHeartRate?.ToString() ?? "--";

        var start = run.LocalStartTime;
        _chart.Points = readings.Select(r => ((r.Time - start).TotalSeconds, r.Bpm)).ToList();
        _chart.DurationSeconds = run.Duration.TotalSeconds;
        HeartRateChart.Invalidate();

        OnPropertyChanged(nameof(HasHeartRate));
        OnPropertyChanged(nameof(NoHeartRate));
        OnPropertyChanged(nameof(HeartRateMessage));
        OnPropertyChanged(nameof(AvgBpmText));
        OnPropertyChanged(nameof(MaxBpmText));
        OnPropertyChanged(nameof(MinBpmText));
    }

    private DateTime ToLocal(DateTime dt)
    {
        if (dt.Kind == DateTimeKind.Local) return dt;
        if (dt.Kind == DateTimeKind.Utc) return dt.ToLocalTime();
        return DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime();
    }

    private async void OnSaveClicked(object sender, EventArgs e)
    {
        if (_run == null) return;

        // Combine local date/time and convert to UTC for storage
        var combinedLocal = DateTime.SpecifyKind(StartDate.Date + StartTimeOfDay, DateTimeKind.Local);
        _run.StartTime = combinedLocal.ToUniversalTime();
        if (_run.Duration > TimeSpan.Zero)
            _run.EndTime = _run.StartTime + _run.Duration;

        try
        {
            await _runService.UpdateRunAsync(_run);
            // Navigate back to history
            await Shell.Current.GoToAsync("..");
        }
        catch (Exception ex)
        {
            await DisplayAlert("Error", "Failed to save run: " + ex.Message, "OK");
        }
    }

    private async void OnExportPdfClicked(object sender, EventArgs e)
    {
        //if (_run == null) return;

        //try
        //{
        //    var fileName = $"Run_{_run.StartTime:yyyyMMdd_HHmm}_{_run.Id}.pdf";
        //    var cachePath = Path.Combine(FileSystem.CacheDirectory, fileName);

        //    GenerateRunPdf(_run, cachePath);

        //    var request = new ShareFileRequest
        //    {
        //        Title = "Export Run",
        //        File = new ShareFile(cachePath)
        //    };

        //    await Share.RequestAsync(request);
        //}
        //catch (Exception ex)
        //{
        //    await DisplayAlert("Export failed", ex.Message, "OK");
        //}
        if (_run == null) return;

        try
        {
            var fileName = $"Run_{_run.StartTime:yyyyMMdd_HHmm}_{_run.Id}.pdf";
            var cachePath = Path.Combine(FileSystem.CacheDirectory, fileName);

            GenerateRunPdf(_run, cachePath);

            // Save a copy to the public Downloads folder
            var downloadsPath = Path.Combine(
                Android.OS.Environment.GetExternalStoragePublicDirectory(
                    Android.OS.Environment.DirectoryDownloads).AbsolutePath,
                fileName);

            File.Copy(cachePath, downloadsPath, true);

            // Also offer the share sheet, using the cache copy
            var request = new ShareFileRequest
            {
                Title = "Export Run",
                File = new ShareFile(cachePath)
            };

            await Share.RequestAsync(request);

            await DisplayAlert("Saved", $"PDF saved to Downloads:\n{downloadsPath}", "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert("Export failed", ex.Message, "OK");
        }
    }

    private void GenerateRunPdf(RunSession run, string path)
    {
        int width = 800, height = 400;

        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);

        // Fonts (size + typeface now live on SKFont, not SKPaint)
        using var titleTypeface = SKTypeface.FromFamilyName("sans-serif", SKFontStyle.Bold);
        using var titleFont = new SKFont(titleTypeface, 28);
        using var bodyFont = new SKFont(SKTypeface.FromFamilyName("sans-serif"), 18);
        using var footerFont = new SKFont(SKTypeface.FromFamilyName("sans-serif"), 14);

        // Paints now only hold color/style
        using var blackPaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var grayPaint = new SKPaint { Color = SKColors.Gray, IsAntialias = true };

        canvas.DrawText("Run Report", 30, 50, titleFont, blackPaint);
        canvas.DrawText($"Date: {run.StartTime:MMM dd, yyyy - HH:mm}", 30, 100, bodyFont, blackPaint);
        canvas.DrawText($"Distance: {run.DistanceFormatted.ToString("0.00")} km", 30, 130, bodyFont, blackPaint);
        canvas.DrawText($"Duration: {run.DurationFormatted}", 30, 160, bodyFont, blackPaint);
        canvas.DrawText($"Average Pace: {run.AveragePaceMinPerKmFormatted}", 30, 190, bodyFont, blackPaint);
        canvas.DrawText($"Average Speed: {run.AveragePaceFormatted}", 30, 220, bodyFont, blackPaint);
        canvas.DrawText($"Max Speed: {(run.MaxSpeedKmh is double max ? $"{max:0.##} km/h" : "--")}", 30, 250, bodyFont, blackPaint);
        canvas.DrawText("(Exported from RunWise)", 30, 300, footerFont, grayPaint);

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var imgStream = new MemoryStream(data.ToArray());

        var document = new PdfDocument();
        var page = document.AddPage();
        page.Width = XUnit.FromPoint(width);
        page.Height = XUnit.FromPoint(height);

        var gfx = XGraphics.FromPdfPage(page);
        var xImage = XImage.FromStream(() => imgStream);
        gfx.DrawImage(xImage, 0, 0, width, height);

        document.Save(path);
    }

    private async void OnShareClicked(object sender, EventArgs e)
    {
        if (_run != null) await RunSharer.ShareAsync(this, _run);
    }

    private async void OnCloseClicked(object sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("..");
    }

    private async void OnRecommendFoodClicked(object sender, EventArgs e)
    {
        if (_run == null)
        {
            await DisplayAlert("No run", "No run data available to recommend food for.", "OK");
            return;
        }

        // Open Log food on the run's day, on the Recommended tab, for the meal after the run
        var start = _run.LocalStartTime;
        var meal = LogFoodPage.MealFor(start + _run.Duration);
        try
        {
            await Navigation.PushModalAsync(new LogFoodPage(start.Date, meal, tab: ViewModels.LogFoodTab.Recommended));
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Couldn't open Log food", ex.Message, "OK");
        }
    }
}