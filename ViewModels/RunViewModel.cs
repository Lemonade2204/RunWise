using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RunWise.Models;
using RunWise.Services;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using static RunWise.Models.RunSession;

namespace RunWise.ViewModels;

public partial class RunViewModel : ObservableObject
{
	// One run for the whole app: the Run page can be left, rebuilt or reopened from the notification
	// without losing the run in progress
	private static RunViewModel? _shared;
	public static RunViewModel Shared => _shared ??= new RunViewModel();

	// Without creating the view model: is a run being recorded right now?
	public static bool HasActiveRun => _shared?.IsTracking == true;

	// The route so far, so the Run page can redraw it when it comes back
	public IReadOnlyList<(double Lat, double Lon)> CurrentRoute =>
		_currentRun?.RoutePoints.Select(p => (p.Latitude, p.Longitude)).ToList() ?? new List<(double, double)>();

	private int _secondsSinceNotification;

	private string BackgroundText() =>
		$"{DistanceKm:0.00} km · {FormatElapsed(_stopwatch.Elapsed)}" + (IsPaused ? " · Paused" : $" · {CurrentPaceMinPerKm} /km");

	private static string FormatElapsed(TimeSpan t) =>
		t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

	private readonly RunTrackerService _trackerService;
	private readonly Stopwatch _stopwatch = new();
	private readonly System.Timers.Timer _uiTimer;
	// Drops bad fixes, smooths the rest and decides when a step counts as distance
	private readonly GpsFilter _gps = new();
	private bool _isListening = false;

	private readonly OpenRouterService _openRouterService;

	// Spoken splits, tips and warnings (settings on the Profile page)
	private readonly VoiceCoach _coach;
	private int? _latestBpm;

	// Health Connect: live heart rate while running, and saving the finished run
	// v2: asked once more so existing users also see the new background read permission
	private const string HealthPermissionsAskedKey = "hc_run_permissions_asked_v2";
	private const int HeartRatePollSeconds = 15;
	private static readonly TimeSpan MaxHeartRateAge = TimeSpan.FromMinutes(2);
	private readonly HeartRateService _heartRate = new();
	private int _secondsSinceHeartRatePoll;

	[ObservableProperty]
	private string currentHeartRate = "--";

	// Injury risk: pre-run warning when the risk is HIGH, and the easy session option
	private readonly InjuryRiskService _risk = InjuryRiskService.Instance;

	[ObservableProperty]
	private bool showRiskWarning;

	[ObservableProperty]
	private string riskWarningText = "";

	[ObservableProperty]
	private bool isEasySession;

	public string RiskDisclaimer => RunWise.Services.InjuryRisk.RiskGuidance.Disclaimer;

    [ObservableProperty]
	private TimeSpan elapsedTime = TimeSpan.Zero;

	[ObservableProperty]
	private double distanceKm = 0;

	[ObservableProperty]
	private string currentPaceKmh = "0.0";

	// average pace so far in min/km
	[ObservableProperty]
	private string currentPaceMinPerKm = "--:--";

	// elevation gain from GPS altitude, smoothed to filter out GPS noise
	private readonly ElevationTracker _elevation = new();

	[ObservableProperty]
	private double elevationGainMeters = 0;

	// top speed from GPS speed readings, averaged over a few readings to ignore spikes
	private readonly SpeedTracker _speed = new();

	[ObservableProperty]
	private double maxSpeedKmh = 0;

	[ObservableProperty]
	private bool isTracking = false;

	[ObservableProperty]
	private bool isPaused = false;

	[ObservableProperty]
	private ObservableCollection<RunSession> runHistory = new();

	public event Func<double, double, Task>? OnLocationUpdated;
	public event Action<double, double>? OnFirstLocationFixed;
	public event Func<Task>? OnTrackingStopped;

	private RunSession? _currentRun;

