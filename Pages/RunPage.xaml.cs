using Microsoft.Maui.Platform;
using RunWise.Services;
using RunWise.ViewModels;
using System.Globalization;

namespace RunWise.Pages;

public partial class RunPage : ContentPage
{
    private bool _mapLoaded = false;
    private RunViewModel? _viewModel;

    public RunPage()
    {
        InitializeComponent();
        // A run survives the app being closed and reopened, but the old page doesn't: Android
        // destroys its views without OnDisappearing, so cut it loose before this one takes over
        DetachLive();
        _live = this;

        // Shared with the rest of the app, so a run keeps going when this page is left or rebuilt
        _viewModel = RunViewModel.Shared;
        BindingContext = _viewModel;
        _heading.HeadingChanged += OnHeadingChanged;
    }

    private static RunPage? _live;

    // Called when the app window closes (and before a new Run page is built): stops this page from
    // reacting to the run, so the shared run never touches views that Android has destroyed
    public static void DetachLive()
    {
        var page = _live;
        _live = null;
        page?.Detach();
    }

    private void Detach()
    {
        _pageVisible = false;
        try { _heading.Stop(); } catch { }
        try { StopPreview(); } catch { }
        try { StopGpsPill(); } catch { }
        Unsubscribe();
        try { BindingContext = null; } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Run page detach: {ex.Message}"); }
    }

    // The page only listens while it's on screen; the run itself carries on either way
    private bool _subscribed;

    private void Subscribe()
    {
        if (_subscribed || _viewModel == null) return;
        _viewModel.OnFirstLocationFixed += OnFirstLocationFixed;
        _viewModel.OnLocationUpdated += OnLocationUpdated;
        _viewModel.OnTrackingStopped += ClearMapDisplay;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.AskSaveEmptyRun = AskSaveEmptyRunAsync;
        _subscribed = true;
    }

    private void Unsubscribe()
    {
        if (!_subscribed || _viewModel == null) return;
        _viewModel.OnFirstLocationFixed -= OnFirstLocationFixed;
        _viewModel.OnLocationUpdated -= OnLocationUpdated;
        _viewModel.OnTrackingStopped -= ClearMapDisplay;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        if (_viewModel.AskSaveEmptyRun == AskSaveEmptyRunAsync) _viewModel.AskSaveEmptyRun = null;
        _emptyRunAnswer?.TrySetResult(true);   // leaving mid-question keeps the run
        _subscribed = false;
    }

    // ---------- Empty run pop-up ----------

    private TaskCompletionSource<bool>? _emptyRunAnswer;

    // True = save anyway, false = discard
    private async Task<bool> AskSaveEmptyRunAsync(RunWise.Models.RunSession run)
    {
        _emptyRunAnswer?.TrySetResult(true);
        var answer = _emptyRunAnswer = new TaskCompletionSource<bool>();

        EmptyRunDistance.Text = $"{Math.Round(run.DistanceMeters):0} m";
        EmptyRunDuration.Text = run.Duration.TotalHours >= 1
            ? run.Duration.ToString(@"h\:mm\:ss")
            : run.Duration.ToString(@"mm\:ss");

        EmptyRunOverlay.Opacity = 0;
        EmptyRunCard.Scale = 0.92;
        EmptyRunOverlay.IsVisible = true;
        await Task.WhenAll(EmptyRunOverlay.FadeToAsync(1, 160), EmptyRunCard.ScaleToAsync(1, 200, Easing.CubicOut));

        var save = await answer.Task;
        await EmptyRunOverlay.FadeToAsync(0, 140);
        EmptyRunOverlay.IsVisible = false;
        return save;
    }

    private void OnDiscardEmptyRunClicked(object? sender, EventArgs e) => _emptyRunAnswer?.TrySetResult(false);

    private void OnSaveEmptyRunClicked(object? sender, EventArgs e) => _emptyRunAnswer?.TrySetResult(true);

    // Android back button answers "keep it" rather than leaving the question open
    protected override bool OnBackButtonPressed()
    {
        if (EmptyRunOverlay.IsVisible)
        {
            _emptyRunAnswer?.TrySetResult(true);
            return true;
        }
        return base.OnBackButtonPressed();
    }

    // ---------- Live position before a run starts ----------
    // GPS has one owner at a time: this preview while the run isn't tracking, the run itself while it is.

    private bool _previewing;
    private bool _pageVisible;

