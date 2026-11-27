using System.Text.RegularExpressions;

namespace RunWise.Services;

// The runner's food allergies and foods they avoid, used to keep those foods out of every food
// recommendation and search result. The food database only gives dish names (no ingredient lists),
// so matching is by name, including common Filipino dishes known to contain the allergen.
public static class DietaryProfile
{
    public sealed record Allergen(string Key, string Label, string Noun, Regex Pattern);

    private static Allergen A(string key, string label, string noun, string words) =>
        new(key, label, noun, new Regex($@"\b({words})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    // Stored keys (profiles.allergies) and the names that give each allergen away
    public static readonly IReadOnlyList<Allergen> Allergens = new[]
    {
        A("peanuts", "Peanuts", "peanuts", @"peanuts?|mani\b|kare[- ~]?kare|satay|turon de mani"),
        A("tree_nuts", "Tree nuts", "nuts", @"almonds?|cashews?|kasoy|walnuts?|pecans?|pistachios?|hazelnuts?|macadamia|pili\b|brazil nuts?|nutella|praline|marzipan|mixed nuts|\bnuts\b|nut butter"),
        A("milk", "Milk / dairy", "dairy", @"(?<!coconut |coco |almond |soy |oat |rice )milk(?!fish)|polvoron|cheese|keso|queso|yogh?urt|(?<!peanut |nut |almond |cashew )butter|cream|leche|gatas|whey|latte|cappuccino|custard|ice cream|mozzarella|cheddar|parmesan|ghee|kesong|pastillas|yema|buko pandan|halo[- ]?halo|milkshake|frappe"),
        A("eggs", "Eggs", "eggs", @"eggs?(?!plant)\b|itlog|omelet(te)?|torta\b|tortang|\w*silog|leche flan|flan|custard|mayo(nnaise)?|meringue|ensaymada|yema|siopao|egg ?pie|carbonara|quiche|french toast|pancakes?|waffles?|balut|kwek[- ]?kwek|tokneneng"),
        A("fish", "Fish", "fish", @"fish|isda|bangus|milkfish|tilapia|tuna|salmon|sardines?|sardinas|galunggong|tinapa|daing|tuyo|dilis|anchov(y|ies)|mackerel|cod|lapu[- ]?lapu|maya[- ]?maya|tanigue|dalagang bukid|hasa[- ]?hasa|sinigang na isda|patis|fish sauce|bagoong|kinilaw|paksiw na isda|escabeche|sushi|sashimi"),
        A("shellfish", "Shellfish", "shellfish", @"shrimps?|prawns?|hipon|crabs?|alimango|alimasag|talangka|lobsters?|ulang|clams?|halaan|tulya|mussels?|tahong|oysters?|talaba|scallops?|squid|pusit|calamari|octopus|pugita|bagoong|alamang|seafood|crab ?sticks?|kani\b|binagoongan|guinataang (hipon|alimango)"),
        A("soy", "Soy", "soy", @"soy|soya|tofu|tokwa|taho|edamame|miso|tempeh|toyo|adobo|tausi|black bean sauce|teriyaki|bistek|tokwa't baboy|hoisin"),
        A("wheat", "Wheat / gluten", "wheat or gluten", @"wheat|gluten|bread|tinapay|pandesal|pan de sal|toast|sandwich|burger|pasta|spaghetti|macaroni|sopas|noodles?|pancit (canton|habhab|lomi|miki)|canton|miki|lomi|mami|ramen|udon|flour|cake|cookies?|biscuits?|crackers?|pancakes?|waffles?|donuts?|doughnuts?|siopao|siomai|dumplings?|lumpia|empanada|pizza|croissant|bagel|muffin|ensaymada|monay|puto|kutsinta|breaded|tempura|cereal|granola|oat ?meal|barley|beer"),
        A("sesame", "Sesame", "sesame", @"sesame|linga|tahini|hummus"),
        A("pork", "No pork", "pork", @"pork|baboy|lechon|liempo|sisig|longganisa|tocino|ham\b|bacon|chicharr?on|chicharon|crispy pata|pata\b|dinuguan|menudo|igado|bopis|spam|hot ?dogs?|sausage|chorizo|embutido|humba|binagoongan|pinakbet|kare[- ]?kare|tokwa't baboy|siomai|siopao|lumpiang shanghai"),
    };

    private static string? _cachedFor;
    private static HashSet<string> _allergies = new();
    private static List<string> _avoid = new();

    private static string? CurrentUserId =>
        (MauiProgram.Services?.GetService(typeof(SupabaseAuthService)) as SupabaseAuthService)?.UserId;

    private static string AllergiesKey(string uid) => $"diet_allergies_{uid}";
    private static string AvoidKey(string uid) => $"diet_avoid_{uid}";

    // The signed-in runner's allergy keys (e.g. "peanuts", "shellfish")
    public static IReadOnlyCollection<string> Allergies { get { Load(); return _allergies; } }

    // Their own "other foods to avoid", as typed (comma separated)
    public static string FoodsToAvoid { get { Load(); return string.Join(", ", _avoid); } }

    public static bool HasAny { get { Load(); return _allergies.Count > 0 || _avoid.Count > 0; } }

    // Remembers the choices on this phone (filtering happens offline, on every search)
    public static void Save(string userId, IEnumerable<string> allergies, string? foodsToAvoid)
    {
        try
        {
            Preferences.Default.Set(AllergiesKey(userId), string.Join(',', allergies.Distinct()));
            Preferences.Default.Set(AvoidKey(userId), foodsToAvoid?.Trim() ?? "");
        }
        catch { }
        _cachedFor = null;
    }

    private static void Load()
    {
        var uid = CurrentUserId ?? "";
        if (_cachedFor == uid) return;
        _cachedFor = uid;
        _allergies = new HashSet<string>();
        _avoid = new List<string>();
        if (uid.Length == 0) return;
        try
        {
            _allergies = Preferences.Default.Get(AllergiesKey(uid), "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
            _avoid = SplitFoods(Preferences.Default.Get(AvoidKey(uid), ""));
        }
        catch { }
    }

    public static List<string> SplitFoods(string? text) =>
        (text ?? "").Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length >= 2).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    // What in this food the runner must avoid ("peanuts", "mango"), or null when it looks fine
    public static string? Conflict(string? foodName)
    {
        if (string.IsNullOrWhiteSpace(foodName)) return null;
        Load();
        foreach (var a in Allergens)
            if (_allergies.Contains(a.Key) && a.Pattern.IsMatch(foodName))
                return a.Noun;
        foreach (var food in _avoid)
            if (foodName.Contains(food, StringComparison.OrdinalIgnoreCase))
                return food;
        return null;
    }

    public static bool IsSafe(string? foodName) => Conflict(foodName) == null;

    // Explains an empty search: "Foods with peanuts are hidden ÃƒÆ’Ã‚Â¢ÃƒÂ¢Ã¢â‚¬Å¡Ã‚Â¬Ãƒâ€šÃ‚Â¦", or null when the search isn't the reason
    public static string? HiddenMessage(string query) =>
        Conflict(query) is string what
            ? $"Foods with {what} are hidden because of your food allergies and foods you avoid. You can change them in Profile."
            : null;

    public static string LabelFor(string key) => Allergens.FirstOrDefault(a => a.Key == key)?.Label ?? key;
}
