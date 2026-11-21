using AndroidX.Health.Connect.Client;
using AndroidX.Health.Connect.Client.Records;
using AndroidX.Health.Connect.Client.Records.Metadata;
using AndroidX.Health.Connect.Client.Request;
using AndroidX.Health.Connect.Client.Response;
using AndroidX.Health.Connect.Client.Time;
using Kotlin.Coroutines;
using Kotlin.Coroutines.Intrinsics;
using Kotlin.Jvm;
using Device = AndroidX.Health.Connect.Client.Records.Metadata.Device;

namespace RunWise.Services
{
    public partial class HeartRateService
    {
        private const string ReadHeartRatePermission = "android.permission.health.READ_HEART_RATE";
        private const string ReadRestingHeartRatePermission = "android.permission.health.READ_RESTING_HEART_RATE";
        private const string WriteExercisePermission = "android.permission.health.WRITE_EXERCISE";
        private const string WriteDistancePermission = "android.permission.health.WRITE_DISTANCE";
        // Lets RunWise attach heart rate to a run after the watch syncs, even with the app closed
        private const string ReadInBackgroundPermission = "android.permission.health.READ_HEALTH_DATA_IN_BACKGROUND";
        // Asked for together so the user sees a single Health Connect dialog
        private static readonly string[] BasePermissions =
        {
            ReadHeartRatePermission, ReadRestingHeartRatePermission, WriteExercisePermission, WriteDistancePermission
        };

        // The background permission is only asked for where Health Connect supports it
        private static string[] Permissions =>
            BackgroundReadSupported() ? BasePermissions.Append(ReadInBackgroundPermission).ToArray() : BasePermissions;

        private static bool BackgroundReadSupported()
        {
            try
            {
                if (HealthConnectClient.GetSdkStatus(Context) != HealthConnectClient.SdkAvailable) return false;
                var client = HealthConnectClient.GetOrCreate(Context);
                return client.Features.GetFeatureStatus(HealthConnectFeatures.FeatureReadHealthDataInBackground)
                       == HealthConnectFeatures.FeatureStatusAvailable;
            }
            catch
            {
                return false;
            }
        }

        private async Task<bool> CanReadInBackgroundCoreAsync()
        {
            if (!BackgroundReadSupported()) return false;
            return (await GetGrantedPermissionsAsync()).Contains(ReadInBackgroundPermission);
        }

        private static Android.Content.Context Context => Platform.AppContext;

        private HealthConnectStatus GetStatusCore()
        {
            try
            {
                var status = HealthConnectClient.GetSdkStatus(Context);
                if (status == HealthConnectClient.SdkAvailable) return HealthConnectStatus.Available;
                if (status == HealthConnectClient.SdkUnavailableProviderUpdateRequired) return HealthConnectStatus.UpdateRequired;
                return HealthConnectStatus.NotInstalled;
            }
            catch
            {
                return HealthConnectStatus.NotSupported;
            }
        }

        private async Task<bool> HasPermissionsCoreAsync() =>
            (await GetGrantedPermissionsAsync()).Contains(ReadHeartRatePermission);

        private async Task<List<string>> GetGrantedPermissionsAsync()
        {
            if (GetStatusCore() != HealthConnectStatus.Available) return new List<string>();

            var client = HealthConnectClient.GetOrCreate(Context);
            var result = await SuspendAsync(c => client.PermissionController.GetGrantedPermissions(c));
            return ToStrings(result);
        }

        // Unlike the Connect button this also asks when only the write permissions are missing
        // (e.g. heart rate access was granted before RunWise could save runs)
        private async Task<bool> RequestRunPermissionsCoreAsync()
        {
            if (GetStatusCore() != HealthConnectStatus.Available) return false;
            var granted = await GetGrantedPermissionsAsync();
            var wanted = Permissions;
            if (wanted.All(granted.Contains)) return true;

            var activity = MainActivity.Current;
            if (activity == null) return false;

            var result = await MainThread.InvokeOnMainThreadAsync(() => activity.RequestHealthPermissionsAsync(wanted));
            return result.Contains(WriteExercisePermission);
        }

