using Microsoft.Maui.Platform;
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
        _viewModel = new RunViewModel();
        BindingContext = _viewModel;
        _viewModel.OnFirstLocationFixed += OnFirstLocationFixed;
        _viewModel.OnLocationUpdated += OnLocationUpdated;
        _viewModel.OnTrackingStopped += ClearMapDisplay;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _heading.HeadingChanged += OnHeadingChanged;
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
            if (status != PermissionStatus.Granted || Geolocation.Default.IsListeningForeground) return;

            Geolocation.Default.LocationChanged += OnPreviewLocation;
            // High = GPS, every 2 seconds, only while this page is open
            _previewing = await Geolocation.Default.StartListeningForegroundAsync(
                new GeolocationListeningRequest(GeolocationAccuracy.High, TimeSpan.FromSeconds(2)));
            if (!_previewing) Geolocation.Default.LocationChanged -= OnPreviewLocation;
            System.Diagnostics.Debug.WriteLine($"RunPage preview listening: {_previewing}");
        }
        catch (Exception ex)
        {
            Geolocation.Default.LocationChanged -= OnPreviewLocation;
            _previewing = false;
            System.Diagnostics.Debug.WriteLine($"RunPage preview failed: {ex}");
        }
    }

    private void StopPreview()
    {
        if (!_previewing) return;
        Geolocation.Default.LocationChanged -= OnPreviewLocation;
        try { Geolocation.Default.StopListeningForeground(); } catch { }
        _previewing = false;
    }

    private void OnPreviewLocation(object? sender, GeolocationLocationChangedEventArgs e)
    {
        var lat = e.Location.Latitude;
        var lon = e.Location.Longitude;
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
        // Compass while standing, GPS direction once running
        _heading.Start();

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

    protected override async void OnDisappearing()
    {
        base.OnDisappearing();
        _pageVisible = false;
        _heading.Stop();
        StopPreview();
        if (_viewModel?.IsTracking == true)
        {
            await _viewModel.StopTrackingCommand.ExecuteAsync(null);
        }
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

    private void LoadMap(double lat, double lon)
    {
        var latStr = lat.ToString(CultureInfo.InvariantCulture);
        var lonStr = lon.ToString(CultureInfo.InvariantCulture);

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
