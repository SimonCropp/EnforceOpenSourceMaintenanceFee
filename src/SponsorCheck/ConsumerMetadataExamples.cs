// Renders the multi-line "here's what to paste" blocks that wrap each consumer-side diagnostic
// message. Centralised so the choice of <PackageReference> vs <PackageVersion> and the target
// file path stay consistent across SC001/SC005/SC007/SC009/SC011/SC013/SC015/SC020.
//
// All blocks use \n joins. The MSBuild console logger preserves embedded newlines on its own
// line; multi-line errors are common (e.g. C# compiler output) so this is well within MSBuild's
// normal display behaviour.
public static class ConsumerMetadataExamples
{
    const char newline = '\n';

    public static string RenderLicenseModeOptions(
        ConsumerContext context,
        IReadOnlyList<AuthorAccount> authorAccounts,
        IReadOnlyDictionary<string, ExemptionDefinition>? exemptionsDefined = null,
        bool includeIgnoreOption = true,
        bool includeExemptionOption = true,
        int privateSponsorMaxTermMonths = PrivateSponsorTerm.DefaultMaxTermMonths)
    {
        // Sponsor options come first, then time-bounded license, then publisher-defined exemptions
        // (when any are defined), then the breach-of-license ignore hatch last — same ordering
        // convention as the SC003/SC004 conflict message.
        var lines = context.IsOwner
            ? new List<string>
            {
                "Set ONE of the following properties (in a <PropertyGroup> in Directory.Build.props or the consuming project):"
            }
            : new List<string>
            {
                $"Add ONE of the following attributes to the existing <{context.ElementName}> for '{context.PackageId}' in:",
                $"  {context.TargetFilePath}"
            };

        foreach (var account in authorAccounts)
        {
            lines.Add("");
            lines.Add($"Option — Sponsor on {FriendlyPlatformName(account.PlatformId)} ({account.SponsorUrl}):");
            lines.Add($"  {RenderItem(context, (account.MetadataName, $"<your-{LowerHyphen(account.PlatformId)}-account>"))}");
        }

        // A private (GitHub Sponsors) or incognito (Open Collective) sponsorship is deliberately
        // never bundled, so pasting a sponsor account on its own only trades this diagnostic for
        // SC007/SC008/SC024. Rendered as its own option rather than a footnote on the options
        // above: like the capped-exemption option, the pair is a complete pasteable configuration,
        // and the pair — not SponsorshipPrivateUntil alone, which is a qualifier that selects no
        // mode — is what LicenseModeResolver accepts. Rendered once off the first platform so the
        // block does not double with every platform the author enabled, and suppressed entirely
        // when none are: with nowhere to sponsor there is no sponsorship to declare private.
        if (authorAccounts.Count > 0)
        {
            var firstAccount = authorAccounts[0];
            lines.Add("");
            lines.Add($"Option — Sponsor privately (a private or incognito sponsorship is never bundled, so declare an end month alongside the account; at most {MonthsWord(privateSponsorMaxTermMonths)} out):");
            lines.Add($"  {RenderItem(context, (firstAccount.MetadataName, $"<your-{LowerHyphen(firstAccount.PlatformId)}-account>"), ("SponsorshipPrivateUntil", "yyyy-MM"))}");
        }

        lines.Add("");
        lines.Add("Option — Time-bounded license (replace yyyy-MM with the last covered month):");
        lines.Add($"  {RenderItem(context, ("SponsorshipLicensedUntil", "yyyy-MM"))}");

        // The exemption option only renders when the publisher actually defined at least one
        // <SponsorExemption> at pack time. Same suppression rule as includeIgnoreOption — the
        // SC029/SC030/SC031 messages (exemption already claimed) skip this so they don't
        // re-offer the option that fired the message.
        if (includeExemptionOption && exemptionsDefined is { Count: > 0 })
        {
            lines.Add("");
            lines.Add("Option — Claim a publisher-defined exemption (use the example under the one that applies):");
            AddExemptionList(lines, context, exemptionsDefined);
        }

        // Omitted when the warning being rendered is itself the "license ignored" warning —
        // re-offering the option that already fired the warning is noise.
        if (includeIgnoreOption)
        {
            lines.Add("");
            lines.Add("Option — Mark as ignored (you accept that the build is in breach of the package license):");
            lines.Add($"  {RenderItem(context, ("SponsorshipLicenseIgnored", "true"))}");
        }

        var sponsorAt = RenderSponsorAtBlock(authorAccounts);
        if (sponsorAt.Length > 0)
        {
            lines.Add("");
            lines.Add(sponsorAt);
        }

        return string.Join(newline, lines);
    }