        private async Task<bool> SaveRunCoreAsync(RunWise.Models.RunSession run)
        {
            var granted = await GetGrantedPermissionsAsync();
            if (!granted.Contains(WriteExercisePermission)) return false;

            var start = run.StartTime.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(run.StartTime, DateTimeKind.Utc)
                : run.StartTime;
            var end = run.EndTime is DateTime e && e > start ? e : start + run.Duration;
            if (end <= start) return false;

            var startInstant = ToInstant(start);
            var endInstant = ToInstant(end);
            var startOffset = ToZoneOffset(start);
            var endOffset = ToZoneOffset(end);
            var device = new Device(Device.TypePhone, Android.OS.Build.Manufacturer, Android.OS.Build.Model);

            // The client record ids make saving the same run twice update it instead of duplicating it.
            // The C# binding doesn't declare that records implement Record, so they're cast on the Java side.
            var records = new List<IRecord>
            {
                Android.Runtime.Extensions.JavaCast<IRecord>(new ExerciseSessionRecord(
                    startInstant, startOffset, endInstant, endOffset,
                    Metadata.ActivelyRecorded(device, $"runwise-session-{run.Id}"),
                    ExerciseSessionRecord.ExerciseTypeRunning, "RunWise run"))
            };
            if (run.DistanceMeters > 0 && granted.Contains(WriteDistancePermission))
            {
                records.Add(Android.Runtime.Extensions.JavaCast<IRecord>(new DistanceRecord(
                    startInstant, startOffset, endInstant, endOffset,
                    AndroidX.Health.Connect.Client.Units.Length.InvokeMeters(run.DistanceMeters),
                    Metadata.ActivelyRecorded(device, $"runwise-distance-{run.Id}"))));
            }

            var client = HealthConnectClient.GetOrCreate(Context);
            await SuspendAsync(c => client.InsertRecords(records, c));
            return true;
        }

        // --- Importing runs recorded by watches (Samsung Health, Fitbit, Garmin, ...) ---

        private const string ReadExercisePermission = "android.permission.health.READ_EXERCISE";
        private const string ReadExerciseRoutesPermission = "android.permission.health.READ_EXERCISE_ROUTES";
        private const string ReadDistancePermission = "android.permission.health.READ_DISTANCE";
        private const string ReadStepsPermission = "android.permission.health.READ_STEPS";
        private const string ReadTotalCaloriesPermission = "android.permission.health.READ_TOTAL_CALORIES_BURNED";
        private const string ReadActiveCaloriesPermission = "android.permission.health.READ_ACTIVE_CALORIES_BURNED";

        private static readonly string[] ImportPermissions =
        {
            ReadExercisePermission, ReadExerciseRoutesPermission, ReadDistancePermission, ReadStepsPermission,
            ReadTotalCaloriesPermission, ReadActiveCaloriesPermission, ReadHeartRatePermission
        };

        private async Task<bool> CanImportRunsCoreAsync() =>
            (await GetGrantedPermissionsAsync()).Contains(ReadExercisePermission);

        private async Task<bool> RequestImportPermissionsCoreAsync()
        {
            if (GetStatusCore() != HealthConnectStatus.Available) return false;
            var granted = await GetGrantedPermissionsAsync();
            // The route permission isn't offered on every Health Connect version, so it isn't required
            if (ImportPermissions.Where(p => p != ReadExerciseRoutesPermission).All(granted.Contains)) return true;

            var activity = MainActivity.Current;
            if (activity == null) return false;

            var result = await MainThread.InvokeOnMainThreadAsync(() => activity.RequestHealthPermissionsAsync(ImportPermissions));
            return result.Contains(ReadExercisePermission);
        }

