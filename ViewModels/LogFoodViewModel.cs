using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using RunWise.Models;
using RunWise.Services;

namespace RunWise.ViewModels
{
    // One option of the Breakfast/Lunch/Dinner/Snack selector
    public class MealChoice
    {
        public MealType Type { get; init; }
        public bool IsSelected { get; init; }
        public string Label => Type.ToString();
        public Color Background => IsSelected ? Color.FromArgb("#4A6CF7") : Colors.White;
        public Color Stroke => IsSelected ? Color.FromArgb("#4A6CF7") : Color.FromArgb("#E6EAF3");
        public Color TextColor => IsSelected ? Colors.White : Color.FromArgb("#1B2237");
    }

    // A food that can be added from the Search tab
    public class FoodOption
    {
        public string Title { get; init; } = string.Empty;
        public int Calories { get; init; }
        // Size of one serving as the food database gives it: "1 serving", "1 pack", "100g", "2 pieces"
        public string Measurement { get; init; } = string.Empty;
        // Weight of one serving when known (50, "g")
        public double? ServingAmount { get; init; }
        public string ServingUnit { get; init; } = string.Empty;
        // Recommended foods may be scaled up to hit a calorie target; Calories is already for all of them
        public int Servings { get; init; } = 1;
        public string Brand { get; init; } = string.Empty;
        public bool IsMine { get; init; }
        // Estimated from a food photo by the AI, not from the food database
        public bool IsPhotoEstimate { get; init; }
        public bool IsLowConfidence { get; init; }

        // "1 cup · 250 g" (photo results show the calories separately)
        public string PortionShort
        {
            get
            {
                var m = string.IsNullOrWhiteSpace(Measurement) ? "1 serving" : Measurement.Trim();
                if (Servings > 1) m = $"{Servings} × {m}";
                return ServingAmount is double a && a > 0
                    ? $"{m} · {a * Servings:0} {(string.IsNullOrWhiteSpace(ServingUnit) ? "g" : ServingUnit.Trim())}"
                    : m;
            }
        }

        // The amount the calories are for: "1 large = 50 g", "100g", "2 × 1 cup = 316 g" when scaled;
        // brand in front when known ("Lucky Me · 1 pack = 60 g")
        public string ServingText => PortionText;

        // What gets saved with the meal: the full amount eaten
        public string PortionText => FoodItem.Portion(Measurement, ServingAmount, ServingUnit, Servings);

        public string CaloriesText => $"{Calories:N0} kcal";

        // Second line of the card: "1 serving = 305 kcal", "2 × 1 cup = 410 kcal"
        public string ServingLine
        {
            get
            {
                var m = string.IsNullOrWhiteSpace(Measurement) ? "1 serving" : Measurement.Trim();
                return $"{(Servings > 1 ? $"{Servings} × {m}" : m)} = {Calories:N0} kcal";
            }
        }

        public static FoodOption From(FoodItem f, bool mine = false) => new FoodOption
        {
            Title = f.Title, Calories = f.Calories, Measurement = f.Measurement,
            ServingAmount = f.ServingAmount, ServingUnit = f.ServingUnit,
            Brand = f.Description?.Trim() ?? string.Empty, IsMine = mine
        };
    }

    public enum LogFoodTab { Search, Recommended, Own }

    public class LogFoodViewModel : INotifyPropertyChanged
    {
        private const string NoResultsMessage = "No foods found. Try \"My own food\" to add it yourself.";

        // Recommended foods from the calorie API, cached for the app session
        // because loading them takes several API requests.
        private static List<FoodOption>? _recommendedCache;

        // Run recommendations by date, meal and calorie target, kept for the app session
        // so reopening Log food doesn't wait on the calorie API again
        private static readonly Dictionary<string, List<FoodOption>> _runFoodsCache = new();
        private static readonly Dictionary<string, List<FoodItem>> _apiTermCache = new(StringComparer.OrdinalIgnoreCase);
        private const int MaxRunFoods = 10;
        private static double? _weightKg;
        private const double DefaultWeightKg = 65;

