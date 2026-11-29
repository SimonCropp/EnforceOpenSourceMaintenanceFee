// yearlyPrices are the one-time amounts the author declared to buy a year (GitHubYearlyPrices).
// The shared instance in PlatformRegistry has none; a fetch for an author who declared some runs on
// an instance of its own (SponsorFetch.Configure).
public sealed class GitHubSponsorsPlatform(HttpClient? client = null, GitHubYearlyPrices? yearlyPrices = null) :
    ISponsorshipPlatform
{
    const string endpoint = "https://api.github.com/graphql";

    // sponsorshipsAsMaintainer (not the simpler `sponsors` connection) so each sponsorship exposes
    // isOneTimePayment / isActive / createdAt. activeOnly:false includes lapsed recurring sponsors
    // and one-time payments past their window; IsValidAt filters them explicitly so the one-time
    // inclusion window is driven by SponsorCheck (one month from the latest payment, or a year for
    // a declared yearly price) rather than GitHub's own "active" definition for one-time payments.
    //
    // tierSelectedAt is what dates that payment, and tier is what it paid. A sponsor who pays again
    // keeps the same sponsorship, so createdAt is their first payment and tierSelectedAt their
    // latest. A one-time payment's tier is a one-time tier priced at the amount paid, whether the
    // sponsor picked one of the maintainer's tiers or typed in a custom amount.
    //
    // includePrivate stays true even though private sponsors are never bundled (IsPublic drops
    // them). Asking for them is what makes the excluded count knowable, so the pack log can tell
    // the author how many sponsors need SponsorshipPrivateUntil instead. includePrivate:false
    // would filter server-side and leave nothing to count.
    const string query =
        """
        query($login: String!, $cursor: String) {
          user(login: $login) {
            sponsorshipsAsMaintainer(first: 100, after: $cursor, activeOnly: false, includePrivate: true) {
              pageInfo { hasNextPage endCursor }
              nodes {
                isActive
                isOneTimePayment
                createdAt
                tierSelectedAt
                tier { monthlyPriceInCents }
                privacyLevel
                sponsorEntity {
                  __typename
                  ... on User { login }
                  ... on Organization { login }
                }
              }
            }
          }
          organization(login: $login) {
            sponsorshipsAsMaintainer(first: 100, after: $cursor, activeOnly: false, includePrivate: true) {
              pageInfo { hasNextPage endCursor }
              nodes {
                isActive
                isOneTimePayment
                createdAt
                tierSelectedAt
                tier { monthlyPriceInCents }
                privacyLevel
                sponsorEntity {
                  __typename
                  ... on User { login }
                  ... on Organization { login }
                }
              }
            }
          }
        }
        """;

    public static readonly TimeSpan OneTimeWindow = TimeSpan.FromDays(30);

    public GitHubYearlyPrices YearlyPrices { get; } = yearlyPrices ?? GitHubYearlyPrices.None;

    // Resolve the shared HttpClient lazily. PlatformRegistry constructs all three platforms just for
    // id→URL/name mapping on the verifier's hot path; building them must not allocate an HttpClient.
    // Only an actual fetch (bundler pack time) touches the network. Tests inject a stub client.
    HttpClient Client => client ?? HttpClientFactory.Get();

    public string Id => "GitHubSponsors";

    public string SponsorPageUrl(string ownerAccount) =>
        $"https://github.com/sponsors/{ownerAccount}";

    public async Task<IReadOnlyList<string>> FetchSponsorAccounts(
        string ownerAccount,
        string? token,
        TaskLoggingHelper log,
        Cancel cancel)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new MissingCredentialException(
                TokenSetupAdvice.MissingTokenMessage(
                    "GitHub Sponsors",
                    "GitHubToken",
                    "SponsorCheck:GitHubToken",
                    "Unauthenticated GitHub API calls hit a low rate limit and cause SC100 failures on shared CI IPs."));
        }

        var logins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var yearlyLogins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? userCursor = null;
        string? orgCursor = null;
        var userDone = false;
        var orgDone = false;
        var resolved = false;
        var privateCount = 0;
        var now = DateTime.UtcNow;

        while (!(userDone && orgDone))
        {
            var json = await Post(
                ownerAccount,
                userDone ? null : userCursor,
                orgDone ? null : orgCursor,
                token,
                cancel).ConfigureAwait(false);
            var page = ParseResponse(json);
            if (page.UserExists || page.OrgExists)
            {
                resolved = true;
            }

            foreach (var entry in page.UserSponsorships.Concat(page.OrgSponsorships))
            {
                if (!IsValidAt(entry, YearlyPrices, now))
                {
                    continue;
                }

                if (entry.IsPrivate)
                {
                    privateCount++;
                    continue;
                }

                logins.Add(entry.Login);
                if (PaysForAYear(entry, YearlyPrices))
                {
                    yearlyLogins.Add(entry.Login);
                }
            }

            if (page.UserHasNextPage)
            {
                userCursor = page.UserEndCursor;
            }
            else
            {
                userDone = true;
            }

            if (page.OrgHasNextPage)
            {
                orgCursor = page.OrgEndCursor;
            }
            else
            {
                orgDone = true;
            }

            if (!page.UserExists)
            {
                userDone = true;
            }

            if (!page.OrgExists)
            {
                orgDone = true;
            }
        }

        if (!resolved)
        {
            throw new MaintenanceFeeException(
                $"GitHub Sponsors: '{ownerAccount}' is neither a user nor an organization (or your token lacks visibility).");
        }

        log.LogMessage(MessageImportance.Normal, $"GitHub Sponsors: fetched {logins.Count} sponsors of '{ownerAccount}'.");
        // The one sign that the declared prices matched anything: a typo in them packs cleanly and
        // only shows as yearly sponsors dropping out a month after they paid.
        if (!YearlyPrices.IsEmpty)
        {
            log.LogMessage(MessageImportance.Normal, $"GitHub Sponsors: {yearlyLogins.Count} of them paid one of the yearly prices ({GitHubYearlyPrices.AuthorMetadataName}='{YearlyPrices}') and count for a year from that payment.");
        }

        if (privateCount > 0)
        {
            log.LogMessage(MessageImportance.High, PrivateSponsorAdvice.ExcludedMessage("GitHub Sponsors", privateCount, "private"));
        }

        return [.. logins];
    }

    // Recurring sponsors count while their sponsorship is active. One-time sponsors count for one
    // month from their latest payment — pairs with the OSS author setting GitHub's "Set minimum
    // amount" to match their min monthly tier, so a single one-time payment of at least the tier
    // value effectively earns one month of sponsor status. A payment of one of the author's
    // declared yearly prices counts for a calendar year from that payment instead.
    public static bool IsValidAt(SponsorshipEntry entry, DateTime now) =>
        IsValidAt(entry, GitHubYearlyPrices.None, now);

    public static bool IsValidAt(SponsorshipEntry entry, GitHubYearlyPrices yearlyPrices, DateTime now)
    {
        if (!entry.IsOneTimePayment)
        {
            return entry.IsActive;
        }

        if (PaysForAYear(entry, yearlyPrices))
        {
            return entry.PaidAt.AddYears(1) >= now;
        }

        return entry.PaidAt + OneTimeWindow >= now;
    }

    // Matched on the amount, not on which tier it went through: a sponsor who types in a declared
    // price rather than picking the tier at that price has paid what the author said buys a year.
    // Only a one-time payment can match. A recurring tier at a declared price is paid monthly and
    // counts while it is active, like any other.
    public static bool PaysForAYear(SponsorshipEntry entry, GitHubYearlyPrices yearlyPrices) =>
        entry is
        {
            IsOneTimePayment: true,
            TierPriceInCents: { } amount
        } &&
        yearlyPrices.Contains(amount);

    async Task<string> Post(string login, string? userCursor, string? orgCursor, string? token, Cancel cancel)
    {
        var variables = new Dictionary<string, object?>
        {
            ["login"] = login,
            ["cursor"] = userCursor ?? orgCursor
        };

        var payload = GraphQlPayload.Write(query, variables);

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        request.Headers.Authorization = new("Bearer", token);

        using var response = await Client.SendAsync(request, cancel).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return body;
        }

        var status = (int) response.StatusCode;
        if (status == 401)
        {
            throw new InvalidCredentialException(CredentialRejectedMessage(token));
        }

        if (IsRateLimited(response, status))
        {
            throw new RateLimitedException(
                $"GitHub Sponsors: the API rate limit is exhausted (HTTP {status}). {RateLimitAdvice.ResetAdvice(response, DateTime.UtcNow)} {sharedBudgetNote}");
        }

        throw new MaintenanceFeeException($"GitHub GraphQL HTTP {status}: {body}");
    }

    const string sharedBudgetNote =
        "The limit is charged against the token making the call, not the repository, so a CI matrix that packs several projects at once draws them all from one budget. Nothing is misconfigured — re-running the build after the reset is the fix.";

    // GitHub signals an exhausted primary limit as 429, or as 403 with x-ratelimit-remaining: 0, and
    // a secondary (abuse) limit as 403 with Retry-After. A 403 without either is a real permission
    // failure and has to stay on the generic path.
    static bool IsRateLimited(HttpResponseMessage response, int status)
    {
        if (status == 429)
        {
            return true;
        }

        if (status != 403)
        {
            return false;
        }

        return RateLimitAdvice.Header(response, "x-ratelimit-remaining") == "0" ||
               RateLimitAdvice.Header(response, "retry-after") != null;
    }

    // GitHub answers an unknown credential with a bare 401 and no machine-readable reason, so the
    // token's own published prefix is the only available signal for separating "correct kind of
    // token, dead value" from "wrong kind of token entirely". Those two have completely different
    // fixes and otherwise render identically.
    public static string CredentialRejectedMessage(string? token)
    {
        var diagnosis = TokenShape.Prefix(token) switch
        {
            "ghp_" => "That is a classic PAT, which is the correct type, so GitHub no longer recognizes this particular value — it has been deleted or regenerated. Issue a replacement at https://github.com/settings/tokens with read:user (plus read:org when sponsored as an organization).",
            "github_pat_" => "That is a fine-grained PAT. Fine-grained tokens expose no Sponsorships permission and cannot read sponsor lists at all — issue a classic PAT at https://github.com/settings/tokens/new with read:user (plus read:org when sponsored as an organization).",
            "ghs_" => "That is a GitHub App installation token, which is what secrets.GITHUB_TOKEN expands to on GitHub Actions. It cannot read sponsorships — store a classic PAT as your own secret and expose that one under the GitHubToken name instead.",
            "gho_" or "ghu_" => "That is an OAuth app token rather than a personal access token. Issue a classic PAT at https://github.com/settings/tokens/new with read:user (plus read:org when sponsored as an organization).",
            _ => "GitHub tokens carry a published prefix (ghp_ for classic, github_pat_ for fine-grained), so this value is most likely truncated, a placeholder, or an unrelated secret."
        };

        return $"GitHub Sponsors: the configured token was rejected (HTTP 401 Bad credentials). Token supplied: {TokenShape.Describe(token)}. {diagnosis} A 401 means GitHub does not recognize the credential itself — a missing scope returns INSUFFICIENT_SCOPES and an organization that blocks classic PATs returns FORBIDDEN, so this is not a scope, SSO, or org-policy failure.";
    }

    public readonly record struct SponsorshipEntry(
        string Login,
        bool IsOneTimePayment,
        bool IsActive,
        DateTime CreatedAt,
        bool IsPrivate,
        DateTime? TierSelectedAt = null,
        int? TierPriceInCents = null)
    {
        // When a one-time sponsor last paid. GitHub records the tier a second or so before the
        // sponsorship it belongs to, so the later of the two is taken rather than tierSelectedAt
        // alone, which would date a first payment a moment early.
        public DateTime PaidAt =>
            TierSelectedAt is { } selected && selected > CreatedAt ? selected : CreatedAt;
    }

    public readonly record struct PageResult(
        bool UserExists,
        bool OrgExists,
        IReadOnlyList<SponsorshipEntry> UserSponsorships,
        IReadOnlyList<SponsorshipEntry> OrgSponsorships,
        bool UserHasNextPage,
        bool OrgHasNextPage,
        string? UserEndCursor,
        string? OrgEndCursor);

    public static PageResult ParseResponse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("errors", out var errors) &&
            errors.GetArrayLength() > 0)
        {
            var fatal = new List<JsonElement>();
            foreach (var error in errors.EnumerateArray())
            {
                if (IsExpectedNotFound(error) ||
                    IsWindowFieldError(error))
                {
                    continue;
                }

                if (IsClassicPatForbidden(error, out var orgName))
                {
                    throw new MaintenanceFeeException(
                        $"GitHub Sponsors: organization '{orgName}' has disabled access via classic personal access tokens. Fine-grained PATs don't expose a Sponsorships permission, so a classic PAT is the only token type that can read private sponsors. Ask an admin of '{orgName}' to re-enable classic-PAT access in the org's personal-access-token settings, then refresh SponsorCheck:GitHubToken (or the GitHubToken MSBuild property / env var).");
                }

                if (IsRateLimited(error))
                {
                    // GraphQL reports an exhausted budget as a 200 carrying a RATE_LIMITED error,
                    // so this never reaches the HTTP status check in Post.
                    throw new RateLimitedException(
                        $"GitHub Sponsors: the API rate limit is exhausted (GraphQL RATE_LIMITED). The GraphQL budget is 5,000 points per hour and refills on a rolling hourly window. {sharedBudgetNote}");
                }

                if (IsInsufficientScopes(error))
                {
                    throw new MaintenanceFeeException(
                        "GitHub Sponsors: the configured token is missing the 'read:user' scope. SponsorCheck reads per-sponsorship metadata (isOneTimePayment, createdAt, isActive) from sponsorshipsAsMaintainer, which GitHub gates on 'read:user' even for organization maintainers. Edit the classic PAT at https://github.com/settings/tokens to add 'read:user' (keep 'read:org' alongside it if sponsored as an organization), then refresh SponsorCheck:GitHubToken (or the GitHubToken MSBuild property / env var).");
                }

                fatal.Add(error);
            }

            if (fatal.Count > 0)
            {
                throw new MaintenanceFeeException($"GitHub GraphQL errors: [{string.Join(',', fatal)}]");
            }
        }

        if (!doc.RootElement.TryGetProperty("data", out var data))
        {
            throw new MaintenanceFeeException("GitHub GraphQL: missing 'data' in response.");
        }

        var (userExists, userEntries, userNext, userCursor) = ParseConnection(data, "user");
        var (orgExists, orgEntries, orgNext, orgCursor) = ParseConnection(data, "organization");
        return new(userExists, orgExists, userEntries, orgEntries, userNext, orgNext, userCursor, orgCursor);
    }

    // tierSelectedAt only moves a one-time payment's window later, and tier only lengthens it to a
    // year. If GitHub refuses either to this viewer (an error whose path runs through it, with null
    // in its place), the pack falls back to one month from createdAt, which is what it did before
    // they were read, rather than failing.
    static bool IsWindowFieldError(JsonElement error)
    {
        if (!error.TryGetProperty("path", out var path) ||
            path.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var segment in path.EnumerateArray())
        {
            if (segment.ValueKind == JsonValueKind.String &&
                segment.GetString() is "tierSelectedAt" or "tier")
            {
                return true;
            }
        }

        return false;
    }

    static bool IsClassicPatForbidden(JsonElement error, out string? orgName)
    {
        orgName = null;
        if (!error.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String ||
            !string.Equals(type.GetString(), "FORBIDDEN", StringComparison.Ordinal))
        {
            return false;
        }

        if (!error.TryGetProperty("message", out var message) ||
            message.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var text = message.GetString();
        if (text == null ||
            text.IndexOf("personal access token (classic)", StringComparison.Ordinal) < 0)
        {
            return false;
        }

        // Message format: "`<orgName>` forbids access via a personal access token (classic)..."
        var first = text.IndexOf('`');
        if (first >= 0)
        {
            var second = text.IndexOf('`', first + 1);
            if (second > first)
            {
                orgName = text.Substring(first + 1, second - first - 1);
            }
        }

        return true;
    }

    static bool IsRateLimited(JsonElement error)
    {
        if (!error.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        return string.Equals(type.GetString(), "RATE_LIMITED", StringComparison.Ordinal);
    }

    static bool IsInsufficientScopes(JsonElement error)
    {
        if (!error.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        return string.Equals(type.GetString(), "INSUFFICIENT_SCOPES", StringComparison.Ordinal);
    }

    static bool IsExpectedNotFound(JsonElement error)
    {
        if (!error.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String ||
            !string.Equals(type.GetString(), "NOT_FOUND", StringComparison.Ordinal))
        {
            return false;
        }

        if (!error.TryGetProperty("path", out var path) ||
            path.ValueKind != JsonValueKind.Array ||
            path.GetArrayLength() == 0)
        {
            return false;
        }

        var first = path[0];
        if (first.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var name = first.GetString();
        return name is "user" or "organization";
    }

    static (bool exists, IReadOnlyList<SponsorshipEntry> entries, bool hasNext, string? cursor) ParseConnection(JsonElement data, string key)
    {
        if (!data.TryGetProperty(key, out var node) ||
            node.ValueKind == JsonValueKind.Null)
        {
            return (false, [], false, null);
        }

        var entries = new List<SponsorshipEntry>();
        var hasNext = false;
        string? cursor = null;
        if (node.TryGetProperty("sponsorshipsAsMaintainer", out var sponsorships))
        {
            if (sponsorships.TryGetProperty("nodes", out var nodes) &&
                nodes.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in nodes.EnumerateArray())
                {
                    if (TryParseEntry(entry, out var parsed))
                    {
                        entries.Add(parsed);
                    }
                }
            }

            if (sponsorships.TryGetProperty("pageInfo", out var pageInfo))
            {
                if (pageInfo.TryGetProperty("hasNextPage", out var next) &&
                    next.ValueKind == JsonValueKind.True)
                {
                    hasNext = true;
                }

                if (pageInfo.TryGetProperty("endCursor", out var endCursor) &&
                    endCursor.ValueKind == JsonValueKind.String)
                {
                    cursor = endCursor.GetString();
                }
            }
        }

        return (true, entries, hasNext, cursor);
    }

    static bool TryParseEntry(JsonElement node, out SponsorshipEntry entry)
    {
        entry = default;
        if (!node.TryGetProperty("sponsorEntity", out var sponsorEntity) ||
            sponsorEntity.ValueKind != JsonValueKind.Object ||
            !sponsorEntity.TryGetProperty("login", out var login) ||
            login.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var loginValue = login.GetString();
        if (string.IsNullOrWhiteSpace(loginValue))
        {
            return false;
        }

        if (ParseTimestamp(node, "createdAt") is not { } when)
        {
            return false;
        }

        var isActive = node.TryGetProperty("isActive", out var active) &&
                       active.ValueKind == JsonValueKind.True;
        var isOneTime = node.TryGetProperty("isOneTimePayment", out var oneTime) &&
                        oneTime.ValueKind == JsonValueKind.True;
        // SponsorshipPrivacyLevel is PUBLIC or PRIVATE. Only an explicit PRIVATE marks the entry
        // private: an absent or unrecognized value has to read as public, since treating "unknown"
        // as private would silently drop every sponsor if GitHub ever renamed the field.
        var isPrivate = node.TryGetProperty("privacyLevel", out var privacy) &&
                        privacy.ValueKind == JsonValueKind.String &&
                        string.Equals(privacy.GetString(), "PRIVATE", StringComparison.OrdinalIgnoreCase);

        // Both only move or lengthen a one-time payment's window, so a value that is missing or
        // unreadable leaves the entry worth one month from createdAt, as it was before they were read.
        var tierSelectedAt = ParseTimestamp(node, "tierSelectedAt");
        var tierPrice = node.TryGetProperty("tier", out var tier) ? PriceInCents(tier) : null;

        entry = new(loginValue!, isOneTime, isActive, when, isPrivate, tierSelectedAt, tierPrice);
        return true;
    }

    static int? PriceInCents(JsonElement tier)
    {
        if (tier.ValueKind == JsonValueKind.Object &&
            tier.TryGetProperty("monthlyPriceInCents", out var price) &&
            price.ValueKind == JsonValueKind.Number &&
            price.TryGetInt32(out var cents))
        {
            return cents;
        }

        return null;
    }

    static DateTime? ParseTimestamp(JsonElement node, string name)
    {
        if (node.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.String &&
            DateTime.TryParse(
                value.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var when))
        {
            return when;
        }

        return null;
    }
}
