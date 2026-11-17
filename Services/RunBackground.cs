namespace RunWise.Services;

// Keeps a run going while the app is in the background or the screen is off. On Android this is a
// foreground service with an ongoing "Run in progress" notification: Android then keeps the app
// alive and keeps sending GPS updates at full rate. Started and stopped by RunViewModel.
public static partial class RunBackground
{
    public static void Start(string text) => StartCore(text);
    public static void Update(string text) => UpdateCore(text);
    public static void Stop() => StopCore();

#if !ANDROID
    private static void StartCore(string text) { }
    private static void UpdateCore(string text) { }
    private static void StopCore() { }
#endif
}