    private async void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(RunViewModel.IsTracking) || _viewModel == null) return;
        if (_viewModel.IsTracking) StopPreview();        // raised just before the run starts listening
        else await StartPreviewAsync();                  // run finished: follow the dot again
    }

    private async Task StartPreviewAsync()
    {
        if (_previewing || !_pageVisible || _viewModel?.IsTracking == true) return;
        try
        {
            var status = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
            if (status != PermissionStatus.Granted)
                status = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
            if (status != PermissionStatus.Granted) return;

            // Warms GPS up while the runner gets ready; the run takes over the same updates on Start
            LocationHub.FixReceived += OnPreviewLocation;
            _previewing = await LocationHub.AcquireAsync(PreviewHolder);
            if (!_previewing) LocationHub.FixReceived -= OnPreviewLocation;
            System.Diagnostics.Debug.WriteLine($"RunPage preview listening: {_previewing}");
            UpdateGpsPill();
        }
        catch (Exception ex)
        {
            LocationHub.FixReceived -= OnPreviewLocation;
            _previewing = false;
            System.Diagnostics.Debug.WriteLine($"RunPage preview failed: {ex}");
        }
    }

    private const string PreviewHolder = "run-preview";

    // ---------- GPS status pill ----------
    private IDispatcherTimer? _gpsPillTimer;
    private GpsSignalLevel? _shownSignal;

    private void StartGpsPill()
    {
        UpdateGpsPill();
        _gpsPillTimer ??= Dispatcher.CreateTimer();
        _gpsPillTimer.Interval = TimeSpan.FromSeconds(1);
        _gpsPillTimer.Tick -= OnGpsPillTick;
        _gpsPillTimer.Tick += OnGpsPillTick;
        _gpsPillTimer.Start();
    }

    private void StopGpsPill() => _gpsPillTimer?.Stop();

    private void OnGpsPillTick(object? sender, EventArgs e) => UpdateGpsPill();

    // Re-checked every second too, so a lost signal (tunnel, indoors) shows even without new fixes
    private void UpdateGpsPill()
    {
        try
        {
            var level = LocationHub.Signal;
            var latest = LocationHub.Latest;
            GpsPill.IsVisible = level != GpsSignalLevel.Off;
            GpsPillLabel.Text = GpsSignal.Text(level, latest);
            if (_shownSignal == level) return;
            _shownSignal = level;
            GpsPillDot.Fill = new SolidColorBrush(Color.FromArgb(level == GpsSignalLevel.Good ? "#22B07D" : "#F5A623"));
        }
        catch { }
    }

    private void StopPreview()
    {
        if (!_previewing) return;
        LocationHub.FixReceived -= OnPreviewLocation;
        // GPS keeps running when the run holds it too (Start), or for a few seconds otherwise
        LocationHub.Release(PreviewHolder);
        _previewing = false;
    }

    private void OnPreviewLocation(LocationFix fix)
    {
        UpdateGpsPill();
        var lat = fix.Latitude;
        var lon = fix.Longitude;
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (!_previewing) return;
            if (!_mapLoaded)
            {
                LoadMap(lat, lon);
                _mapLoaded = true;
                return;
            }
            try
            {
                await MapWebView.EvaluateJavaScriptAsync(
                    $"if (window.moveMe) moveMe({lat.ToString(CultureInfo.InvariantCulture)},{lon.ToString(CultureInfo.InvariantCulture)});");
            }
            catch { }
        });
    }

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _pageVisible = true;
        Subscribe();
        StartGpsPill();
        // Compass while standing, GPS direction once running
        _heading.Start();

        // Back on the page during a run: redraw everything recorded while it was out of view
        if (_viewModel?.IsTracking == true)
        {
            var route = _viewModel.CurrentRoute;
            if (route.Count > 0)
            {
                LoadMap(route[^1].Lat, route[^1].Lon, route);
                _mapLoaded = true;
                return;
            }
        }

        // Show the map centered on last known location, but do NOT start tracking/listening yet.
        try
        {
            var last = await Geolocation.Default.GetLastKnownLocationAsync();
            if (last != null && !_mapLoaded)
            {
                LoadMap(last.Latitude, last.Longitude);
                _mapLoaded = true;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error getting last known location: {ex.Message}");
        }

        // Move the dot as the user moves, even before pressing Start
        await StartPreviewAsync();
    }

    // Leaving the page no longer ends the run: it keeps recording (also in the background) until Stop
    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _pageVisible = false;
        _heading.Stop();
        StopPreview();
        StopGpsPill();
        Unsubscribe();
    }

    private void OnFirstLocationFixed(double latitude, double longitude)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!_mapLoaded)
            {
                LoadMap(latitude, longitude);
                _mapLoaded = true;
            }
        });
    }

    private async Task OnLocationUpdated(double latitude, double longitude)
    {
        if (_mapLoaded)
        {
            var latStr = latitude.ToString(CultureInfo.InvariantCulture);
            var lonStr = longitude.ToString(CultureInfo.InvariantCulture);
            try
            {
                await MapWebView.EvaluateJavaScriptAsync($"addPoint({latStr},{lonStr});");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"JS Error: {ex.Message}");
            }
        }
    }

    private void LoadMap(double lat, double lon, IReadOnlyList<(double Lat, double Lon)>? route = null)
    {
        var latStr = lat.ToString(CultureInfo.InvariantCulture);
        var lonStr = lon.ToString(CultureInfo.InvariantCulture);
        // The run so far, drawn straight away when coming back to the page mid-run
        var initial = route == null ? "" : string.Join(",", route.Select(p =>
            $"[{p.Lat.ToString("0.######", CultureInfo.InvariantCulture)},{p.Lon.ToString("0.######", CultureInfo.InvariantCulture)}]"));

        // Leaflet map: the runner's dot with a direction cone, the route as a blue line with a white
        // outline, a green dot where the run started, and follow mode (paused while the user pans,
        // back after 10 seconds).
        var html = $@"
<!DOCTYPE html>
<html>
<head>
    <meta charset='utf-8'/>
    <meta name='viewport' content='width=device-width, initial-scale=1, maximum-scale=1, user-scalable=no'/>
    <link rel='stylesheet' href='https://unpkg.com/leaflet@1.9.4/dist/leaflet.css'/>
    <script src='https://unpkg.com/leaflet@1.9.4/dist/leaflet.js'></script>
    <style>
        html, body, #map {{ height: 100%; margin: 0; background: #F8F9FC; }}
        {RunWise.Services.MapTiles.TileCss()}
        {RunWise.Services.MapUserMarker.Css()}
        .leaflet-control-attribution {{ font-size: 9px; background: rgba(255,255,255,0.7) !important; }}
    </style>
</head>
<body>
    <div id='map'></div>
    <script>
        var pos = [{latStr}, {lonStr}];
        var map = L.map('map', {{ zoomControl: false }}).setView(pos, 17);
        map.attributionControl.setPrefix(false);
        {RunWise.Services.MapTiles.LeafletLayerJs()}
        {RunWise.Services.MapUserMarker.Js()}

        // Route: white outline underneath, brand-blue line on top
        var lineStyle = {{ lineCap: 'round', lineJoin: 'round', interactive: false }};
        var routeOutline = L.polyline([], Object.assign({{ color: '#FFFFFF', weight: 10, opacity: 0.9 }}, lineStyle)).addTo(map);
        var route = L.polyline([], Object.assign({{ color: '#4A6CF7', weight: 6, opacity: 1 }}, lineStyle)).addTo(map);
        var startDot = null;

        var marker = L.marker(pos, {{ icon: meIcon(), interactive: false, zIndexOffset: 1000 }}).addTo(map);

        // Follow the runner; pause while they look around, then come back
        var following = true, resumeTimer = null;
        function pauseFollow() {{
            following = false;
            clearTimeout(resumeTimer);
            resumeTimer = setTimeout(function () {{ following = true; map.panTo(pos, {{ animate: true }}); }}, 10000);
        }}
        map.on('dragstart', pauseFollow);

        function addPoint(lat, lon) {{
            pos = [lat, lon];
            if (!startDot) {{
                startDot = L.circleMarker(pos, {{ radius: 7, color: '#FFFFFF', weight: 3, fillColor: '#22B07D', fillOpacity: 1, interactive: false }}).addTo(map);
            }}
            routeOutline.addLatLng(pos);
            route.addLatLng(pos);
            marker.setLatLng(pos);
            if (following) map.panTo(pos, {{ animate: true, duration: 0.5 }});
        }}

        // Moves the dot without drawing a line (before a run starts)
        function moveMe(lat, lon) {{
            pos = [lat, lon];
            marker.setLatLng(pos);
            if (following) map.panTo(pos, {{ animate: true, duration: 0.5 }});
        }}

        function clearMap() {{
            routeOutline.setLatLngs([]);
            route.setLatLngs([]);
            if (startDot) {{ map.removeLayer(startDot); startDot = null; }}
            following = true;
        }}

        // Route recorded while the page was closed
        var initial = [{initial}];
        if (initial.length > 0) {{
            startDot = L.circleMarker(initial[0], {{ radius: 7, color: '#FFFFFF', weight: 3, fillColor: '#22B07D', fillOpacity: 1, interactive: false }}).addTo(map);
            routeOutline.setLatLngs(initial);
            route.setLatLngs(initial);
            pos = initial[initial.length - 1];
            marker.setLatLng(pos);
            map.setView(pos, 17);
        }}
    </script>
</body>
</html>";
        MapWebView.Source = new HtmlWebViewSource { Html = html };
    }

    // ---------- Direction cone ----------

    private readonly RunWise.Services.HeadingTracker _heading = new();

    private async void OnHeadingChanged(double degrees)
    {
        if (!_mapLoaded) return;
        try
        {
            await MapWebView.EvaluateJavaScriptAsync(
                $"if (window.setHeading) setHeading({degrees.ToString("0.#", CultureInfo.InvariantCulture)});");
        }
        catch { }
    }

    // After Stop: reload a fresh map at the current position, without the run's line.
    // Only runs when a run ends, so tracking during a run is unchanged.
    private async Task ClearMapDisplay()
    {
        try
        {
            var here = await Geolocation.Default.GetLastKnownLocationAsync();
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (here != null)
                {
                    LoadMap(here.Latitude, here.Longitude);
                    _mapLoaded = true;
                }
                else
                {
                    // No position known yet: the next location update loads the map
                    _mapLoaded = false;
                }
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error refreshing map: {ex.Message}");
        }
    }
}
