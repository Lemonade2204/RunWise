using Android.App;
using Android.Content.PM;
using Android.OS;
using AndroidX.Activity.Result;
using AndroidX.Health.Connect.Client;

namespace RunWise
{
    [Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
    public class MainActivity : MauiAppCompatActivity
    {
        public static MainActivity? Current { get; private set; }

        private ActivityResultLauncher? _healthPermissionLauncher;
        private TaskCompletionSource<ICollection<string>>? _healthPermissionTcs;

        // Health Connect's per-workout "allow access to this route?" screen
        private ActivityResultLauncher? _routeLauncher;
        private TaskCompletionSource<Java.Lang.Object?>? _routeTcs;

        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);
            Current = this;

            // Activity result launchers must be registered before the activity is started
            try
            {
                var contract = PermissionController.CreateRequestPermissionResultContract();
                _healthPermissionLauncher = RegisterForActivityResult(contract, new ResultCallback(OnHealthPermissionResult));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Health Connect launcher unavailable: {ex.Message}");
            }
            try
            {
                _routeLauncher = RegisterForActivityResult(
                    new AndroidX.Health.Connect.Client.Contracts.ExerciseRouteRequestContract(),
                    new ResultCallback(result =>
                    {
                        _routeTcs?.TrySetResult(result);
                        _routeTcs = null;
                    }));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Health Connect route launcher unavailable: {ex.Message}");
            }

            OpenNotificationRoute(Intent);
        }

        // Tapping a notification while the app is already open
        protected override void OnNewIntent(Android.Content.Intent? intent)
        {
            base.OnNewIntent(intent);
            OpenNotificationRoute(intent);
        }

        // Notifications carry the page to open (e.g. "//history"); wait for the Shell on a cold start
        private static void OpenNotificationRoute(Android.Content.Intent? intent)
        {
            var route = intent?.GetStringExtra(RunWise.Services.NotificationService.RouteExtra);
            if (string.IsNullOrEmpty(route)) return;
            intent!.RemoveExtra(RunWise.Services.NotificationService.RouteExtra);

            _ = Task.Run(async () =>
            {
                for (int i = 0; i < 50 && Shell.Current == null; i++) await Task.Delay(100);
                await Task.Delay(300);
                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    try
                    {
                        if (Shell.Current != null) await Shell.Current.GoToAsync(route);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Notification route failed: {ex.Message}");
                    }
                });
            });
        }

        protected override void OnDestroy()
        {
            if (Current == this) Current = null;
            base.OnDestroy();
        }

        // Opens the Health Connect permission dialog and returns the permissions that were granted.
        public Task<ICollection<string>> RequestHealthPermissionsAsync(IEnumerable<string> permissions)
        {
            if (_healthPermissionLauncher == null)
                return Task.FromResult<ICollection<string>>(Array.Empty<string>());

            _healthPermissionTcs?.TrySetCanceled();
            _healthPermissionTcs = new TaskCompletionSource<ICollection<string>>();

            var set = new Java.Util.HashSet();
            foreach (var p in permissions) set.Add(new Java.Lang.String(p));
            _healthPermissionLauncher.Launch(set);

            return _healthPermissionTcs.Task;
        }

        // Asks the runner to allow one workout's route; the ExerciseRoute, or null when declined
        public Task<Java.Lang.Object?> RequestExerciseRouteAsync(string exerciseSessionId)
        {
            if (_routeLauncher == null) return Task.FromResult<Java.Lang.Object?>(null);
            _routeTcs?.TrySetResult(null);
            _routeTcs = new TaskCompletionSource<Java.Lang.Object?>();
            _routeLauncher.Launch(new Java.Lang.String(exerciseSessionId));
            return _routeTcs.Task;
        }

        private void OnHealthPermissionResult(Java.Lang.Object? result)
        {
            var granted = new List<string>();
            if (result is Java.Util.ISet set)
            {
                var it = set.Iterator();
                while (it.HasNext) granted.Add(it.Next()?.ToString() ?? "");
            }
            _healthPermissionTcs?.TrySetResult(granted);
            _healthPermissionTcs = null;
        }

        private sealed class ResultCallback : Java.Lang.Object, IActivityResultCallback
        {
            private readonly Action<Java.Lang.Object?> _onResult;
            public ResultCallback(Action<Java.Lang.Object?> onResult) => _onResult = onResult;
            public void OnActivityResult(Java.Lang.Object? result) => _onResult(result);
        }
    }
}
