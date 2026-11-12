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
	private readonly RunTrackerService _trackerService;
	private readonly Stopwatch _stopwatch = new();
	private readonly System.Timers.Timer _uiTimer;
	private Location? _lastLocation;
	private bool _isListening = false;

	// next kilometer milestone to announce (1km, 2km, ...)
	private double _nextMilestoneKm = 1.0;
	private readonly OpenRouterService _openRouterService;
    private bool _overexertionAlerted;

	// Health Connect: live heart rate while running, and saving the finished run
	private const string HealthPermissionsAskedKey = "hc_run_permissions_asked";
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
	private DateTimeOffset? _lastFixTime;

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
		_uiTimer = new System.Timers.Timer(1000);
		_uiTimer.Elapsed += (s, e) =>
		{
			MainThread.BeginInvokeOnMainThread(() =>
			{
				ElapsedTime = _stopwatch.Elapsed;
				if (_currentRun != null && _stopwatch.IsRunning)
				{
					_currentRun.Duration = _stopwatch.Elapsed;
					UpdatePace();

					if (++_secondsSinceHeartRatePoll >= HeartRatePollSeconds)
					{
						_secondsSinceHeartRatePoll = 0;
						_ = RefreshHeartRateAsync();
					}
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

			// Check for overexertion (threshold: 15 km/h)
			if (pace > 15.0 && !_overexertionAlerted)
			{
				_overexertionAlerted = true;
				_ = TriggerOverexertionAlertAsync(pace);
			}
			else if (pace <= 15.0 && _overexertionAlerted)
			{
				// reset alert when pace drops back below threshold
				_overexertionAlerted = false;
			}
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
		await BeginTrackingAsync();
		try { await TextToSpeech.Default.SpeakAsync("Easy session today. Keep a relaxed, conversational pace."); } catch { }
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

		await AskForHealthConnectOnceAsync();

		_currentRun = new RunSession();
		CurrentHeartRate = "--";
		_secondsSinceHeartRatePoll = 0;
		_ = RefreshHeartRateAsync();
		_lastLocation = null;
		_elevation.Reset();
		_speed.Reset();
		_lastFixTime = null;
		ElapsedTime = TimeSpan.Zero;
		DistanceKm = 0;
		ElevationGainMeters = 0;
		MaxSpeedKmh = 0;
		CurrentPaceKmh = "0.0";
		CurrentPaceMinPerKm = "--:--";
		IsTracking = true;
		IsPaused = false;

		_stopwatch.Restart();
		_uiTimer.Start();
		await StartLocationUpdates();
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
			await StartLocationUpdates();
		}
		else
		{
			// Pause
			IsPaused = true;
			_stopwatch.Stop();
			_uiTimer.Stop();
			await StopLocationUpdates();
		}
	}

	[RelayCommand]
	public async Task StopTracking()
	{
		if (!IsTracking) return;

		_stopwatch.Stop();
		_uiTimer.Stop();
		await StopLocationUpdates();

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
		}
		catch (Exception ex)
		{
			Debug.WriteLine($"Live heart rate error: {ex.Message}");
		}
	}

	// Heart rate stats go into the saved run. A watch that hasn't synced yet leaves them empty;
	// the run details page fills them in later.
	private async Task ApplyHeartRateAsync(RunSession run)
	{
		try
		{
			if (!await _heartRate.CanReadAsync()) return;
			HeartRateService.ApplyStats(run, await _heartRate.ReadRunHeartRateAsync(run));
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
			var last = await Geolocation.Default.GetLastKnownLocationAsync();
			if (last != null)
			{
				OnFirstLocationFixed?.Invoke(last.Latitude, last.Longitude);
				if (_currentRun != null)
				{
					//_currentRun.RoutePoints.Add((last.Latitude, last.Longitude));
					_currentRun.RoutePoints.Add(new RoutePoint { Latitude = last.Latitude, Longitude = last.Longitude });
				}
			}

			var listenRequest = new GeolocationListeningRequest(GeolocationAccuracy.Best);
			Geolocation.Default.LocationChanged += OnLocationChanged;
			_isListening = await Geolocation.Default.StartListeningForegroundAsync(listenRequest);
		}
		catch (Exception ex)
		{
			Console.WriteLine($"Location error: {ex.Message}");
		}
	}

	private async Task StopLocationUpdates()
	{
		if (!_isListening) return;

		Geolocation.Default.LocationChanged -= OnLocationChanged;
		Geolocation.Default.StopListeningForeground();
		_isListening = false;
	}

	private void OnLocationChanged(object? sender, GeolocationLocationChangedEventArgs e)
	{
		MainThread.BeginInvokeOnMainThread(async () =>
		{
			if (_currentRun == null) return;

			var lat = e.Location.Latitude;
			var lon = e.Location.Longitude;

			// only keep altitude when the fix is accurate enough vertically
			double? altitude = ElevationTracker.IsUsable(e.Location.Altitude, e.Location.VerticalAccuracy)
				? e.Location.Altitude
				: null;

			// GPS speed (m/s) when the phone gives it, otherwise distance / time since the last fix
			double? speedKmh = e.Location.Speed * 3.6;
			if (speedKmh == null && _lastLocation != null && _lastFixTime is DateTimeOffset lastTime)
			{
				var seconds = (e.Location.Timestamp - lastTime).TotalSeconds;
				if (seconds > 0)
					speedKmh = DistanceBetween(_lastLocation.Latitude, _lastLocation.Longitude, lat, lon) / seconds * 3.6;
			}
			if (!SpeedTracker.IsUsable(speedKmh, e.Location.Accuracy)) speedKmh = null;
			_lastFixTime = e.Location.Timestamp;

			//_currentRun.RoutePoints.Add((lat, lon));
			_currentRun.RoutePoints.Add(new RoutePoint { Latitude = lat, Longitude = lon, Altitude = altitude, Speed = speedKmh });

			_elevation.Add(altitude);
			ElevationGainMeters = _elevation.GainMeters;

			_speed.Add(speedKmh);
			MaxSpeedKmh = _speed.MaxKmh;

			if (_lastLocation != null)
			{
				double distance = DistanceBetween(
					_lastLocation.Latitude, _lastLocation.Longitude,
					lat, lon);

				DistanceKm += distance / 1000.0;
				_currentRun.DistanceMeters += distance;
				UpdatePace();

				// Check for kilometer milestones (1km, 2km, ...)
				if (DistanceKm >= _nextMilestoneKm - 0.0001)
				{
					// capture milestone value
					var milestone = _nextMilestoneKm;
					// schedule async coaching without blocking location handler
					_ = TriggerCoachingAsync(milestone);
					_nextMilestoneKm += 1.0;
				}
			}


			_lastLocation = new Location(lat, lon);

			if (OnLocationUpdated != null)
				await OnLocationUpdated.Invoke(lat, lon);
		});
	}

	private double DistanceBetween(double lat1, double lon1, double lat2, double lon2)
	{
		double R = 6371000;
		double dLat = (lat2 - lat1) * Math.PI / 180.0;
		double dLon = (lon2 - lon1) * Math.PI / 180.0;
		double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
				   Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0) *
				   Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
		double c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
		return R * c;
	}

	private async Task TriggerCoachingAsync(double milestoneKm)
	{
		try
		{
			// Build a concise prompt for the AI
			var prompt = $"You are a friendly running coach. The runner has just reached {milestoneKm:F0} km. Give a short (1-2 sentence) motivational cue and one quick tip to maintain pace or form. Keep it upbeat and concise. make it short, Also tell him that he has reached the milestone";
			// Live risk context (level + pattern names only) so cues stay calm when risk is elevated
			var riskContext = _risk.GetCoachPromptContext();
			if (riskContext.Length > 0) prompt += " " + riskContext;

			var cue = await _openRouterService.GetCoachingCueAsync(prompt);
			if (!string.IsNullOrWhiteSpace(cue))
			{
				await TextToSpeech.Default.SpeakAsync(cue);
			}
			else
			{
				await TextToSpeech.Default.SpeakAsync($"Great job — you've reached {milestoneKm:F0} kilometers. Keep it up!");
			}

			// When the risk isn't shared with the AI, still give the safety cue locally
			if (riskContext.Length == 0 && (IsEasySession || _risk.Current?.Level == RunWise.Services.InjuryRisk.RiskLevel.High))
				await TextToSpeech.Default.SpeakAsync("Remember to keep it easy today.");
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"Coaching error: {ex}");
			await TextToSpeech.Default.SpeakAsync($"Great job — you've reached {milestoneKm:F0} kilometers. Keep going!");
		}
	}

    private async Task TriggerOverexertionAlertAsync(double paceKmh)
    {
        try
        {
            // Try to get a short warning from the AI first
            var prompt = $"You are a concise safety coach. The runner is currently running at {paceKmh:F1} km/h, which is very fast. Give a short (1-2 sentence) warning to slow down slightly to avoid overexertion and also give him a quick tip to maintain pace or form.";
            var riskContext = _risk.GetCoachPromptContext();
            if (riskContext.Length > 0) prompt += " " + riskContext;

            var cue = await _openRouterService.GetCoachingCueAsync(prompt);
            if (!string.IsNullOrWhiteSpace(cue))
            {
                await TextToSpeech.Default.SpeakAsync(cue);
            }
            else
            {
                await TextToSpeech.Default.SpeakAsync($"Warning: your speed is {paceKmh:F1} kilometers per hour. Please slow down to avoid overexertion.");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Overexertion alert error: {ex}");
            await TextToSpeech.Default.SpeakAsync($"Warning: your speed is {paceKmh:F1} kilometers per hour. Please slow down to avoid overexertion.");
        }
    }

}
