namespace RunWise.Services;

// Writes any crash to a file on the phone, and the next start shows it once (with a Copy button), so a
// "RunWise keeps stopping" on someone's phone can be fixed without a USB cable or Visual Studio.
public static class CrashLog
{
    private static string FilePath => Path.Combine(FileSystem.AppDataDirectory, "last_crash.txt");
    private static bool _installed;

    public static void Install()
    {
        if (_installed) return;
        _installed = true;

        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write(e.ExceptionObject as Exception, "Unhandled");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write(e.Exception, "Unobserved task");
            e.SetObserved();   // a forgotten background task shouldn't take the app down
        };
#if ANDROID
        Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => Write(e.Exception, "Android");
#endif
    }

    public static void Write(Exception? ex, string source)
    {
        if (ex == null) return;
        try
        {
            var text = $"RunWise {AppInfo.Current.VersionString} ({AppInfo.Current.BuildString}) · " +
                       $"{DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model} · Android {DeviceInfo.Current.VersionString}\n" +
                       $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} · {source}\n\n{ex}";
            File.WriteAllText(FilePath, text);
        }
        catch { }
    }

    // The last crash, once; null when there wasn't one
    public static string? TakeLast()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var text = File.ReadAllText(FilePath);
            File.Delete(FilePath);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch { return null; }
    }
}
