namespace RunWise.Services;

// The app's one source of location updates. Everything that needs live position (the Run page
// preview, the run itself, the heading cone, the Maps page) acquires it with its own name and
// releases it when done; GPS runs while anyone holds it.
//
// On Android it uses Google's fused location (GPS + Wi-Fi + cell + sensors) for a fast first fix,
// falling back to plain GPS on phones without Google Play Services. Elsewhere: plain MAUI geolocation.
//
// Releasing the last hold waits a few seconds before switching GPS off, so handing over (Run page
// preview -> the run starting, or moving between pages) never restarts GPS and loses the fix.
public static partial class LocationHub
{
    private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(5);
    private static readonly HashSet<string> Holders = new();
    private static readonly object Sync = new();
    private static readonly SemaphoreSlim StartGate = new(1, 1);
    private static int _generation;

    // Raised for every new position, on the main thread
    public static event Action<LocationFix>? FixReceived;

    public static LocationFix? Latest { get; private set; }
    public static bool IsListening { get; private set; }
    public static bool UsingFusedLocation { get; private set; }

    public static GpsSignalLevel Signal => GpsSignal.Evaluate(IsListening, Latest, DateTimeOffset.UtcNow);

    // The latest position if it's recent and accurate enough to start a route from
    public static LocationFix? FreshFix(TimeSpan maxAge)
    {
        var fix = Latest;
        if (fix == null || DateTimeOffset.UtcNow - fix.Time > maxAge) return null;
        return fix.AccuracyMeters is double a && a <= GpsFilter.MaxAccuracyMeters ? fix : null;
    }

    // Starts location updates if they aren't running. False when permission is missing or it failed.
    public static async Task<bool> AcquireAsync(string holder)
    {
        lock (Sync)
        {
            Holders.Add(holder);
            _generation++;   // cancels a pending stop
        }
        await StartGate.WaitAsync();
        try
        {
            if (IsListening) return true;
            if (await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>() != PermissionStatus.Granted)
            {
                lock (Sync) Holders.Remove(holder);
                return false;
            }
            var started = await MainThread.InvokeOnMainThreadAsync(StartPlatformAsync);
            IsListening = started;
            if (!started) lock (Sync) Holders.Remove(holder);
            System.Diagnostics.Debug.WriteLine($"LocationHub started: {started} (fused: {UsingFusedLocation})");
            return started;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LocationHub start failed: {ex}");
            lock (Sync) Holders.Remove(holder);
            return false;
        }
        finally
        {
            StartGate.Release();
        }
    }

    public static void Release(string holder)
    {
        int generation;
        lock (Sync)
        {
            if (!Holders.Remove(holder) || Holders.Count > 0) return;
            generation = ++_generation;
        }
        _ = StopLaterAsync(generation);
    }

    private static async Task StopLaterAsync(int generation)
    {
        await Task.Delay(StopGrace);
        lock (Sync)
        {
            // someone acquired it again in the meantime
            if (generation != _generation || Holders.Count > 0) return;
        }
        await StartGate.WaitAsync();
        try
        {
            lock (Sync) { if (generation != _generation || Holders.Count > 0) return; }
            if (!IsListening) return;
            IsListening = false;
            await MainThread.InvokeOnMainThreadAsync(StopPlatform);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"LocationHub stop failed: {ex.Message}"); }
        finally { StartGate.Release(); }
    }

    // Called by the platform code for every position
    private static void Publish(LocationFix fix)
    {
        // providers sometimes repeat a fix; ignore anything not newer than what we have
        if (Latest != null && fix.Time <= Latest.Time) return;
        Latest = fix;
        if (MainThread.IsMainThread) FixReceived?.Invoke(fix);
        else MainThread.BeginInvokeOnMainThread(() => FixReceived?.Invoke(fix));
    }

    // --- Plain MAUI geolocation (non-Android, and Android without Google Play Services) ---

    private static async Task<bool> StartMauiAsync()
    {
        Geolocation.Default.LocationChanged += OnMauiLocation;
        var ok = await Geolocation.Default.StartListeningForegroundAsync(
            new GeolocationListeningRequest(GeolocationAccuracy.Best, TimeSpan.FromSeconds(1)));
        if (!ok) Geolocation.Default.LocationChanged -= OnMauiLocation;
        return ok;
    }

    private static void StopMaui()
    {
        Geolocation.Default.LocationChanged -= OnMauiLocation;
        try { Geolocation.Default.StopListeningForeground(); } catch { }
    }

    private static void OnMauiLocation(object? sender, GeolocationLocationChangedEventArgs e)
    {
        var l = e.Location;
        Publish(new LocationFix(l.Latitude, l.Longitude, l.Accuracy, l.Altitude, l.VerticalAccuracy,
            l.Speed, l.Course, l.Timestamp));
    }

#if !ANDROID
    private static Task<bool> StartPlatformAsync()
    {
        UsingFusedLocation = false;
        return StartMauiAsync();
    }

    private static void StopPlatform() => StopMaui();
#endif
}