        private readonly MealStore _store;
        private readonly CalorieApiService? _api;
        private readonly Func<Task>? _onLogged;
        private readonly RunTrackerService _runs;
        private CancellationTokenSource? _searchCts;
        private CancellationTokenSource? _recommendCts;
        // date + meal the current run recommendations were made for
        private string? _recommendKey;

        public LogFoodViewModel(DateTime date, MealType meal, Func<Task>? onLogged = null)
        {
            PhotoFoods.CollectionChanged += (_, _) => NotifyPhotoFoods();
            _store = MauiProgram.Services.GetService(typeof(MealStore)) as MealStore ?? new MealStore();
            _api = MauiProgram.Services.GetService(typeof(CalorieApiService)) as CalorieApiService;
            _runs = MauiProgram.Services.GetService(typeof(RunTrackerService)) as RunTrackerService ?? new RunTrackerService();
            _onLogged = onLogged;
            _date = date.Date;
            _selectedMeal = meal;

            SelectMealCommand = new Command<MealChoice>(c => { if (c != null) SelectedMeal = c.Type; });
            ShowSearchCommand = new Command(() => Tab = LogFoodTab.Search);
            ShowRecommendedCommand = new Command(() => Tab = LogFoodTab.Recommended);
            ShowOwnCommand = new Command(() => Tab = LogFoodTab.Own);
            RefreshRecommendationsCommand = new Command(() => _ = LoadRunRecommendationsAsync(force: true));
            IncrementServingsCommand = new Command(() => Servings = Math.Min(20, Servings + 1));
            DecrementServingsCommand = new Command(() => Servings = Math.Max(1, Servings - 1));

            BuildMealChoices();
            _ = SearchDebouncedAsync(string.Empty);
        }

        public ObservableCollection<MealChoice> MealChoices { get; } = new ObservableCollection<MealChoice>();
        public ObservableCollection<FoodOption> Foods { get; } = new ObservableCollection<FoodOption>();
        public ObservableCollection<FoodOption> RunFoods { get; } = new ObservableCollection<FoodOption>();

        // ---------- Food photo (Search tab) ----------

        public ObservableCollection<FoodOption> PhotoFoods { get; } = new ObservableCollection<FoodOption>();

        private ImageSource? _photo;
        public ImageSource? Photo
        {
            get => _photo;
            private set { _photo = value; OnPropertyChanged(nameof(Photo)); OnPropertyChanged(nameof(HasPhoto)); OnPropertyChanged(nameof(NoPhoto)); }
        }
        public bool HasPhoto => Photo != null;
        public bool NoPhoto => Photo == null;

        private bool _isRecognizing;
        public bool IsRecognizing
        {
            get => _isRecognizing;
            private set
            {
                _isRecognizing = value;
                OnPropertyChanged(nameof(IsRecognizing));
                OnPropertyChanged(nameof(NotRecognizing));
                OnPropertyChanged(nameof(PhotoTitle));
            }
        }
        public bool NotRecognizing => !IsRecognizing;

        public bool HasPhotoFoods => PhotoFoods.Count > 0;
        public bool HasSeveralPhotoFoods => PhotoFoods.Count > 1;

        // "3 items · about 820 kcal in total"
        public string PhotoTotalText
        {
            get
            {
                var total = PhotoFoods.Sum(f => f.Calories);
                return PhotoFoods.Count == 1 ? $"About {total:N0} kcal" : $"{PhotoFoods.Count} items · about {total:N0} kcal in total";
            }
        }

        private void NotifyPhotoFoods()
        {
            OnPropertyChanged(nameof(HasPhotoFoods));
            OnPropertyChanged(nameof(HasSeveralPhotoFoods));
            OnPropertyChanged(nameof(PhotoTotalText));
        }