	public RunViewModel()
	{
		_trackerService = new RunTrackerService();
		_openRouterService = new OpenRouterService();
		_coach = new VoiceCoach(_openRouterService, _risk);
		_uiTimer = new System.Timers.Timer(1000);
		_uiTimer.Elapsed += (s, e) =>
		{
			MainThread.BeginInvokeOnMainThread(() =>
			{
				// The run keeps going with the app closed: a screen being torn down must never stop it
				try
				{
					ElapsedTime = _stopwatch.Elapsed;
					if (_currentRun != null && _stopwatch.IsRunning)
					{
						_currentRun.Duration = _stopwatch.Elapsed;
						UpdatePace();

						// Notification text every 5 seconds is plenty and easy on the battery
						if (++_secondsSinceNotification >= 5)
						{
							_secondsSinceNotification = 0;
							RunBackground.Update(BackgroundText());
						}

						if (++_secondsSinceHeartRatePoll >= HeartRatePollSeconds)
						{
							_secondsSinceHeartRatePoll = 0;
							_ = RefreshHeartRateAsync();
						}
					}
				}
				catch (Exception ex)
				{
					Debug.WriteLine($"Run timer update failed: {ex.Message}");
				}
			});
		};
		LoadHistory();
	}

    private async void LoadHistory()
	{
		var runs = await _trackerService.GetAllRunsAsync();
		RunHistory.Clear();
		foreach (var run in runs)
		{
			RunHistory.Add(run);
		}
	}

	private void UpdatePace()
	{
		if (_currentRun != null && _stopwatch.Elapsed.TotalSeconds > 0)
		{
			var pace = _currentRun.DistanceKm / _stopwatch.Elapsed.TotalHours;
			CurrentPaceKmh = $"{pace:F1}";
			CurrentPaceMinPerKm = RunSession.FormatPace(_currentRun.DistanceKm, _stopwatch.Elapsed);
		}
	}

	[RelayCommand]
	public async Task StartTracking()
	{
		if (IsTracking) return;

		// High risk: ask first (continue / easy session / skip) unless they already chose an easy run today
		try
		{
			var risk = await _risk.GetCurrentAsync();
			IsEasySession = _risk.EasySessionChosenToday;
			if (risk is { Level: RunWise.Services.InjuryRisk.RiskLevel.High, HasEnoughData: true } && !IsEasySession)
			{
				var reasons = risk.FlaggedFactors.Take(2).Select(f => f.Name.ToLowerInvariant()).ToList();
				RiskWarningText = "Your recent training shows a high injury risk pattern" +
					(reasons.Count > 0 ? $" ({string.Join(", ", reasons)})" : "") +
					". A rest day or an easy run is the safer choice today.";
				ShowRiskWarning = true;
				return;
			}
		}
		catch (Exception ex)
		{
			// Never block a run because the risk check failed
			Debug.WriteLine($"Pre-run risk check failed: {ex.Message}");
		}

		await BeginTrackingAsync();
	}

	[RelayCommand]
	private async Task ContinueAnyway()
	{
		ShowRiskWarning = false;
		await BeginTrackingAsync();
	}

	[RelayCommand]
	private async Task StartEasyRun()
	{
		ShowRiskWarning = false;
		IsEasySession = true;
		await _risk.MarkEasySessionAsync();
		// The coach's start announcement mentions the easy session
		await BeginTrackingAsync();
	}

	[RelayCommand]
	private async Task SkipToday()
	{
		ShowRiskWarning = false;
		var page = Shell.Current?.CurrentPage;
		if (page != null)
			await page.DisplayAlertAsync("Rest day",
				"Good call. Resting today gives your body time to recover and adapt.", "OK");
	}

