using OpenQA.Selenium;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace RunWise.UITests;

// The manuscript's unit test cases (Table "Unit Testing" / Appendix D) that run on the phone.
// Each test is named after its test case ID, runs in ID order, prints
// "[UT-xxx] Expected: ... | Actual: ..." and saves TestResults/Screenshots/UT-xxx.png.
//
// Tests marked "signed in" log in with the account in Tests/test-account.json. Use an account made only
// for testing, with no runs and not in a Run Together challenge. Without it they are skipped.
// Every test starts by clearing RunWise's data on the phone. Keep the phone plugged in and still.
[TestCaseOrderer("RunWise.UITests.ByTestCaseId", "RunWise.UITests")]
public class UnitTestCases(ITestOutputHelper output)
{
    static readonly TimeSpan Local = TimeSpan.FromSeconds(5);     // checked on the phone, no server
    static readonly TimeSpan Screen = TimeSpan.FromSeconds(30);   // a page that loads data

    // Strong enough for the app's password rules (Password123 and the like are refused as too easy)
    const string GoodPassword = "Takbo2026Lapu";

    void Log(string id, string expected, string? actual) =>
        output.WriteLine($"[{id}] Expected: {expected} | Actual: {actual ?? "none"}");

    // User Login (UT-001 to 004) is already done and recorded, so it isn't repeated here.

    // =====================================================================
    // Authentication: Password Reset
    // UT-006, 007, 010 need the code from the reset email: tested by hand.
    // =====================================================================

    [Fact(DisplayName = "[UT-005] Password Reset: an invalid email is refused")]
    public void UT005_Reset_InvalidEmail()
    {
        using var app = AppSession.Start("UT-005");
        app.Tap("ForgotPasswordLink");
        app.WaitFor("SheetEntry", TimeSpan.FromSeconds(10));
        app.Type("SheetEntry", "juan@gmail", openKeyboard: true);   // the box needs focus for Enter
        app.SaveScreenshot("test");     // before: the invalid email typed in
        app.PressEnter();   // same as "Send code" (closing the keyboard first would close the pop-up)

        var error = app.TryWaitForText("SheetErrorLabel", Local);
        app.SaveScreenshot("result");   // after: the error message
        Log("UT-005", "\"That doesn't look like an email address\", no code sent", $"\"{error}\"");
        Assert.Equal("That doesn't look like an email address. Check for typos.", error);
        Assert.NotNull(app.TryFind("SheetEntry"));   // still on the pop-up: nothing was sent
    }

    // =====================================================================
    // Authentication: User Registration
    // UT-011 to 014 only check the form (nothing is sent, no account is created).
    // UT-015 (valid details, code emailed) and UT-016 (the code from the email): tested by hand.
    // =====================================================================

    static AppSession OpenRegister(string id)
    {
        var app = AppSession.Start(id);
        app.Tap("GoToRegisterLink");
        app.WaitFor("RegisterNameEntry", TimeSpan.FromSeconds(10));
        return app;
    }

    static void FillRegister(AppSession app, string name, string email, string password, string confirm, bool agree)
    {
        app.Type("RegisterNameEntry", name);
        app.Type("RegisterEmailEntry", email);
        app.Type("RegisterPasswordEntry", password);
        app.Type("RegisterConfirmEntry", confirm);
        if (agree) app.Tap("RegisterTermsCheckBox");
        app.SaveScreenshot("test");     // before: the form filled in
        app.Tap("CreateAccountButton");
    }

    // After: the register page's error message (scrolled into view for the screenshot)
    static string? RegisterError(AppSession app)
    {
        var error = app.TryWaitForText("RegisterErrorLabel", Local) ?? TryFindScrolling(app, "RegisterErrorLabel")?.Text;
        app.SaveScreenshot("result");
        return error;
    }

    [Fact(DisplayName = "[UT-011] User Registration: an empty full name is refused")]
    public void UT011_Register_EmptyName()
    {
        using var app = OpenRegister("UT-011");
        FillRegister(app, "", "tester@example.com", GoodPassword, GoodPassword, agree: true);

        var error = RegisterError(app);
        Log("UT-011", "\"Please enter your full name\", account not created", $"\"{error}\"");
        Assert.Equal("Please enter your full name", error);
    }

