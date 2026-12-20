namespace LibraryReference.Api.Security;

/// <summary>
/// Settings for the anonymous initial-librarian setup endpoint, bound from the "Setup" configuration section.
/// Outside Development a bootstrap secret is mandatory (validated at startup) so that only the operator who
/// deployed the system can claim the first librarian account.
/// </summary>
public sealed class SetupOptions
{
    public const string SectionName = "Setup";

    /// <summary>Request header that carries the bootstrap secret.</summary>
    public const string SecretHeaderName = "X-Setup-Secret";

    public string? BootstrapSecret { get; init; }
}