	private async Task BeginTrackingAsync()
	{
		if (IsTracking) return;

		// A run can't be tracked without GPS: ask for location first and don't start if it's refused
		if (!await EnsureLocationPermissionAsync()) return;

		await AskForHealthConnectOnceAsync();

		_currentRun = new RunSession();
		CurrentHeartRate = "--";
		_secondsSinceHeartRatePoll = 0;
		_ = RefreshHeartRateAsync();
		_gps.Reset();
		_elevation.Reset();
		_speed.Reset();
		ElapsedTime = TimeSpan.Zero;
		DistanceKm = 0;
		ElevationGainMeters = 0;
		MaxSpeedKmh = 0;
		CurrentPaceKmh = "0.0";
		CurrentPaceMinPerKm = "--:--";
		IsTracking = true;
		IsPaused = false;
		_latestBpm = null;

		// Fresh split counter for every run, with this runner's usual pace and max heart rate
		_coach.BeginRun(RunHistory, IsEasySession);
		_coach.AnnounceStart();

		_stopwatch.Restart();
		_uiTimer.Start();
		// Before GPS starts, while the app is on screen (Android only allows it from the foreground)
		_secondsSinceNotification = 0;
		// Location access was granted above (Android 14+ only starts a location service once it is)
		RunBackground.Start(BackgroundText());
		await StartLocationUpdates();
	}

	// Asks for location if needed. Returns false (and explains why) when the runner refuses,
	// so the run never starts without GPS.
	private static async Task<bool> EnsureLocationPermissionAsync()
	{
		try
		{
			var status = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
			if (status != PermissionStatus.Granted)
				status = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
			if (status == PermissionStatus.Granted) return true;

			var page = Shell.Current?.CurrentPage;
			if (page != null)
			{
				var openSettings = await page.DisplayAlertAsync("Location needed",
					"RunWise needs your location to track your run. Allow location access to start a run.",
					"Open settings", "Not now");
				if (openSettings) AppInfo.Current.ShowSettingsUI();
			}
			return false;
		}
		catch (Exception ex)
		{
			// If the check itself fails, don't block the run
			Debug.WriteLine($"Location permission check failed: {ex.Message}");
			return true;
		}
	}

	[RelayCommand]
	public async Task PauseTracking()
	{
		if (!IsTracking) return;

		if (IsPaused)
		{
			// Resume
			IsPaused = false;
			_stopwatch.Start();
			_uiTimer.Start();
			_coach.AnnounceResumed();
			RunBackground.Update(BackgroundText());
			// Start a new segment so walking around during the pause isn't counted
			_gps.Reset();
			await StartLocationUpdates();
		}
		else
		{
			// Pause
			IsPaused = true;
			_stopwatch.Stop();
			_uiTimer.Stop();
			_coach.AnnouncePaused();
			RunBackground.Update(BackgroundText());
			await StopLocationUpdates();
		}
	}

	[RelayCommand]
	public async Task StopTracking()
	{
		if (!IsTracking) return;

		_stopwatch.Stop();
		_uiTimer.Stop();
		_coach.AnnounceFinish(DistanceKm, _stopwatch.Elapsed);
		await StopLocationUpdates();
		RunBackground.Stop();

		// Under 50 m (a test, or GPS never got a signal): ask before it lands in history, stats and injury risk
		if (_currentRun != null && _currentRun.IsEmpty && !await ConfirmSaveEmptyRunAsync(_currentRun))
			_currentRun = null;

		if (_currentRun != null)
		{
			_currentRun.Duration = _stopwatch.Elapsed;
			_currentRun.EndTime = DateTime.UtcNow;

			// Estimate steps and calories based on distance if not set by sensors
			var km = _currentRun.DistanceMeters / 1000.0;
			// average steps per km ~1300, calories burned per km ~62 (approx)
			_currentRun.Steps = (int)Math.Round(km * 1300.0);
			_currentRun.Calories = (int)Math.Round(km * 62.0);
			_currentRun.CalculateElevation();
			_currentRun.CalculateMaxSpeed();

			await ApplyHeartRateAsync(_currentRun);
			await _trackerService.SaveRunAsync(_currentRun);
			await SaveToHealthConnectAsync(_currentRun);
			_ = RecalculateRiskAsync(_currentRun);
			// The watch usually syncs a few minutes later: attach its heart rate then, on its own
			if (_currentRun.AvgHeartRate == null) HeartRateAutoLink.AfterRun();

			RunHistory.Insert(0, _currentRun);
			_currentRun = null;
		}

		IsTracking = false;
		IsPaused = false;
		IsEasySession = false;
		ElapsedTime = TimeSpan.Zero;
		DistanceKm = 0;
		ElevationGainMeters = 0;
		MaxSpeedKmh = 0;
		CurrentPaceKmh = "0.0";
		CurrentPaceMinPerKm = "--:--";
		CurrentHeartRate = "--";

		// Notify that tracking has stopped
		if (OnTrackingStopped != null)
			await OnTrackingStopped.Invoke();
	}