        private async Task<List<WatchWorkout>> ReadWatchWorkoutsCoreAsync(DateTime start, DateTime end)
        {
            var workouts = new List<WatchWorkout>();
            var granted = await GetGrantedPermissionsAsync();
            if (!granted.Contains(ReadExercisePermission)) return workouts;

            var ownPackage = Context.PackageName;
            var sessions = await ReadRecordsRawAsync(Java.Lang.Class.FromType(typeof(ExerciseSessionRecord)), start, end, new List<DataOrigin>());
            foreach (var record in sessions)
            {
                if (record is not ExerciseSessionRecord session) continue;
                if (session.ExerciseType != ExerciseSessionRecord.ExerciseTypeRunning &&
                    session.ExerciseType != ExerciseSessionRecord.ExerciseTypeRunningTreadmill) continue;

                var origin = session.Metadata.DataOrigin;
                // RunWise's own runs are already in the history
                if (origin.PackageName == ownPackage) continue;

                try
                {
                    workouts.Add(await ToWorkoutAsync(session, origin, granted));
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Skipping workout {session.Metadata.Id}: {ex.Message}");
                }
            }
            return workouts;
        }

        private async Task<WatchWorkout> ToWorkoutAsync(ExerciseSessionRecord session, DataOrigin origin, List<string> granted)
        {
            var start = ToUtc(session.StartTime);
            var end = ToUtc(session.EndTime);
            // Only the recording app's own numbers: the phone may have logged distance/steps too
            var origins = new List<DataOrigin> { origin };

            double? distance = null;
            if (granted.Contains(ReadDistancePermission))
                distance = await SumAsync<DistanceRecord>(start, end, origins, r =>
                    (ToUtc(r.StartTime), ToUtc(r.EndTime), r.Distance.Meters));

            double? steps = null;
            if (granted.Contains(ReadStepsPermission))
                steps = await SumAsync<StepsRecord>(start, end, origins, r =>
                    (ToUtc(r.StartTime), ToUtc(r.EndTime), r.Count));

            double? calories = null;
            if (granted.Contains(ReadTotalCaloriesPermission))
                calories = await SumAsync<TotalCaloriesBurnedRecord>(start, end, origins, r =>
                    (ToUtc(r.StartTime), ToUtc(r.EndTime), r.Energy.Kilocalories));
            if (calories is null or <= 0 && granted.Contains(ReadActiveCaloriesPermission))
                calories = await SumAsync<ActiveCaloriesBurnedRecord>(start, end, origins, r =>
                    (ToUtc(r.StartTime), ToUtc(r.EndTime), r.Energy.Kilocalories));

            // Without the route permission (or on older Health Connect) the route says ConsentRequired
            var route = new List<RunWise.Models.RunSession.RoutePoint>();
            if (session.ExerciseRouteResult is ExerciseRouteResult.Data data)
            {
                foreach (var location in data.ExerciseRoute.Route)
                {
                    route.Add(new RunWise.Models.RunSession.RoutePoint
                    {
                        Latitude = location.Latitude,
                        Longitude = location.Longitude,
                        Altitude = location.Altitude?.Meters
                    });
                }
            }

            // No blanket route permission on this phone: the route can still be read once the
            // runner allows it for this workout (RequestWatchRouteCoreAsync)
            var needsConsent = session.ExerciseRouteResult is ExerciseRouteResult.ConsentRequired;

            return new WatchWorkout(session.Metadata.Id, origin.PackageName, start, end,
                distance, steps is double s ? (int)Math.Round(s) : null, calories, route, needsConsent);
        }

