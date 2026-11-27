using OpenQA.Selenium;
using OpenQA.Selenium.Appium;
using OpenQA.Selenium.Appium.Android;

namespace RunWise.UITests;

// One Appium session per test. Starting a session clears the app's data, so every test
// begins logged out on the Login page. Disposing it saves a screenshot of the final screen
// to TestResults/Screenshots/<test id>.png (proof for the test report) and closes the session.
public sealed class AppSession : IDisposable
{
    public const string AppPackage = "com.larpstone.runwise";

    // Settings a tester can change without editing code (see README.md)
    static string ServerUrl => Env("APPIUM_SERVER_URL") ?? "http://127.0.0.1:4723";
    static string? DeviceId => Env("RUNWISE_DEVICE");          // adb serial; empty = the only connected device
    // env vars, else Tests/test-account.json (git-ignored), see Tests/TestAccount.cs
    public static string? TestEmail => RunWise.Testing.TestAccount.Email;
    public static string? TestPassword => RunWise.Testing.TestAccount.Password;

    public static readonly string ScreenshotFolder =
        Path.Combine(AppContext.BaseDirectory, "TestResults", "Screenshots");

    readonly string _testId;
    public AndroidDriver Driver { get; }

    AppSession(string testId, AndroidDriver driver)
    {
        _testId = testId;
        Driver = driver;
    }

    public static AppSession Start(string testId)
    {
        var options = new AppiumOptions
        {
            PlatformName = "Android",
            AutomationName = "UiAutomator2",
        };
        options.AddAdditionalAppiumOption("appPackage", AppPackage);
        options.AddAdditionalAppiumOption("noReset", false);          // clear app data = logged out
        options.AddAdditionalAppiumOption("newCommandTimeout", 120);
        if (DeviceId is { } udid) options.AddAdditionalAppiumOption("udid", udid);

        var driver = new AndroidDriver(new Uri(ServerUrl), options, TimeSpan.FromMinutes(3));
        var session = new AppSession(testId, driver);
        try { driver.PressKeyCode(224); } catch (WebDriverException) { }   // KEYCODE_WAKEUP: turn the screen on if it went dark

        // The app opens on a splash screen while it checks for a saved login (slower right after an install)
        try { session.WaitFor("LoginEmailEntry", TimeSpan.FromSeconds(60)); }
        catch
        {
            session.Dispose();   // keep a screenshot of what was on screen, and don't leave the session open
            throw;
        }
        return session;
    }

    // ---------- Finding controls ----------

    // MAUI exposes AutomationId as the Android resource-id (<package>:id/<AutomationId>);
    // content-desc is checked too in case a control reports it there instead.
    static By ById(string automationId) => By.XPath(
        $"//*[@resource-id='{AppPackage}:id/{automationId}' or @resource-id='{automationId}' or @content-desc='{automationId}']");

    public IWebElement? TryFind(string automationId)
    {
        var found = Driver.FindElements(ById(automationId));
        if (found.Count > 0) return found[0];
        // A permission box on top hides the whole page from Appium: close it and look again
        if (!DismissPermissionDialog()) return null;
        Thread.Sleep(500);
        found = Driver.FindElements(ById(automationId));
        return found.Count > 0 ? found[0] : null;
    }

    // Every text on screen, for the test output when something isn't where it should be
    public string ScreenTexts() => string.Join(" | ", Driver.FindElements(By.XPath("//*[@text!='']"))
        .Select(e => { try { return e.Text; } catch (WebDriverException) { return ""; } })
        .Where(t => !string.IsNullOrWhiteSpace(t)));

    public IWebElement Find(string automationId)
    {
        if (TryFind(automationId) is { } el) return el;

        // Not on screen: scroll the page until it is
        HideKeyboard();
        foreach (var target in new[] { $"resourceIdMatches(\".*{automationId}\")", $"description(\"{automationId}\")" })
        {
            try
            {
                Driver.FindElement(MobileBy.AndroidUIAutomator(
                    $"new UiScrollable(new UiSelector().scrollable(true)).scrollIntoView(new UiSelector().{target})"));
            }
            catch (WebDriverException) { }
            if (TryFind(automationId) != null) break;
        }

        return TryFind(automationId)
            ?? throw new NoSuchElementException($"No control with AutomationId '{automationId}' on screen.");
    }

