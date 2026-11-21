using Android.Gms.Common;
using Android.Gms.Location;
using Android.OS;

namespace RunWise.Services;

// Fused location: Google Play Services mixes GPS with Wi-Fi, cell towers and motion sensors, and
// uses downloaded satellite data, so the first fix comes in seconds instead of waiting for a
// cold GPS lock. Phones without Play Services (e.g. Huawei) use plain GPS instead.
public static partial class LocationHub
{
    private static IFusedLocationProviderClient? _fused;
    private static LocationCallback? _callback;

    private static async Task<bool> StartPlatformAsync()
    {
        if (PlayServicesAvailable())
        {
            try
            {
                var context = Platform.AppContext;
                _fused = LocationServices.GetFusedLocationProviderClient(context);
                var request = new LocationRequest.Builder(Priority.PriorityHighAccuracy, 1000)
                    .SetMinUpdateIntervalMillis(500)
                    // no batching: every fix right away, the run screen and the voice coach need them live
                    .SetMaxUpdateDelayMillis(0)
                    .SetWaitForAccurateLocation(false)
                    .Build();

                _callback = new LocationCallback();
                _callback.LocationResult += OnFusedResult;
                await _fused.RequestLocationUpdatesAsync(request, _callback, Looper.MainLooper);
                UsingFusedLocation = true;

                // An instant starting point while satellites lock in (only shown if it's recent)
                _ = PublishLastKnownAsync();
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Fused location failed, using plain GPS: {ex.Message}");
                CleanUpFused();
            }
        }

        UsingFusedLocation = false;
        return await StartMauiAsync();
    }

    private static void StopPlatform()
    {
        if (UsingFusedLocation) CleanUpFused();
        else StopMaui();
        UsingFusedLocation = false;
    }

    private static void CleanUpFused()
    {
        try
        {
            if (_fused != null && _callback != null) _fused.RemoveLocationUpdates(_callback);
        }
        catch { }
        if (_callback != null) _callback.LocationResult -= OnFusedResult;
        _callback = null;
        _fused = null;
    }

    private static void OnFusedResult(object? sender, LocationCallbackResultEventArgs e)
    {
        var locations = e.Result?.Locations;
        if (locations == null) return;
        foreach (var location in locations)
            Publish(ToFix(location));
    }

    private static async Task PublishLastKnownAsync()
    {
        try
        {
            if (_fused == null) return;
            if (await _fused.GetLastLocationAsync() is Android.Locations.Location last)
            {
                var fix = ToFix(last);
                // GpsSignal / GpsFilter ignore it anyway when it's old; skip it so it can't look live
                if (DateTimeOffset.UtcNow - fix.Time < GpsSignal.StaleAfter) Publish(fix);
            }
        }
        catch { }
    }

    private static LocationFix ToFix(Android.Locations.Location l) => new(
        l.Latitude,
        l.Longitude,
        l.HasAccuracy ? l.Accuracy : null,
        l.HasAltitude ? l.Altitude : null,
        OperatingSystem.IsAndroidVersionAtLeast(26) && l.HasVerticalAccuracy ? l.VerticalAccuracyMeters : null,
        l.HasSpeed ? l.Speed : null,
        l.HasBearing ? l.Bearing : null,
        DateTimeOffset.FromUnixTimeMilliseconds(l.Time));

    private static bool PlayServicesAvailable()
    {
        try
        {
            return GoogleApiAvailability.Instance.IsGooglePlayServicesAvailable(Platform.AppContext) == ConnectionResult.Success;
        }
        catch
        {
            return false;
        }
    }
}
