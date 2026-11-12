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
        // Asked for together so the user sees a single Health Connect dialog
        private static readonly string[] Permissions =
        {
            ReadHeartRatePermission, ReadRestingHeartRatePermission, WriteExercisePermission, WriteDistancePermission
        };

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
            if (Permissions.All(granted.Contains)) return true;

            var activity = MainActivity.Current;
            if (activity == null) return false;

            var result = await MainThread.InvokeOnMainThreadAsync(() => activity.RequestHealthPermissionsAsync(Permissions));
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
            var records = new List<Java.Lang.Object>();
            if (!await HasPermissionsCoreAsync()) return records;

            var client = HealthConnectClient.GetOrCreate(Context);
            var kclass = JvmClassMappingKt.GetKotlinClass(recordClass);
            var filter = TimeRangeFilter.Between(ToInstant(start), ToInstant(end));

            string? pageToken = null;
            do
            {
                var request = new ReadRecordsRequest(kclass, filter, new List<DataOrigin>(), true, 1000, pageToken);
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