    // Renders the body of SC032/SC033/SC034 (unknown-exemption errors). When the publisher has
    // defined exemptions, lists each name with its full criteria text and a copy-paste claim.
    // When no exemptions are defined, says so directly so the consumer knows they need to talk
    // to the publisher instead of guessing names.
    public static string RenderAvailableExemptions(
        ConsumerContext context,
        IReadOnlyDictionary<string, ExemptionDefinition> exemptionsDefined)
    {
        if (exemptionsDefined.Count == 0)
        {
            return "The publisher has not defined any exemptions for this package.";
        }

        var lines = new List<string> { "Available exemptions:" };
        AddExemptionList(lines, context, exemptionsDefined);

        lines.Add("");
        if (context.IsOwner)
        {
            lines.Add("Claim one by setting the properties under it in Directory.Build.props or the consuming project.");
            return string.Join(newline, lines);
        }

        lines.Add("Claim one in:");
        lines.Add($"  {context.TargetFilePath}");
        return string.Join(newline, lines);
    }

    // Body of SC038/SC039/SC040 (a capped exemption claimed without an end month) and of
    // SC044/SC045/SC046 (an end month past the publisher's ceiling). Both are fixed the same
    // way — put a month no later than the ceiling on the claim — so they share one block, and
    // like RenderLicensedUntilMaxFix the example renders the real ceiling rather than a
    // yyyy-MM placeholder so it is directly pasteable.
    public static string RenderExemptionUntilFix(ConsumerContext context, string exemptionName, string maxMonth)
    {
        if (context.IsOwner)
        {
            return
                $"""
                 Set the {context.OwnerId}_SponsorshipExemptionUntil property to {maxMonth} or earlier in Directory.Build.props or the consuming project.

                 Example format:

                   {RenderExemptionUntilExample(context, exemptionName, maxMonth)}
                 """;
        }

        return
            $"""
             Set the SponsorshipExemptionUntil attribute to {maxMonth} or earlier in:

               {context.TargetFilePath}

             Example format:

               {RenderExemptionUntilExample(context, exemptionName, maxMonth)}
             """;
    }

    // Body of SC041/SC042/SC043. The value isn't a month at all, so there is nothing to compare
    // against a ceiling — the example shows the shape.
    public static string RenderExemptionUntilFormatFix(ConsumerContext context, string exemptionName)
    {
        if (context.IsOwner)
        {
            return
                $"""
                 Fix the {context.OwnerId}_SponsorshipExemptionUntil property in Directory.Build.props or the consuming project.

                 Example format:

                   {RenderExemptionUntilExample(context, exemptionName, null)}
                 """;
        }

        return
            $"""
             Fix the SponsorshipExemptionUntil attribute in:

               {context.TargetFilePath}

             Example format:

               {RenderExemptionUntilExample(context, exemptionName, null)}
             """;

    }

    // Body of SC047/SC048/SC049. The lead line is deliberately not "extend it" — an expired bound
    // is the prompt to re-check whether the carve-out still applies, which is the entire reason
    // the publisher time-bounded it. maxMonth is null when the consumer bounded an uncapped
    // exemption of their own accord, so there is no ceiling to name.
    public static string RenderExemptionUntilRenewal(ConsumerContext context, string exemptionName, string? maxMonth)
    {
        var ceiling = maxMonth is null ? "" : $" to {maxMonth} or earlier";
        if (context.IsOwner)
        {
            return
                $"""
                 Confirm the exemption still applies, then set the {context.OwnerId}_SponsorshipExemptionUntil property{ceiling} in Directory.Build.props or the consuming project. Otherwise switch to another license mode.

                 Example format:

                   {RenderExemptionUntilExample(context, exemptionName, maxMonth)}
                 """;
        }

        return
            $"""
             Confirm the exemption still applies, then set the SponsorshipExemptionUntil attribute{ceiling} in:

               {context.TargetFilePath}

             Otherwise switch to another license mode.

             Example format:

               {RenderExemptionUntilExample(context, exemptionName, maxMonth)}
             """;
    }

