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
    public string HeaderText => _run != null
        ? $"{(_run.IsWalk ? "WALK · " : "")}DISTANCE · {_run.LocalStartTime:MMM dd, yyyy}".ToUpperInvariant()
        : "DISTANCE";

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

        ShowRoute(_run);
        if (_run != null) await LoadHeartRateAsync(_run);
    }

    // ---------- Route map ----------

    public bool HasRoute { get; private set; }
    public bool NoRoute => !HasRoute;
    private string? _routeKey;

    // Draws the saved GPS points (route_points JSON) on a Leaflet map: the route line, a green start
    // and a red finish dot, zoomed to fit. Static, so scrolling the page doesn't move the map.
    private void ShowRoute(RunSession? run)
    {
        var points = run?.RoutePoints
            .Where(p => Math.Abs(p.Latitude) <= 90 && Math.Abs(p.Longitude) <= 180 && !(p.Latitude == 0 && p.Longitude == 0))
            .Select(p => (p.Latitude, p.Longitude))
            .ToList() ?? new();

        HasRoute = points.Count >= 2;
        OnPropertyChanged(nameof(HasRoute));
        OnPropertyChanged(nameof(NoRoute));
        if (!HasRoute) { _routeKey = null; return; }

        // Coming back from Edit reloads the run: only redraw when the route changed
        var key = $"{run!.Id}|{points.Count}";
        if (key == _routeKey) return;
        _routeKey = key;

        // Long runs can have thousands of points; ~1500 is plenty for a small map
        var step = Math.Max(1, points.Count / 1500);
        var thinned = points.Where((_, i) => i % step == 0).ToList();
        if (thinned[^1] != points[^1]) thinned.Add(points[^1]);

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var coords = string.Join(",", thinned.Select(p => $"[{p.Latitude.ToString("0.######", inv)},{p.Longitude.ToString("0.######", inv)}]"));

        var html = $@"
<!DOCTYPE html>
<html>
<head>
    <meta charset='utf-8'/>
    <meta name='viewport' content='width=device-width, initial-scale=1, maximum-scale=1, user-scalable=no'/>
    <link rel='stylesheet' href='https://unpkg.com/leaflet@1.9.4/dist/leaflet.css'/>
    <script src='https://unpkg.com/leaflet@1.9.4/dist/leaflet.js'></script>
    <style>
        html, body, #map {{ height: 100%; margin: 0; background: #F3F1FB; }}
        {MapTiles.TileCss()}
        .leaflet-control-attribution {{ font-size: 9px; background: rgba(255,255,255,0.7) !important; }}
    </style>
</head>
<body>
    <div id='map'></div>
    <script>
        var pts = [{coords}];
        var map = L.map('map', {{
            zoomControl: false, dragging: false, touchZoom: false, scrollWheelZoom: false,
            doubleClickZoom: false, boxZoom: false, keyboard: false, tap: false
        }});
        map.attributionControl.setPrefix(false);
        {MapTiles.LeafletLayerJs()}

        var lineStyle = {{ lineCap: 'round', lineJoin: 'round', interactive: false }};
        L.polyline(pts, Object.assign({{ color: '#FFFFFF', weight: 9, opacity: 0.9 }}, lineStyle)).addTo(map);
        var route = L.polyline(pts, Object.assign({{ color: '#4A6CF7', weight: 5, opacity: 1 }}, lineStyle)).addTo(map);

        function dot(p, color) {{
            return L.circleMarker(p, {{ radius: 7, color: '#FFFFFF', weight: 3, fillColor: color, fillOpacity: 1, interactive: false }}).addTo(map);
        }}
        dot(pts[pts.length - 1], '#E5484D');
        dot(pts[0], '#22B07D');

        // The WebView can still be 0 px tall when this runs (the card was hidden until now), so fit
        // again once it has its real size and whenever the size changes
        function fit() {{
            map.invalidateSize(false);
            map.fitBounds(route.getBounds(), {{ padding: [28, 28], maxZoom: 17, animate: false }});
        }}
        fit();
        setTimeout(fit, 250);
        setTimeout(fit, 800);
        window.addEventListener('resize', fit);
    </script>
</body>
</html>";
        RouteMap.Source = new HtmlWebViewSource { Html = html };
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
                message = run.IsWalk
                    ? "No heart rate was recorded during this walk."
                    : "No heart rate was recorded during this run. Wear your watch while running to see it here.";
            }
        }
        catch (Exception ex)
        {
            message = "Couldn't read heart rate: " + ex.Message;
        }

        // Store the stats and the graph's samples with the run once Health Connect has all of them
        // (watches can sync after the run ends). A half-synced run is shown but not saved, so the
        // auto-link still finishes it. Older runs get their graph saved the first time they're opened.
        var saved = run.HeartRateSeries.ToList();
        var complete = HeartRateAutoLink.IsComplete(run, readings, DateTime.Now);
        if (readings.Count > 0 && complete)
        {
            if (HeartRateService.ApplyStats(run, readings)) _ = _runService.SaveHeartRateAsync(run);
        }
        else if (readings.Count > 0 && saved.Count == 0)
        {
            HeartRateService.ApplyStats(run, readings);   // shown now, saved once the watch has synced it all
        }

        // The graph: Health Connect's samples when it has them, otherwise the ones saved with the run
        // (another phone, a reinstall, older runs Health Connect no longer keeps)
        List<(double Seconds, int Bpm)> points = readings.Count > 0
            ? HeartRateService.ToSeries(run, readings).Select(p => ((double)p.S, p.Bpm)).ToList()
            : saved.Select(p => ((double)p.S, p.Bpm)).ToList();

        HasHeartRate = points.Count > 0;
        if (!HasHeartRate && run.AvgHeartRate.HasValue)
            message = "Only the heart rate summary was saved for this run, so there's no graph for it.";
        HeartRateMessage = message;
        AvgBpmText = run.AvgHeartRate?.ToString() ?? "--";
        MaxBpmText = run.MaxHeartRate?.ToString() ?? "--";
        MinBpmText = run.MinHeartRate?.ToString() ?? "--";

        _chart.Points = points;
        _chart.DurationSeconds = Math.Max(run.Duration.TotalSeconds, points.Count > 0 ? points[^1].Seconds : 0);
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

    // A4 run report (route map, stats, elevation, splits, heart rate): download, print or share
    private bool _exporting;
    private async void OnExportPdfClicked(object sender, EventArgs e)
    {
        if (_run == null || _exporting) return;
        _exporting = true;
        try
        {
            var run = _run;
            var heartRate = _chart.Points.Select(p => (p.Seconds, (double)p.Bpm)).ToList();
            var fileName = $"RunWise_Run_{run.LocalStartTime:yyyyMMdd_HHmm}.pdf";
            await ReportFileService.ExportAsync(this, "Export run", fileName, "RunWise run report", path =>
            {
                // Runs off the UI thread: downloading the map tiles here keeps the menu instant
                var report = RunReport.BuildAsync(run, heartRate).GetAwaiter().GetResult();
                AnalyticsPdfReport.WriteRun(report, path);
            });
        }
        finally
        {
            _exporting = false;
        }
    }

    // Shows the confirmation card (it can't be undone); the run is only deleted from its red button
    private async void OnDeleteRunClicked(object sender, EventArgs e)
    {
        if (_run == null || DeleteOverlay.IsVisible) return;
        var run = _run;

        DeleteWhen.Text = $"{run.LocalStartTime:dddd, MMM d} · {run.LocalStartTime:h:mm tt}";
        DeleteDistance.Text = run.IsEmpty ? $"{Math.Round(run.DistanceMeters):0} m" : $"{run.DistanceKm:N2} km";
        DeleteDuration.Text = run.Duration.TotalHours >= 1 ? run.Duration.ToString(@"h\:mm\:ss") : run.Duration.ToString(@"mm\:ss");
        // Over 100 km, or faster than 25 km/h on average, can't be a real run
        DeleteBrokenNote.IsVisible = run.DistanceKm > 100 ||
            (run.Duration.TotalHours > 0 && run.DistanceKm / run.Duration.TotalHours > 25);
        DeleteConfirmButton.IsEnabled = true;
        DeleteConfirmButton.Text = "Delete run";

        DeleteOverlay.Opacity = 0;
        DeleteCard.Scale = 0.92;
        DeleteOverlay.IsVisible = true;
        await Task.WhenAll(DeleteOverlay.FadeToAsync(1, 160), DeleteCard.ScaleToAsync(1, 200, Easing.CubicOut));
    }

    private async void OnDeleteConfirmClicked(object sender, EventArgs e)
    {
        if (_run == null) return;
        DeleteConfirmButton.IsEnabled = false;
        DeleteConfirmButton.Text = "Deleting…";
        try
        {
            await _runService.DeleteRunAsync(_run.Id);
            _runIdValue = null;   // don't reload the deleted run if this page shows again
            DeleteOverlay.IsVisible = false;
            await Shell.Current.GoToAsync("..");
        }
        catch (Exception ex)
        {
            DeleteConfirmButton.IsEnabled = true;
            DeleteConfirmButton.Text = "Delete run";
            await DisplayAlertAsync("Couldn't delete run", ex.Message, "OK");
        }
    }

    private async void OnDeleteCancelClicked(object? sender, EventArgs e) => await HideDeleteAsync();

    private async Task HideDeleteAsync()
    {
        if (!DeleteOverlay.IsVisible || !DeleteConfirmButton.IsEnabled) return;   // not while deleting
        await DeleteOverlay.FadeToAsync(0, 140);
        DeleteOverlay.IsVisible = false;
    }

    // Android back button closes the card first
    protected override bool OnBackButtonPressed()
    {
        if (DeleteOverlay.IsVisible)
        {
            _ = HideDeleteAsync();
            return true;
        }
        return base.OnBackButtonPressed();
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