	// The Run page's own pop-up while it's on screen; true = save anyway, false = discard
	public Func<RunSession, Task<bool>>? AskSaveEmptyRun { get; set; }

	// True = save it anyway. Without a page to ask on, the run is kept (never lose a run silently).
	private async Task<bool> ConfirmSaveEmptyRunAsync(RunSession run)
	{
		try
		{
			run.Duration = _stopwatch.Elapsed;
			if (AskSaveEmptyRun is { } ask) return await ask(run);

			var page = Shell.Current?.CurrentPage;
			if (page == null) return true;
			var metres = Math.Round(run.DistanceMeters);
			return !await page.DisplayAlertAsync("Discard this run?",
				$"This run only recorded {metres:0} m, so it was probably a test or GPS had no signal. " +
				"Discarding keeps it out of your history and stats.",
				"Discard", "Save anyway");
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Empty run prompt failed: {ex.Message}");
			return true;
		}
	}

	// Re-scores the injury risk with the run that was just saved. The saved run is added
	// explicitly in case the server sync failed and the fetched history doesn't have it yet.
	private async Task RecalculateRiskAsync(RunSession saved)
	{
		try
		{
			var runs = await _trackerService.GetAllRunsAsync();
			var earlier = runs.Where(r => r.Id != saved.Id).ToList();
			await _risk.RecalculateAsync(earlier.Append(saved));

			// First saved run is a good moment to ask for notifications (Android 13+)
			await NotificationService.RequestPermissionOnceAsync();
			NotificationService.CheckPersonalBests(saved, earlier);
			NotificationService.CheckAchievements(saved, earlier);
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Injury risk recalculation failed: {ex.Message}");
		}
	}

	// Shows the Health Connect dialog before the first run only, so runs can be saved there.
	// Later the user can still grant access from the Heart rate page or the Health Connect app.
	private async Task AskForHealthConnectOnceAsync()
	{
		try
		{
			if (Preferences.Default.Get(HealthPermissionsAskedKey, false)) return;
			if (_heartRate.GetStatus() != HealthConnectStatus.Available) return;
			Preferences.Default.Set(HealthPermissionsAskedKey, true);
			await _heartRate.RequestRunPermissionsAsync();
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Health Connect permission error: {ex.Message}");
		}
	}

	private async Task RefreshHeartRateAsync()
	{
		try
		{
			if (!await _heartRate.CanReadAsync()) return;
			var latest = await _heartRate.ReadLatestHeartRateAsync(MaxHeartRateAge);
			// Run may have stopped while Health Connect was answering
			if (!IsTracking) return;
			CurrentHeartRate = latest != null ? latest.Bpm.ToString() : "--";
			_latestBpm = latest?.Bpm;
			if (latest != null) _coach.OnHeartRate(latest.Bpm);
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Live heart rate error: {ex.Message}");
		}
	}

	// Heart rate stats go into the saved run when the watch has already synced the whole run.
	// Otherwise they stay empty and HeartRateAutoLink fills them in once it has.
	private async Task ApplyHeartRateAsync(RunSession run)
	{
		try
		{
			if (!await _heartRate.CanReadAsync()) return;
			var readings = await _heartRate.ReadRunHeartRateAsync(run);
			if (HeartRateAutoLink.IsComplete(run, readings, DateTime.Now))
				HeartRateService.ApplyStats(run, readings);
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Run heart rate error: {ex.Message}");
		}
	}

