using Android.App;
using Android.Content;
using Android.OS;
using Android.Widget;

namespace RunWise
{
    // Health Connect only shows its permission dialog if the app declares a screen explaining
    // how the data is used. Android 13 and lower open this via the intent filter below;
    // Android 14+ open it through the activity-alias in AndroidManifest.xml.
    [Activity(Name = "com.larpstone.runwise.PermissionsRationaleActivity", Exported = true, Label = "RunWise health data")]
    [IntentFilter(new[] { "androidx.health.ACTION_SHOW_PERMISSIONS_RATIONALE" })]
    public class PermissionsRationaleActivity : Activity
    {
        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);

            var padding = (int)(24 * Resources!.DisplayMetrics!.Density);
            var text = new TextView(this)
            {
                Text = "RunWise reads your heart rate from Health Connect to show your daily, weekly and " +
                       "monthly heart rate, resting heart rate, recent readings and the heart rate during your runs.\n\n" +
                       "When you finish a run, RunWise saves it to Health Connect as a running session with its " +
                       "distance. Nothing else is written, and your health data is never shared. " +
                       "You can revoke access at any time in the Health Connect app.",
                TextSize = 16
            };
            text.SetPadding(padding, padding, padding, padding);
            SetContentView(text);
        }
    }
}