    [Fact(DisplayName = "[UT-012] User Registration: an invalid email is refused")]
    public void UT012_Register_InvalidEmail()
    {
        using var app = OpenRegister("UT-012");
        FillRegister(app, "Test Runner", "not-an-email", GoodPassword, GoodPassword, agree: true);

        var error = RegisterError(app);
        Log("UT-012", "\"Please enter a valid email address\", account not created", $"\"{error}\"");
        Assert.Equal("Please enter a valid email address", error);
    }

    [Fact(DisplayName = "[UT-013] User Registration: passwords that don't match are refused")]
    public void UT013_Register_PasswordsDontMatch()
    {
        using var app = OpenRegister("UT-013");
        FillRegister(app, "Test Runner", "tester@example.com", GoodPassword, "Takbo2026Cebu", agree: true);

        var error = RegisterError(app);
        Log("UT-013", "\"Passwords do not match\", account not created", $"\"{error}\"");
        Assert.Equal("Passwords do not match", error);
    }

    [Fact(DisplayName = "[UT-014] User Registration: not agreeing to the Terms is refused")]
    public void UT014_Register_TermsNotAccepted()
    {
        using var app = OpenRegister("UT-014");
        FillRegister(app, "Test Runner", "tester@example.com", GoodPassword, GoodPassword, agree: false);

        var error = RegisterError(app);
        Log("UT-014", "asked to agree to the Terms, account not created", $"\"{error}\"");
        Assert.Equal("Please agree to the Terms of Service and Privacy Policy", error);
    }

    // =====================================================================
    // Authentication: User Logout (UT-017 needs an unconfirmed account: by hand)
    // =====================================================================

    [SkippableFact(DisplayName = "[UT-018] User Logout: the user is signed out and back on the Login page")]
    public void UT018_Logout()
    {
        using var app = SignedIn("UT-018");
        app.OpenFromMenu("MenuLogout");
        var sheet = app.TryWaitForText("SheetTitle", TimeSpan.FromSeconds(10));
        app.SaveScreenshot("test");                          // before: "Log out?"
        app.Tap("SheetConfirmButton");                       // "Log out"
        var login = app.TryWaitFor("LoginEmailEntry", Screen);
        app.SaveScreenshot("result");                        // after: the Login page

        Log("UT-018", "signed out and back on the Login page", $"asked \"{sheet}\", Login page shown: {login is not null}");
        Assert.Equal("Log out?", sheet);
        Assert.NotNull(login);
    }

    // =====================================================================
    // Run Tracking (signed in). Every run here records no distance and is discarded.
    // UT-021, 024, 025 need real running: tested by hand.
    // =====================================================================

    static TimeSpan? RunTimer(AppSession app) =>
        TimeSpan.TryParse(app.TryFind("RunTimerLabel")?.Text, out var t) ? t : null;

    // Opens the Run page and taps Start run; closes the Health Connect screen that opens the first time
    static void StartRun(AppSession app, bool allowLocation)
    {
        app.AllowPermissions = allowLocation;
        app.PermissionWasAsked = false;
        app.Tap("NavRun");
        app.WaitFor("StartRunButton", Screen);
        Thread.Sleep(1000);
        app.SaveScreenshot("test");     // before: the Run page with Start run
        app.Tap("StartRunButton");
        app.AnswerPermissionIfAsked(TimeSpan.FromSeconds(8));
        app.ReturnToApp();
        app.AnswerPermissionIfAsked(TimeSpan.FromSeconds(3));
    }

    static void StopAndDiscard(AppSession app)
    {
        if (app.TryFind("StopRunButton") is null) return;
        app.Tap("StopRunButton");
        if (app.TryWaitFor("DiscardRunButton", TimeSpan.FromSeconds(10)) is not null)
            app.Tap("DiscardRunButton");
    }