    // Each exemption carries its own claim. A single example under the list could only ever name
    // one of them, so it read as a recommendation of the alphabetically-first exemption, and the
    // consumer was left to rewrite it for any other — including working out whether the one they
    // picked needs an end month too.
    static void AddExemptionList(
        List<string> lines,
        ConsumerContext context,
        IReadOnlyDictionary<string, ExemptionDefinition> exemptionsDefined)
    {
        foreach (var pair in exemptionsDefined)
        {
            // The cap is part of choosing between the names, not a detail to discover later —
            // a consumer picking a time-bounded exemption needs to know it comes with an end date.
            var bound = pair.Value.MaxTermMonths is { } months
                ? $" [time-bounded: SponsorshipExemptionUntil required, at most {MonthsWord(months)} out]"
                : "";
            lines.Add($"  - {pair.Key}: {pair.Value.Message}{bound}");
            foreach (var line in RenderItemLines(context, ExemptionClaim(pair.Key, pair.Value)))
            {
                lines.Add($"    {line}");
            }
        }
    }

    // A capped exemption is only claimable with an end month, so its claim has to show both
    // attributes — pasting the name alone would just trade the error for SC038.
    static (string Attribute, string Value)[] ExemptionClaim(string name, ExemptionDefinition definition)
    {
        if (definition.MaxTermMonths is null)
        {
            return [("SponsorshipExemption", name)];
        }

        return [("SponsorshipExemption", name), ("SponsorshipExemptionUntil", "yyyy-MM")];
    }

    // The copy-pasteable snippet shared by every SponsorshipExemptionUntil block: the claimed
    // exemption plus its end month. A null maxMonth means there is no ceiling to paste (an
    // uncapped exemption, or a value that never parsed), so the literal placeholder stands in.
    static string RenderExemptionUntilExample(ConsumerContext context, string exemptionName, string? maxMonth) =>
        RenderItem(
            context,
            ("SponsorshipExemption", exemptionName),
            ("SponsorshipExemptionUntil", maxMonth ?? "yyyy-MM"));

    public static string RenderSponsorshipStartHint(
        ConsumerContext context,
        IReadOnlyDictionary<string, string> attemptedAccounts)
    {
        // Pick whichever platform/account the consumer already supplied so the rendered example
        // shows the existing line plus the new SponsorshipStart attribute.
        var pair = attemptedAccounts.FirstOrDefault();
        var existing = pair.Key is null
            ? Array.Empty<(string, string)>()
            : [(ConsumerMetadataNames.For(pair.Key), pair.Value)];
        var attributes = existing.Append(("SponsorshipStart", "yyyy-MM-dd")).ToArray();

        if (context.IsOwner)
        {
            return
                $"""
                 If sponsorship started after this package was released, attest to the start date by setting the {context.OwnerId}_SponsorshipStart property in Directory.Build.props or the consuming project.

                 Example format:

                   {RenderItem(context, attributes)}
                 """;
        }

        return
            $"""
             If sponsorship started after this package was released, attest to the start date in:

               {context.TargetFilePath}

             Example format:

               {RenderItem(context, attributes)}
             """;
    }

    // Appended to the SC007/SC008/SC024 body. A private or incognito sponsorship is deliberately
    // never bundled, so a genuine private sponsor lands on "no account matches the bundled list"
    // with nothing wrong on their side — this is the only place that tells them so.
    //
    // Names the cap as a duration ("at most 12 months out") rather than rendering the ceiling month
    // the way the SponsorshipPrivateUntil-specific blocks do. This block rides on a message the
    // build clock doesn't otherwise touch, and baking today+N into it would make the SC007/SC008/
    // SC024 text — and every snapshot of it — change every month for no behavioural reason.
    public static string RenderPrivateSponsorHint(
        ConsumerContext context,
        IReadOnlyDictionary<string, string> attemptedAccounts,
        int maxTermMonths)
    {
        var maxTermWords = MonthsWord(maxTermMonths);
        if (context.IsOwner)
        {
            return
                $"""
                 If the sponsorship is private (GitHub Sponsors) or incognito (Open Collective), it is deliberately excluded from the bundled list and cannot match. Attest to it by setting the {context.OwnerId}_SponsorshipPrivateUntil property, at most {maxTermWords} out, in Directory.Build.props or the consuming project.

                 Example format:

                   {RenderPrivateUntilExample(context, attemptedAccounts, null)}
                 """;
        }

        return
            $"""
             If the sponsorship is private (GitHub Sponsors) or incognito (Open Collective), it is deliberately excluded from the bundled list and cannot match. Attest to it by setting SponsorshipPrivateUntil, at most {maxTermWords} out, in:

               {context.TargetFilePath}

             Example format:

               {RenderPrivateUntilExample(context, attemptedAccounts, null)}
             """;
    }

