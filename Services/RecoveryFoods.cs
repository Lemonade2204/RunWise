using RunWise.Models;

namespace RunWise.Services;

// Post-run food choices: what to search the calorie database for and which results to skip
public static class RecoveryFoods
{
    // Recovery dishes to look up in the calorie database for each meal
    // Healthier picks: lean protein, whole grains, fruit and vegetables; grilled, boiled or stewed
    // rather than deep-fried, and no processed meat (longganisa, tocino, corned beef) or instant food
    private static readonly string[] BreakfastTerms =
    {
        "tapsilog", "arroz caldo", "oatmeal", "boiled egg", "egg omelette", "tuna pandesal",
        "banana", "greek yogurt", "peanut butter toast", "egg sandwich", "chicken arroz caldo", "fruit salad"
    };
    private static readonly string[] MainTerms =
    {
        "boiled Egg", "egg omelette", "fried egg", "chicken tinola", "sinigang na isda", "inihaw na bangus", "chicken inasal", "grilled tilapia",
        "chicken adobo", "ginisang monggo", "pinakbet", "chopsuey", "chicken afritada", "beef nilaga",
        "grilled chicken breast", "tuna sandwich", "lumpiang sariwa", "fish fillet", "chicken sopas"
    };
    private static readonly string[] SnackTerms =
    {
        "banana", "boiled saba", "boiled egg", "chocolate milk", "boiled kamote", "puto",
        "greek yogurt", "peanut butter sandwich", "mango", "milk", "apple", "peanuts"
    };

    // Small targets also search snacks so a nearly used-up budget still gets sensible options.
    // Dishes the runner is allergic to or avoids aren't searched at all.
    public static IEnumerable<string> SearchTerms(MealType meal, int targetKcal)
    {
        IEnumerable<string> terms = meal switch
        {
            MealType.Breakfast => BreakfastTerms,
            MealType.Snack => SnackTerms,
            _ => MainTerms,
        };
        if (targetKcal < 300 && meal != MealType.Snack) terms = terms.Concat(SnackTerms).Distinct();
        return terms.Where(DietaryProfile.IsSafe);
    }

    // Database entries that are ingredients or condiments rather than something you'd eat as a meal
    private static readonly System.Text.RegularExpressions.Regex NotAMeal = new(
        @"\b(sauce|mix|seasoning|powder|paste|marinade|dressing|syrup|oil|raw|uncooked|dry|flour|spice|vinegar|gravy|cube|extract|concentrate|base|starter|recipe kit)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // Not a good recovery meal: instant/packaged noodles and flavour variants, junk food, deep-fried and
    // processed meat. Also plain rice or bread on its own: a side, not a meal.
    private static readonly System.Text.RegularExpressions.Regex Unhealthy = new(
        @"\b(instant|noodles?|ramen|canton|cup|flavou?r(ed)?|chips|crisps|chicharon|chicharr?on|crackers?|candy|soda|cola|" +
        @"juice drink|fried|crispy|lechon|hot ?dog|spam|luncheon|sausage|bacon|longganisa|nuggets?|burger|pizza|fries|" +
        @"donut|doughnut|cake|cookies?|ice cream|sweetened)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static readonly System.Text.RegularExpressions.Regex PlainSide = new(
        @"^\s*(steamed |plain |cooked )?(white |brown |red |fried )?(rice|bread|pandesal|toast)\s*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static bool IsNotAMeal(string name) =>
        NotAMeal.IsMatch(name) || Unhealthy.IsMatch(name) || PlainSide.IsMatch(name);

    // Runnable on foot: under 100 km and an average under 25 km/h. A GPS jump can turn a run into
    // thousands of km, so those runs are left out of the meal size.
    public static bool IsPlausibleRun(RunSession r) =>
        r.DistanceKm <= 100 && (r.Duration.TotalHours <= 0 || r.DistanceKm / r.Duration.TotalHours <= 25);

    // Refuel what the day's runs burned, kept to one meal's size
    public static int TargetKcal(int burnedKcal, MealType meal) =>
        Math.Clamp(burnedKcal, 150, meal == MealType.Snack ? 400 : 900);
}