    public IWebElement WaitFor(string automationId, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (true)
        {
            DismissPermissionDialog();
            if (TryFind(automationId) is { Displayed: true } el) return el;
            if (DateTime.UtcNow > until)
                throw new TimeoutException($"'{automationId}' did not appear within {timeout.TotalSeconds:0} s.");
            Thread.Sleep(500);
        }
    }

    // Waits for an error label to show a message and returns its text
    public string WaitForText(string automationId, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (true)
        {
            var text = TryFind(automationId)?.Text;
            if (!string.IsNullOrWhiteSpace(text)) return text.Trim();
            if (DateTime.UtcNow > until)
                throw new TimeoutException($"'{automationId}' showed no text within {timeout.TotalSeconds:0} s.");
            Thread.Sleep(500);
        }
    }

    // Same as WaitFor / WaitForText, but return null instead of throwing, so a test can log
    // "Actual: none" before its assertion fails
    public IWebElement? TryWaitFor(string automationId, TimeSpan timeout)
    {
        try { return WaitFor(automationId, timeout); } catch (TimeoutException) { return null; }
    }

    public string? TryWaitForText(string automationId, TimeSpan timeout)
    {
        try { return WaitForText(automationId, timeout); } catch (TimeoutException) { return null; }
    }

    // Waits until a control's text contains `part` (e.g. a search result message that changes) and returns it
    public string? TryWaitForTextContaining(string automationId, string part, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        string? last = null;
        while (DateTime.UtcNow <= until)
        {
            last = TryFind(automationId)?.Text?.Trim();
            if (last != null && last.Contains(part, StringComparison.OrdinalIgnoreCase)) return last;
            Thread.Sleep(500);
        }
        return last;
    }

    // ---------- Signed-in tests ----------

    // Logs in with the test account (Tests/test-account.json) and waits for the Home page
    public void LogIn()
    {
        if (TestEmail is null || TestPassword is null)
            throw new InvalidOperationException("No test account: fill in Tests/test-account.json (see README.md).");
        Type("LoginEmailEntry", TestEmail);
        Type("LoginPasswordEntry", TestPassword);
        Tap("LoginButton");
        WaitFor("HomeTitle", TimeSpan.FromSeconds(60));
        Thread.Sleep(1500);   // let Home finish loading before navigating away
    }

    // Opens the side menu and taps one of its items (MenuExercises, MenuInjuryRisk, ...)
    // screenshotStep: also save <test id>-<step>.png of the open menu before tapping the item
    public void OpenFromMenu(string menuItemId, string? screenshotStep = null)
    {
        Tap("TopBarMenu");
        WaitFor(menuItemId, TimeSpan.FromSeconds(10));
        Thread.Sleep(400);    // drawer slide-in animation
        if (screenshotStep != null) SaveScreenshot(screenshotStep);
        Tap(menuItemId);
    }