        // Logs every food from the photo to the selected meal (one serving each)
        public async Task AddAllPhotoFoodsAsync()
        {
            var foods = PhotoFoods.ToList();
            if (foods.Count == 0) return;
            foreach (var food in foods)
            {
                await LogAsync(new MealItem
                {
                    Name = food.Title,
                    Calories = Math.Max(0, food.Calories),
                    Type = SelectedMeal,
                    Quantity = 1,
                    Date = Date,
                    Notes = string.IsNullOrWhiteSpace(food.PortionText) ? null : food.PortionText
                });
            }
            StatusMessage = $"Added {foods.Count} foods ({foods.Sum(f => f.Calories):N0} kcal) to {SelectedMeal}";
        }

        private string _photoDescription = string.Empty;
        public string PhotoDescription
        {
            get => _photoDescription;
            private set { _photoDescription = value; OnPropertyChanged(nameof(PhotoDescription)); OnPropertyChanged(nameof(HasPhotoDescription)); }
        }
        public bool HasPhotoDescription => PhotoDescription.Length > 0;

        private string _photoMessage = string.Empty;
        public string PhotoMessage
        {
            get => _photoMessage;
            private set { _photoMessage = value; OnPropertyChanged(nameof(PhotoMessage)); OnPropertyChanged(nameof(HasPhotoMessage)); }
        }
        public bool HasPhotoMessage => PhotoMessage.Length > 0;

        public string PhotoTitle => IsRecognizing ? "Looking at your photo…" : "From your photo";

        // Shrinks the photo, sends it, and shows each recognised food with its estimated calories
        public async Task RecognizePhotoAsync(FileResult file)
        {
            PhotoFoods.Clear();
            PhotoDescription = string.Empty;
            PhotoMessage = string.Empty;
            IsRecognizing = true;
            try
            {
                var jpeg = await FoodPhotoService.PrepareAsync(file);
                Photo = ImageSource.FromStream(() => new System.IO.MemoryStream(jpeg));

                var result = await FoodPhotoService.RecognizeAsync(jpeg);
                if (result.Error != null)
                {
                    PhotoMessage = result.Error;
                    return;
                }
                if (result.Items.Count == 0)
                {
                    PhotoMessage = "No food found in this photo. Try a clearer photo from above, or search by name.";
                    return;
                }

                PhotoDescription = result.Description;
                foreach (var f in result.Items)
                {
                    PhotoFoods.Add(new FoodOption
                    {
                        Title = Capitalize(f.Name),
                        Calories = f.Calories,
                        Measurement = string.IsNullOrWhiteSpace(f.Portion) ? "1 serving" : f.Portion,
                        ServingAmount = f.Grams,
                        ServingUnit = f.Grams.HasValue ? "g" : string.Empty,
                        IsPhotoEstimate = true,
                        IsLowConfidence = f.Confidence == "low",
                    });
                }
            }
            catch (Exception ex)
            {
                PhotoMessage = ex.Message;
            }
            finally
            {
                IsRecognizing = false;
            }
        }

        public void ClearPhoto()
        {
            PhotoFoods.Clear();
            Photo = null;
            PhotoDescription = string.Empty;
            PhotoMessage = string.Empty;
        }

        // Look the dish up in the food database instead of using the photo estimate
        public void SearchFor(string name) => SearchText = name;

        private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];

        public ICommand SelectMealCommand { get; }
        public ICommand ShowSearchCommand { get; }
        public ICommand ShowRecommendedCommand { get; }
        public ICommand ShowOwnCommand { get; }
        public ICommand RefreshRecommendationsCommand { get; }
        public ICommand IncrementServingsCommand { get; }
        public ICommand DecrementServingsCommand { get; }

        private DateTime _date;
        public DateTime Date
        {
            get => _date;
            set
            {
                if (_date == value.Date) return;
                _date = value.Date;
                OnPropertyChanged(nameof(Date));
                if (IsRecommendedMode) _ = LoadRunRecommendationsAsync();
            }
        }

        private MealType _selectedMeal;
        public MealType SelectedMeal
        {
            get => _selectedMeal;
            set
            {
                if (_selectedMeal == value) return;
                _selectedMeal = value;
                OnPropertyChanged(nameof(SelectedMeal));
                OnPropertyChanged(nameof(AddOwnButtonText));
                BuildMealChoices();
                if (IsRecommendedMode) _ = LoadRunRecommendationsAsync();
            }
        }