	private async Task SaveToHealthConnectAsync(RunSession run)
	{
		try
		{
			await _heartRate.SaveRunAsync(run);
		}
		catch (Exception ex)
		{
			// The run is already saved in RunWise; Health Connect is a bonus
			Debug.WriteLine($"Health Connect save error: {ex.Message}");
		}
	}

	private async Task StartLocationUpdates()
	{
		if (_isListening) return;

		try
		{
			// Only centres the map: the last known location can be minutes old and far away,
			// so it never goes into the route or the distance
			var last = await Geolocation.Default.GetLastKnownLocationAsync();
			if (last != null)
				OnFirstLocationFixed?.Invoke(last.Latitude, last.Longitude);

			// Shared with the Run page preview, so GPS is usually already locked on and keeps running
			LocationHub.FixReceived += OnLocationChanged;
			_isListening = await LocationHub.AcquireAsync(LocationHolder);
			if (!_isListening)
			{
				LocationHub.FixReceived -= OnLocationChanged;
				return;
			}

			// Start the route from the position the preview already has, instead of waiting for the next fix
			if (LocationHub.FreshFix(TimeSpan.FromSeconds(5)) is { } warm)
				OnLocationChanged(warm);
		}
		catch (Exception ex)
		{
			Console.WriteLine($"Location error: {ex.Message}");
		}
	}

	private const string LocationHolder = "run";

	private async Task StopLocationUpdates()
	{
		if (!_isListening) return;

		LocationHub.FixReceived -= OnLocationChanged;
		LocationHub.Release(LocationHolder);
		_isListening = false;
		await Task.CompletedTask;
	}

	private void OnLocationChanged(LocationFix location)
	{
		MainThread.BeginInvokeOnMainThread(async () =>
		{
		  // A screen being torn down while the app closes must never break the recording
		  try
		  {
			if (_currentRun == null) return;

			if (IsPaused) return;

			var fix = new GpsFix(location.Latitude, location.Longitude, location.AccuracyMeters, location.Time);
			var step = _gps.Add(fix, DateTimeOffset.UtcNow);
			// Too inaccurate, too old or an impossible jump
			if (!step.Accepted) return;

			// only keep altitude when the fix is accurate enough vertically
			double? altitude = ElevationTracker.IsUsable(location.Altitude, location.VerticalAccuracyMeters)
				? location.Altitude
				: null;

			// GPS speed (m/s) when the phone gives it, otherwise distance / time since the last fix
			double? speedKmh = (location.SpeedMps ?? step.ImpliedSpeedMps) * 3.6;
			if (!SpeedTracker.IsUsable(speedKmh, location.AccuracyMeters)) speedKmh = null;

			_elevation.Add(altitude);
			ElevationGainMeters = _elevation.GainMeters;

			_speed.Add(speedKmh);
			MaxSpeedKmh = _speed.MaxKmh;

			// The first fix of a run (or after resuming) starts the route; after that only real
			// movement is added, so GPS jitter while standing still adds no distance or zigzags
			var isFirstPoint = _currentRun.RoutePoints.Count == 0;
			if (!step.Moved && !isFirstPoint) return;

			_currentRun.RoutePoints.Add(new RoutePoint { Latitude = step.Latitude, Longitude = step.Longitude, Altitude = altitude, Speed = speedKmh });

			if (step.Moved)
			{
				DistanceKm += step.DistanceMeters / 1000.0;
				_currentRun.DistanceMeters += step.DistanceMeters;
				UpdatePace();

				// Voice coach: announces a split each time the chosen interval is passed
				_coach.OnProgress(DistanceKm, _stopwatch.Elapsed, _latestBpm);
			}

			if (OnLocationUpdated != null)
				await OnLocationUpdated.Invoke(step.Latitude, step.Longitude);
		  }
		  catch (Exception ex)
		  {
			Debug.WriteLine($"Run location update failed: {ex.Message}");
		  }
		});
	}

}