        // Shows Health Connect's "allow access to this route?" screen for one workout. The route,
        // or null when the runner declined or there was nothing to share.
        private async Task<List<RunWise.Models.RunSession.RoutePoint>?> RequestWatchRouteCoreAsync(string recordId)
        {
            var activity = MainActivity.Current;
            if (activity == null || GetStatusCore() != HealthConnectStatus.Available) return null;

            var result = await MainThread.InvokeOnMainThreadAsync(() => activity.RequestExerciseRouteAsync(recordId));
            if (result is not ExerciseRoute route) return null;

            var points = new List<RunWise.Models.RunSession.RoutePoint>();
            foreach (var location in route.Route)
                points.Add(new RunWise.Models.RunSession.RoutePoint
                {
                    Latitude = location.Latitude,
                    Longitude = location.Longitude,
                    Altitude = location.Altitude?.Meters
                });
            return points.Count >= 2 ? points : null;
        }

        // Adds up records inside the window. A record that only partly overlaps it counts
        // in proportion. Null when there were no records at all.
        private async Task<double?> SumAsync<T>(DateTime start, DateTime end, List<DataOrigin> origins,
            Func<T, (DateTime Start, DateTime End, double Value)> read) where T : Java.Lang.Object
        {
            var records = await ReadRecordsRawAsync(Java.Lang.Class.FromType(typeof(T)), start, end, origins);
            if (records.Count == 0) return null;

            double total = 0;
            foreach (var record in records)
            {
                if (record is not T typed) continue;
                var (from, to, value) = read(typed);
                var length = (to - from).TotalSeconds;
                if (length <= 0) { total += value; continue; }
                var overlap = ((to < end ? to : end) - (from > start ? from : start)).TotalSeconds;
                total += value * Math.Clamp(overlap / length, 0, 1);
            }
            return total;
        }

        private static DateTime ToUtc(Java.Time.Instant instant) =>
            DateTimeOffset.FromUnixTimeMilliseconds(instant.ToEpochMilli()).UtcDateTime;

        private async Task<bool> RequestPermissionsCoreAsync()
        {
            if (GetStatusCore() != HealthConnectStatus.Available) return false;
            if (await HasPermissionsCoreAsync()) return true;

            var activity = MainActivity.Current;
            if (activity == null) return false;

            var granted = await MainThread.InvokeOnMainThreadAsync(() => activity.RequestHealthPermissionsAsync(Permissions));
            return granted.Contains(ReadHeartRatePermission);
        }

        private async Task<List<HeartRateReading>> ReadHeartRateCoreAsync(DateTime start, DateTime end)
        {
            // Health Connect matches a heart rate record by its start time, but one record holds a
            // whole series of samples (often hours of them). Read from earlier so a record that began
            // before the window still counts, then keep only the samples that fall inside it.
            var from = ToLocal(start);
            var to = ToLocal(end);
            var readings = new List<HeartRateReading>();
            foreach (var record in await ReadRecordsAsync(Java.Lang.Class.FromType(typeof(HeartRateRecord)), start - SeriesLookBack, end))
            {
                if (record is not HeartRateRecord hr) continue;
                foreach (var sample in hr.Samples)
                {
                    var time = ToLocal(sample.Time);
                    if (time >= from && time <= to)
                        readings.Add(new HeartRateReading(time, (int)sample.BeatsPerMinute));
                }
            }
            return readings.OrderBy(r => r.Time).ToList();
        }

        private static readonly TimeSpan SeriesLookBack = TimeSpan.FromHours(12);

        private static DateTime ToLocal(DateTime time) => time.Kind == DateTimeKind.Utc ? time.ToLocalTime() : time;

        private async Task<List<HeartRateReading>> ReadRestingHeartRateCoreAsync(DateTime start, DateTime end)
        {
            var readings = new List<HeartRateReading>();
            foreach (var record in await ReadRecordsAsync(Java.Lang.Class.FromType(typeof(RestingHeartRateRecord)), start, end))
            {
                if (record is RestingHeartRateRecord rhr)
                    readings.Add(new HeartRateReading(ToLocal(rhr.Time), (int)rhr.BeatsPerMinute));
            }
            return readings.OrderBy(r => r.Time).ToList();
        }

