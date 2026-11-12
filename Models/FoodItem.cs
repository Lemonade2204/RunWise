namespace RunWise.Models
{
    public class FoodItem
    {
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public int Calories { get; set; }
        // Optional URL to an image for the food
        public string ImageUrl { get; set; } = string.Empty;
        // Short nutrients summary if available (e.g. "Protein: 10g • Fat: 5g")
        public string NutrientsSummary { get; set; } = string.Empty;
        // One serving as the food database names it: "1 large", "1 pack", "100g"
        public string Measurement { get; set; } = string.Empty;
        // Its weight when known (50, "g"), shown as "1 large = 50 g"
        public double? ServingAmount { get; set; }
        public string ServingUnit { get; set; } = string.Empty;

        // "1 large = 50 g", "1 pack = 60 g", "100g", or "1 serving" when nothing is known
        public string ServingText => Portion(Measurement, ServingAmount, ServingUnit, 1);

        // The same text for several servings, with the weight added up: "2 × 1 cup = 316 g"
        public static string Portion(string measurement, double? amount, string unit, int servings)
        {
            var m = string.IsNullOrWhiteSpace(measurement) ? "1 serving" : measurement.Trim();
            var label = servings > 1 ? $"{servings} × {m}" : m;
            if (amount is not double a || a <= 0) return label;
            var u = string.IsNullOrWhiteSpace(unit) ? "g" : unit.Trim();
            return $"{label} = {a * servings:0.#} {u}";
        }
        // Grams per serving when the source has them
        public double? Protein { get; set; }
        public double? Carbs { get; set; }
        public string Guidance { get; set; } = string.Empty;
        public string CaloriesDisplay => Calories > 0 ? $"{Calories} kcal" : "N/A";

        // Second line of the card: "1 serving = 305 kcal"
        public string ServingLine
        {
            get
            {
                var m = string.IsNullOrWhiteSpace(Measurement) ? "1 serving" : Measurement.Trim();
                return Calories > 0 ? $"{m} = {Calories:N0} kcal" : m;
            }
        }
    }
}