    // Body of SC053/SC054/SC055 (an end month past the publisher's ceiling). Like
    // RenderExemptionUntilFix the example renders the real ceiling rather than a yyyy-MM
    // placeholder, so it is directly pasteable.
    public static string RenderPrivateUntilFix(
        ConsumerContext context,
        IReadOnlyDictionary<string, string> attemptedAccounts,
        string maxMonth)
    {
        if (context.IsOwner)
        {
            return
                $"""
                 Set the {context.OwnerId}_SponsorshipPrivateUntil property to {maxMonth} or earlier in Directory.Build.props or the consuming project.

                 Example format:

                   {RenderPrivateUntilExample(context, attemptedAccounts, maxMonth)}
                 """;
        }

        return
            $"""
             Set the SponsorshipPrivateUntil attribute to {maxMonth} or earlier in:

               {context.TargetFilePath}

             Example format:

               {RenderPrivateUntilExample(context, attemptedAccounts, maxMonth)}
             """;
    }

    // Body of SC050/SC051/SC052. The value isn't a month at all, so there is nothing to compare
    // against a ceiling — the example shows the shape.
    public static string RenderPrivateUntilFormatFix(
        ConsumerContext context,
        IReadOnlyDictionary<string, string> attemptedAccounts)
    {
        if (context.IsOwner)
        {
            return
                $"""
                 Fix the {context.OwnerId}_SponsorshipPrivateUntil property in Directory.Build.props or the consuming project.

                 Example format:

                   {RenderPrivateUntilExample(context, attemptedAccounts, null)}
                 """;
        }

        return
            $"""
             Fix the SponsorshipPrivateUntil attribute in:

               {context.TargetFilePath}

             Example format:

               {RenderPrivateUntilExample(context, attemptedAccounts, null)}
             """;
    }

    // Body of SC056/SC057/SC058. As with an expired exemption the lead line is deliberately not
    // "extend it" — an expired bound is the prompt to confirm the sponsorship is still running,
    // which is the entire reason the claim is time-bounded.
    public static string RenderPrivateUntilRenewal(
        ConsumerContext context,
        IReadOnlyDictionary<string, string> attemptedAccounts,
        string maxMonth)
    {
        if (context.IsOwner)
        {
            return
                $"""
                 Confirm the private sponsorship is still active, then set the {context.OwnerId}_SponsorshipPrivateUntil property to {maxMonth} or earlier in Directory.Build.props or the consuming project. Otherwise switch to another license mode.

                 Example format:

                   {RenderPrivateUntilExample(context, attemptedAccounts, maxMonth)}
                 """;
        }

        return
            $"""
             Confirm the private sponsorship is still active, then set the SponsorshipPrivateUntil attribute to {maxMonth} or earlier in:

               {context.TargetFilePath}

             Otherwise switch to another license mode.

             Example format:

               {RenderPrivateUntilExample(context, attemptedAccounts, maxMonth)}
             """;
    }

    // The copy-pasteable snippet shared by every SponsorshipPrivateUntil block: whichever platform
    // account the consumer already supplied, plus the end month. Same approach as
    // RenderSponsorshipStartHint — show the existing line with the new attribute added, rather than
    // a standalone attribute the consumer has to work out where to put.
    static string RenderPrivateUntilExample(
        ConsumerContext context,
        IReadOnlyDictionary<string, string> attemptedAccounts,
        string? maxMonth)
    {
        var pair = attemptedAccounts.FirstOrDefault();
        var existing = pair.Key is null
            ? Array.Empty<(string, string)>()
            : [(ConsumerMetadataNames.For(pair.Key), pair.Value)];
        var attributes = existing
            .Append(("SponsorshipPrivateUntil", maxMonth ?? "yyyy-MM"))
            .ToArray();
        return RenderItem(context, attributes);
    }

