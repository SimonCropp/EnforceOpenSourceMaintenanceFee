// Fetches the sponsor list of each platform account once for a whole build.
//
// The bundler runs in every packable project and used to call the platform API in each: a repo of
// twenty packages asked the same question twenty times per pack, and drew all twenty from one
// rate-limit budget. SponsorCheck.targets now has each project <MSBuild>-call a target in that
// same file to do the fetch, and MSBuild caches a build result per (project file, global
// properties, targets) in the scheduler, so the first project's call runs this task and every
// other project in the build, on whatever node, is served its result.
//
// It never fails and never logs an error or a warning. What goes wrong here is reported by each
// project that asked, with the code and text its own fetch would have produced, so a failure
// travels back as a result (see SharedFetchResult) instead of being raised where no project owns
// it. A bare task name is safe for the reason BundleSponsorListTask's is: a project references
// one SponsorCheck version.
public sealed class FetchSponsorListTask :
    Microsoft.Build.Utilities.Task
{
    public string GitHubSponsorsAccount { get; set; } = "";
    public string OpenCollectiveAccount { get; set; } = "";
    public string PolarAccount { get; set; } = "";

    // The unmerged GitHubSponsorsYearlyPrices, like the accounts. A list that does not parse fails
    // the bundler with SC110 before it looks at a shared result, so the GitHub fetch is skipped
    // rather than spent on a pack that is going to fail.
    public string GitHubSponsorsYearlyPrices { get; set; } = "";

    public string GitHubToken { get; set; } = "";
    public string OpenCollectiveToken { get; set; } = "";
    public string PolarToken { get; set; } = "";
    public string UserSecretsId { get; set; } = "";

    [Output]
    public ITaskItem[] Fetched { get; set; } = [];

    public override bool Execute()
    {
        var userSecrets = LoadUserSecrets();
        var results = new List<ITaskItem>();
        Fetch("GitHubSponsors", GitHubSponsorsAccount, GitHubToken);
        Fetch("OpenCollective", OpenCollectiveAccount, OpenCollectiveToken);
        Fetch("Polar", PolarAccount, PolarToken);
        Fetched = [.. results];
        return true;

        void Fetch(string platformId, string account, string explicitToken)
        {
            if (string.IsNullOrWhiteSpace(account))
            {
                return;
            }

            var owner = account.Trim();
            var platform = PlatformRegistry.Get(platformId);
            if (platform is GitHubSponsorsPlatform)
            {
                if (!GitHubYearlyPrices.TryParse(GitHubSponsorsYearlyPrices, out var yearlyPrices, out _))
                {
                    Log.LogMessage(MessageImportance.Low, $"SponsorCheck: {GitHubYearlyPrices.AuthorMetadataName}='{GitHubSponsorsYearlyPrices}' does not parse, so the {platform.Id} sponsor list is not fetched for the build; each project reports it.");
                    return;
                }

                platform = SponsorFetch.Configure(platform, yearlyPrices);
            }

            var tokens = BundleSponsorListTask.ResolveTokens(platformId, explicitToken, userSecrets);
            Log.LogMessage(MessageImportance.Low, $"SponsorCheck: fetching the {platform.Id} sponsor list of '{owner}' once for this build.");
            var result = SharedFetchResult.Run(platform, owner, tokens, Log).GetAwaiter().GetResult();
            if (result.Failure != null)
            {
                Log.LogMessage(
                    MessageImportance.Low,
                    $"SponsorCheck: the {platform.Id} fetch failed ({result.Failure.Message.Split('\n')[0]}); each project that asked for it reports the failure.");
            }

            results.Add(result.ToItem());
        }
    }

    // A secrets file that cannot be read is not reported from here: every project reads the same
    // file to work out its own credentials and raises SC103 itself.
    IReadOnlyDictionary<string, string> LoadUserSecrets()
    {
        if (string.IsNullOrWhiteSpace(UserSecretsId))
        {
            return new Dictionary<string, string>();
        }

        try
        {
            return UserSecretsReader.Read(UserSecretsId);
        }
        catch (Exception exception)
        {
            Log.LogMessage(MessageImportance.Low, $"SponsorCheck: could not read user-secrets at '{UserSecretsReader.ResolvePath(UserSecretsId)}': {exception.Message}");
            return new Dictionary<string, string>();
        }
    }
}