        public string AddOwnButtonText => $"Add to {SelectedMeal}";

        private LogFoodTab _tab = LogFoodTab.Search;
        public LogFoodTab Tab
        {
            get => _tab;
            set
            {
                if (_tab == value) return;
                _tab = value;
                foreach (var name in new[] { nameof(Tab), nameof(IsSearchMode), nameof(IsRecommendedMode), nameof(IsOwnMode),
                                             nameof(SearchTabBackground), nameof(SearchTabText),
                                             nameof(RecommendedTabBackground), nameof(RecommendedTabText),
                                             nameof(OwnTabBackground), nameof(OwnTabText) })
                    OnPropertyChanged(name);
                if (IsRecommendedMode) _ = LoadRunRecommendationsAsync();
            }
        }
        public bool IsSearchMode => Tab == LogFoodTab.Search;
        public bool IsRecommendedMode => Tab == LogFoodTab.Recommended;
        public bool IsOwnMode => Tab == LogFoodTab.Own;

        private Color TabBackground(LogFoodTab t) => Tab == t ? Colors.White : Colors.Transparent;
        private Color TabText(LogFoodTab t) => Tab == t ? Color.FromArgb("#4A6CF7") : Color.FromArgb("#9AA3B5");
        public Color SearchTabBackground => TabBackground(LogFoodTab.Search);
        public Color SearchTabText => TabText(LogFoodTab.Search);
        public Color RecommendedTabBackground => TabBackground(LogFoodTab.Recommended);
        public Color RecommendedTabText => TabText(LogFoodTab.Recommended);
        public Color OwnTabBackground => TabBackground(LogFoodTab.Own);
        public Color OwnTabText => TabText(LogFoodTab.Own);

        // "Recommended food" tab state
        private string _runSummary = string.Empty;
        public string RunSummary { get => _runSummary; private set { _runSummary = value; OnPropertyChanged(nameof(RunSummary)); } }

        private string _runTargetText = string.Empty;
        public string RunTargetText
        {
            get => _runTargetText;
            private set { _runTargetText = value; OnPropertyChanged(nameof(RunTargetText)); OnPropertyChanged(nameof(HasRunTarget)); }
        }
        public bool HasRunTarget => !string.IsNullOrEmpty(RunTargetText);

        private string _budgetText = string.Empty;
        public string BudgetText
        {
            get => _budgetText;
            private set { _budgetText = value; OnPropertyChanged(nameof(BudgetText)); OnPropertyChanged(nameof(HasBudget)); }
        }
        public bool HasBudget => !string.IsNullOrEmpty(BudgetText);

        private bool _isRecommending;
        public bool IsRecommending { get => _isRecommending; private set { _isRecommending = value; OnPropertyChanged(nameof(IsRecommending)); } }

        private string _recommendMessage = string.Empty;
        public string RecommendMessage
        {
            get => _recommendMessage;
            private set { _recommendMessage = value; OnPropertyChanged(nameof(RecommendMessage)); OnPropertyChanged(nameof(HasRecommendMessage)); }
        }
        public bool HasRecommendMessage => !string.IsNullOrEmpty(RecommendMessage);

        private int _servings = 1;
        public int Servings
        {
            get => _servings;
            set { if (_servings != value) { _servings = value; OnPropertyChanged(nameof(Servings)); } }
        }

