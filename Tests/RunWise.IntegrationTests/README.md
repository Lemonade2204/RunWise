# RunWise Integration Tests

Unit tests (`RunWise.Tests`) check one module at a time. These tests check that modules work **together**: the output of one module goes into the next one, the same way it does in the app, and the test checks what the second module does with it. Each test matches a test case ID in the manuscript's Integration Testing table and Appendix E.

| Test case | Module 1 → Module 2 | What it checks |
|---|---|---|
| INT-001 | Smartwatch → Run History | A watch run is imported once, with a Watch label |
| INT-002 | Run Tracking → Smartwatch | A run tracked on the phone *and* the watch is kept once |
| INT-003 | Smartwatch → Health Analytics | Heart rate from one app only, correct time in zones |
| INT-004 | Smartwatch → Injury Risk | Too few runs shows "Not enough data yet" |
| INT-005 | Run History → Injury Risk | Steady training is LOW risk |
| INT-006 | Run History → Injury Risk | A weekly distance jump raises the risk |
| INT-007 | Run History → Injury Risk | 5+ days in a row flags recovery |
| INT-008 | Injury Risk → Home Dashboard | A HIGH assessment shows on the risk card |
| INT-009 | Injury Risk → Training Plan | HIGH risk turns today's run into rest/recovery |
| INT-010 | Injury Risk → Training Plan | LOW risk keeps today's run as planned |
| INT-011 | Run Tracking → Training Plan | A saved run ticks off the planned session |
| INT-012 | Run History → Health Analytics | Weekly totals match the saved runs |
| INT-013 | Run Tracking → Achievements | A new 5 km run unlocks its badges |
| INT-014 | Run Tracking → Run Together | Runs during a challenge decide the winner |
| INT-015 | Authentication → Run History (Supabase) | Signed-in user's run is saved, read back and deleted |
| INT-016 | Authentication → Run History (Supabase) | Signed out, runs can't be read or written |
| INT-017 | Profile Setup → Food Recommendation | An egg allergy keeps egg dishes out of the recommendations |
| INT-018 | Run Tracking → Food Recommendation | The recovery meal is sized to the run's calories |
| INT-019 | Injury Risk → AI Voice Coach | HIGH risk: the coach is told to keep it easy; only the risk level is sent |

INT-001 to INT-014 and INT-017 to INT-019 need nothing extra. INT-015 and INT-016 talk to the real Supabase backend.
INT-020 (Authentication → Admin Monitoring) is tested by hand in the admin website.

## Pictures for the manuscript

- `capture-results.ps1` runs each test on its own and saves its output as `TestResults\Screenshots\INT-xxx.png`
  (the "Automated Test Result" figures).
- The matching app screens come from `Tests\RunWise.UITests\IntegrationScreens.cs` (phone + Appium, see that
  project's README): `INT-xxx-test.png` and `INT-xxx-result.png`.

## Running

From the repository folder:

```
dotnet test Tests\RunWise.IntegrationTests --logger "console;verbosity=detailed"
```

Each test prints a line like `[INT-006] Expected: ... | Actual: ...`. Copy the Actual part into the testing table.

### Backend tests (INT-015, INT-016)

These need internet and a RunWise account made only for testing (not a personal one):

```
$env:RUNWISE_TEST_EMAIL = "tester@example.com"
$env:RUNWISE_TEST_PASSWORD = "the-password"
dotnet test Tests\RunWise.IntegrationTests --logger "console;verbosity=detailed"
```

Without these they are **skipped**, not failed. INT-015 deletes the run it creates, even when it fails.

For a results file to attach as evidence:

```
dotnet test Tests\RunWise.IntegrationTests --logger "trx;LogFileName=integration-results.trx"
```

## Adding a test

Build the data the first module produces (a `RunSession`, a `WatchWorkout`, a `RiskAssessment`...) with the helpers in `TestData.cs`, pass it into the second module through the same method the app calls, and assert on what comes out. If the hand-off code lives in a class that needs MAUI, move it into a small MAUI-free helper first (like `Services/InjuryRisk/RunInputMapper.cs`) and link that file in the `.csproj`.