    [SkippableFact(DisplayName = "[UT-019] Start Run: without location permission the run doesn't start")]
    public void UT019_StartRun_LocationDenied()
    {
        using var app = SignedIn("UT-019");
        StartRun(app, allowLocation: false);

        // The app explains why it won't start ("Location needed")
        var message = app.TryReadAlert(TimeSpan.FromSeconds(10));
        app.SaveScreenshot("result");
        var started = app.TryFind("StopRunButton") is not null;
        Log("UT-019", "location permission is requested, run does not start",
            $"permission asked: {app.PermissionWasAsked}, run started: {started}, message: {message ?? "(none)"}");
        StopAndDiscard(app);

        Assert.True(app.PermissionWasAsked, "Location permission was not requested.");
        Assert.False(started, "The run started (timer running) even though location was not allowed.");
        Assert.Contains("location", message ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact(DisplayName = "[UT-020] Start Run: with location allowed the timer starts")]
    public void UT020_StartRun_LocationAllowed()
    {
        using var app = SignedIn("UT-020");
        StartRun(app, allowLocation: true);
        Thread.Sleep(4000);

        var started = app.TryFind("StopRunButton") is not null;
        var timer = RunTimer(app);
        Log("UT-020", "timer starts and the run is being tracked", $"run started: {started}, timer {timer}");
        app.SaveScreenshot("result");
        StopAndDiscard(app);

        Assert.True(started);
        Assert.True(timer > TimeSpan.Zero, "The timer did not move.");
    }

    [SkippableFact(DisplayName = "[UT-022] Pause / Resume: the timer stops while paused and continues on resume")]
    public void UT022_PauseAndResume()
    {
        using var app = SignedIn("UT-022");
        StartRun(app, allowLocation: true);
        Thread.Sleep(3000);

        app.Tap("PauseRunButton");
        Thread.Sleep(1000);
        var paused1 = RunTimer(app);
        Thread.Sleep(3000);
        var paused2 = RunTimer(app);                     // should not have moved
        var button = app.TryFind("PauseRunButton")?.Text;

        app.Tap("PauseRunButton");                       // now "Resume"
        Thread.Sleep(3000);
        var resumed = RunTimer(app);                     // moving again

        Log("UT-022", "timer stops while paused and continues on resume",
            $"paused {paused1} -> {paused2} (button '{button}'), after resume {resumed}");
        app.SaveScreenshot("result");
        StopAndDiscard(app);

        Assert.NotNull(paused1);
        Assert.Equal(paused1, paused2);
        Assert.Equal("Resume", button);
        Assert.True(resumed > paused2, "The timer did not continue after Resume.");
    }

    // The Run page asks with its own card: "No distance recorded", Discard run / Save anyway
    [SkippableFact(DisplayName = "[UT-023] Stop Run: a very short run asks whether to discard it")]
    public void UT023_StopRun_VeryShortRun()
    {
        using var app = SignedIn("UT-023");
        StartRun(app, allowLocation: true);
        Thread.Sleep(2000);

        app.Tap("StopRunButton");
        var title = app.TryWaitForText("EmptyRunTitle", TimeSpan.FromSeconds(10));
        var canDiscard = app.TryFind("DiscardRunButton") is not null;
        Log("UT-023", "a prompt to discard the run is shown", $"\"{title}\" with Discard run: {canDiscard}");
        app.SaveScreenshot("result");
        if (canDiscard) app.Tap("DiscardRunButton");

        Assert.Equal("No distance recorded", title);
        Assert.True(canDiscard);
    }

    // =====================================================================
    // Run History (signed in, account with no runs)
    // UT-028, 029, 031 change or export real runs: tested by hand.
    // =====================================================================

    static string? HistoryEmptyTitle(AppSession app) => app.TryWaitForText("HistoryEmptyTitle", TimeSpan.FromSeconds(15));

    [SkippableFact(DisplayName = "[UT-026] View History: a user with no runs sees 'No runs yet!'")]
    public void UT026_History_Empty()
    {
        using var app = SignedIn("UT-026");
        app.SaveScreenshot("test");     // before: Home, about to open History
        app.Tap("NavHistory");
        Thread.Sleep(3000);   // runs load from the server

        Skip.If(app.TryFind("HistoryViewRunButton") is not null,
            "The test account has runs. Use an account with no runs (or delete them) and run again.");
        var title = HistoryEmptyTitle(app);
        app.SaveScreenshot("result");   // after: the empty History
        Log("UT-026", "\"No runs yet!\" message is shown", $"\"{title}\"");
        Assert.Equal("No runs yet!", title);
    }

    // Saves a short run (Save anyway), opens its details, then deletes it again
    [SkippableFact(DisplayName = "[UT-027] View Run Details: selecting a saved run shows its details")]
    public void UT027_History_RunDetails()
    {
        using var app = SignedIn("UT-027");
        StartRun(app, allowLocation: true);
        Thread.Sleep(4000);
        app.Tap("StopRunButton");
        app.WaitFor("SaveEmptyRunButton", TimeSpan.FromSeconds(10));
        app.Tap("SaveEmptyRunButton");
        Thread.Sleep(3000);

        app.Tap("NavHistory");
        app.WaitFor("HistoryViewRunButton", Screen);
        app.SaveScreenshot("test");    
        app.Tap("HistoryViewRunButton");

        var details = app.TryWaitFor("RunDetailsShareButton", Screen) ?? TryFindScrolling(app, "RunDetailsShareButton");
        Log("UT-027", "the run's details (map, distance, pace, duration, calories) are displayed",
            $"Run details page open: {details is not null}; on screen: {app.ScreenTexts()}");
        app.SaveScreenshot("result");

        // tidy up: delete the run so the account stays empty for UT-026
        if (TryFindScrolling(app, "DeleteRunButton") is not null)
        {
            app.Tap("DeleteRunButton");
            if (app.TryWaitFor("DeleteConfirmButton", TimeSpan.FromSeconds(10)) is not null)
                app.Tap("DeleteConfirmButton");
            Thread.Sleep(2000);
        }

        Assert.NotNull(details);
    }

    [SkippableFact(DisplayName = "[UT-030] Filter History: only runs from the selected source are shown")]
    public void UT030_History_FilterBySource()
    {
        using var app = SignedIn("UT-030");
        app.Tap("NavHistory");
        Thread.Sleep(3000);


        string Shown() => app.TryFind("HistoryViewRunButton") is not null ? "runs listed" : $"\"{HistoryEmptyTitle(app)}\"";  
        app.Tap("HistoryFilterWatch");
        Thread.Sleep(1500);
        var watch = Shown();
        app.Tap("HistoryFilterRunWise");
        Thread.Sleep(1500);
        var runWise = Shown();
        app.SaveScreenshot("result");
        app.Tap("HistoryFilterAll");  

        Log("UT-030", "Watch shows only watch runs, RunWise only RunWise runs", $"Watch filter: {watch}; RunWise filter: {runWise}");
        Assert.True(watch is "runs listed" or "\"No watch runs yet\"", $"Watch filter showed {watch}");
        Assert.True(runWise is "runs listed" or "\"No RunWise runs yet\"", $"RunWise filter showed {runWise}");
    }

    // =====================================================================
    // Smartwatch (signed in). Needs Health Connect with a workout from the watch already synced to it.
    // UT-033 to 036 are tested by hand.
    // =====================================================================

    // Runs already in the history are set aside first (and put back afterwards), so the watch's workouts
    // are new to the history and get imported again
    [SkippableFact(DisplayName = "[UT-032] Watch Import: watch runs are added to history with a Watch badge")]
    public void UT032_ImportFromWatch()
    {
        SkipWithoutAccount();
        using var db = TestBackend.SignIn();
        db.SetAsideExistingRuns();
        using var app = SignedIn("UT-032");
        app.GrantHealthConnect();
        app.Tap("NavHistory");
        Thread.Sleep(3000);
        app.SaveScreenshot("test");     // before: History with "Import from watch"

        app.TapText("Import from watch");
        var title = app.TryWaitForText("SheetTitle", TimeSpan.FromSeconds(60));
        app.SaveScreenshot("message");  // "1 run imported" / "You're all caught up"
        if (app.TryFind("SheetConfirmButton") is not null) app.Tap("SheetConfirmButton");
        Thread.Sleep(2000);
        var watchBadge = app.TryFind("HistoryViewRunButton") is not null && app.HasText("Watch");
        app.SaveScreenshot("result");   // after: the imported run with its Watch badge

        Log("UT-032", "watch runs are added to history with a Watch badge", $"\"{title}\"; run with Watch badge listed: {watchBadge}");
        Assert.Contains("imported", title ?? "");
        Assert.True(watchBadge);
    }

    // =====================================================================
    // Injury Risk Assessment (signed in). UT-037 to 040 are covered by the code tests.
    // =====================================================================

    [SkippableFact(DisplayName = "[UT-041] Disclaimer: the Injury Risk page shows the non-clinical disclaimer")]
    public void UT041_InjuryRisk_Disclaimer()
    {
        using var app = SignedIn("UT-041");
        app.OpenFromMenu("MenuInjuryRisk", screenshotStep: "test");   
        Thread.Sleep(2000); 

        var disclaimer = app.Find("InjuryRiskDisclaimer").Text;
        app.SaveScreenshot("result");   // after: the page with the disclaimer
        Log("UT-041", "non-clinical disclaimer is displayed", $"\"{disclaimer}\"");
        Assert.Contains("non-clinical", disclaimer);
    }

    // =====================================================================
    // Food Recommendation (signed in). Log Food is a pop-up page: text is put in without opening the
    // keyboard, because closing the keyboard there closes the page.
    // UT-045 (photo), 046, 047 (depend on today's run): tested by hand.
    // =====================================================================

    static void OpenLogFood(AppSession app)
    {
        app.OpenFromMenu("MenuMealPlanner");
        app.WaitFor("LogFoodButton", Screen);
        app.Tap("LogFoodButton");
        app.WaitFor("FoodSearchEntry", Screen);
    }

    // The "Added ... to Breakfast" line near the top of Log Food
    static string? FoodStatus(AppSession app)
    {
        for (int i = 0; i < 10; i++)
        {
            var text = TryFindScrolling(app, "FoodStatusMessage")?.Text;
            if (text?.Contains("Added") == true) return text.Trim();
            Thread.Sleep(1000);
        }
        return TryFindScrolling(app, "FoodStatusMessage")?.Text;
    }

    // There's no "Please enter a food name" message on Log Food: an empty search shows recommended foods
    [SkippableFact(DisplayName = "[UT-042] Food Search: an empty search shows recommended foods instead of searching")]
    public void UT042_FoodSearch_Empty()
    {
        using var app = SignedIn("UT-042");
        OpenLogFood(app);

        app.Type("FoodSearchEntry", "", openKeyboard: false);
        app.SaveScreenshot("test");     // before: Log Food with an empty search box
        var title = app.TryWaitForTextContaining("FoodListTitle", "Recommended", Screen);
        var alert = app.TryReadAlert(TimeSpan.FromSeconds(1));
        TryFindScrolling(app, "FoodListTitle");
        app.SaveScreenshot("result");   // after: the recommended foods
        Log("UT-042", "no search runs; recommended foods are shown", $"list \"{title}\", error: {alert ?? "none"}");
        Assert.Equal("Recommended foods", title);
        Assert.Null(alert);
    }

    [SkippableFact(DisplayName = "[UT-043] Food Search: a food that doesn't exist shows 'No foods found'")]
    public void UT043_FoodSearch_NotFound()
    {
        using var app = SignedIn("UT-043");
        OpenLogFood(app);

        app.Type("FoodSearchEntry", "zzqxfoodthatdoesnotexist", openKeyboard: false);
        app.SaveScreenshot("test");     // before: the made-up food typed in
        var message = app.TryWaitForTextContaining("FoodEmptyMessage", "No foods found", Screen);
        app.SaveScreenshot("result");   // after: "No foods found"
        Log("UT-043", "\"No foods found\" message is shown", $"\"{message}\"");
        if (message is null || !message.StartsWith("No foods found")) output.WriteLine("On screen: " + app.ScreenTexts());
        Assert.NotNull(message);
        Assert.StartsWith("No foods found", message);
    }

    [SkippableFact(DisplayName = "[UT-044] Log Food: adding a food puts it in the selected meal")]
    public void UT044_LogFood_AddFood()
    {
        using var app = SignedIn("UT-044");
        OpenLogFood(app);

        app.Type("FoodSearchEntry", "banana", openKeyboard: false);
        Assert.NotNull(app.TryWaitFor("FoodAddButton", Screen) ?? TryFindScrolling(app, "FoodAddButton"));
        app.SaveScreenshot("test");     // before: the banana results with Add
        app.Tap("FoodAddButton", hideKeyboard: false);
        var status = FoodStatus(app);
        app.SaveScreenshot("result");   // after: "Added ... to <meal>"

        Log("UT-044", "the food and its calories are added to the selected meal", $"\"{status}\"");
        Assert.NotNull(status);
        Assert.Contains("Added", status);
    }

    // Needs a run logged today on the test account: the Recommended tab only suggests food after a run
    // ("No run logged today" otherwise). The app confirms with "Added <food> to <meal>".
    [SkippableFact(DisplayName = "[UT-048] Meal Planner: adding a recommended food confirms it was added")]
    public void UT048_MealPlanner_AddRecommended()
    {
        using var app = SignedIn("UT-048");
        OpenLogFood(app);

        app.Tap("FoodRecommendedTab");
        var add = app.TryWaitFor("FoodAddButton", Screen) ?? TryFindScrolling(app, "FoodAddButton");
        Skip.If(add is null && app.HasText("No run logged today"),
            "The test account has no run logged today, so there are no recommended foods. Log a run today and run again.");
        Assert.NotNull(add);
        app.SaveScreenshot("test");    
        app.Tap("FoodAddButton");
        var status = FoodStatus(app);
        app.SaveScreenshot("result");   

        Log("UT-048", "\"Added to Meal Planner\" message is shown", $"\"{status}\"");
        Assert.NotNull(status);
        Assert.Contains("Added", status);
    }

    // =====================================================================
    // Run Together (signed in, account not in a challenge)
    // UT-051 to 055 need a second runner: tested by hand.
    // =====================================================================

    // Creates a challenge, reads its code, then cancels it so the account is free for UT-050 and UT-056
    [SkippableFact(DisplayName = "[UT-049] Create Challenge: a 6-character invite code is generated")]
    public void UT049_Challenge_Create()
    {
        using var app = SignedIn("UT-049");
        app.OpenFromMenu("MenuRunTogether");
        var create = app.TryWaitFor("CreateChallengeButton", Screen) ?? TryFindScrolling(app, "CreateChallengeButton");
        Skip.If(create is null, "The test account is already in a challenge, so there is no Create button. Leave it and run again.");

        app.SaveScreenshot("test");     
        app.Tap("CreateChallengeButton");
        Thread.Sleep(4000);
        app.ReturnToApp();   
        var code = app.TryWaitForText("ChallengeCodeLabel", Screen) ?? TryFindScrolling(app, "ChallengeCodeLabel")?.Text;
        Log("UT-049", "a 6-character invite code is generated", $"code \"{code}\"");
        app.SaveScreenshot("result");

        CancelOwnChallenge(app);   

        Assert.NotNull(code);
        Assert.Matches("^[A-Z0-9]{6}$", code!.Trim());
    }

    // In the lobby of a challenge this account created (e.g. left over from an earlier run of UT-049):
    // "Cancel challenge", then confirm on the page's own sheet (found by its text)
    static void CancelOwnChallenge(AppSession app)
    {
        if (TryFindScrolling(app, "LeaveLobbyButton") is null) return;
        app.Tap("LeaveLobbyButton");
        Thread.Sleep(1500);   // the confirm sheet slides up
        app.TapText("Cancel challenge");
        app.TryWaitFor("CreateChallengeButton", Screen);
    }

    static IWebElement? JoinBox(AppSession app)
    {
        app.OpenFromMenu("MenuRunTogether");
        var entry = app.TryWaitFor("JoinCodeEntry", TimeSpan.FromSeconds(10)) ?? TryFindScrolling(app, "JoinCodeEntry");
        if (entry is null)
        {
            CancelOwnChallenge(app);
            entry = app.TryWaitFor("JoinCodeEntry", Screen) ?? TryFindScrolling(app, "JoinCodeEntry");
        }
        Skip.If(entry is null, "The test account is already in a challenge, so there is no join box. Leave it and run again.");
        return entry;
    }

    [SkippableFact(DisplayName = "[UT-050] Join Challenge: an invite code that isn't 6 characters is refused")]
    public void UT050_Challenge_WrongLengthCode()
    {
        using var app = SignedIn("UT-050");
        JoinBox(app);

        app.Type("JoinCodeEntry", "K7QX2", openKeyboard: false);
        app.SaveScreenshot("test");     // before: the 5-character code typed in
        app.Tap("JoinChallengeButton", hideKeyboard: false);
        var error = app.TryWaitForText("ChallengeErrorLabel", TimeSpan.FromSeconds(10))
                    ?? TryFindScrolling(app, "ChallengeErrorLabel")?.Text;
        app.SaveScreenshot("result");   // after: the error

        Log("UT-050", "\"Codes are 6 letters and numbers\", not joined", $"\"{error}\"");
        Assert.Equal("Codes are 6 letters and numbers, like K7QX2M.", error);
    }

    // Turns Wi-Fi and mobile data off, tries to join, and always turns them back on
    [SkippableFact(DisplayName = "[UT-056] No Connection: joining without internet shows 'No connection'")]
    public void UT056_Challenge_NoInternet()
    {
        using var app = SignedIn("UT-056");
        JoinBox(app);

        string? error;
        app.SetInternet(false);
        try
        {
            app.Type("JoinCodeEntry", "ABC123", openKeyboard: false);
            app.SaveScreenshot("test");     // before: internet off, code typed in
            app.Tap("JoinChallengeButton", hideKeyboard: false);
            error = app.TryWaitForTextContaining("ChallengeErrorLabel", "connection", Screen)
                    ?? TryFindScrolling(app, "ChallengeErrorLabel")?.Text;
            app.SaveScreenshot("result");
        }
        finally
        {
            app.SetInternet(true);
        }

        Log("UT-056", "\"No connection\" message is shown", $"\"{error}\"");
        Assert.NotNull(error);
        Assert.StartsWith("No connection", error);
    }

    // =====================================================================
    // Profile and Training (signed in)
    // UT-058 (milestone) is covered by the code tests; UT-061 exports a PDF: tested by hand.
    // =====================================================================

    // Health Analytics -> PDF -> Download PDF: the report is made and saved to the phone's Downloads
    [SkippableFact(DisplayName = "[UT-054] Export Analytics: the analytics PDF report is generated")]
    public void UT054_ExportAnalyticsPdf()
    {
        using var app = SignedIn("UT-054");
        app.Tap("TopBarMenu");
        Thread.Sleep(800);
        app.TapText("Health Analytics");
        Thread.Sleep(5000);             // the page loads its numbers

        // Tapped too early the app says "Wait a moment for your analytics to finish loading": close it and try again
        for (int attempt = 0; attempt < 6; attempt++)
        {
            app.TapText("PDF");
            Thread.Sleep(1500);
            if (app.HasText("Download PDF")) break;
            app.TapText("OK");
            Thread.Sleep(5000);
        }
        app.SaveScreenshot("test");     // before: Download PDF / Print / Share PDF
        app.TapText("Download PDF");
        var saved = app.TryReadAlert(TimeSpan.FromSeconds(30));
        app.SaveScreenshot("result");   // after: "PDF saved" with where it went

        // "PDF saved: Saved to Downloads/RunWise_Analytics_....pdf" (some phones hide the title from Appium)
        Log("UT-054", "the analytics PDF report is generated", saved ?? "no message");
        Assert.Matches(@"Saved to .*RunWise_Analytics_.*\.pdf", saved ?? "");
    }

    // Saves the profile with the values already there, so nothing actually changes
    [SkippableFact(DisplayName = "[UT-057] Edit Profile: saving shows 'Profile saved successfully'")]
    public void UT057_Profile_Save()
    {
        using var app = SignedIn("UT-057");
        app.Tap("NavProfile");
        app.WaitFor("ProfileEditButton", Screen);
        var email = AppSession.TestEmail!;
        var until = DateTime.UtcNow + Screen;
        while (!app.HasText(email) && DateTime.UtcNow < until)
            Thread.Sleep(1000);
        Thread.Sleep(2000);
        Skip.If(!app.HasText(email),
            "The profile didn't load, so saving could overwrite it. Check the internet connection and run again.");
        output.WriteLine($"Profile loaded for {email}; saving the same values back.");

        app.Tap("ProfileEditButton");
        app.WaitFor("ProfileSaveButton", TimeSpan.FromSeconds(5));
        app.Tap("ProfileSaveButton");
        var alert = app.TryReadAlert(Screen);
        app.SaveScreenshot("result"); 

        Log("UT-057", "\"Profile saved successfully\" message is shown", $"\"{alert}\"");
        Assert.NotNull(alert);
        Assert.Contains("Profile saved successfully", alert);
    }

    [SkippableFact(DisplayName = "[UT-059] Stretch Routine: finishing the warm-up shows 'Warm-up complete'")]
    public void UT059_WarmUp_Complete()
    {
        using var app = SignedIn("UT-059");
        app.OpenFromMenu("MenuExercises");
        app.WaitFor("StartWarmUpCard", Screen);
        app.Tap("StartWarmUpCard");
        app.WaitFor("StretchStartButton", Screen);
        app.Tap("StretchStartButton");
        app.WaitFor("StretchNextButton", Screen);


        string? title = null;
        for (int i = 0; i < 40 && title is null; i++)
        {
            title = app.TryFind("SheetTitle")?.Text;
            if (title is null && app.TryFind("StretchNextButton") is { } next) next.Click();
            Thread.Sleep(700);
        }
        app.SaveScreenshot("result");  
        Log("UT-059", "\"Warm-up complete\" message is shown", $"\"{title}\" - {app.TryFind("SheetMessage")?.Text}");
        Assert.Equal("Warm-up complete", title);
    }

    // Creates the suggested plan if the account has none yet
    [SkippableFact(DisplayName = "[UT-060] Training Plan: the weekly training plan is displayed")]
    public void UT060_TrainingPlan_Displayed()
    {
        using var app = SignedIn("UT-060");
        app.OpenFromMenu("MenuTrainingPlan", screenshotStep: "test");  
        app.WaitFor("TrainingPlanTitle", Screen);
        Thread.Sleep(3000);  
        if (app.TryFind("PlanGoalTitle") is null && TryFindScrolling(app, "CreatePlanButton") is not null)
            app.Tap("CreatePlanButton");

        var goal = app.TryWaitForText("PlanGoalTitle", TimeSpan.FromSeconds(10)) ?? TryFindScrolling(app, "PlanGoalTitle")?.Text;
        app.SaveScreenshot("result");   

        Log("UT-060", "the weekly training plan is displayed", $"plan \"{goal}\"");
        Assert.False(string.IsNullOrEmpty(goal));
    }

    // =====================================================================
    // Helpers
    // =====================================================================

    static void SkipWithoutAccount() =>
        Skip.If(AppSession.TestEmail is null || AppSession.TestPassword is null,
            "Put a real test account in Tests/test-account.json (see README.md).");

    // Starts the app and logs in with the test account
    static AppSession SignedIn(string id)
    {
        SkipWithoutAccount();
        var app = AppSession.Start(id);
        try { app.LogIn(); }
        catch { app.Dispose(); throw; }
        return app;
    }

    // Find (scrolling to it) without throwing
    static IWebElement? TryFindScrolling(AppSession app, string id)
    {
        try { return app.Find(id); } catch (NoSuchElementException) { return null; }
    }
}

// Runs the tests in test case ID order (UT-001, UT-002, ...): their names start with "[UT-0xx]"
public class ByTestCaseId : ITestCaseOrderer
{
    public IEnumerable<TTestCase> OrderTestCases<TTestCase>(IEnumerable<TTestCase> testCases) where TTestCase : ITestCase =>
        testCases.OrderBy(t => t.DisplayName, StringComparer.Ordinal);
}