    // Android's own message box (DisplayAlert): returns "Title: message", or null if none appeared
    public string? TryReadAlert(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow <= until)
        {
            var message = Driver.FindElements(By.Id("android:id/message"));
            if (message.Count > 0)
            {
                var title = Driver.FindElements(By.Id("android:id/alertTitle"));
                return (title.Count > 0 ? title[0].Text + ": " : "") + message[0].Text;
            }
            Thread.Sleep(500);
        }
        return null;
    }

    // ---------- Actions ----------

    // By default the text is put straight into the box without tapping it, so the keyboard never opens.
    // An open keyboard covers the lower half of the screen, and closing it acts like the Back button on
    // some phones (it closed the Register page and the app). openKeyboard: true types like a person.
    public void Type(string automationId, string text, bool openKeyboard = false)
    {
        var entry = Find(automationId);
        if (openKeyboard) entry.Click();
        entry.Clear();
        if (text.Length > 0) entry.SendKeys(text);
    }

    // The keyboard isn't opened by Type (see above), so there's nothing to close by default.
    // hideKeyboard: true closes it first, but that can act like Back and leave the page.
    public void Tap(string automationId, bool hideKeyboard = false)
    {
        if (hideKeyboard) HideKeyboard();
        var element = Find(automationId);
        // A button half under Android's Back/Home bar: tapping its middle can hit Back and close the page.
        // Swipe the page up a little first so the whole button is on screen.
        if (IsUnderNavigationBar(element))
        {
            SwipeUpALittle();
            element = Find(automationId);
        }
        element.Click();
    }

    // Taps the last control on screen that shows exactly this text (e.g. a confirm button in a sheet
    // that has no AutomationId). The last one is the newest, i.e. the sheet on top.
    public bool TapText(string text)
    {
        var found = Driver.FindElements(By.XPath($"(//*[@text=\"{text}\"])[last()]"));
        if (found.Count == 0) return false;
        found[0].Click();
        return true;
    }

    // True when any control on screen shows text containing `part`
    public bool HasText(string part) =>
        Driver.FindElements(By.XPath($"//*[contains(@text, \"{part}\")]")).Count > 0;

    bool IsUnderNavigationBar(IWebElement element)
    {
        try
        {
            // the bottom ~15% is covered by RunWise's own bottom bar (Home / Map / Run / History / Profile)
            // and Android's Back/Home bar: a tap there hits those instead (e.g. the Run button)
            var screen = Driver.Manage().Window.Size.Height;
            return element.Location.Y + element.Size.Height > screen * 0.84;
        }
        catch (WebDriverException) { return false; }
    }

    void SwipeUpALittle()
    {
        try
        {
            var size = Driver.Manage().Window.Size;
            Driver.ExecuteScript("mobile: swipeGesture", new Dictionary<string, object>
            {
                ["left"] = size.Width / 10, ["top"] = size.Height / 3,
                ["width"] = size.Width * 8 / 10, ["height"] = size.Height / 3,
                ["direction"] = "up", ["percent"] = 0.6
            });
            Thread.Sleep(600);
        }
        catch (WebDriverException) { }
    }

    public void HideKeyboard()
    {
        try { if (Driver.IsKeyboardShown()) Driver.HideKeyboard(); } catch (WebDriverException) { }
    }

    // The keyboard's Enter / Search / Go key: submits the focused box without closing the keyboard
    // (closing it can close a pop-up page too)
    public void PressEnter() => Driver.PressKeyCode(66);   // KEYCODE_ENTER

    // Scrolls the page down one screen without closing the keyboard
    public void ScrollDown()
    {
        try
        {
            Driver.FindElement(MobileBy.AndroidUIAutomator(
                "new UiScrollable(new UiSelector().scrollable(true)).scrollForward()"));
        }
        catch (WebDriverException) { }   // it reports "not found" even after scrolling
    }

    // How Android's permission boxes (location, notifications) are answered while this test runs.
    // Default "Don't allow"; a test that needs location sets AllowPermissions = true first.
    public bool AllowPermissions { get; set; }

    // Set when a permission box was answered, so a test can check that it was asked
    public bool PermissionWasAsked { get; set; }

    // Android asks for permissions the first time the app opens after its data was cleared.
    // Answer it (deny by default) so it doesn't cover the screen under test. Phone makers word and
    // label it differently (Xiaomi: "Don't allow" / "While using the app"), so the text is matched too,
    // but only outside RunWise's own screens.
    bool DismissPermissionDialog()
    {
        const string pc = "com.android.permissioncontroller:id/", pi = "com.android.packageinstaller:id/";
        var notApp = $"@package!='{AppPackage}'";
        var xpath = AllowPermissions
            ? $"//*[@resource-id='{pc}permission_allow_foreground_only_button' or @resource-id='{pc}permission_allow_button' or " +
              $"@resource-id='{pi}permission_allow_button' or @resource-id='{pc}permission_allow_one_time_button' or " +
              $"(({notApp}) and (@text='While using the app' or @text='Allow' or @text='Only this time'))]"
            : $"//*[@resource-id='{pc}permission_deny_button' or @resource-id='{pi}permission_deny_button' or " +
              $"@resource-id='{pc}permission_deny_and_dont_ask_again_button' or " +
              $"(({notApp}) and (@text=\"Don't allow\" or @text='Deny'))]";
        try
        {
            var button = Driver.FindElements(By.XPath(xpath));
            if (button.Count == 0) return false;
            button[0].Click();
            PermissionWasAsked = true;
            return true;
        }
        catch (WebDriverException) { return false; }
    }

    // Answers a permission box if one appears within `timeout` (e.g. right after tapping Start run)
    public bool AnswerPermissionIfAsked(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow <= until)
        {
            if (DismissPermissionDialog()) { Thread.Sleep(800); DismissPermissionDialog(); return true; }   // location can ask twice (precise / approximate)
            Thread.Sleep(500);
        }
        return false;
    }

    // Another app opened on top (Health Connect's permission screen, Android's Share screen): go back to RunWise
    public void ReturnToApp()
    {
        for (int i = 0; i < 3; i++)
        {
            string? package = null;
            try { package = Driver.ExecuteScript("mobile: getCurrentPackage")?.ToString(); } catch (WebDriverException) { }
            if (package == null || package == AppPackage) return;
            Driver.Navigate().Back();
            Thread.Sleep(1000);
        }
    }

    // Turns the phone's Wi-Fi and mobile data off or on (for "no connection" tests). Always turn it back on.
    public void SetInternet(bool on)
    {
        Driver.ExecuteScript("mobile: setConnectivity", new Dictionary<string, object> { ["wifi"] = on, ["data"] = on });
        Thread.Sleep(on ? 5000 : 2000);   // give the connection time to come back
    }

    // Gives RunWise its Health Connect read access (what tapping "Allow all" on Health Connect's screen does).
    // Clearing the app's data at the start of a session takes it away again. Needs adb on PATH (Android 14+).
    public void GrantHealthConnect()
    {
        foreach (var p in new[] { "READ_EXERCISE", "READ_EXERCISE_ROUTES", "READ_DISTANCE", "READ_STEPS", "READ_HEART_RATE",
                                  "READ_RESTING_HEART_RATE", "READ_ACTIVE_CALORIES_BURNED", "READ_TOTAL_CALORIES_BURNED" })
        {
            var args = (DeviceId is { } udid ? $"-s {udid} " : "") + $"shell pm grant {AppPackage} android.permission.health.{p}";
            using var adb = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("adb", args)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true });
            adb?.WaitForExit(10000);
        }
    }

    // ---------- Cleanup ----------

    // Saves TestResults/Screenshots/<test id>.png now: a test calls this while the result is on screen,
    // before it tidies up (stops or deletes the run it made). Otherwise Dispose saves the last screen.
    // With a step name it saves <test id>-<step>.png (e.g. UT-005-test.png before the action,
    // UT-005-result.png after) and still lets Dispose save the final <test id>.png.
    bool _screenshotSaved;
    public void SaveScreenshot(string? step = null)
    {
        try
        {
            Directory.CreateDirectory(ScreenshotFolder);
            var name = step is null ? _testId : $"{_testId}-{step}";
            Driver.GetScreenshot().SaveAsFile(Path.Combine(ScreenshotFolder, $"{name}.png"));
            if (step is null) _screenshotSaved = true;
        }
        catch { }
    }

    public void Dispose()
    {
        if (!_screenshotSaved) SaveScreenshot();
        try { Driver.Quit(); } catch { }
    }

    static string? Env(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;
}
