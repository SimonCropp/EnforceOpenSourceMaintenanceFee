public sealed class BundleSponsorListTask :
    Microsoft.Build.Utilities.Task
{
    public string GitHubSponsorsAccountFromRef { get; set; } = "";
    public string GitHubSponsorsAccountFromVer { get; set; } = "";
    public string OpenCollectiveAccountFromRef { get; set; } = "";
    public string OpenCollectiveAccountFromVer { get; set; } = "";
    public string PolarAccountFromRef { get; set; } = "";
    public string PolarAccountFromVer { get; set; } = "";

    // Owner mode opt-in. When set, the generated verifier targets read global MSBuild properties
    // instead of per-package item metadata, so one config covers every package from this owner.
    public string SponsorOwnerFromRef { get; set; } = "";
    public string SponsorOwnerFromVer { get; set; } = "";

    public string GitHubToken { get; set; } = "";
    public string OpenCollectiveToken { get; set; } = "";
    public string PolarToken { get; set; } = "";
    public string UserSecretsId { get; set; } = "";
    public string OverrideListPath { get; set; } = "";

    // What FetchSponsorListTask fetched once for the whole build, one item per platform. Empty for
    // a direct caller and whenever SponsorCheck.targets skipped the shared fetch; this task then
    // fetches for itself.
    public ITaskItem[] SharedFetch { get; set; } = [];

    public string SponsorLandingUrlFromRef { get; set; } = "";
    public string SponsorLandingUrlFromVer { get; set; } = "";

    // How far ahead a consumer may set SponsorshipPrivateUntil when attesting to a private or
    // incognito sponsorship. Baked into the generated verifier targets rather than a sidecar file:
    // it is one integer, and the templates already carry element-content placeholders.
    public string PrivateSponsorMaxTermMonthsFromRef { get; set; } = "";
    public string PrivateSponsorMaxTermMonthsFromVer { get; set; } = "";

    // The one-time GitHub Sponsors amounts that buy a year of sponsorship (GitHubYearlyPrices).
    public string GitHubSponsorsYearlyPricesFromRef { get; set; } = "";
    public string GitHubSponsorsYearlyPricesFromVer { get; set; } = "";

    public string NoLicenseSpecifiedSeverityOverrideFromRef { get; set; } = "";
    public string NoLicenseSpecifiedSeverityOverrideFromVer { get; set; } = "";
    public string LicenseIgnoredSeverityOverrideFromRef { get; set; } = "";
    public string LicenseIgnoredSeverityOverrideFromVer { get; set; } = "";
    public string InvalidAccountSeverityOverrideFromRef { get; set; } = "";
    public string InvalidAccountSeverityOverrideFromVer { get; set; } = "";
    public string LicenseExpiredSeverityOverrideFromRef { get; set; } = "";
    public string LicenseExpiredSeverityOverrideFromVer { get; set; } = "";

    public string NoLicenseSpecifiedMessageOverrideFromRef { get; set; } = "";
    public string NoLicenseSpecifiedMessageOverrideFromVer { get; set; } = "";
    public string LicenseIgnoredMessageOverrideFromRef { get; set; } = "";
    public string LicenseIgnoredMessageOverrideFromVer { get; set; } = "";
    public string InvalidAccountMessageOverrideFromRef { get; set; } = "";
    public string InvalidAccountMessageOverrideFromVer { get; set; } = "";
    public string LicenseExpiredMessageOverrideFromRef { get; set; } = "";
    public string LicenseExpiredMessageOverrideFromVer { get; set; } = "";

    [Required]
    public string VerifierTargetsTemplatePath { get; set; } = "";

    public string VerifierOwnerTargetsTemplatePath { get; set; } = "";

    // When the author package also ships its own build/<PackageId>.targets, SponsorCheck claims the
    // <PackageId>.targets auto-import slot for the verifier and relocates the author's file to this
    // sidecar name (set by SponsorCheck.targets). Non-empty means "emit an <Import> of that sidecar
    // into the generated verifier so the author's own build logic still runs in consumers". Empty
    // (the common case, no author-owned targets) emits no import.
    public string InnerTargetsImportFileName { get; set; } = "";

    [Required]
    public string ThePackageId { get; set; } = "";

    [Required]
    public string OutputHashListPath { get; set; } = "";

    [Required]
    public string OutputVerifierTargetsPath { get; set; } = "";

    [Required]
    public string OutputPackDatePath { get; set; } = "";

    [Required]
    public string OutputAuthorAccountsPath { get; set; } = "";

    [Required]
    public string OutputSeverityOverridesPath { get; set; } = "";

    [Required]
    public string OutputMessageOverridesPath { get; set; } = "";

    [Required]
    public string OutputLandingUrlPath { get; set; } = "";

    [Required]
    public string OutputExemptionsPath { get; set; } = "";

    // Publisher-defined exempt scenarios. Each item's ItemSpec is the exemption name (e.g.
    // "Consulting") and the required Message metadata is the criteria text that becomes the
    // body of the consumer-side audit message (SC029/SC030/SC031) when claimed. Optional MaxTermMonths
    // metadata makes the claim time-bounded — see ExemptionDefinition.
    public ITaskItem[] SponsorExemptions { get; set; } = [];

    public string OverridePackDate { get; set; } = "";

    public override bool Execute()
    {
        try
        {
            EnsureDirectory(OutputHashListPath);
            EnsureDirectory(OutputVerifierTargetsPath);
            EnsureDirectory(OutputSeverityOverridesPath);
            EnsureDirectory(OutputMessageOverridesPath);
            EnsureDirectory(OutputLandingUrlPath);
            EnsureDirectory(OutputExemptionsPath);

            // Author-supplied SponsorLandingUrl replaces the per-platform sponsor URLs in
            // consumer-side diagnostic messages. Always write the sidecar (empty when unset)
            // so the verifier can rely on the file existing.
            var landingUrl = PackageMetadataMerger.Merge("SponsorLandingUrl", SponsorLandingUrlFromRef, SponsorLandingUrlFromVer) ?? "";
            File.WriteAllText(OutputLandingUrlPath, landingUrl);

            if (!TryResolvePrivateSponsorMaxTermMonths(out var privateSponsorMaxTermMonths))
            {
                return false;
            }

            if (!TryResolveGitHubYearlyPrices(out var yearlyPrices))
            {
                return false;
            }

            if (!TryResolveSeverityOverrides(out var severityOverrides))
            {
                return false;
            }

            SeverityOverrideFile.Write(OutputSeverityOverridesPath, severityOverrides);

            if (!TryResolveMessageOverrides(out var messageOverrides))
            {
                return false;
            }

            MessageOverrideFile.Write(OutputMessageOverridesPath, messageOverrides);

            if (!TryResolveExemptions(out var exemptions))
            {
                return false;
            }

            SponsorshipExemptionsFile.Write(OutputExemptionsPath, exemptions);

            var enabled = ResolveEnabledPlatforms();
            if (enabled.Count == 0)
            {
                SponsorCheckLog.Error(
                    Log,
                    "SC101",
                    "SponsorCheck: at least one platform account metadata must be set on the PackageReference or PackageVersion (e.g. GitHubSponsorsAccount=\"acmecorp\").");
                return false;
            }

            IReadOnlyList<SponsorEntry>? entries;
            if (string.IsNullOrWhiteSpace(OverrideListPath))
            {
                entries = FetchFromPlatformsAsync(enabled, yearlyPrices).GetAwaiter().GetResult();
            }
            else
            {
                entries = FetchFromOverride();
            }

            var hashes = SponsorHasher.HashAll(entries)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(_ => _, StringComparer.Ordinal)
                .ToList();

            File.WriteAllLines(OutputHashListPath, hashes);
            EnsureDirectory(OutputAuthorAccountsPath);
            AuthorAccountsFile.Write(OutputAuthorAccountsPath, enabled);
            EnsureDirectory(OutputPackDatePath);
            string packDate;
            if (string.IsNullOrWhiteSpace(OverridePackDate))
            {
                packDate = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            else
            {
                packDate = OverridePackDate.Trim();
            }

            File.WriteAllText(OutputPackDatePath, packDate);
            var ownerId = PackageMetadataMerger.Merge("SponsorOwner", SponsorOwnerFromRef, SponsorOwnerFromVer);
            var isOwnerMode = !string.IsNullOrWhiteSpace(ownerId);
            if (isOwnerMode && !IsValidOwnerId(ownerId!))
            {
                SponsorCheckLog.Error(
                    Log,
                    "SC105",
                    $"SponsorCheck: SponsorOwner='{ownerId}' is not a valid MSBuild property prefix. SponsorOwner is baked into the consumer-side property names (e.g. <{ownerId}_GitHubSponsorAccount>) so it must start with a letter and contain only letters, digits, and underscores.");
                return false;
            }

            var templatePath = isOwnerMode ? VerifierOwnerTargetsTemplatePath : VerifierTargetsTemplatePath;
            var template = File.ReadAllText(templatePath);
            // Substitute package id into target/item names. Package IDs are restricted to
            // alphanumeric + . _ - so MSBuild-safe; we replace . - with _ to keep MSBuild
            // identifier rules happy (no dots/dashes in target/item names).
            var sanitizedId = Sanitize(ThePackageId);
            // __SC_TASK_NAME__ binds the verifier to the version-scoped task type compiled into the
            // SponsorCheck copy packed alongside it, so a package bundling a different SponsorCheck
            // version can't win the task-registry slot and be handed this verifier's parameters.
            var rendered = template
                .Replace("__SC_PACKAGE_ID__", sanitizedId)
                .Replace(">__SC_PACKAGE_ID_RAW__<", $">{ThePackageId}<")
                .Replace(">__SC_PRIVATE_MAX_MONTHS_RAW__<", $">{privateSponsorMaxTermMonths}<")
                .Replace("__SC_TASK_NAME__", VersionedTaskName.Verify);
            if (isOwnerMode)
            {
                // __SC_OWNER_ID__ keys the per-owner run-once guard property (must be an MSBuild-safe
                // identifier — hash-suffixed so two owners with the same sanitization don't collide);
                // __SC_OWNER_ID_RAW__ is the literal owner id used in diagnostics. __SC_OWNER_PREFIX__
                // is the owner-scoped property prefix the consumer types (no hash — already validated
                // above to be a clean MSBuild identifier).
                rendered = rendered
                    .Replace("__SC_OWNER_ID__", Sanitize(ownerId!))
                    .Replace(">__SC_OWNER_ID_RAW__<", $">{ownerId}<")
                    .Replace("__SC_OWNER_PREFIX__", $"{ownerId}_");
            }

            rendered = rendered.Replace("__SC_INNER_IMPORT__", RenderInnerImport());

            File.WriteAllText(OutputVerifierTargetsPath, rendered);

            Log.LogMessage(
                MessageImportance.High,
                $"SponsorCheck: bundled {hashes.Count} sponsor entries across {entries.Select(_ => _.Platform).Distinct(StringComparer.OrdinalIgnoreCase).Count()} platform(s) into '{ThePackageId}'.");
            return true;
        }
        catch (MissingCredentialException exception)
        {
            SponsorCheckLog.Error(Log, "SC102", exception.Message);
            return false;
        }
        catch (InvalidCredentialException exception)
        {
            SponsorCheckLog.Error(Log, "SC107", exception.Message);
            return false;
        }
        catch (RateLimitedException exception)
        {
            SponsorCheckLog.Error(Log, "SC108", exception.Message);
            return false;
        }
        catch (MaintenanceFeeException exception)
        {
            SponsorCheckLog.Error(Log, "SC100", exception.Message);
            return false;
        }
        catch (Exception exception)
        {
            Log.LogErrorFromException(exception, showStackTrace: false);
            return false;
        }
    }

    bool TryResolveSeverityOverrides(out Dictionary<string, Severity> overrides)
    {
        overrides = new(StringComparer.Ordinal);
        foreach (var entry in OverrideableCodes.All)
        {
            var (fromRef, fromVer) = SeverityValuesFor(entry.Stem);
            var raw = PackageMetadataMerger.Merge(entry.SeverityMetadataName, fromRef, fromVer);
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            if (!SeverityOverrideFile.TryParseSeverity(raw!, out var severity))
            {
                SponsorCheckLog.Error(
                    Log,
                    "SC104",
                    $"{entry.SeverityMetadataName}='{raw}' is not a recognized severity. Allowed: error, warning, message.");
                return false;
            }

            overrides[entry.Code] = severity;
            overrides[entry.CpmCode] = severity;
            overrides[entry.OwnerCode] = severity;
        }

        return true;
    }

    bool TryResolveMessageOverrides(out Dictionary<string, string> overrides)
    {
        overrides = new(StringComparer.Ordinal);
        foreach (var entry in OverrideableCodes.All)
        {
            var (fromRef, fromVer) = MessageValuesFor(entry.Stem);
            var raw = PackageMetadataMerger.Merge(entry.MessageMetadataName, fromRef, fromVer);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                overrides[entry.Code] = raw!;
                overrides[entry.CpmCode] = raw!;
                overrides[entry.OwnerCode] = raw!;
            }
        }

        return true;
    }

    // Same NumberStyles.None rule as MaxTermMonths on an exemption, so "+6", "6.0" and hex are all
    // rejected rather than quietly reinterpreted. Unset means the documented default — this is the
    // knob's off position, not an error.
    bool TryResolvePrivateSponsorMaxTermMonths(out int result)
    {
        result = PrivateSponsorTerm.DefaultMaxTermMonths;
        var raw = (PackageMetadataMerger.Merge(
            PrivateSponsorTerm.AuthorMetadataName,
            PrivateSponsorMaxTermMonthsFromRef,
            PrivateSponsorMaxTermMonthsFromVer) ?? "").Trim();
        if (raw.Length == 0)
        {
            return true;
        }

        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var months) ||
            months < 1)
        {
            SponsorCheckLog.Error(
                Log,
                "SC109",
                $"SponsorCheck: {PrivateSponsorTerm.AuthorMetadataName}='{raw}' is not a positive whole number of months.");
            return false;
        }

        result = months;
        return true;
    }

    // Failing the pack is deliberate: a list that is silently ignored would pack cleanly and then
    // drop every yearly sponsor a month after they paid.
    bool TryResolveGitHubYearlyPrices(out GitHubYearlyPrices result)
    {
        var raw = PackageMetadataMerger.Merge(
            GitHubYearlyPrices.AuthorMetadataName,
            GitHubSponsorsYearlyPricesFromRef,
            GitHubSponsorsYearlyPricesFromVer);
        if (GitHubYearlyPrices.TryParse(raw, out result, out var invalid))
        {
            return true;
        }

        SponsorCheckLog.Error(
            Log,
            "SC110",
            $"SponsorCheck: {GitHubYearlyPrices.AuthorMetadataName}='{raw}' contains '{invalid}', which is not a positive whole number of dollars. List each yearly price in whole dollars, separated by ';' (e.g. 60;240;1200).");
        return false;
    }

    // Validate @(SponsorExemption) items: non-empty Name (ItemSpec), non-empty Message, a positive
    // integer MaxTermMonths when supplied, and no duplicate names. Names are compared
    // case-insensitively because the verifier's lookup is case-insensitive too. The result
    // preserves the author's original casing — the publisher chose how their exemption name
    // should appear in any documentation that references it.
    bool TryResolveExemptions(out Dictionary<string, ExemptionDefinition> result)
    {
        result = new(StringComparer.OrdinalIgnoreCase);
        foreach (var item in SponsorExemptions)
        {
            var name = item.ItemSpec?.Trim() ?? "";
            if (name.Length == 0)
            {
                SponsorCheckLog.Error(Log, "SC106", "SponsorExemption: an item has an empty Name (Include attribute).");
                return false;
            }

            var message = (item.GetMetadata("Message") ?? "").Trim();
            if (message.Length == 0)
            {
                SponsorCheckLog.Error(Log, "SC106", $"SponsorExemption '{name}': Message metadata is empty.");
                return false;
            }

            if (result.ContainsKey(name))
            {
                SponsorCheckLog.Error(Log, "SC106", $"SponsorExemption '{name}': duplicate definition.");
                return false;
            }

            // NumberStyles.None so "+6", " 6 " (already trimmed), "6.0" and hex are all rejected —
            // the value is baked into every consumer's build, so a typo should fail the author's
            // pack rather than silently round to something else.
            int? maxTermMonths = null;
            var rawMaxTermMonths = (item.GetMetadata("MaxTermMonths") ?? "").Trim();
            if (rawMaxTermMonths.Length > 0)
            {
                if (!int.TryParse(rawMaxTermMonths, NumberStyles.None, CultureInfo.InvariantCulture, out var months) ||
                    months < 1)
                {
                    SponsorCheckLog.Error(
                        Log,
                        "SC106",
                        $"SponsorExemption '{name}': MaxTermMonths='{rawMaxTermMonths}' is not a positive whole number of months.");
                    return false;
                }

                maxTermMonths = months;
            }

            result[name] = new(message, maxTermMonths);
        }

        return true;
    }

    (string FromRef, string FromVer) SeverityValuesFor(string stem) => stem switch
    {
        "NoLicenseSpecified" => (NoLicenseSpecifiedSeverityOverrideFromRef, NoLicenseSpecifiedSeverityOverrideFromVer),
        "LicenseIgnored" => (LicenseIgnoredSeverityOverrideFromRef, LicenseIgnoredSeverityOverrideFromVer),
        "InvalidAccount" => (InvalidAccountSeverityOverrideFromRef, InvalidAccountSeverityOverrideFromVer),
        "LicenseExpired" => (LicenseExpiredSeverityOverrideFromRef, LicenseExpiredSeverityOverrideFromVer),
        _ => throw new InvalidOperationException($"Unknown override stem: {stem}")
    };

    (string FromRef, string FromVer) MessageValuesFor(string stem) => stem switch
    {
        "NoLicenseSpecified" => (NoLicenseSpecifiedMessageOverrideFromRef, NoLicenseSpecifiedMessageOverrideFromVer),
        "LicenseIgnored" => (LicenseIgnoredMessageOverrideFromRef, LicenseIgnoredMessageOverrideFromVer),
        "InvalidAccount" => (InvalidAccountMessageOverrideFromRef, InvalidAccountMessageOverrideFromVer),
        "LicenseExpired" => (LicenseExpiredMessageOverrideFromRef, LicenseExpiredMessageOverrideFromVer),
        _ => throw new InvalidOperationException($"Unknown override stem: {stem}")
    };

    Dictionary<string, string> ResolveEnabledPlatforms()
    {
        var enabled = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Maybe("GitHubSponsors", GitHubSponsorsAccountFromRef, GitHubSponsorsAccountFromVer);
        Maybe("OpenCollective", OpenCollectiveAccountFromRef, OpenCollectiveAccountFromVer);
        Maybe("Polar", PolarAccountFromRef, PolarAccountFromVer);
        return enabled;

        void Maybe(string id, string fromRef, string fromVer)
        {
            var merged = PackageMetadataMerger.Merge($"{id}Account", fromRef, fromVer);
            if (!string.IsNullOrWhiteSpace(merged))
            {
                enabled[id] = merged!;
            }
        }
    }

    IReadOnlyList<SponsorEntry> FetchFromOverride()
    {
        Log.LogMessage(MessageImportance.High, $"SponsorCheck: using sponsor override list '{OverrideListPath}'.");
        // Canonicalize each entry's platform id through the registry (and reject unknown platforms).
        // SponsorHasher does not case-fold the platform id, and the verifier always hashes with the
        // canonical literal ("GitHubSponsors" etc.), so an override entry like "githubsponsors" would
        // otherwise bundle a hash no consumer could ever match — packing cleanly, then failing every
        // consumer with SC007. The API path never hits this because it already resolves canonical ids
        // via PlatformRegistry; Get throws MaintenanceFeeException (SC100) for an unknown platform.
        var entries = SponsorOverrideFile.Read(OverrideListPath);
        var normalized = new List<SponsorEntry>(entries.Count);
        foreach (var entry in entries)
        {
            var platform = PlatformRegistry.Get(entry.Platform);
            normalized.Add(entry with {Platform = platform.Id});
        }

        return normalized;
    }

    async Task<IReadOnlyList<SponsorEntry>> FetchFromPlatformsAsync(Dictionary<string, string> enabled, GitHubYearlyPrices yearlyPrices)
    {
        var shared = SharedFetchResult.FromItems(SharedFetch);
        var results = new List<SponsorEntry>();
        foreach (var pair in enabled)
        {
            var platform = SponsorFetch.Configure(PlatformRegistry.Get(pair.Key), yearlyPrices);
            var tokens = TokensFor(pair.Key);
            var accounts = FromSharedFetch(shared, platform, pair.Value, tokens);
            accounts ??= await SponsorFetch.WithCandidateTokens(platform, pair.Value, tokens, Log)
                .ConfigureAwait(false);
            foreach (var account in accounts)
            {
                if (!string.IsNullOrWhiteSpace(account))
                {
                    results.Add(new(platform.Id, account));
                }
            }
        }

        return results;
    }

    // The fetch SponsorCheck.targets ran once for the build, if it is this project's own: the same
    // platform and account, asked with the credentials this project would have used and, for GitHub
    // Sponsors, with the same yearly prices. Null sends
    // the project to its own fetch, which is what it does when nothing was shared at all, so a
    // result that does not match costs a call and never changes what is bundled.
    //
    // A shared failure is thrown as the exception it was, so it reaches the same catch block and
    // the same SC code as a failure of this project's own fetch.
    IReadOnlyList<string>? FromSharedFetch(
        IReadOnlyList<SharedFetchResult> shared,
        ISponsorshipPlatform platform,
        string ownerAccount,
        IReadOnlyList<TokenCandidate> tokens)
    {
        var credentials = SharedFetchResult.Fingerprint(tokens);
        var yearlyPrices = SharedFetchResult.YearlyPricesOf(platform);
        var result = shared.FirstOrDefault(_ => _.IsFor(platform.Id, ownerAccount, credentials, yearlyPrices));
        if (result == null)
        {
            // Said out loud because nothing else shows it: the pack succeeds either way, and the
            // only symptom is a fetch per project where one was expected.
            var forAccount = shared.Where(_ => _.IsForAccount(platform.Id, ownerAccount)).ToList();
            if (forAccount.Any(_ => _.Credentials != credentials))
            {
                Log.LogMessage(MessageImportance.Low, $"SponsorCheck: the {platform.Id} sponsor list of '{ownerAccount}' fetched once for this build was fetched with other credentials than this project's, so the project fetches its own.");
            }
            else if (forAccount.Count > 0)
            {
                Log.LogMessage(MessageImportance.Low, $"SponsorCheck: the {platform.Id} sponsor list of '{ownerAccount}' fetched once for this build was fetched with other {GitHubYearlyPrices.AuthorMetadataName} than this project's, so the project fetches its own.");
            }

            return null;
        }

        if (result.Failure != null)
        {
            Log.LogMessage(MessageImportance.Low, $"SponsorCheck: reporting the failure of the {platform.Id} fetch for '{ownerAccount}' made once for this build.");
            throw result.Failure.ToException();
        }

        Log.LogMessage(MessageImportance.Low, $"SponsorCheck: using the {platform.Id} sponsor list of '{ownerAccount}' fetched once for this build.");
        return result.Accounts;
    }

    IReadOnlyDictionary<string, string> UserSecrets => field ??= LoadUserSecrets();

    IReadOnlyDictionary<string, string> LoadUserSecrets()
    {
        if (string.IsNullOrWhiteSpace(UserSecretsId))
        {
            return new Dictionary<string, string>();
        }

        try
        {
            var secrets = UserSecretsReader.Read(UserSecretsId);
            if (secrets.Count > 0)
            {
                Log.LogMessage(MessageImportance.Low, $"SponsorCheck: loaded {secrets.Count} user-secrets from id '{UserSecretsId}'.");
            }

            return secrets;
        }
        catch (Exception exception)
        {
            SponsorCheckLog.Warning(
                Log,
                "SC103",
                $"SponsorCheck: could not read user-secrets at '{UserSecretsReader.ResolvePath(UserSecretsId)}': {exception.Message}");
            return new Dictionary<string, string>();
        }
    }

    IReadOnlyList<TokenCandidate> TokensFor(string platformId)
    {
        var explicitToken = platformId switch
        {
            "GitHubSponsors" => GitHubToken,
            "OpenCollective" => OpenCollectiveToken,
            "Polar" => PolarToken,
            _ => null
        };
        return ResolveTokens(platformId, explicitToken, UserSecrets);
    }

    // Token resolution candidates: explicit MSBuild property (or env-var-promoted property) first,
    // then user-secret. The caller tries them in order — a stale env-var token (e.g. set up before
    // a new required scope landed) shouldn't shadow a working user-secret token. GitHub uses the
    // standard "GitHubToken" name (matching the GITHUB_TOKEN env var convention); other platforms
    // use "SponsorCheck:{PlatformId}Token". Static + injected secrets dict so this is unit-testable
    // without writing to the real user-secrets directory.
    public static IReadOnlyList<TokenCandidate> ResolveTokens(string platformId, string? explicitToken, IReadOnlyDictionary<string, string> userSecrets)
    {
        // Both names spelled out per branch rather than composing the key from propertyName. The
        // literal "SponsorCheck:GitHubToken" is what RepoContractTests.UserSecretKeysFollowConvention
        // greps for to anchor the wizard's advertised key to the code that actually reads it — build
        // the key by interpolation and that guard silently stops guarding anything.
        var (propertyName, secretKey) = platformId == "GitHubSponsors"
            ? ("GitHubToken", "SponsorCheck:GitHubToken")
            : ($"{platformId}Token", $"SponsorCheck:{platformId}Token");
        var tokens = new List<TokenCandidate>();
        if (!string.IsNullOrWhiteSpace(explicitToken))
        {
            tokens.Add(new(explicitToken!, $"the <{propertyName}> MSBuild property (which MSBuild also auto-imports from a '{propertyName}' env var)"));
        }

        if (userSecrets.TryGetValue(secretKey, out var value) &&
            !string.IsNullOrWhiteSpace(value) &&
            !tokens.Any(_ => string.Equals(_.Value, value, StringComparison.Ordinal)))
        {
            tokens.Add(new(value, $"user-secrets key '{secretKey}'"));
        }

        return tokens;
    }

    // Back-compat wrapper for callers/tests asserting the precedence-winner. The bundler itself
    // uses ResolveTokens so it can fall through to a later candidate when an earlier one fails.
    public static string? ResolveToken(string platformId, string? explicitToken, IReadOnlyDictionary<string, string> userSecrets)
    {
        var tokens = ResolveTokens(platformId, explicitToken, userSecrets);
        if (tokens.Count == 0)
        {
            return null;
        }

        return tokens[0].Value;
    }

    // MSBuild target/item names reject dots and dashes, so non-alphanumeric chars are
    // replaced with '_'. That alone collides ids like "Acme.Lib", "Acme-Lib", and
    // "Acme_Lib" (all -> "Acme_Lib"); a consumer that PackageReferences two such
    // packages would get duplicate target/item names at MSBuild import time. Append a
    // 32-bit SHA256 prefix of the raw id so each id maps to a unique sanitized name.
    // SponsorOwner is baked into consumer-side property names like <{owner}_GitHubSponsorAccount>,
    // so it must be a valid MSBuild property name prefix AND a valid XML element name part: starts
    // with an ASCII letter, then ASCII letters, digits, or underscores. ASCII-only is deliberately
    // stricter than what XML or MSBuild technically allow (both accept many Unicode characters):
    // Unicode property names are untested in MSBuild, and confusables (Latin 'a' vs Cyrillic 'а')
    // would let an author spoof another owner's property namespace. Hyphens are valid MSBuild
    // property name chars but easy to mis-type, so they're excluded too.
    public static bool IsValidOwnerId(string ownerId)
    {
        if (string.IsNullOrEmpty(ownerId) ||
            !char.IsAsciiLetter(ownerId[0]))
        {
            return false;
        }

        for (var i = 1; i < ownerId.Length; i++)
        {
            var character = ownerId[i];
            if (!char.IsAsciiLetterOrDigit(character) && character != '_')
            {
                return false;
            }
        }

        return true;
    }

    public static string Sanitize(string packageId)
    {
        var builder = new StringBuilder(packageId.Length + 9);
        foreach (var character in packageId)
        {
            builder.Append(char.IsLetterOrDigit(character) ? character : '_');
        }

        builder.Append('_');
        using var sha = SHA256.Create();
        var digest = sha.ComputeHash(Encoding.UTF8.GetBytes(packageId));
        builder.Append(Convert.ToHexStringLower(digest, 0, 4));

        return builder.ToString();
    }

    // Renders the <Import> injected into the generated verifier (at the __SC_INNER_IMPORT__ placeholder)
    // when the author package ships its own <PackageId>.targets. The author's file was relocated to a
    // sidecar alongside the verifier, so importing it by MSBuildThisFileDirectory keeps the author's
    // build logic running in consumers. Empty string when there is no author-owned targets to chain.
    //
    // The AnnounceCode half of the condition skips the author's file when the verifier is being built
    // as a project in its own right to announce a diagnostic (see the announce target in the
    // templates). Nothing there needs the author's build logic, and evaluating it outside a real
    // project — with no SDK imported and none of its properties defined — is a failure mode this
    // package has no business introducing into someone else's build.
    string RenderInnerImport()
    {
        if (string.IsNullOrWhiteSpace(InnerTargetsImportFileName))
        {
            return "";
        }

        var fileName = InnerTargetsImportFileName.Trim();
        return $"  <Import Project=\"$(MSBuildThisFileDirectory){fileName}\" Condition=\"'$(_SponsorCheck_AnnounceCode)' == '' and Exists('$(MSBuildThisFileDirectory){fileName}')\" />";
    }

    static void EnsureDirectory(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }
}
