using System;
namespace RunWise.Models;

public class Profile
{
    public string? Id { get; set; }
    public string? Email { get; set; }
    public string? Username { get; set; }
    public double? WeightKg { get; set; }
    public double? HeightCm { get; set; }
    public double? WeeklyAverageDistanceKm { get; set; }
    public int? WeeklyAverageTimeSeconds { get; set; }
    public double? AllTimeDistanceKm { get; set; }
    public int? AllTimeTimeSeconds { get; set; }
    // New profile fields
    public DateTime? DateOfBirth { get; set; }
    public string? Gender { get; set; }

    // Food allergy keys (DietaryProfile.Allergens) and other foods to avoid. Null = not loaded or
    // not being changed, so a save leaves them as they are.
    public List<string>? Allergies { get; set; }
    public string? FoodsToAvoid { get; set; }

    // The basics the app asks for right after sign-up
    public bool HasBasics =>
        WeightKg is > 0 && HeightCm is > 0 && DateOfBirth.HasValue && !string.IsNullOrWhiteSpace(Gender);
}
