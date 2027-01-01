namespace UpdateKit;

/// <summary>Every user-visible string. English defaults match the product standard.</summary>
public sealed class UpdateStrings
{
    public static UpdateStrings English { get; } = new();

    public string PromptTitle { get; init; } = "Update available";

    public string PromptBody { get; init; } = "{0} {1} is available. You have {2}.";

    public string Update { get; init; } = "Update";

    public string Later { get; init; } = "Later";

    public string Cancel { get; init; } = "Cancel";

    public string WhatsNew { get; init; } = "What's new";

    public string FullReleaseNotes { get; init; } = "Full release notes";

    public string Downloading { get; init; } = "Downloading update\u2026";

    public string UpdatingNotice { get; init; } = "Updating {0}\u2026";

    public string UpdatedBanner { get; init; } = "Updated to v{0}";

    public string UpToDate { get; init; } = "You're up to date (v{0})";

    public string Unreachable { get; init; } = "Couldn't reach the update server";

    public string OtherCopiesOpen { get; init; } = "Close the other open copies of {0} to update.";

    /// <summary>Short inline message when What's new fails for a reason other than hiding the link.</summary>
    public string WhatsNewUnavailable { get; init; } = "What's new isn't available.";
}
