# RunWise UI Tests (Appium)

These tests open the RunWise app on an Android phone or emulator and use it like a person would: they tap buttons, type into fields and check what appears on screen. Each test matches a test case ID in the manuscript's unit testing table.

| Test case | What it checks |
|---|---|
| UT-001 | Login with empty fields is refused |
| UT-002 | Login with an invalid email is refused |
| UT-003 | Login with a wrong password is refused *(needs a test account)* |
| UT-004 | Login with valid credentials opens the Home page *(needs a test account)* |
| UT-011 | Registration with an empty full name is refused |
| UT-012 | Registration with an invalid email is refused |
| UT-013 | Registration with passwords that don't match is refused |
| UT-014 | Registration without agreeing to the Terms is refused |
| UT-005 | Password reset ("Forgot password?") with an invalid email is refused |
| UT-041 | The Injury Risk page shows the non-clinical disclaimer *(needs a test account)* |
| UT-043 | Searching Log Food for a food that doesn't exist shows "No foods found" *(needs a test account)* |
| UT-050 | Joining Run Together with a code that isn't 6 characters is refused *(needs a test account that isn't in a challenge, otherwise skipped)* |
| UT-057 | Saving the profile shows "Profile saved successfully" *(needs a test account; saves the values already there)* |
| UT-059 | Finishing the warm-up shows "Warm-up complete" *(needs a test account)* |
| UT-018 | Logout returns to the Login page |
| UT-019 | Start run with location denied: permission is asked, run should not start |
| UT-020 | Start run with location allowed: the timer starts |
| UT-022 | Pause stops the timer, Resume continues it |
| UT-023 | Stopping a very short run asks to discard it ("No distance recorded") |
| UT-026 | History of an account with no runs shows "No runs yet!" |
| UT-027 | A saved run's details open (the test saves a short run, then deletes it) |
| UT-030 | History filter: Watch / RunWise show only their own runs |
| UT-042 | Empty food search shows recommended foods |
| UT-044 | Adding a searched food ("banana") to the current meal |
| UT-048 | Adding a recommended food |
| UT-049 | Creating a challenge gives a 6-character code (the test cancels it again) |
| UT-056 | Joining with Wi-Fi and data off shows "No connection" (turned back on afterwards) |
| UT-060 | The training plan is displayed (creates the suggested plan if there is none) |

All the signed-in tests need the test account in `Tests\test-account.json`. Use an account made only for testing, **with no runs and not in a challenge**: UT-026 expects an empty history, UT-049/050/056 need the Run Together start screen, and UT-044/048/060 add a meal and a training plan to it. Keep the phone still during the Run tests.

The registration tests only check the form's error messages. They never create an account or send an email.

**Test account.** Put it in `Tests\test-account.json` (git-ignored, so it is never committed):

```json
{ "email": "tester@example.com", "password": "the-password" }
```

The `RUNWISE_TEST_EMAIL` / `RUNWISE_TEST_PASSWORD` environment variables below still work and win over the file.

**Keep the phone awake.** Turn on *Developer options → Stay awake* (screen stays on while charging), or the screen can turn off mid-run and the next test fails with a black screenshot.

---

## One-time setup

You need **Node.js** (already installed on the developer PC) and the **.NET 10 SDK**.

**1. Install Appium and its Android driver**

```
npm install -g appium
appium driver install uiautomator2
```

**2. Let Appium find the Android SDK**

Set these two environment variables (Windows: Start → "Edit the system environment variables" → Environment Variables), then open a new terminal:

| Variable | Value |
|---|---|
| `ANDROID_HOME` | `C:\Program Files (x86)\Android\android-sdk` |
| `JAVA_HOME` | the JDK folder Visual Studio uses, e.g. `C:\Program Files\Microsoft\jdk-17...` |

Also add `C:\Program Files (x86)\Android\android-sdk\platform-tools` to `Path` so `adb` works.

**3. Prepare the phone**

- Turn on **Developer options** and **USB debugging**, then connect the phone with a USB cable.
- Run `adb devices`. The phone should be listed as `device`. If it says `unauthorized`, accept the prompt on the phone.
- **Install the latest RunWise build** on it (Run from Visual Studio, or install the APK). The tests rely on `AutomationId`s in the app, so an older build without them will fail.

An Android emulator from Visual Studio's Android Device Manager also works instead of a phone.

---

## Running the tests

**1. Start the Appium server** in its own terminal and leave it open:

```
appium
```

**2. (For UT-003 and UT-004) set the test account.** Use a RunWise account made only for testing, not a personal one:

PowerShell:
```
$env:RUNWISE_TEST_EMAIL = "tester@example.com"
$env:RUNWISE_TEST_PASSWORD = "the-password"
```

If these aren't set, UT-003 and UT-004 are **skipped**, not failed.

**3. Run the tests** in a second terminal, from this folder:

```
dotnet test --logger "console;verbosity=normal"
```

Or open the solution in Visual Studio, go to **Test → Test Explorer**, and run the `RunWise.UITests` tests.

The tests run one at a time. Each one clears the app's data first so it starts logged out, which also means **any data in RunWise on that phone is wiped**. Use a test phone or emulator, or sign back in afterwards.

---

## Results

- Test Explorer or the terminal shows **Passed / Failed / Skipped** for every test case ID.
- A screenshot of the last screen of each test is saved to
  `bin\Debug\net10.0\TestResults\Screenshots\UT-xxx.png`. Use these as evidence in the testing table.
- For a results file, run:
  ```
  dotnet test --logger "trx;LogFileName=ui-results.trx"
  ```
  The file is written to `TestResults\ui-results.trx` and opens in Visual Studio.

---

## Optional settings

| Variable | Default | When to change it |
|---|---|---|
| `APPIUM_SERVER_URL` | `http://127.0.0.1:4723` | Appium runs on another port or PC |
| `RUNWISE_DEVICE` | the only connected device | More than one phone/emulator is connected. Use the ID from `adb devices` |

---

## Troubleshooting

| Problem | Fix |
|---|---|
| `Could not find a connected Android device` | Check `adb devices`; reconnect the cable and accept the USB debugging prompt |
| `Connection refused` to `127.0.0.1:4723` | The Appium server isn't running. Start it with `appium` |
| `'LoginEmailEntry' did not appear` | RunWise isn't installed, or the installed build is older than the AutomationIds. Reinstall the latest build |
| A test fails because of a system pop-up | Dismiss it by hand once, or turn off the app's notifications in Android settings, then re-run |
| UT-002/UT-003/UT-004 fail with no error shown | The phone has no internet; login needs to reach the server |

---

## Adding more tests

1. In the app's `.xaml` page, give the control an `AutomationId`, e.g. `<Button AutomationId="StartRunButton" ... />`, and rebuild the app.
2. Add a test to `UnitTestCases.cs` (all the phone tests are in that one class, run in test case ID order). Name it `[UT-0xx] ...` in `DisplayName`, start with `using var app = AppSession.Start("UT-0xx");` (or `SignedIn("UT-0xx")` for a logged-in user), then use `app.Type(...)`, `app.Tap(...)`, `app.WaitFor(...)` and `app.WaitForText(...)` with those IDs.