    // Renders the "Sponsor at..." block used in SC007-SC010 messages. Single-platform collapses
    // to an inline "Sponsor at {url}" line; multiple platforms use a "Sponsor at:\n  {url1}\n  {url2}" block.
    // Returns an empty string when there are no platforms (caller is responsible for not adding a
    // leading blank line in that case).
    public static string RenderSponsorAtBlock(IReadOnlyList<AuthorAccount> authorAccounts)
    {
        if (authorAccounts.Count == 0)
        {
            return "";
        }

        // Dedupe identical URLs so a SponsorLandingUrl override (which collapses every platform
        // to the same URL) renders as a single "Sponsor at <url>" line instead of repeating it.
        var distinctUrls = new List<string>();
        foreach (var account in authorAccounts)
        {
            if (!distinctUrls.Contains(account.SponsorUrl, StringComparer.Ordinal))
            {
                distinctUrls.Add(account.SponsorUrl);
            }
        }

        if (distinctUrls.Count == 1)
        {
            return $"Sponsor at {distinctUrls[0]}";
        }

        var lines = new List<string> { "Sponsor at:" };
        foreach (var url in distinctUrls)
        {
            lines.Add($"  {url}");
        }

        return string.Join(newline, lines);
    }

    public static string RenderLicensedUntilRenewal(ConsumerContext context)
    {
        if (context.IsOwner)
        {
            return
                $"""
                 Renew the license by updating the {context.OwnerId}_SponsorshipLicensedUntil property in Directory.Build.props or the consuming project.

                 Example format:

                   {RenderItem(context, ("SponsorshipLicensedUntil", "yyyy-MM"))}
                 """;
        }

        return
            $"""
             Renew the license in:

               {context.TargetFilePath}

             Example format:

               {RenderItem(context, ("SponsorshipLicensedUntil", "yyyy-MM"))}
             """;
    }

    public static string RenderLicensedUntilFormatFix(ConsumerContext context)
    {
        if (context.IsOwner)
        {
            return
                $"""
                 Fix the {context.OwnerId}_SponsorshipLicensedUntil property in Directory.Build.props or the consuming project.

                 Example format:

                   {RenderItem(context, ("SponsorshipLicensedUntil", "yyyy-MM"))}
                 """;
        }

        return
            $"""
             Fix the SponsorshipLicensedUntil attribute in:

               {context.TargetFilePath}

             Example format:

               {RenderItem(context, ("SponsorshipLicensedUntil", "yyyy-MM"))}
             """;
    }

    // Body of SC035/SC036/SC037 (license dated beyond the one-year cap). Unlike the format-fix
    // block this renders the actual cap month rather than a literal "yyyy-MM" placeholder — the
    // consumer needs to know the ceiling, and it makes the example directly pasteable.
    public static string RenderLicensedUntilMaxFix(ConsumerContext context, string maxMonth)
    {
        if (context.IsOwner)
        {
            return
                $"""
                 Set the {context.OwnerId}_SponsorshipLicensedUntil property to {maxMonth} or earlier in Directory.Build.props or the consuming project.

                 Example format:

                   {RenderItem(context, ("SponsorshipLicensedUntil", maxMonth))}
                 """;
        }

        return
            $"""
             Set the SponsorshipLicensedUntil attribute to {maxMonth} or earlier in:

               {context.TargetFilePath}

             Example format:

               {RenderItem(context, ("SponsorshipLicensedUntil", maxMonth))}
             """;
    }

    public static string RenderSponsorshipStartFix(ConsumerContext context)
    {
        if (context.IsOwner)
        {
            return
                $"""
                 Fix the {context.OwnerId}_SponsorshipStart property in Directory.Build.props or the consuming project.

                 Example format:

                   {RenderItem(context, ("SponsorshipStart", "yyyy-MM-dd"))}
                 """;
        }

        return
            $"""
             Fix the SponsorshipStart attribute in:

               {context.TargetFilePath}

             Example format:

               {RenderItem(context, ("SponsorshipStart", "yyyy-MM-dd"))}
             """;
    }

