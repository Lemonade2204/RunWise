using RunWise.Models;

namespace RunWise.Services;

// Post-run food choices: what to search the calorie database for and which results to skip
public static class RecoveryFoods
{
    // Recovery dishes to look up in the calorie database for each meal
    private static readonly string[] BreakfastTerms =
    {
        "tapsilog", "longsilog", "arroz caldo", "champorado", "pandesal", "oatmeal",
        "egg", "banana", "yogurt", "peanut butter toast", "corned beef", "tocino"
    };
    private static readonly string[] MainTerms =
    {
        "chicken adobo", "tinola", "sinigang", "bangus", "chicken inasal", "tilapia", "menudo",
        "caldereta", "monggo", "pancit", "kare-kare", "sopas", "afritada", "chicken breast", "tuna", "rice"
    };
    private static readonly string[] SnackTerms =
    {
        "banana", "saba", "boiled egg", "chocolate milk", "kamote", "turon", "puto",
        "yogurt", "peanut butter", "pandesal", "mango", "milk"
    };

    // Small targets also search snacks so a nearly used-up budget still gets sensible options
    public static IEnumerable<string> SearchTerms(MealType meal, int targetKcal)
    {
        var terms = meal switch
        {
            MealType.Breakfast => BreakfastTerms,
            MealType.Snack => SnackTerms,
            _ => MainTerms,
        };
        return targetKcal < 300 && meal != MealType.Snack ? terms.Concat(SnackTerms).Distinct() : terms;
    }

    // Database entries that are ingredients or condiments rather than something you'd eat as a meal
    private static readonly System.Text.RegularExpressions.Regex NotAMeal = new(
        @"\b(sauce|mix|seasoning|powder|paste|marinade|dressing|syrup|oil|raw|uncooked|dry|flour|spice|vinegar|gravy|cube|extract|concentrate|base|starter|recipe kit)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static bool IsNotAMeal(string name) => NotAMeal.IsMatch(name);
}