        private string _searchText = string.Empty;
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (_searchText == value) return;
                _searchText = value ?? string.Empty;
                OnPropertyChanged(nameof(SearchText));
                _ = SearchDebouncedAsync(_searchText);
            }
        }

        private string _listTitle = "Recommended foods";
        public string ListTitle
        {
            get => _listTitle;
            private set { _listTitle = value; OnPropertyChanged(nameof(ListTitle)); }
        }

        private bool _isSearching;
        public bool IsSearching
        {
            get => _isSearching;
            private set { _isSearching = value; OnPropertyChanged(nameof(IsSearching)); }
        }

        private string _emptyMessage = string.Empty;
        public string EmptyMessage
        {
            get => _emptyMessage;
            private set { _emptyMessage = value; OnPropertyChanged(nameof(EmptyMessage)); OnPropertyChanged(nameof(HasEmptyMessage)); }
        }
        public bool HasEmptyMessage => !string.IsNullOrEmpty(EmptyMessage);

        private string _statusMessage = string.Empty;
        public string StatusMessage
        {
            get => _statusMessage;
            private set { _statusMessage = value; OnPropertyChanged(nameof(StatusMessage)); OnPropertyChanged(nameof(HasStatus)); }
        }
        public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);

        // "My own food" form
        private string _ownName = string.Empty;
        public string OwnName { get => _ownName; set { _ownName = value ?? string.Empty; OnPropertyChanged(nameof(OwnName)); } }
        private string _ownCalories = string.Empty;
        public string OwnCalories { get => _ownCalories; set { _ownCalories = value ?? string.Empty; OnPropertyChanged(nameof(OwnCalories)); } }
        private string _ownServing = string.Empty;
        public string OwnServing { get => _ownServing; set { _ownServing = value ?? string.Empty; OnPropertyChanged(nameof(OwnServing)); } }
        private bool _saveToMyFoods = true;
        public bool SaveToMyFoods { get => _saveToMyFoods; set { _saveToMyFoods = value; OnPropertyChanged(nameof(SaveToMyFoods)); } }

        private void BuildMealChoices()
        {
            MealChoices.Clear();
            foreach (var t in new[] { MealType.Breakfast, MealType.Lunch, MealType.Dinner, MealType.Snack })
                MealChoices.Add(new MealChoice { Type = t, IsSelected = t == SelectedMeal });
        }

        // My foods first, then recommendations from the calorie API
        private async Task ShowRecommendedAsync(CancellationTokenSource cts)
        {
            var mine = MyFoodsStore.GetAll().Select(f => FoodOption.From(f, true)).ToList();
            ListTitle = "Recommended foods";
            EmptyMessage = string.Empty;
            // (filtered again: allergies may have changed since the list was cached)
            SetFoods(mine.Concat((_recommendedCache ?? new List<FoodOption>()).Where(f => DietaryProfile.IsSafe(f.Title))));

            if (_recommendedCache == null && _api != null)
            {
                IsSearching = true;
                List<FoodItem> remote;
                try { remote = await _api.GetCandidatesAsync(300, number: 15); }
                catch { remote = new List<FoodItem>(); }
                var recommended = remote.Select(f => FoodOption.From(f)).ToList();
                if (recommended.Count > 0) _recommendedCache = recommended;
                if (cts.IsCancellationRequested) return;

                IsSearching = false;
                SetFoods(mine.Concat(recommended));
            }

            if (Foods.Count == 0) EmptyMessage = "Couldn't load foods right now. Search for a food or add your own.";
        }

        // Recommends foods that refuel the calories burned in the runs on the selected date
        private async Task LoadRunRecommendationsAsync(bool force = false)
        {
            var key = $"{Date:yyyy-MM-dd}|{SelectedMeal}";
            if (!force && key == _recommendKey) return;
            _recommendKey = key;

            _recommendCts?.Cancel();
            var cts = _recommendCts = new CancellationTokenSource();
            var day = Date.Date == DateTime.Today ? "today" : $"on {Date:ddd, MMM d}";

            // On refresh, ask for dishes other than the ones already showing
            var previous = force ? RunFoods.Select(f => f.Title).ToList() : new List<string>();

            RunFoods.Clear();
            RecommendMessage = string.Empty;
            RunTargetText = string.Empty;
            BudgetText = string.Empty;
            RunSummary = "Checking your runs…";
            IsRecommending = true;

            try
            {
                var dayRuns = (await _runs.GetAllRunsAsync()).Where(r => r.LocalStartTime.Date == Date.Date).ToList();
                if (cts.IsCancellationRequested) return;

                if (dayRuns.Count == 0)
                {
                    RunSummary = $"No run logged {day}.";
                    RecommendMessage = "Finish a run and we'll suggest food to refuel the calories you burned.";
                    return;
                }

                // A GPS jump can turn a run into thousands of km: leave those out of the meal size
                var runs = dayRuns.Where(RecoveryFoods.IsPlausibleRun).ToList();
                if (runs.Count == 0)
                {
                    RunSummary = $"Your run data {day} looks wrong (a GPS error made it far too long).";
                    RecommendMessage = "Fix or delete that run in History, and we'll suggest food for it.";
                    return;
                }

                var burned = runs.Sum(r => r.Calories);
                var km = runs.Sum(r => r.DistanceMeters) / 1000.0;
                var minutes = runs.Sum(r => r.Duration.TotalMinutes);
                RunSummary = runs.Count == 1
                    ? $"You ran {km:0.##} km {day} and burned {burned:N0} kcal."
                    : $"You ran {runs.Count} times ({km:0.##} km) {day} and burned {burned:N0} kcal.";

                if (burned <= 0)
                {
                    RecommendMessage = "Your run has no calorie data, so we can't size a meal for it yet.";
                    return;
                }

                // What's already logged that day
                var meals = await _store.GetMealsForDateAsync(Date);
                var eaten = meals.Sum(m => m.Calories * (int)Math.Max(1, Math.Round(m.Quantity)));
                if (cts.IsCancellationRequested) return;

                // Refuel what the run burned, kept to one meal's size
                var target = RecoveryFoods.TargetKcal(burned, SelectedMeal);
                RunTargetText = $"Target for {SelectedMeal}: about {target:N0} kcal";
                BudgetText = $"{eaten:N0} kcal eaten {day}";

                var weight = await GetWeightKgAsync();
                var (protein, _) = RecoveryMacros(weight, minutes, target);

                var cacheKey = $"{key}|{target}";
                if (!force && _runFoodsCache.TryGetValue(cacheKey, out var cached))
                {
                    foreach (var f in cached.Where(f => DietaryProfile.IsSafe(f.Title))) RunFoods.Add(f);
                    if (RunFoods.Count > 0) return;
                }

                // Only real foods from the calorie database, skipping what's already eaten or was just shown
                var eatenNames = meals.Select(m => m.Name).Where(n => !string.IsNullOrWhiteSpace(n));
                var apiFoods = await GetApiFoodsAsync(SelectedMeal, target);
                if (cts.IsCancellationRequested) return;

                // Best overall first (calories, protein and how healthy), not just closest to the calories
                var foods = PickApiFoods(apiFoods, target, protein, eatenNames.Concat(previous), MaxRunFoods, force).ToList();
                foreach (var f in foods) RunFoods.Add(f);
                if (RunFoods.Count == 0)
                {
                    RecommendMessage = "Couldn't load recommendations right now. Tap refresh to try again.";
                    _recommendKey = null;
                }
                else _runFoodsCache[cacheKey] = foods;
            }
            finally
            {
                if (!cts.IsCancellationRequested) IsRecommending = false;
            }
        }

        // Calorie database results for each recovery search term, for the app session
        private async Task<List<(string Term, FoodItem Food)>> GetApiFoodsAsync(MealType meal, int target)
        {
            if (_api == null) return new List<(string, FoodItem)>();
            var terms = RecoveryFoods.SearchTerms(meal, target).ToList();
            var missing = terms.Where(t => !_apiTermCache.ContainsKey(t)).ToList();

            // A few searches at a time keeps it quick without flooding the API
            using var gate = new SemaphoreSlim(3);
            await Task.WhenAll(missing.Select(async term =>
            {
                await gate.WaitAsync();
                try
                {
                    var found = await _api.GetCandidatesAsync(target, number: 5, searchTerm: term);
                    if (found.Count > 0) lock (_apiTermCache) _apiTermCache[term] = found;
                }
                catch { }
                finally { gate.Release(); }
            }));

            // Each food keeps the search word it came from, so the list can show one per dish type
            return terms.Where(_apiTermCache.ContainsKey)
                .SelectMany(t => _apiTermCache[t].Select(f => (Term: t, Food: f)))
                .GroupBy(x => x.Food.Title.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
        }

        private const int MaxServings = 3;          // 4 bowls of rice or 3 packs of noodles isn't a meal
        private const double GoodProteinShare = 0.20; // ~20% of calories from protein suits recovery

        // Healthier recovery picks from the database: sized to the target (1 to 3 servings), ranked by how
        // close they get to the calories, the protein goal and a decent protein share; one dish per search word
        private static IEnumerable<FoodOption> PickApiFoods(List<(string Term, FoodItem Food)> items, int target, int proteinGoal,
            IEnumerable<string> exclude, int count, bool shuffle)
        {
            if (count <= 0) return Enumerable.Empty<FoodOption>();
            var skip = exclude.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();

            return items
                .Where(x => x.Food.Calories > 0 && !RecoveryFoods.IsNotAMeal(x.Food.Title) && DietaryProfile.IsSafe(x.Food.Title))
                .Where(x => !skip.Any(s => x.Food.Title.Contains(s, StringComparison.OrdinalIgnoreCase)
                                        || s.Contains(x.Food.Title, StringComparison.OrdinalIgnoreCase)))
                .Select(x =>
                {
                    var f = x.Food;
                    var servings = Math.Clamp((int)Math.Round(target / (double)f.Calories), 1, MaxServings);
                    var kcal = f.Calories * servings;
                    var protein = f.Protein * servings;

                    // Calories close to the target, protein close to the goal, and not mostly carbs/fat
                    var proteinShare = protein.HasValue && kcal > 0 ? protein.Value * 4 / kcal : 0;
                    var score = Math.Abs(kcal - target) / (double)target
                              + (protein.HasValue ? 0.6 * Math.Abs(protein.Value - proteinGoal) / Math.Max(proteinGoal, 1) : 0.8)
                              + Math.Max(0, GoodProteinShare - proteinShare) * 3
                              + (shuffle ? Random.Shared.NextDouble() * 0.3 : 0);
                    return (x.Term, Food: f, Servings: servings, Kcal: kcal, Score: score);
                })
                .Where(x => Math.Abs(x.Kcal - target) <= target * 0.35)
                .OrderBy(x => x.Score)
                // Variety: the best match for each search word, then one entry per dish name
                .GroupBy(x => x.Term)
                .Select(g => g.First())
                .GroupBy(x => TidyName(x.Food.Title).ToLowerInvariant())
                .Select(g => g.First())
                .OrderBy(x => x.Score)
                .Take(count)
                .Select(x => new FoodOption
                {
                    Title = TidyName(x.Food.Title),
                    Calories = x.Kcal,
                    Measurement = x.Food.Measurement,
                    ServingAmount = x.Food.ServingAmount,
                    ServingUnit = x.Food.ServingUnit,
                    Servings = x.Servings,
                    Brand = x.Food.Description?.Trim() ?? string.Empty
                })
                .ToList();
        }

        // Database names are often all caps ("MILD KARE~KARE"); show them in title case
        private static string TidyName(string name)
        {
            var n = name.Trim().Replace('~', '-');
            return n.Any(char.IsLower) ? n
                : System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(n.ToLowerInvariant());
        }

        // Body weight from the profile, looked up once per app session
        private static async Task<double> GetWeightKgAsync()
        {
            if (_weightKg.HasValue) return _weightKg.Value;
            try
            {
                if (MauiProgram.Services.GetService(typeof(SupabaseAuthService)) is SupabaseAuthService auth)
                {
                    var (ok, _, profile) = await auth.GetProfileAsync();
                    if (ok && profile?.WeightKg is double kg and > 20 and < 300)
                    {
                        _weightKg = kg;
                        return kg;
                    }
                }
            }
            catch { }
            return DefaultWeightKg;
        }

        // Post-run recovery: ~0.3 g protein per kg, and 1 g carbs per kg after an hour or more
        // of running (0.6 g/kg for shorter runs), scaled down when that won't fit the meal's calories
        private static (int Protein, int Carbs) RecoveryMacros(double weightKg, double runMinutes, int targetKcal)
        {
            var protein = 0.3 * weightKg;
            var carbs = (runMinutes >= 60 ? 1.0 : 0.6) * weightKg;
            var budget = targetKcal * 0.85 / 4; // grams of protein + carbs, leaving room for fat
            if (protein + carbs > budget)
            {
                var scale = budget / (protein + carbs);
                protein *= scale;
                carbs *= scale;
            }
            return ((int)Math.Round(protein), (int)Math.Round(carbs));
        }

        private void SetFoods(IEnumerable<FoodOption> foods)
        {
            Foods.Clear();
            foreach (var f in foods
                .Where(f => !string.IsNullOrWhiteSpace(f.Title))
                .GroupBy(f => f.Title.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First()))
                Foods.Add(f);
        }

        private async Task SearchDebouncedAsync(string text)
        {
            _searchCts?.Cancel();
            var cts = _searchCts = new CancellationTokenSource();
            var query = text.Trim();

            if (query.Length == 0)
            {
                IsSearching = false;
                await ShowRecommendedAsync(cts);
                return;
            }

            try { await Task.Delay(400, cts.Token); } catch (TaskCanceledException) { return; }

            // Matching My foods show immediately; API results are appended when they arrive
            var local = MyFoodsStore.GetAll().Select(f => FoodOption.From(f, true))
                .Where(f => f.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
            SetFoods(local);
            ListTitle = "Results";
            EmptyMessage = string.Empty;

            if (_api == null)
            {
                if (local.Count == 0) EmptyMessage = NoResultsMessage;
                return;
            }

            IsSearching = true;
            List<FoodItem> remote;
            try { remote = await _api.GetCandidatesAsync(0, number: 12, searchTerm: query); }
            catch { remote = new List<FoodItem>(); }
            if (cts.IsCancellationRequested) return;

            IsSearching = false;
            SetFoods(local.Concat(remote.Select(f => FoodOption.From(f))));
            if (Foods.Count == 0) EmptyMessage = DietaryProfile.HiddenMessage(query) ?? NoResultsMessage;
        }

        public async Task AddFoodAsync(FoodOption food)
        {
            var meal = new MealItem
            {
                Name = food.Title,
                Calories = Math.Max(0, food.Calories),
                Type = SelectedMeal,
                Quantity = Servings,
                Date = Date,
                Notes = string.IsNullOrWhiteSpace(food.PortionText) ? null : food.PortionText
            };
            await LogAsync(meal);
            StatusMessage = Servings == 1
                ? $"Added {food.Title} to {SelectedMeal}"
                : $"Added {Servings} × {food.Title} to {SelectedMeal}";
            Servings = 1;
        }

        // Returns an error message, or null when the food was logged
        public async Task<string?> AddOwnFoodAsync()
        {
            var name = OwnName.Trim();
            if (name.Length == 0) return "Please enter a meal name.";
            if (!int.TryParse(OwnCalories.Trim(), out var cal) || cal <= 0) return "Calories must be a positive number.";
            var serving = OwnServing.Trim();

            if (SaveToMyFoods)
                MyFoodsStore.Save(new FoodItem { Title = name, Calories = cal, Measurement = serving });

            await LogAsync(new MealItem
            {
                Name = name,
                Calories = cal,
                Type = SelectedMeal,
                Quantity = 1,
                Date = Date,
                Notes = serving.Length == 0 ? null : serving
            });

            StatusMessage = $"Added {name} to {SelectedMeal}";
            OwnName = OwnCalories = OwnServing = string.Empty;
            // re-run the current list so a newly saved food shows up
            if (SaveToMyFoods) _ = SearchDebouncedAsync(SearchText);
            return null;
        }

        private async Task LogAsync(MealItem meal)
        {
            await _store.AddMealAsync(meal);
            try
            {
                var sup = MauiProgram.Services.GetService(typeof(SupabaseDatabaseService)) as SupabaseDatabaseService;
                if (sup != null) _ = await sup.CreateMealAsync(meal);
            }
            catch { }
            if (_onLogged != null) await _onLogged();
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
