namespace RevitAgent.Core.Notify;

/// <summary>
/// Language of the words RevitAgent itself puts in a message to the owner ("From", "Due", "Revit is not responding"...).
/// The Host keeps it equal to the dashboard language; without a Host it is English.
/// </summary>
public sealed class OwnerLanguage
{
    public const string Default = "en-US";

    private volatile string _culture = Default;

    public string Culture
    {
        get => _culture;
        set => _culture = string.IsNullOrWhiteSpace(value) ? Default : value.Trim();
    }

    /// <summary>The wording in the owner's language. Both stand where the message is sent, so that a change does not forget one.</summary>
    public string Say(string english, string vietnamese) => _culture.StartsWith("vi", StringComparison.OrdinalIgnoreCase) ? vietnamese : english;
}
