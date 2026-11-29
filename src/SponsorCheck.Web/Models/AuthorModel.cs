namespace SponsorCheck.Web.Models;

/// <summary>
/// All author choices the wizard collects. Bound directly to the step components and consumed
/// (read-only) by <see cref="Services.AuthorConfigGenerator"/> to produce the outputs.
/// </summary>
public sealed class AuthorModel
{
    // Step: package
    public string PackageId { get; set; } = "";
    public string PackageVersion { get; set; } = "1.0.0";
    public string SponsorCheckVersion { get; set; } = WizardDefaults.SponsorCheckVersion;
    public RepoShape RepoShape { get; set; } = RepoShape.SingleProject;

    // Step: platforms (at least one enabled with an account is required)
    public Dictionary<PlatformKind, PlatformSelection> Platforms { get; } =
        Platform.All.ToDictionary(_ => _.Kind, _ => new PlatformSelection());

    // Step: mode & scope
    public bool OwnerMode { get; set; }
    public string OwnerId { get; set; } = "";
    public bool CheckTransitive { get; set; }

    // Step: options (all optional)
    public Dictionary<OverrideKind, OverrideSelection> Overrides { get; } =
        OverrideInfo.All.ToDictionary(_ => _.Kind, _ => new OverrideSelection());
    public List<ExemptionEntry> Exemptions { get; } = [];
    public string LandingUrl { get; set; } = "";

    /// <summary>Blank leaves the shipped default in place. Only a positive whole number is emitted;
    /// anything else would fail the pack with SC109, so the wizard simply doesn't write it.</summary>
    public string PrivateSponsorMaxTermMonths { get; set; } = "";

    public int? ParsedPrivateSponsorMaxTermMonths =>
        int.TryParse(PrivateSponsorMaxTermMonths.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var months) && months >= 1
            ? months
            : null;

    /// <summary>The one-time GitHub Sponsors amounts that buy a year, in whole dollars separated by
    /// ';'. Blank means every one-time payment counts for one month. Only a list the bundler accepts is
    /// emitted; anything else would fail the pack with SC110.</summary>
    public string GitHubYearlyPrices { get; set; } = "";

    public const string GitHubYearlyPricesMetadata = "GitHubSponsorsYearlyPrices";

    public bool OffersGitHubYearlyPrices => EnabledPlatforms.Any(_ => _.Platform.Kind == PlatformKind.GitHub);

    /// <summary>Mirrors the bundler's rule (NumberStyles.None per price, at least $1, ';'-separated,
    /// empty entries skipped): the prices ascending and de-duplicated, or null when the list is blank
    /// or would fail with SC110.</summary>
    public IReadOnlyList<int>? ParsedGitHubYearlyPrices
    {
        get
        {
            var prices = new SortedSet<int>();
            foreach (var part in GitHubYearlyPrices.Split(';'))
            {
                var price = part.Trim();
                if (price.Length == 0)
                {
                    continue;
                }

                if (!int.TryParse(price, NumberStyles.None, CultureInfo.InvariantCulture, out var dollars) || dollars < 1)
                {
                    return null;
                }

                prices.Add(dollars);
            }

            return prices.Count == 0 ? null : [.. prices];
        }
    }

    public bool IsGitHubYearlyPricesInvalid =>
        GitHubYearlyPrices.Replace(";", "").Trim().Length > 0 && ParsedGitHubYearlyPrices is null;

    public PlatformSelection Selection(PlatformKind kind) => Platforms[kind];

    public OverrideSelection Selection(OverrideKind kind) => Overrides[kind];

    /// <summary>Enabled platforms that also have a non-blank account, paired with their account value.</summary>
    public IEnumerable<(Platform Platform, string Account)> EnabledPlatforms =>
        Platform.All
            .Where(_ => Platforms[_.Kind] is { Enabled: true } selection && !string.IsNullOrWhiteSpace(selection.Account))
            .Select(_ => (_, Platforms[_.Kind].Account.Trim()));

    public bool HasPlatform => EnabledPlatforms.Any();

    public bool HasLandingUrl => !string.IsNullOrWhiteSpace(LandingUrl);

    /// <summary>Mirrors the SC105 rule: the owner id is baked into consumer-side property names, so it
    /// must start with a letter and contain only letters, digits, and underscores.</summary>
    public bool IsOwnerIdValid
    {
        get
        {
            var trimmed = OwnerId.Trim();
            if (trimmed.Length == 0 || !char.IsAsciiLetter(trimmed[0]))
            {
                return false;
            }

            return trimmed.All(_ => char.IsAsciiLetterOrDigit(_) || _ == '_');
        }
    }

    public IReadOnlyList<ExemptionEntry> CompletedExemptions =>
        [.. Exemptions.Where(_ => _.IsComplete)];

    public bool HasExemptions => CompletedExemptions.Count > 0;

    /// <summary>Mirrors the SC106 pack-time validation: no empty names, no empty criteria text, a
    /// positive whole number of months when a cap is set, and no case-insensitive duplicate names.
    /// Fully blank rows are ignored (treated as not-yet-filled).</summary>
    public IReadOnlyList<string> ExemptionErrors
    {
        get
        {
            var errors = new List<string>();
            foreach (var entry in Exemptions.Where(_ => !_.IsBlank))
            {
                if (entry.Name.Trim().Length == 0)
                {
                    errors.Add("An exemption needs a name (SC106).");
                }
                else if (entry.Message.Trim().Length == 0)
                {
                    errors.Add($"Exemption '{entry.Name.Trim()}' needs criteria text (SC106).");
                }
                else if (!entry.IsMaxTermMonthsValid)
                {
                    errors.Add($"Exemption '{entry.Name.Trim()}': max term '{entry.MaxTermMonths.Trim()}' must be a positive whole number of months (SC106).");
                }
            }

            var duplicates = Exemptions
                .Where(_ => _.Name.Trim().Length > 0)
                .GroupBy(_ => _.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .Where(_ => _.Count() > 1)
                .Select(_ => _.Key);
            foreach (var duplicate in duplicates)
            {
                errors.Add($"Duplicate exemption name '{duplicate}' — names are case-insensitive (SC106).");
            }

            return errors;
        }
    }

    /// <summary>The wizard can produce output once a package id and at least one platform account are set
    /// (and a valid owner id is present when owner mode is on, and exemption rows are valid).</summary>
    public bool IsComplete =>
        !string.IsNullOrWhiteSpace(PackageId) &&
        HasPlatform &&
        (!OwnerMode || IsOwnerIdValid) &&
        ExemptionErrors.Count == 0;
}
