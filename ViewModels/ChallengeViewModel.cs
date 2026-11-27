using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RunWise.Models;
using RunWise.Services;

namespace RunWise.ViewModels;

// What the confirmation sheet asks (shown by the page; Danger = red confirm button)
public sealed record ConfirmRequest(string Title, string Message, string ConfirmText, string CancelText, bool Danger, string IconData);

// One runner in the lobby list / scoreboard
public sealed class ChallengePlayerItem
{
    public string Name { get; init; } = "";
    public string Initial { get; init; } = "";
    public Color SoftColor { get; init; } = Colors.LightGray;
    public bool IsMe { get; init; }
    public bool IsHost { get; init; }
    public Color Color { get; init; } = Colors.Gray;
    public string KmText { get; init; } = "0";
    public double Bar { get; init; }
    public string Detail { get; init; } = "";
    public string PlaceText { get; init; } = "";
    public bool ShowPlace => PlaceText.Length > 0;
    public bool IsWinner { get; init; }
}

// A length quick-pick on the create card (3 / 7 / 14 / 30 days)
public partial class DayChoice : ObservableObject
{
    public int Days { get; init; }
    public string Label => $"{Days} days";
    [ObservableProperty] bool isSelected;
}

// Run Together: the host picks a length (1-30 days) and gets a code, up to 4 friends join the
// lobby, the host presses Start, and whoever runs the most km by the end wins.
public partial class ChallengeViewModel : ObservableObject
{
    private readonly SupabaseDatabaseService? _db;
    private readonly SupabaseAuthService? _auth;
    private Challenge? _challenge;
    private bool _iAmHost;

    public ChallengeViewModel()
    {
        _db = IPlatformApplication.Current?.Services.GetService<SupabaseDatabaseService>();
        _auth = IPlatformApplication.Current?.Services.GetService<SupabaseAuthService>();
        foreach (var d in new[] { 3, 7, 14, 30 })
            DayChoices.Add(new DayChoice { Days = d, IsSelected = d == SelectedDays });
    }

    [ObservableProperty] bool isLoading;
    [ObservableProperty] bool isBusy;
    [ObservableProperty] string errorText = "";
    [ObservableProperty] bool hasError;