        private async Task<List<Java.Lang.Object>> ReadRecordsAsync(Java.Lang.Class recordClass, DateTime start, DateTime end)
        {
            if (!await HasPermissionsCoreAsync()) return new List<Java.Lang.Object>();
            return await ReadRecordsRawAsync(recordClass, start, end, new List<DataOrigin>());
        }

        // Callers check the record type's read permission first. An empty origins list means every app.
        private async Task<List<Java.Lang.Object>> ReadRecordsRawAsync(Java.Lang.Class recordClass, DateTime start, DateTime end,
            List<DataOrigin> origins)
        {
            var records = new List<Java.Lang.Object>();
            var client = HealthConnectClient.GetOrCreate(Context);
            var kclass = JvmClassMappingKt.GetKotlinClass(recordClass);
            var filter = TimeRangeFilter.Between(ToInstant(start), ToInstant(end));

            string? pageToken = null;
            do
            {
                var request = new ReadRecordsRequest(kclass, filter, origins, true, 1000, pageToken);
                var response = await SuspendAsync(c => client.ReadRecords(request, c)) as ReadRecordsResponse;
                if (response == null) break;

                records.AddRange(response.Records.Cast<Java.Lang.Object>());
                pageToken = response.PageToken;
            }
            while (!string.IsNullOrEmpty(pageToken));

            return records;
        }

        private static Java.Time.Instant ToInstant(DateTime time) =>
            Java.Time.Instant.OfEpochMilli(new DateTimeOffset(time).ToUnixTimeMilliseconds())!;

        private static Java.Time.ZoneOffset ToZoneOffset(DateTime time) =>
            Java.Time.ZoneOffset.OfTotalSeconds((int)TimeZoneInfo.Local.GetUtcOffset(time).TotalSeconds)!;

        private static DateTime ToLocal(Java.Time.Instant instant) =>
            DateTimeOffset.FromUnixTimeMilliseconds(instant.ToEpochMilli()).LocalDateTime;

        private static List<string> ToStrings(Java.Lang.Object? javaSet)
        {
            var list = new List<string>();
            if (javaSet is Java.Util.ICollection collection)
            {
                var it = collection.Iterator();
                while (it.HasNext) list.Add(it.Next()?.ToString() ?? "");
            }
            return list;
        }

        // --- Kotlin coroutine bridge ---
        // Health Connect's API is made of Kotlin suspend functions. From C# they take an extra
        // IContinuation argument and either return the result directly or COROUTINE_SUSPENDED,
        // in which case the result arrives later through the continuation.

        private static async Task<Java.Lang.Object?> SuspendAsync(Func<IContinuation, Java.Lang.Object?> call)
        {
            var continuation = new TaskContinuation();
            var result = call(continuation);

            if (result != null && Android.Runtime.JNIEnv.IsSameObject(result.Handle, IntrinsicsKt.COROUTINE_SUSPENDED.Handle))
                return await continuation.Task;

            return TaskContinuation.Unwrap(result);
        }

        private sealed class TaskContinuation : Java.Lang.Object, IContinuation
        {
            private readonly TaskCompletionSource<Java.Lang.Object?> _tcs =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public Task<Java.Lang.Object?> Task => _tcs.Task;

            public ICoroutineContext Context => EmptyCoroutineContext.Instance;

            public void ResumeWith(Java.Lang.Object result)
            {
                try { _tcs.TrySetResult(Unwrap(result)); }
                catch (Exception ex) { _tcs.TrySetException(ex); }
            }

            // A failed Kotlin Result arrives as a kotlin.Result$Failure wrapping the exception
            public static Java.Lang.Object? Unwrap(Java.Lang.Object? result)
            {
                if (result == null || result.Class.Name != "kotlin.Result$Failure") return result;

                var field = result.Class.GetDeclaredField("exception");
                field.Accessible = true;
                var error = Android.Runtime.Extensions.JavaCast<Java.Lang.Throwable>(field.Get(result));
                throw new InvalidOperationException(error?.Message ?? "Health Connect request failed", error);
            }
        }
    }
}
