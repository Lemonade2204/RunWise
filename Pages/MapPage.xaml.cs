using System.Globalization;
using RunWise.ViewModels;
using Microsoft.Maui.ApplicationModel;
using System.Threading.Tasks;

namespace RunWise.Pages;

public partial class MapPage : ContentPage
{
    private readonly MapViewModel _viewModel;

    public MapPage()
    {
        InitializeComponent();
        _viewModel = new MapViewModel();

        // Wire up ViewModel events to UI actions
        _viewModel.LocationFirstFixed += (lat, lon, acc) =>
        {
            LoadMap(lat, lon, acc);
            ShowFix(acc);
        };
        _viewModel.LocationUpdated += async (lat, lon, acc) =>
        {
            ShowFix(acc);
            await MapWebView.EvaluateJavaScriptAsync(
                $"if (window.updateLocation) updateLocation({Js(lat)}, {Js(lon)}, {Js(acc ?? 0)});");
        };

        BindingContext = _viewModel;
    }

    private static string Js(double v) => v.ToString(CultureInfo.InvariantCulture);

    // Updates the floating card and hides the loading spinner once we have a position
    private void ShowFix(double? accuracy)
    {
        LoadingOverlay.IsVisible = false;
        RecenterButton.IsVisible = true;
        StatusLabel.Text = accuracy is double a && a > 0
            ? $"GPS accuracy ±{a:0} m"
            : "Location found";
    }

    private async void OnRecenterTapped(object? sender, TappedEventArgs e)
    {
        await MapWebView.EvaluateJavaScriptAsync("if (window.recenter) recenter();");
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RequestPermissionAndStartAsync();
    }

    private async Task RequestPermissionAndStartAsync()
    {
        try
        {
            var status = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
            if (status != PermissionStatus.Granted)
            {
                // Show rationale if needed
                if (Permissions.ShouldShowRationale<Permissions.LocationWhenInUse>())
                {
                    var allow = await DisplayAlert("Location required", "This app needs access to your location to show your position on the map.", "Allow", "Cancel");
                    if (!allow)
                        return;
                }

                status = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
            }

            if (status == PermissionStatus.Granted)
            {
                await _viewModel.StartLocationUpdates();
            }
            else
            {
                StatusLabel.Text = "Location permission is off";
                LoadingOverlay.IsVisible = false;
                var open = await DisplayAlert("Permission denied", "Location permission was denied. Open app settings to enable it?", "Open Settings", "Cancel");
                if (open)
                {
                    AppInfo.ShowSettingsUI();
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Permission request error: {ex.Message}");
        }
    }

    protected override async void OnDisappearing()
    {
        base.OnDisappearing();
        await _viewModel.StopLocationUpdates();
    }

    void LoadMap(double lat, double lon, double? accuracy)
    {
        // Leaflet map inside the WebView: softened map tiles, a pulsing blue
        // "you are here" dot with an accuracy circle, and follow mode that pauses
        // when the user pans and resumes when they tap the re-center button.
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
        .leaflet-control-attribution {{
            font-size: 9px; background: rgba(255,255,255,0.7) !important;
            border-radius: 6px 0 0 0; padding: 1px 6px;
        }}
        .me {{ position: relative; width: 22px; height: 22px; }}
        .me-dot {{
            position: absolute; inset: 3px; border-radius: 50%;
            background: #4A6CF7; border: 3px solid #fff;
            box-shadow: 0 2px 6px rgba(27,34,55,0.35);
        }}
        .me-pulse {{
            position: absolute; inset: -8px; border-radius: 50%;
            background: rgba(74,108,247,0.35);
            animation: pulse 2s ease-out infinite;
        }}
        @keyframes pulse {{
            0%   {{ transform: scale(0.4); opacity: 0.9; }}
            100% {{ transform: scale(1.6); opacity: 0; }}
        }}
    </style>
</head>
<body>
    <div id='map'></div>
    <script>
        var pos = [{Js(lat)}, {Js(lon)}];
        var following = true;

        var map = L.map('map', {{ zoomControl: false, attributionControl: true }}).setView(pos, 17);
        map.attributionControl.setPrefix(false);

        {RunWise.Services.MapTiles.LeafletLayerJs()}

        var accuracyCircle = L.circle(pos, {{
            radius: {Js(accuracy ?? 0)},
            color: '#4A6CF7', weight: 1, opacity: 0.4,
            fillColor: '#4A6CF7', fillOpacity: 0.10,
            interactive: false
        }}).addTo(map);

        var meIcon = L.divIcon({{
            className: '',
            html: ""<div class='me'><div class='me-pulse'></div><div class='me-dot'></div></div>"",
            iconSize: [22, 22],
            iconAnchor: [11, 11]
        }});
        var marker = L.marker(pos, {{ icon: meIcon, interactive: false }}).addTo(map);

        // stop following once the user drags the map themselves
        map.on('dragstart', function () {{ following = false; }});

        window.updateLocation = function (lat, lon, acc) {{
            pos = [lat, lon];
            marker.setLatLng(pos);
            accuracyCircle.setLatLng(pos);
            accuracyCircle.setRadius(acc || 0);
            if (following) map.panTo(pos, {{ animate: true }});
        }};

        window.recenter = function () {{
            following = true;
            map.flyTo(pos, Math.max(map.getZoom(), 17), {{ duration: 0.6 }});
        }};
    </script>
</body>
</html>";

        MapWebView.Source = new HtmlWebViewSource { Html = html };
    }
}