    // ---------- Which part of the page shows ----------
    [ObservableProperty] bool showSignIn;
    [ObservableProperty] bool showStart;     // no challenge going: create or join

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSharingCard))]
    bool showLobby;     // created / joined, waiting for the host to press Start

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSharingCard), nameof(ShowStartSharing))]
    bool showScore;     // running or finished

    public bool ShowSharingCard => ShowLobby || ShowScore;
    // the start screen's own switch only when no challenge card (with its switch) is above it
    public bool ShowStartSharing => !ShowScore;
    [ObservableProperty] bool isActive;
    [ObservableProperty] bool isFinished;

    // ---------- Create: how many days ----------
    public ObservableCollection<DayChoice> DayChoices { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedDaysText), nameof(CanAddDay), nameof(CanRemoveDay))]
    int selectedDays = 7;

    public string SelectedDaysText => $"{SelectedDays} day{(SelectedDays == 1 ? "" : "s")}";
    public bool CanAddDay => SelectedDays < Challenge.MaxDays;
    public bool CanRemoveDay => SelectedDays > Challenge.MinDays;

    partial void OnSelectedDaysChanged(int value)
    {
        foreach (var choice in DayChoices) choice.IsSelected = choice.Days == value;
    }

    [RelayCommand]
    void PickDays(DayChoice choice) { if (choice != null) SelectedDays = choice.Days; }

    [RelayCommand]
    void AddDay() { if (CanAddDay) SelectedDays++; }

    [RelayCommand]
    void RemoveDay() { if (CanRemoveDay) SelectedDays--; }

    // ---------- Lobby / scoreboard ----------
    [ObservableProperty] string code = "";
    [ObservableProperty] string joinCode = "";
    public ObservableCollection<ChallengePlayerItem> Players { get; } = new();
    [ObservableProperty] string playersCountText = "";
    [ObservableProperty] string lengthText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotHost))]
    bool isHost;

    public bool IsNotHost => !IsHost;
    [ObservableProperty] bool canStart;
    [ObservableProperty] string lobbyHint = "";
    [ObservableProperty] bool canInvite;

    [ObservableProperty] string headline = "";
    [ObservableProperty] string timeLeft = "";
    [ObservableProperty] double weekProgress;
    [ObservableProperty] string datesText = "";
    [ObservableProperty] string challengeLabel = "";   // "3-day challenge"
    [ObservableProperty] string dayOfText = "";        // "Day 1 of 3"
    [ObservableProperty] string endsText = "";         // "Ends Mon 23 Nov, 6:04 PM"
    [ObservableProperty] string statusText = "LIVE";   // "LIVE" / "FINISHED"

    // ---------- Confirmation sheet ----------
    // The page shows its own bottom sheet; without one (e.g. in tests) the system alert is used
    public Func<ConfirmRequest, Task<bool>>? Confirm { get; set; }

    private static class Icons
    {
        public const string Flag = "M6 21 V4 M6 4 H17 L14.5 8 L17 12 H6";
        public const string Play = "M8 5 L19 12 L8 19 Z";
        public const string Cross = "M12 3 A9 9 0 1 0 12.01 3 Z M9 9 L15 15 M15 9 L9 15";
        public const string Leave = "M14 4 H19 V20 H14 M10 8 L6 12 L10 16 M6 12 H15";
    }

    private async Task<bool> AskAsync(ConfirmRequest request)
    {
        if (Confirm != null) return await Confirm(request);
        var page = Shell.Current?.CurrentPage;
        return page == null || await page.DisplayAlertAsync(request.Title, request.Message, request.ConfirmText, request.CancelText);
    }

    // ---------- Route sharing (opt-in, per runner) ----------
    private const string ShareRoutesKey = "challenge_share_routes";
    private bool _applying;

    // The choice for the next challenge (start screen), remembered on this phone
    [ObservableProperty] bool shareRoutes = LoadSharePreference();

    // This runner's choice in the current challenge (can be changed any time)
    [ObservableProperty] bool mySharesRoutes;
    [ObservableProperty] string sharingSummary = "";

    private static bool LoadSharePreference()
    {
        try { return Preferences.Default.Get(ShareRoutesKey, false); } catch { return false; }
    }

    partial void OnShareRoutesChanged(bool value)
    {
        try { Preferences.Default.Set(ShareRoutesKey, value); } catch { }
    }

    partial void OnMySharesRoutesChanged(bool value)
    {
        if (_applying || _challenge == null || _db == null) return;
        _ = SaveSharingAsync(_challenge.Id, value);
    }

    private async Task SaveSharingAsync(Guid id, bool value)
    {
        try
        {
            var (ok, err) = await _db!.SetRouteSharingAsync(id, value);
            if (ok)
            {
                ShareRoutes = value;
                await Toast(value ? "Your routes will be in the summary" : "Your routes stay private");
                return;
            }
            SetError(err);
        }
        catch { SetError("No connection. Check your internet and try again."); }
        // put the switch back when saving failed
        _applying = true;
        MySharesRoutes = !value;
        _applying = false;
    }

    // ---------- Challenge history entry card ----------
    [ObservableProperty] bool hasHistory;
    [ObservableProperty] string historyRecord = "";
    [ObservableProperty] string historyCountText = "";

    private async Task LoadHistoryAsync()
    {
        if (_db == null) return;
        var list = await ChallengeHistory.LoadAsync(_db);
        if (list == null) return;
        HasHistory = list.Count > 0;
        HistoryCountText = $"{list.Count} finished challenge{(list.Count == 1 ? "" : "s")}";
        HistoryRecord = ChallengeScore.Record(list.Select(i => i.Result));
    }

    [RelayCommand]
    async Task OpenHistory() => await Shell.Current.GoToAsync("challengehistory");

    // ---------- Loading ----------

    // pull-to-refresh has its own flag: setting the RefreshView's one from code would start another load
    [ObservableProperty] bool isRefreshing;

    [RelayCommand]
    async Task Refresh()
    {
        try { await Load(); }
        finally { IsRefreshing = false; }
    }

    [RelayCommand]
    async Task Load()
    {
        if (_db == null || _auth == null || string.IsNullOrEmpty(_auth.UserId))
        {
            Show(signIn: true);
            return;
        }

        IsLoading = true;
        ClearError();
        try
        {
            var (ok, err, challenge) = await _db.GetLatestChallengeAsync();
            if (!ok)
            {
                SetError(err);
                if (_challenge == null) Show(start: true);
            }
            else
                await ApplyAsync(challenge);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Challenge load failed: {ex}");
            SetError("No connection. Check your internet and try again.");
            if (_challenge == null) Show(start: true);
        }
        finally
        {
            IsLoading = false;
        }
        // history even when the challenge didn't load (offline it comes from this phone)
        try { await LoadHistoryAsync(); } catch { }
    }

    // ---------- Actions ----------

    [RelayCommand]
    async Task Create()
    {
        if (_db == null) return;
        await BusyAsync(async () =>
        {
            var (ok, err, challenge) = await _db.CreateChallengeAsync(ShareRoutes, SelectedDays);
            if (!ok) { SetError(err); return; }
            await ApplyAsync(challenge);
            await ShareCode();
        });
    }

    [RelayCommand]
    async Task Join()
    {
        if (_db == null) return;
        var code = FormRules.InviteCode(JoinCode);
        if (FormRules.InviteCodeError(code) is string invalid)
        {
            SetError(invalid);
            return;
        }
        await BusyAsync(async () =>
        {
            var (ok, err, challenge) = await _db.JoinChallengeAsync(code, ShareRoutes);
            if (!ok) { SetError(err); return; }
            JoinCode = "";
            await ApplyAsync(challenge);
        });
    }

    // Host only, from the lobby
    [RelayCommand]
    async Task StartChallenge()
    {
        if (_db == null || _challenge == null) return;
        if (!await AskAsync(new ConfirmRequest("Start the challenge?",
                $"{PlayersCountText} are in. The {LengthText} start now, and nobody else can join after this.",
                "Start now", "Wait for more", false, Icons.Play)))
            return;

        await BusyAsync(async () =>
        {
            var (ok, err, challenge) = await _db.StartChallengeAsync(_challenge.Id);
            if (!ok) { SetError(err); return; }
            await ApplyAsync(challenge);
        });
    }

    // Host only, while it runs: finish now with the scores as they are
    [ObservableProperty] bool canEndEarly;

    [RelayCommand]
    async Task EndEarly()
    {
        if (_db == null || _challenge == null) return;
        if (!await AskAsync(new ConfirmRequest("End the challenge now?",
                "The scores so far are final, there's a winner, and the summary opens for everyone. This can't be undone.",
                "End now", "Keep going", false, Icons.Flag)))
            return;

        await BusyAsync(async () =>
        {
            var (ok, err, challenge) = await _db.EndChallengeEarlyAsync(_challenge.Id);
            if (!ok) { SetError(err); return; }
            await ApplyAsync(challenge);
            await LoadHistoryAsync();
        });
    }

    [ObservableProperty] string leaveText = "Leave";

    [RelayCommand]
    async Task Leave()
    {
        if (_db == null || _challenge == null) return;
        var lobby = ShowLobby;
        var request = (lobby, _iAmHost) switch
        {
            (true, true) => new ConfirmRequest("Cancel the challenge?",
                "The code stops working and everyone in the lobby is removed.", "Cancel challenge", "Keep it", true, Icons.Cross),
            (true, false) => new ConfirmRequest("Leave the lobby?",
                "You can join again with the code until the host starts it.", "Leave lobby", "Stay", true, Icons.Leave),
            (false, true) => new ConfirmRequest("Cancel for everyone?",
                "The challenge ends for everyone and nobody wins. To keep the scores, use End now instead.", "Cancel for everyone", "Keep it", true, Icons.Cross),
            _ => new ConfirmRequest("Leave the challenge?", Players.Count <= 2
                    ? "The challenge is cancelled for both of you and nobody wins."
                    : "You drop out: your runs stop counting and you won't be in the results.", "Leave", "Stay", true, Icons.Leave)
        };
        if (!await AskAsync(request))
            return;

        await BusyAsync(async () =>
        {
            var (ok, err) = await _db.LeaveChallengeAsync(_challenge.Id);
            if (!ok) { SetError(err); return; }
            _challenge = null;
            Show(start: true);
        });
    }

    [RelayCommand]
    async Task ShareCode()
    {
        if (string.IsNullOrEmpty(Code)) return;
        try
        {
            await Share.Default.RequestAsync(new ShareTextRequest
            {
                Title = "Run Together",
                Text = $"Join my {LengthText} running challenge on RunWise! Open Run Together and enter code {Code}. Most km wins."
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Share failed: {ex.Message}");
        }
    }

    [RelayCommand]
    async Task CopyCode()
    {
        if (string.IsNullOrEmpty(Code)) return;
        try
        {
            await Clipboard.Default.SetTextAsync(Code);
            await Toast("Code copied");
        }
        catch { }
    }

    [RelayCommand]
    async Task OpenSummary()
    {
        if (_challenge == null) return;
        await Shell.Current.GoToAsync($"challengesummary?id={_challenge.Id}");
    }

    // ---------- Showing a challenge ----------

    private async Task ApplyAsync(Challenge? challenge)
    {
        _challenge = challenge;
        var now = DateTimeOffset.UtcNow;
        var state = challenge?.StateAt(now);

        if (challenge == null || state == ChallengeState.Cancelled)
        {
            Show(start: true);
            return;
        }

        Code = challenge.Code;
        LengthText = challenge.LengthText;
        ChallengeLabel = $"{challenge.DurationDays}-day challenge";
        _iAmHost = Guid.TryParse(_auth?.UserId, out var myId) && challenge.IsHost(myId);
        IsHost = _iAmHost;

        var (ok, err, standings) = await _db!.GetChallengeStandingsAsync(challenge.Id);
        if (!ok || standings == null) { SetError(err); return; }

        var me = standings.FirstOrDefault(s => s.IsMe);
        _applying = true;
        MySharesRoutes = me?.SharesRoutes ?? false;
        _applying = false;
        var others = standings.Where(s => !s.IsMe).ToList();
        var sharing = others.Count(s => s.SharesRoutes);
        SharingSummary = others.Count == 0 ? "Nobody else has joined yet"
            : others.Count == 1 ? $"{others[0].DisplayName} {(others[0].SharesRoutes ? "shares their routes" : "keeps their routes private")}"
            : $"{sharing} of {others.Count} others share their routes";

        var colors = ChallengeScore.Colors(standings);
        PlayersCountText = $"{standings.Count} of {challenge.MaxPlayers} runners";

        if (state == ChallengeState.Waiting)
        {
            // lobby: in the order people joined, no scores yet
            Players.Clear();
            foreach (var s in standings.OrderBy(s => s.JoinedAt))
                Players.Add(new ChallengePlayerItem
                {
                    Name = s.IsMe ? "You" : s.DisplayName,
                    Initial = Initial(s.DisplayName),
                    SoftColor = Color.FromArgb(colors[s.UserId]).WithAlpha(0.18f),
                    IsMe = s.IsMe,
                    IsHost = s.IsHost,
                    Color = Color.FromArgb(colors[s.UserId]),
                    Detail = s.SharesRoutes ? "Shares routes" : "Routes private"
                });
            CanInvite = standings.Count < challenge.MaxPlayers;
            CanStart = _iAmHost && standings.Count >= 2;
            var host = standings.FirstOrDefault(s => s.IsHost);
            LobbyHint = _iAmHost
                ? standings.Count < 2 ? "Share the code. You can start once a friend has joined." : "Start whenever everyone's in."
                : $"Waiting for {host?.DisplayName ?? "the host"} to start the challenge.";
            LeaveText = _iAmHost ? "Cancel challenge" : "Leave lobby";
            Show(lobby: true);
            return;
        }

        var finished = state == ChallengeState.Finished;
        TimeLeft = challenge.TimeLeftText(now);
        WeekProgress = challenge.ProgressAt(now);
        DatesText = challenge.StartsAt is { } s0 && challenge.EndsAt is { } e0
            ? $"{s0.LocalDateTime:ddd d MMM, h:mm tt} – {e0.LocalDateTime:ddd d MMM, h:mm tt}"
            : "";
        Headline = ChallengeScore.Headline(standings, finished);
        StatusText = finished ? "FINISHED" : "LIVE";
        if (challenge.StartsAt is { } st && challenge.EndsAt is { } en)
        {
            var dayNumber = Math.Clamp((int)Math.Floor((now - st).TotalDays) + 1, 1, challenge.DurationDays);
            DayOfText = finished ? ChallengeScore.DateRange(st.LocalDateTime, en.LocalDateTime) : $"Day {dayNumber} of {challenge.DurationDays}";
            // finished: the pill already says "Ended early", so the footer just shows the runners
            EndsText = finished
                ? $"{standings.Count} runners"
                : $"Ends {en.LocalDateTime:ddd d MMM, h:mm tt}";
        }

        // scoreboard: ranked by km
        Players.Clear();
        foreach (var p in ChallengeScore.Rank(standings))
        {
            var s = p.Runner;
            Players.Add(new ChallengePlayerItem
            {
                Name = s.IsMe ? "You" : s.DisplayName,
                Initial = Initial(s.DisplayName),
                SoftColor = Color.FromArgb(colors[s.UserId]).WithAlpha(0.18f),
                IsMe = s.IsMe,
                IsHost = s.IsHost,
                Color = Color.FromArgb(colors[s.UserId]),
                KmText = ChallengeScore.Km(s.DistanceKm),
                Bar = ChallengeScore.Bar(s, standings),
                Detail = Detail(s),
                PlaceText = standings.Any(x => x.DistanceKm > 0) ? ChallengeScore.Ordinal(p.Place) : "",
                IsWinner = finished && p.Place == 1 && s.DistanceKm > 0
            });
        }

        LeaveText = _iAmHost ? "Cancel for everyone" : "Leave challenge";
        // the result is on screen now: the "challenge ended" notification would be old news
        if (finished) NotificationService.ChallengeResultSeen(challenge.Id);
        // finished: show the result, and let them start or join the next one right below it
        Show(score: true, start: finished);
        IsActive = !finished;
        IsFinished = finished;
        CanEndEarly = !finished && _iAmHost;
    }

    private static string Initial(string name) =>
        string.IsNullOrWhiteSpace(name) ? "?" : char.ToUpperInvariant(name.Trim()[0]).ToString();

    private static string Detail(ChallengeStanding s) =>
        s.RunCount == 0 ? "No runs yet"
            : $"{s.RunCount} run{(s.RunCount == 1 ? "" : "s")} · {ChallengeSummaryBuilder.Duration(s.DurationSeconds)}";

    private void Show(bool signIn = false, bool start = false, bool lobby = false, bool score = false)
    {
        ShowSignIn = signIn;
        ShowStart = start;
        ShowLobby = lobby;
        ShowScore = score;
        if (!score) { IsActive = false; IsFinished = false; CanEndEarly = false; }
        if (!lobby) CanStart = false;
    }

    private async Task BusyAsync(Func<Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        ClearError();
        try { await work(); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Challenge action failed: {ex}");
            SetError("No connection. Check your internet and try again.");
        }
        finally { IsBusy = false; }
    }

    private void SetError(string? message)
    {
        ErrorText = message ?? "Something went wrong. Try again.";
        HasError = true;
    }

    private void ClearError()
    {
        ErrorText = "";
        HasError = false;
    }

    private static async Task Toast(string text)
    {
        try { await CommunityToolkit.Maui.Alerts.Toast.Make(text).Show(); } catch { }
    }
}
