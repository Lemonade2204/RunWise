using RunWise.Services;
using Xunit;

namespace RunWise.Tests;

public class PasswordRulesTests
{
    [Theory]
    [InlineData("1234567")]      // too short
    [InlineData("abc12")]        // too short
    [InlineData("123456789")]    // common
    [InlineData("password1")]    // common
    [InlineData("Password123")]  // common, any case
    [InlineData("qwerty123")]
    [InlineData("98765432")]     // sequence
    [InlineData("abcdefgh")]     // sequence
    [InlineData("aaaaaaaa")]     // one character
    [InlineData("12121212")]     // repeated chunk
    [InlineData("abcabcabc")]
    [InlineData("runningfast")]  // no number
    [InlineData("20261123")]     // no letter
    [InlineData(" Sunrise42 ")]  // spaces around
    public void Rejects_weak_passwords(string password) =>
        Assert.NotNull(PasswordRules.Check(password));

    [Theory]
    [InlineData("Sunrise42run")]
    [InlineData("tahong7manila")]
    [InlineData("Blue-River-88")]
    public void Accepts_reasonable_passwords(string password) =>
        Assert.Null(PasswordRules.Check(password, "juan.cruz@example.com", "Juan Cruz"));

    [Fact]
    public void Rejects_own_email_or_name()
    {
        Assert.NotNull(PasswordRules.Check("juancruz2026", "juancruz@example.com"));
        Assert.NotNull(PasswordRules.Check("Lemuel123", null, "Lemuel Mangao"));
    }
}