    public static string RenderPlacementError(
        ConsumerContext context,
        IReadOnlyList<string> misplacedMetadataNames)
    {
        var wrongElement = context.IsCpm ? "PackageReference" : "PackageVersion";
        var rightElement = context.ElementName;
        var rightFile = context.TargetFilePath;
        var wrongFile = context.IsCpm ? context.ConsumerProjectPath : context.DirectoryPackagesPropsPath;

        var lines = new List<string>
        {
            context.IsCpm
                ? $"Package '{context.PackageId}' uses Central Package Management, so SponsorCheck metadata must live on <PackageVersion> in Directory.Packages.props — not on <PackageReference>."
                : $"Package '{context.PackageId}' is not using Central Package Management, so SponsorCheck metadata must live on <PackageReference> in the consumer csproj — not on <PackageVersion>.",
            ""
        };

        // Single misplaced attribute: collapse the move-off / move-onto pair into one sentence.
        if (misplacedMetadataNames.Count == 1)
        {
            lines.Add($"Move the {misplacedMetadataNames[0]} attribute from the <{wrongElement}> for '{context.PackageId}' to the <{rightElement}> for '{context.PackageId}' in:");
            lines.Add($"  {rightFile}");
            return string.Join(newline, lines);
        }

        lines.Add($"Move the following attributes off the <{wrongElement}> for '{context.PackageId}'");
        if (!string.IsNullOrWhiteSpace(wrongFile))
        {
            lines.Add($"  in: {wrongFile}");
        }

        foreach (var name in misplacedMetadataNames)
        {
            lines.Add($"  - {name}");
        }

        lines.Add("");
        lines.Add($"...and onto the <{rightElement}> for '{context.PackageId}' in:");
        lines.Add($"  {rightFile}");

        return string.Join(newline, lines);
    }

    // Continuation lines are indented two spaces so multi-property examples stay aligned under
    // the caller's leading indent.
    static string RenderItem(ConsumerContext context, params (string Attribute, string Value)[] extraAttributes) =>
        string.Join($"{newline}  ", RenderItemLines(context, extraAttributes));

    static IEnumerable<string> RenderItemLines(ConsumerContext context, (string Attribute, string Value)[] extraAttributes)
    {
        // Owner mode is property-based: render each license mode as its own MSBuild property element
        // rather than item metadata on a <PackageReference>/<PackageVersion>. The property names are
        // owner-scoped (e.g. <acme_GitHubSponsorAccount> rather than bare <GitHubSponsorAccount>)
        // so a consumer of multiple owner-mode packages can configure each one independently — the
        // verifier targets file built for each owner reads $({owner}_GitHubSponsorAccount). The
        // owner id was validated at pack time (BundleSponsorListTask.IsValidOwnerId) to be a
        // safe MSBuild property name prefix.
        if (context.IsOwner)
        {
            return extraAttributes.Select(_ => $"<{context.OwnerId}_{_.Attribute}>{_.Value}</{context.OwnerId}_{_.Attribute}>");
        }

        // Both <PackageReference> (no-CPM) and <PackageVersion> (CPM) carry a Version attribute,
        // so always render it.
        var builder = new StringBuilder();
        builder.Append($"<{context.ElementName} Include=\"{context.PackageId}\"");
        builder.Append($" Version=\"{context.DisplayVersion}\"");
        foreach (var (attribute, value) in extraAttributes)
        {
            builder.Append($" {attribute}=\"{value}\"");
        }

        builder.Append(" />");
        return [builder.ToString()];
    }

    // Lives here rather than in DecisionApplier because both message renderers and the SC0xx
    // openers phrase the same cap, and a second copy would let the two drift.
    public static string MonthsWord(int months)
    {
        if (months == 1)
        {
            return "1 month";
        }

        return $"{months} months";
    }

    static string FriendlyPlatformName(string platformId) => platformId switch
    {
        "GitHubSponsors" => "GitHub Sponsors",
        "OpenCollective" => "Open Collective",
        "Polar" => "Polar",
        _ => platformId
    };

    static string LowerHyphen(string platformId) => platformId switch
    {
        "GitHubSponsors" => "github",
        "OpenCollective" => "opencollective",
        "Polar" => "polar",
        _ => platformId.ToLowerInvariant()
    };
}
