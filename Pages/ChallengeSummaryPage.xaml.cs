using RunWise.Services;
using RunWise.ViewModels;

namespace RunWise.Pages;

public partial class ChallengeSummaryPage : ContentPage
{
    private bool _mapReady;
    private bool _mapLoading;
    private string? _pendingScript;

    public ChallengeSummaryPage()
    {
        InitializeComponent();
        if (BindingContext is ChallengeSummaryViewModel vm)
            vm.MapScript += RunMapScript;
        DayMap.Navigated += OnMapNavigated;
        DayMap.HandlerChanged += OnMapHandlerChanged;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (BindingContext is ChallengeSummaryViewModel vm)
            await vm.LoadCommand.ExecuteAsync(null);
    }

    // Download / print / share the results as a PDF (route maps are downloaded while it's built)
    private async void OnExportTapped(object? sender, TappedEventArgs e)
    {
        if (BindingContext is not ChallengeSummaryViewModel vm || vm.IsExporting || !vm.HasData) return;
        vm.IsExporting = true;
        try
        {
            await ReportFileService.ExportAsync(this, "Export challenge results", vm.ReportFileName, "RunWise challenge results",
                path =>
                {
                    // runs on a background thread (ExportAsync), so waiting for the map downloads here is fine
                    var report = vm.BuildReportAsync().GetAwaiter().GetResult();
                    AnalyticsPdfReport.WriteChallenge(report, path);
                });
        }
        finally
        {
            vm.IsExporting = false;
        }
    }

    // The map page is built once; switching day or filter only runs JS on it
    private void EnsureMapLoaded()
    {
        if (_mapReady || _mapLoading) return;
        _mapLoading = true;
        DayMap.Source = new HtmlWebViewSource { Html = MapHtml() };
    }

    private void RunMapScript(string script)
    {
        if (string.IsNullOrEmpty(script)) return;
        if (!_mapReady)
        {
            // drawn as soon as the map has loaded; only the latest state matters
            _pendingScript = (BindingContext as ChallengeSummaryViewModel)?.DayJs();
            EnsureMapLoaded();
            return;
        }
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try { await DayMap.EvaluateJavaScriptAsync(script); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Summary map JS: {ex.Message}"); }
        });
    }

    private void OnMapNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (e.Result != WebNavigationResult.Success) return;
        _mapReady = true;
        _mapLoading = false;
        var script = _pendingScript;
        _pendingScript = null;
        if (script != null) RunMapScript(script);
    }

    // Inside a scrolling page, dragging or pinching the map would scroll the page instead.
    // While a finger is on the map, the page is told not to take the gesture.
    private void OnMapHandlerChanged(object? sender, EventArgs e)
    {
#if ANDROID
        if (DayMap.Handler?.PlatformView is Android.Webkit.WebView native)
        {
            native.Touch -= OnNativeMapTouch;
            native.Touch += OnNativeMapTouch;
        }
#endif
    }

#if ANDROID
    private static void OnNativeMapTouch(object? sender, Android.Views.View.TouchEventArgs e)
    {
        if (sender is Android.Views.View view && e.Event != null)
        {
            var action = e.Event.ActionMasked;
            var holding = action != Android.Views.MotionEventActions.Up && action != Android.Views.MotionEventActions.Cancel;
            view.Parent?.RequestDisallowInterceptTouchEvent(holding);
        }
        e.Handled = false;   // the map still gets the touch
    }
#endif

    // Leaflet map with a layer per runner (you blue, your friend yellow), zoom buttons, and
    // functions the view model calls: showDay(mine, theirs, showMine, showTheirs) and setVisible(...)
    private static string MapHtml() => $@"
<!DOCTYPE html>
<html>
<head>
    <meta charset='utf-8'/>
    <meta name='viewport' content='width=device-width, initial-scale=1, maximum-scale=1, user-scalable=no'/>
    <link rel='stylesheet' href='https://unpkg.com/leaflet@1.9.4/dist/leaflet.css'/>
    <script src='https://unpkg.com/leaflet@1.9.4/dist/leaflet.js'></script>
    <style>
        html, body, #map {{ height: 100%; margin: 0; background: #EEF1F6; }}
        {MapTiles.TileCss()}
        .leaflet-control-attribution {{ font-size: 9px; background: rgba(255,255,255,0.7) !important; }}
        .leaflet-bar a {{ width: 32px; height: 32px; line-height: 32px; font-size: 18px; }}
    </style>
</head>
<body>
    <div id='map'></div>
    <script>
        var map = L.map('map', {{ zoomControl: true, tap: false }}).setView([20, 0], 2);
        map.zoomControl.setPosition('topright');
        map.attributionControl.setPrefix(false);
        {MapTiles.LeafletLayerJs()}

        // one layer per runner, in the same order as the km tiles (you first)
        var groups = [], visible = [];

        function addRoute(group, points, color) {{
            var style = {{ lineCap: 'round', lineJoin: 'round', interactive: false }};
            group.addLayer(L.polyline(points, Object.assign({{ color: '#FFFFFF', weight: 9, opacity: 0.9 }}, style)));
            group.addLayer(L.polyline(points, Object.assign({{ color: color, weight: 5, opacity: 1 }}, style)));
        }}

        function apply() {{
            // drawn last-to-first so your line (index 0) ends up on top where routes overlap
            for (var i = groups.length - 1; i >= 0; i--) {{
                if (visible[i]) {{ map.addLayer(groups[i]); groups[i].bringToFront(); }}
                else map.removeLayer(groups[i]);
            }}
        }}

        // zoom to whatever is visible
        function fit() {{
            var b = L.latLngBounds([]);
            groups.forEach(function (g, i) {{ if (visible[i] && g.getLayers().length) b.extend(g.getBounds()); }});
            if (b.isValid()) map.fitBounds(b, {{ padding: [28, 28], maxZoom: 17, animate: true }});
        }}

        // layers: [{{ color, visible, routes: [[[lat, lon], ...], ...] }}, ...]
        function showDay(layers) {{
            groups.forEach(function (g) {{ map.removeLayer(g); }});
            groups = []; visible = [];
            layers.forEach(function (layer) {{
                var g = L.featureGroup();
                layer.routes.forEach(function (r) {{ addRoute(g, r, layer.color); }});
                groups.push(g); visible.push(layer.visible);
            }});
            apply(); fit();
        }}

        function setVisible(flags) {{
            visible = flags;
            apply(); fit();
        }}
    </script>
</body>
</html>";
}
