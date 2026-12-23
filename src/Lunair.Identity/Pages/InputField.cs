namespace Lunair.Identity.Pages;

/// <summary>A form field with its label, hint and problem. See Shared/_Input.cshtml.</summary>
/// <param name="Name">The name of the property it fills in, such as "Input.Email".</param>
/// <param name="Value">What to show at first. Never set it for passwords.</param>
public sealed record InputField(
    string Name, string Label, string Type, string Autocomplete, string? Hint = null, string? Value = null)
{
    /// <summary>What a new password needs: Identity's default rules, which the app doesn't change.</summary>
    public const string StrengthRules =
        "At least 6 characters, with an uppercase letter, a lowercase letter, a number and a symbol.";

    public string Id => Name.Replace('.', '_');
}
