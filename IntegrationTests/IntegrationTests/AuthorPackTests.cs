namespace SponsorCheck.IntegrationTests;

using System.IO.Compression;
using System.Text.RegularExpressions;

public class AuthorPackTests
{
    [Test]
    public async Task ProducedNupkgContainsBuildAndTasksFolders()
    {
        var feed = await ThePackageBuilder.EnsureBuilt();
        var nupkg = Directory.GetFiles(feed, "ThePackage.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entries = zip.Entries.Select(e => e.FullName).ToList();
        await Assert.That(entries).Contains("build/ThePackage.targets");
        await Assert.That(entries).Contains("build/SponsorCheck.SponsorHashes.txt");
        await Assert.That(entries.Any(e => e.StartsWith("tasks/netstandard2.0/SponsorCheck.dll"))).IsTrue();
        await Assert.That(entries.Any(e => e.StartsWith("tasks/net472/SponsorCheck.dll"))).IsTrue();
        // Default (no CheckTransitiveReferences): everything stays under build/, so NuGet only imports
        // the verifier for direct references. Nothing leaks into buildTransitive/.
        await Assert.That(entries.Any(e => e.StartsWith("buildTransitive/"))).IsFalse();
    }

    [Test]
    public async Task CheckTransitiveReferences_PacksVerifierIntoBuildTransitive()
    {
        // ThePackageTransitive sets CheckTransitiveReferences="true". The bundler must ship the
        // generated verifier and its sidecars under buildTransitive/ (imported for direct *and*
        // transitive references) instead of build/ (direct only). The tasks/ DLLs are unaffected.
        var feed = await ThePackageBuilder.EnsureBuilt("ThePackageTransitive");
        var nupkg = Directory.GetFiles(feed, "ThePackageTransitive.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entries = zip.Entries.Select(e => e.FullName).ToList();
        await Assert.That(entries).Contains("buildTransitive/ThePackageTransitive.targets");
        await Assert.That(entries).Contains("buildTransitive/SponsorCheck.SponsorHashes.txt");
        await Assert.That(entries).Contains("buildTransitive/SponsorCheck.PackDate.txt");
        await Assert.That(entries).Contains("buildTransitive/SponsorCheck.AuthorAccounts.txt");
        // The build/ folder must be empty of the verifier — otherwise a direct reference would import
        // it twice (build/ + buildTransitive/) and the data sidecars would be split across folders.
        await Assert.That(entries.Any(e => e.StartsWith("build/"))).IsFalse();
        await Assert.That(entries.Any(e => e.StartsWith("tasks/netstandard2.0/SponsorCheck.dll"))).IsTrue();
    }

    [Test]
    public async Task OwnTargets_RelocatedToSidecar_NoCollision()
    {
        // ThePackageOwnTargets ships its own <PackageId>.targets into build/ AND buildTransitive/ while
        // also setting CheckTransitiveReferences. Both the author file and the generated verifier claim
        // the buildTransitive/<id>.targets auto-import slot. The bundler must relocate the author's file
        // to <id>.SponsorCheckInner.targets and point the verifier's <Import> at it — so the verifier
        // owns the slot and the author's logic still loads — instead of NU5118 / a dropped verifier.
        var feed = await ThePackageBuilder.EnsureBuilt("ThePackageOwnTargets");
        var nupkg = Directory.GetFiles(feed, "ThePackageOwnTargets.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entries = zip.Entries.Select(e => e.FullName).ToList();

        // The author claimed the auto-import slot in both folders, so the verifier takes both — NuGet
        // imports build/<id>.targets for direct references and buildTransitive/<id>.targets for
        // transitive ones, and leaving either to the author would skip verification for those consumers.
        foreach (var folder in new[] { "build", "buildTransitive" })
        {
            await Assert.That(entries).Contains($"{folder}/ThePackageOwnTargets.targets");
            // The author's own targets were relocated to the sidecar the verifier imports.
            await Assert.That(entries).Contains($"{folder}/ThePackageOwnTargets.SponsorCheckInner.targets");
            // Each folder carries its own data files: the verifier resolves them relative to itself.
            await Assert.That(entries).Contains($"{folder}/SponsorCheck.SponsorHashes.txt");
            await Assert.That(entries).Contains($"{folder}/SponsorCheck.PackDate.txt");

            var verifier = await ReadEntry(zip, $"{folder}/ThePackageOwnTargets.targets");
            await Assert.That(verifier).Contains("VerifySponsorshipTask");
            await Assert.That(verifier).Contains("ThePackageOwnTargets.SponsorCheckInner.targets");

            var inner = await ReadEntry(zip, $"{folder}/ThePackageOwnTargets.SponsorCheckInner.targets");
            await Assert.That(inner).Contains("ThePackageOwnTargets_AuthorMarker");
            await Assert.That(inner).DoesNotContain("VerifySponsorshipTask");
        }
    }

    static async Task<string> ReadEntry(ZipArchive zip, string entryName)
    {
        var entry = zip.GetEntry(entryName)!;
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    [Test]
    public async Task OwnTargets_RelocatedToSidecar_Cpm()
    {
        // Regression for an MSBuild Linux quirk: the previous detection property used
        // '$(BuildFolder)\$(PackageId).targets' to build the colliding-PackagePath comparison string.
        // MSBuild on Linux normalises raw '\' between two $(..) references to '/' inside expression
        // results, so the comparison string collapsed to forward-slash and never matched the author's
        // backslash-bearing PackagePath metadata (item metadata IS preserved verbatim on Linux). The
        // relocation silently skipped, the verifier and author's file both claimed the buildTransitive
        // slot, and pack failed with NU5118. The fix is %5C in the property definition, which decodes
        // to literal '\' on every platform and survives normalisation. This fixture exercises that exact
        // shape: CPM with CheckTransitiveReferences on PackageVersion, multi-targeting, and the author
        // packing their own <PackageId>.targets to both build/ and buildTransitive/.
        var feed = await ThePackageBuilder.EnsureBuilt("ThePackageOwnTargetsCpm");
        var nupkg = Directory.GetFiles(feed, "ThePackageOwnTargetsCpm.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entries = zip.Entries.Select(_ => _.FullName).ToList();

        foreach (var folder in new[] { "build", "buildTransitive" })
        {
            await Assert.That(entries).Contains($"{folder}/ThePackageOwnTargetsCpm.targets");
            await Assert.That(entries).Contains($"{folder}/ThePackageOwnTargetsCpm.SponsorCheckInner.targets");

            var verifier = await ReadEntry(zip, $"{folder}/ThePackageOwnTargetsCpm.targets");
            await Assert.That(verifier).Contains("VerifySponsorshipTask");
            await Assert.That(verifier).Contains("ThePackageOwnTargetsCpm.SponsorCheckInner.targets");

            var inner = await ReadEntry(zip, $"{folder}/ThePackageOwnTargetsCpm.SponsorCheckInner.targets");
            await Assert.That(inner).Contains("ThePackageOwnTargetsCpm_AuthorMarker");
            await Assert.That(inner).DoesNotContain("VerifySponsorshipTask");
        }
    }

    [Test]
    public async Task OwnTargets_RelocatedToSidecar_FolderFormPackagePath()
    {
        // Regression: detection previously only matched a PackagePath that named the file
        // ('buildTransitive\<id>.targets'). The far more common authoring style names just the folder
        // ('buildTransitive\'), letting the item's own file name land it in the same slot. That shape
        // went undetected, so nothing was relocated and pack failed with NU5118 (seen in Verify).
        // The relocation must also leave the sibling .props packed to the same folder alone — it shares
        // the folder-form PackagePath, so matching on PackagePath alone would remove it too.
        var feed = await ThePackageBuilder.EnsureBuilt("ThePackageOwnTargetsDir");
        var nupkg = Directory.GetFiles(feed, "ThePackageOwnTargetsDir.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entries = zip.Entries.Select(_ => _.FullName).ToList();

        foreach (var folder in new[] { "build", "buildTransitive" })
        {
            await Assert.That(entries).Contains($"{folder}/ThePackageOwnTargetsDir.targets");
            await Assert.That(entries).Contains($"{folder}/ThePackageOwnTargetsDir.SponsorCheckInner.targets");
            // Siblings sharing the folder-form PackagePath are untouched.
            await Assert.That(entries).Contains($"{folder}/ThePackageOwnTargetsDir.props");

            var verifier = await ReadEntry(zip, $"{folder}/ThePackageOwnTargetsDir.targets");
            await Assert.That(verifier).Contains("VerifySponsorshipTask");
            await Assert.That(verifier).Contains("ThePackageOwnTargetsDir.SponsorCheckInner.targets");

            var inner = await ReadEntry(zip, $"{folder}/ThePackageOwnTargetsDir.SponsorCheckInner.targets");
            await Assert.That(inner).Contains("ThePackageOwnTargetsDir_AuthorMarker");
            await Assert.That(inner).DoesNotContain("VerifySponsorshipTask");
        }
    }

    [Test]
    public async Task BundledHashesMatchOverrideListAndAreDeterministic()
    {
        var feed = await ThePackageBuilder.EnsureBuilt();
        var nupkg = Directory.GetFiles(feed, "ThePackage.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.GetEntry("build/SponsorCheck.SponsorHashes.txt")!;
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        var lines = content.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        // Override list has 4 entries: alice, bob (GitHub), acme-org (OC), acme (Polar)
        await Assert.That(lines.Length).IsEqualTo(4);
        for (var i = 1; i < lines.Length; i++)
        {
            await Assert.That(string.CompareOrdinal(lines[i - 1], lines[i])).IsLessThan(0).Because("output should be sorted ordinal");
        }
    }

    [Test]
    public async Task MultiTargeted_ProducedNupkgContainsBundlerOutputs()
    {
        // Multi-targeted authors hit a different MSBuild import path: NuGet's per-TFM <project>.nuget.g.targets
        // ImportGroups don't fire in the outer multi-target build (where Pack runs). buildMultiTargeting/SponsorCheck.targets
        // is what makes the bundler visible to that outer build.
        var feed = await ThePackageBuilder.EnsureBuilt("ThePackageMulti");
        var nupkg = Directory.GetFiles(feed, "ThePackageMulti.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entries = zip.Entries.Select(e => e.FullName).ToList();
        await Assert.That(entries).Contains("build/ThePackageMulti.targets");
        await Assert.That(entries).Contains("build/SponsorCheck.SponsorHashes.txt");
        await Assert.That(entries.Any(e => e.StartsWith("tasks/netstandard2.0/SponsorCheck.dll"))).IsTrue();
    }

    [Test]
    public async Task CpmMultiTargeted_MetadataOnPackageVersion_BundlesSuccessfully()
    {
        // Regression: when SponsorCheck metadata lives on <PackageVersion> (CPM) and the author project
        // multi-targets, MSBuild *task batches* on `%(ItemGroup.Metadata)` parameters when two ItemGroups
        // are in scope (PackageReference batch + PackageVersion batch). The PackageReference batch under
        // CPM has no SponsorCheck metadata, so that invocation tripped SC101 even though the PackageVersion
        // batch succeeded. Fix: SponsorCheck.targets flattens metadata into scalar properties first
        // (`@(Items->'%(M)')`), which kills the batching. Same fix in ConsumerVerifier.targets — see
        // ConsumerBuildTests.CpmConsumer_LicenseMetadataOnPackageVersion_PassesWithoutBatchingError.
        var feed = await ThePackageBuilder.EnsureBuilt("ThePackageCpm");
        var nupkg = Directory.GetFiles(feed, "ThePackageCpm.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entries = zip.Entries.Select(e => e.FullName).ToList();
        await Assert.That(entries).Contains("build/ThePackageCpm.targets");
        await Assert.That(entries).Contains("build/SponsorCheck.SponsorHashes.txt");
    }

    [Test]
    public async Task OwnerMode_GeneratesOwnerVerifierTargets()
    {
        // ThePackageOwnerMode sets SponsorOwner="acme", so the bundler must emit the owner template
        // (reads global MSBuild properties + bakes in the owner id) rather than the per-package
        // template. The owner-mode license check pulls from $(GitHubSponsorAccount) etc., not from
        // per-PackageReference metadata. The template DOES still query @(PackageReference) for the
        // project-reference coverage responders — that's a separate concern (skip transitive
        // verification when a sibling ProjectReference covers the package directly).
        var feed = await ThePackageBuilder.EnsureBuilt("ThePackageOwnerMode");
        var nupkg = Directory.GetFiles(feed, "ThePackageOwnerMode.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.GetEntry("build/ThePackageOwnerMode.targets")!;
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        await Assert.That(content).Contains("VerifySponsorshipTask");
        await Assert.That(content).Contains("$(GitHubSponsorAccount)");
        // Package-scoped: owner mode emits one verifier per package, so an unscoped name would be
        // shared by every package from this owner — see GeneratedVerifiers_ShareNoPropertyNames.
        // The scope carries a hash suffix, so match around it rather than pinning the rendered id.
        await Assert.That(content).Contains("_OwnerId>acme<");
        await Assert.That(content).Contains("_SponsorCheck_ThePackageOwnerMode_");
        // The license-check task call must not pull from per-package metadata under owner mode.
        await Assert.That(content).DoesNotContain("GitHubFromVer");
        await Assert.That(content).DoesNotContain("IgnoredFromVer");
    }

    [Test]
    public async Task BundledTargetsReferencesRightAssembly()
    {
        var feed = await ThePackageBuilder.EnsureBuilt();
        var nupkg = Directory.GetFiles(feed, "ThePackage.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.GetEntry("build/ThePackage.targets")!;
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        await Assert.That(content).Contains("VerifySponsorshipTask");
        await Assert.That(content).Contains("_SponsorCheck_Verify_ThePackage");
    }

    [Test]
    public async Task BundledTargetsScopeTaskNameToSponsorCheckVersion()
    {
        // MSBuild's task registry is keyed by task name — not by assembly path, identity, or version —
        // and the first UsingTask to claim a name serves every invocation of it in the project. Under
        // the bare name VerifySponsorshipTask, a consumer referencing two packages that each bundle a
        // different SponsorCheck version got one task instance for both verifiers, and the build died
        // with MSB4064 as soon as the newer verifier passed a parameter the older task didn't declare.
        // Regression guard: the packed verifier must bind a version-scoped name.
        var feed = await ThePackageBuilder.EnsureBuilt();
        var nupkg = Directory.GetFiles(feed, "ThePackage.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.GetEntry("build/ThePackage.targets")!;
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();

        var taskName = Regex.Match(content, @"TaskName=""([^""]+)""").Groups[1].Value;
        await Assert.That(taskName).Matches(@"^VerifySponsorshipTask_\d+_\d+_\d+");
        // The task element must call the same scoped name, not the bare one it used to.
        await Assert.That(Regex.IsMatch(content, $@"<{taskName}\s")).IsTrue();
        await Assert.That(Regex.IsMatch(content, @"<VerifySponsorshipTask\s")).IsFalse();
    }

    [Test]
    public async Task SeverityOverrides_BundledIntoNupkg()
    {
        // ThePackageOverridden declares NoLicenseSpecifiedSeverityOverride="warning" and
        // LicenseIgnoredSeverityOverride="error" on its SponsorCheck reference. The bundler
        // should write the resolved pairs to build/SponsorCheck.SeverityOverrides.txt — that's
        // what the verifier reads at consumer build time.
        var feed = await ThePackageBuilder.EnsureBuilt("ThePackageOverridden");
        var nupkg = Directory.GetFiles(feed, "ThePackageOverridden.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.GetEntry("build/SponsorCheck.SeverityOverrides.txt")!;
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        // Each override metadatum applies to the per-package code, its CPM sibling, and its owner-mode
        // sibling, so the bundled file carries three entries per author-supplied override.
        string[] expected = ["SC001=warning", "SC002=warning", "SC021=warning", "SC005=error", "SC006=error", "SC023=error"];
        var lines = content.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        await Assert.That(lines).IsEquivalentTo(expected);
    }

    [Test]
    public async Task MessageOverrides_BundledIntoNupkg()
    {
        // ThePackageOverridden also declares NoLicenseSpecified/LicenseIgnoredMessageOverride —
        // the JSON sidecar must contain the verbatim author-supplied strings.
        var feed = await ThePackageBuilder.EnsureBuilt("ThePackageOverridden");
        var nupkg = Directory.GetFiles(feed, "ThePackageOverridden.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.GetEntry("build/SponsorCheck.MessageOverrides.json")!;
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        await Assert.That(content).Contains("Please sponsor ThePackageOverridden before using.");
        await Assert.That(content).Contains("You agreed not to free-ride this library.");
    }

    [Test]
    public async Task SeverityOverrides_AbsentOnUnoverriddenPackage()
    {
        // The bundler always writes the sidecar (for determinism/path resolution) but it's empty
        // when no override metadata is declared.
        var feed = await ThePackageBuilder.EnsureBuilt();
        var nupkg = Directory.GetFiles(feed, "ThePackage.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.GetEntry("build/SponsorCheck.SeverityOverrides.txt")!;
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        await Assert.That(content.Trim()).IsEqualTo("");
    }

    [Test]
    public async Task MessageOverrides_EmptyJsonOnUnoverriddenPackage()
    {
        var feed = await ThePackageBuilder.EnsureBuilt();
        var nupkg = Directory.GetFiles(feed, "ThePackage.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.GetEntry("build/SponsorCheck.MessageOverrides.json")!;
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        await Assert.That(content.Trim()).IsEqualTo("{}");
    }

    [Test]
    public async Task NoPlatformAccount_FailsPackWithSC101()
    {
        // ThePackageNoPlatform references SponsorCheck without any <Platform>Account metadata.
        // The bundler must fail-fast with SC101 before any platform fetch is attempted.
        var result = await ThePackageBuilder.TryPack("ThePackageNoPlatform");
        await Assert.That(result.ExitCode).IsNotEqualTo(0).Because(result.Combined);
        await Assert.That(result.Combined).Contains("SC101");
        await Assert.That(result.Combined).Contains("at least one platform account metadata");
    }

    [Test]
    public async Task MissingCredential_FailsPackWithSC102()
    {
        // ThePackageMissingCredential declares GitHubSponsorsAccount but supplies no token.
        // Pack without the override list so the real platform fetch is attempted, and force
        // GitHubToken="" so any ambient env-var doesn't satisfy the credential requirement.
        var result = await ThePackageBuilder.TryPack(
            "ThePackageMissingCredential",
            useOverrideList: false,
            extraProperties: new Dictionary<string, string>
            {
                ["GitHubToken"] = ""
            });
        await Assert.That(result.ExitCode).IsNotEqualTo(0).Because(result.Combined);
        await Assert.That(result.Combined).Contains("SC102");
        await Assert.That(result.Combined).Contains("GitHub Sponsors: API token required");
    }

    // The line FetchSponsorListTask logs each time it runs, at low importance, so a detailed log
    // says how many times a build went to the platform.
    const string fetchedOnce = "SponsorCheck: fetching the GitHubSponsors sponsor list of 'acmecorp' once for this build.";

    // The line BundleSponsorListTask logs when what it reports is that fetch's failure and not one
    // of its own.
    const string reportedShared = "SponsorCheck: reporting the failure of the GitHubSponsors fetch for 'acmecorp' made once for this build.";

    [Test]
    public async Task SharedFetch_SeveralPackagesInOneBuild_FetchOnce()
    {
        // Three packages that sponsor-check the same account, packed in one build. The bundler runs
        // in each, but the platform is asked once: the fetch is a build of SponsorCheck's own targets
        // file, and MSBuild serves that one result to every project.
        //
        // No token, as in MissingCredential_FailsPackWithSC102, so the fetch fails before making a
        // request and the suite stays off the network. That is still the whole mechanism: the fetch
        // runs once, and what it found reaches every project. One of the three is multi-targeted,
        // which packs from buildMultiTargeting\SponsorCheck.targets where the others use build\.
        var (result, _) = await ThePackageBuilder.TryPackToFeed(
            "SharedFetch",
            useOverrideList: false,
            extraProperties: new Dictionary<string, string>
            {
                ["GitHubToken"] = ""
            },
            projectFile: "SharedFetch.slnx",
            verbosity: "detailed");

        await Assert.That(result.ExitCode).IsNotEqualTo(0).Because(result.Combined);
        await Assert.That(Occurrences(result.Combined, fetchedOnce)).IsEqualTo(1).Because(result.Combined);

        // And all three took what that one fetch found, where each would otherwise have gone on to
        // fetch for itself and failed the same way.
        await Assert.That(Occurrences(result.Combined, reportedShared)).IsEqualTo(3).Because(result.Combined);

        // Each project still reports the failure itself, with the code its own fetch raises.
        var failures = result.Combined
            .Split('\n')
            .Where(_ => _.Contains("error SC102"))
            .ToList();
        foreach (var project in new[] {"PackageOne.csproj", "PackageTwo.csproj", "PackageMulti.csproj"})
        {
            await Assert.That(failures.Any(_ => _.Contains(project))).IsTrue().Because($"{project} should report SC102:\n{result.Combined}");
        }
    }

    [Test]
    public async Task SharedFetch_NotAskedForWithAnOverrideList()
    {
        // An override list is a file the bundler reads, so there is nothing to share and the build
        // of SponsorCheck's targets file never starts.
        var (result, _) = await ThePackageBuilder.TryPackToFeed("ThePackage", verbosity: "detailed");

        await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Combined);
        await Assert.That(result.Combined).DoesNotContain("_SponsorCheck_FetchSponsorList");
    }

    [Test]
    public async Task SharedFetch_DoesNotHandTheTokensToTheCall()
    {
        // The shared fetch is an <MSBuild> call, and that task prints every property it is handed
        // ("Global Properties:", then Name=Value) at detailed verbosity, wherever the value came
        // from. So the tokens are not among them: the fetch reads them as the bundler does, from
        // properties of the same name.
        //
        // This is about that one place. MSBuild prints a value it expands from the environment
        // itself, at the same verbosity and whether or not the fetch is shared, which is why the
        // assertion is on the Name=Value form the call would add and not on the token alone. The
        // token arrives as an environment variable for the same reason: on the command line it
        // would be in the echoed arguments in exactly that form. It is a Polar token because
        // nothing in the fixture asks Polar anything, so the value is never sent anywhere.
        const string token = "not-a-real-token-0123456789";
        var (result, _) = await ThePackageBuilder.TryPackToFeed(
            "SharedFetch",
            useOverrideList: false,
            extraProperties: new Dictionary<string, string>
            {
                ["GitHubToken"] = ""
            },
            projectFile: "SharedFetch.slnx",
            verbosity: "detailed",
            environment: new Dictionary<string, string>
            {
                ["PolarToken"] = token
            });

        await Assert.That(Occurrences(result.Combined, fetchedOnce)).IsEqualTo(1).Because(result.Combined);
        // The properties the call does pass are printed, which is what makes the absence mean something.
        await Assert.That(result.Combined).Contains("_SponsorCheck_FetchGitHub=acmecorp");
        await Assert.That(result.Combined).DoesNotContain($"PolarToken={token}");
    }

    [Test]
    public async Task SharedFetch_YearlyPrices_ReachTheCallAndTheBundler()
    {
        // GitHubSponsorsYearlyPrices on each SponsorCheck reference (the fixtures read it from
        // FixtureYearlyPrices). It decides which one-time sponsors are in the list, so it is part of
        // what the fetch is asked and of what each project checks before taking the result. Written
        // out of order: the result records the canonical form, and every project still takes it.
        // The call prints the value escaped, as it passes it.
        var (result, _) = await ThePackageBuilder.TryPackToFeed(
            "SharedFetch",
            useOverrideList: false,
            extraProperties: new Dictionary<string, string>
            {
                ["GitHubToken"] = "",
                ["FixtureYearlyPrices"] = "1200%3B60"
            },
            projectFile: "SharedFetch.slnx",
            verbosity: "detailed");

        await Assert.That(result.Combined).Contains("_SponsorCheck_FetchGitHubYearlyPrices=1200%3b60");
        await Assert.That(Occurrences(result.Combined, fetchedOnce)).IsEqualTo(1).Because(result.Combined);
        await Assert.That(Occurrences(result.Combined, reportedShared)).IsEqualTo(3).Because(result.Combined);
    }

    [Test]
    public async Task YearlyPrices_ThatDoNotParse_FailThePackWithSC110()
    {
        var (result, _) = await ThePackageBuilder.TryPackToFeed(
            "SharedFetch",
            useOverrideList: false,
            extraProperties: new Dictionary<string, string>
            {
                ["GitHubToken"] = "",
                ["FixtureYearlyPrices"] = "60%3B1%2C200"
            },
            projectFile: "SharedFetch.slnx",
            verbosity: "detailed");

        await Assert.That(result.ExitCode).IsNotEqualTo(0).Because(result.Combined);
        await Assert.That(result.Combined).Contains("error SC110");
        await Assert.That(result.Combined).Contains("contains '1,200', which is not a positive whole number of dollars");
        // Nothing is fetched for a pack that is going to fail.
        await Assert.That(Occurrences(result.Combined, fetchedOnce)).IsEqualTo(0).Because(result.Combined);
        await Assert.That(result.Combined).DoesNotContain("error SC102");
    }

    static int Occurrences(string haystack, string needle)
    {
        var count = 0;
        var index = haystack.IndexOf(needle, StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = haystack.IndexOf(needle, index + needle.Length, StringComparison.Ordinal);
        }

        return count;
    }

    [Test]
    public async Task PullRequestBuild_SkipsBundling()
    {
        // On PR CI the platform credential is normally unavailable, so rather than failing SC102 the
        // bundler is skipped and the package packs cleanly without the verifier. Simulate a PR via
        // the AppVeyor signal — MSBuild reads the env-var-named property directly.
        // forceBundleInPullRequest:false so the suite's hermeticity guard doesn't re-enable bundling.
        var (result, feed) = await ThePackageBuilder.TryPackToFeed(
            "ThePackage",
            extraProperties: new Dictionary<string, string>
            {
                ["APPVEYOR_PULL_REQUEST_NUMBER"] = "7"
            },
            forceBundleInPullRequest: false);

        await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Combined);
        await Assert.That(result.Combined).Contains("skipping sponsor-list bundling");

        var nupkg = Directory.GetFiles(feed, "ThePackage.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entries = zip.Entries.Select(_ => _.FullName).ToList();
        // No verifier, no bundled sponsor data, no tasks/ DLLs — all live inside the skipped target.
        await Assert.That(entries.Any(_ => _ == "build/ThePackage.targets")).IsFalse();
        await Assert.That(entries.Any(_ => _.StartsWith("build/SponsorCheck."))).IsFalse();
        await Assert.That(entries.Any(_ => _.StartsWith("tasks/"))).IsFalse();
    }

    [Test]
    public async Task PullRequestBuild_OverrideForcesBundling()
    {
        // <SponsorCheckBundleInPullRequest>true</> opts back in: the bundler runs even on a PR, so
        // the verifier and bundled sponsor data are present exactly as on a normal build.
        var (result, feed) = await ThePackageBuilder.TryPackToFeed(
            "ThePackage",
            extraProperties: new Dictionary<string, string>
            {
                ["APPVEYOR_PULL_REQUEST_NUMBER"] = "7"
            },
            forceBundleInPullRequest: true);

        await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Combined);

        var nupkg = Directory.GetFiles(feed, "ThePackage.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entries = zip.Entries.Select(_ => _.FullName).ToList();
        await Assert.That(entries).Contains("build/ThePackage.targets");
        await Assert.That(entries).Contains("build/SponsorCheck.SponsorHashes.txt");
    }

    [Test]
    public async Task SeverityOverrides_InvalidValue_FailsPackWithSC104()
    {
        // ThePackageBadOverride declares NoLicenseSpecifiedSeverityOverride="critical" — not a
        // recognized severity. Pack should fail with SC104, naming the offending metadata.
        var result = await ThePackageBuilder.TryPack("ThePackageBadOverride");
        await Assert.That(result.ExitCode).IsNotEqualTo(0).Because(result.Combined);
        await Assert.That(result.Combined).Contains("SC104");
        await Assert.That(result.Combined).Contains("NoLicenseSpecifiedSeverityOverride");
        await Assert.That(result.Combined).Contains("critical");
    }

    [Test]
    public async Task Exemptions_BundledIntoNupkg()
    {
        // ThePackageWithExemptions declares two <SponsorExemption> items. The bundler must write
        // them into build/SponsorCheck.Exemptions.json as JSON with the publisher's verbatim text.
        var feed = await ThePackageBuilder.EnsureBuilt("ThePackageWithExemptions");
        var nupkg = Directory.GetFiles(feed, "ThePackageWithExemptions.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.GetEntry("build/SponsorCheck.Exemptions.json")!;
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        await Assert.That(content).Contains("Consulting");
        await Assert.That(content).Contains("Organizations that have engaged");
        await Assert.That(content).Contains("SmallRevenue");
        await Assert.That(content).Contains("US$10,000");
    }

    [Test]
    public async Task Exemptions_OwnerMode_BundledIntoNupkg()
    {
        var feed = await ThePackageBuilder.EnsureBuilt("ThePackageOwnerModeWithExemptions");
        var nupkg = Directory.GetFiles(feed, "ThePackageOwnerModeWithExemptions.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.GetEntry("build/SponsorCheck.Exemptions.json")!;
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        await Assert.That(content).Contains("Consulting");
        await Assert.That(content).Contains("SmallRevenue");
    }

    [Test]
    public async Task Exemptions_MaxTermMonths_BundledIntoNupkg()
    {
        var feed = await ThePackageBuilder.EnsureBuilt("ThePackageWithExemptions");
        var nupkg = Directory.GetFiles(feed, "ThePackageWithExemptions.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.GetEntry("build/SponsorCheck.Exemptions.json")!;
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        // The cap has to survive into the nupkg — it is the only place the verifier can learn it.
        await Assert.That(content).Contains("\"maxTermMonths\": 3");
        // Uncapped exemptions carry no cap key at all rather than an explicit null.
        var uncapped = content[content.IndexOf("\"Consulting\"", StringComparison.Ordinal)..content.IndexOf("\"Evaluation\"", StringComparison.Ordinal)];
        await Assert.That(uncapped).DoesNotContain("maxTermMonths");
    }

    [Test]
    public async Task Exemptions_InvalidMaxTermMonths_FailsPackWithSC106()
    {
        var result = await ThePackageBuilder.TryPack("ThePackageBadMaxTermMonths");
        await Assert.That(result.ExitCode).IsNotEqualTo(0).Because(result.Combined);
        await Assert.That(result.Combined).Contains("SC106");
        await Assert.That(result.Combined).Contains("MaxTermMonths");
    }

    [Test]
    public async Task Exemptions_EmptyJsonOnPackageWithoutExemptions()
    {
        // The sidecar is always written (for deterministic packaging) — empty object when
        // no <SponsorExemption> items were declared.
        var feed = await ThePackageBuilder.EnsureBuilt();
        var nupkg = Directory.GetFiles(feed, "ThePackage.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.GetEntry("build/SponsorCheck.Exemptions.json")!;
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var content = await reader.ReadToEndAsync();
        await Assert.That(content.Trim()).IsEqualTo("{}");
    }

    [Test]
    public async Task Exemptions_HiddenFromSolutionExplorer()
    {
        // <SponsorExemption Include="SmallRevenue" ... /> names an exemption — the Include is not a
        // file path. Solution Explorer renders every project item as a file node, so without a
        // Visible=false default the exemption names show up in the tree as missing files. The
        // default is an ItemDefinitionGroup in build/SponsorCheck.targets, which NuGet imports at
        // the *bottom* of the project; item definitions are evaluated in an earlier pass than
        // items, so it still reaches exemptions declared in the csproj body above the import.
        // An author who sets Visible explicitly keeps their value.
        var workDir = TestEnvironment.MakeWorkDir();
        var targets = Path.Combine(TestEnvironment.RepoRoot, "src", "SponsorCheck", "build", "SponsorCheck.targets");
        var project = Path.Combine(workDir, "exemptions.proj");
        await File.WriteAllTextAsync(
            project,
            $"""
             <Project>
               <ItemGroup>
                 <SponsorExemption Include="SmallRevenue" Message="Consumers under US$10,000 annual gross revenue are exempt." />
                 <SponsorExemption Include="Explicit" Message="Author opted this one back into the tree." Visible="true" />
               </ItemGroup>
               <Import Project="{targets}" />
               <Target Name="Show">
                 <Message Importance="high" Text="@(SponsorExemption->'%(Identity)=%(Visible)')" />
               </Target>
             </Project>
             """);

        var result = await DotnetCliRunner.RunMsBuild(project, "Show");
        await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Combined);
        await Assert.That(result.Combined).Contains("SmallRevenue=false");
        await Assert.That(result.Combined).Contains("Explicit=true");
    }

    [Test]
    public async Task Exemptions_InvalidDefinition_FailsPackWithSC106()
    {
        // ThePackageBadExemption declares <SponsorExemption Include="Consulting" Message="" />
        // — empty Message must trip SC106 at pack time.
        var result = await ThePackageBuilder.TryPack("ThePackageBadExemption");
        await Assert.That(result.ExitCode).IsNotEqualTo(0).Because(result.Combined);
        await Assert.That(result.Combined).Contains("SC106");
        await Assert.That(result.Combined).Contains("Consulting");
    }
    [Test]
    public async Task GeneratedVerifiers_ShareNoPropertyNames()
    {
        // MSBuild properties are global and each verifier is imported into the same project, so a
        // name defined by two of them is written twice and the last import wins for both. Every
        // property a verifier defines therefore has to be scoped to what it verifies.
        //
        // The unscoped ones used to be the paths: a project referencing two SponsorCheck packages
        // had both verifiers reading one package's sponsor list, exemptions and task assembly. The
        // same clobbered TasksDir reached the authoring side, where the pack copies
        // $(TasksDir)netstandard2.0\*.dll into the nupkg — so a package could ship the SponsorCheck
        // its *dependency* bundled while its own restore was correct, failing only for consumers.
        // Two owner-mode packages from the same owner: owner mode still emits one verifier per
        // package, so scoping the paths by owner would leave these two sharing them.
        var feed = await ThePackageBuilder.EnsureBuiltCombined("ThePackageOwnerMode", "ThePackageOwnerModeTransitive");

        var first = PropertyNames(feed, "ThePackageOwnerMode");
        var second = PropertyNames(feed, "ThePackageOwnerModeTransitive");

        await Assert.That(first).IsNotEmpty();
        await Assert.That(second).IsNotEmpty();

        // The run-once guard is the one name they are meant to share: it is what makes N
        // packages from one owner verify once instead of N times.
        var shared = first.Intersect(second).ToList();
        await Assert.That(shared.Count).IsEqualTo(1);
        await Assert.That(shared[0]).StartsWith("_SponsorCheck_OwnerVerified_");
    }

    [Test]
    public async Task PrivateSponsorMaxTermMonths_BakedIntoGeneratedTargets()
    {
        // The cap rides in the generated verifier rather than a sidecar, so the substitution is
        // the only thing carrying it to the consumer. An unsubstituted placeholder would silently
        // fall the verifier back to the default and lose the publisher's setting.
        var feed = await ThePackageBuilder.EnsureBuilt("ThePackagePrivateSponsorCap");
        var targets = GeneratedTargets(feed, "ThePackagePrivateSponsorCap");
        // The property name is package-scoped with a hash suffix, so match on the tail plus value.
        await Assert.That(targets).Contains("_PrivateSponsorMaxTermMonths>6<");
        await Assert.That(targets).DoesNotContain("__SC_PRIVATE_MAX_MONTHS_RAW__");
    }

    [Test]
    public async Task PrivateSponsorMaxTermMonths_DefaultsWhenUnset()
    {
        var feed = await ThePackageBuilder.EnsureBuilt();
        var targets = GeneratedTargets(feed, "ThePackage");
        await Assert.That(targets).Contains("_PrivateSponsorMaxTermMonths>12<");
    }

    // The full text of a package's generated verifier targets.
    static string GeneratedTargets(string feed, string packageId)
    {
        var nupkg = Directory.GetFiles(feed, $"{packageId}.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.Entries.Single(_ => _.FullName.EndsWith($"/{packageId}.targets", StringComparison.Ordinal));
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    // The property names a package's generated verifier defines.
    static List<string> PropertyNames(string feed, string packageId)
    {
        var nupkg = Directory.GetFiles(feed, $"{packageId}.*.nupkg").Single();
        using var zip = ZipFile.OpenRead(nupkg);
        var entry = zip.Entries.Single(_ => _.FullName.EndsWith($"/{packageId}.targets", StringComparison.Ordinal));
        using var reader = new StreamReader(entry.Open());
        var targets = reader.ReadToEnd();

        return Regex.Matches(targets, @"<(_SponsorCheck_[A-Za-z0-9_]*)>")
            .Select(_ => _.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}
