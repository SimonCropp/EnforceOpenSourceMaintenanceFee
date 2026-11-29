public class GitHubSponsorsPlatformTests
{
    [Test]
    public async Task LiveLookup()
    {
        var tokens = LiveTokenResolver.ResolveAllOrSkip("GitHubToken", "SponsorCheck:GitHubToken", "GitHub Sponsors");
        var log = new TaskLoggingHelperFor(new StubBuildEngine());
        var platform = new GitHubSponsorsPlatform();
        var sponsors = await LivePlatformFetcher.FetchWithCandidateTokens(platform, "SimonCropp", tokens, log);
        await Assert.That(sponsors).IsNotNull();
    }


    [Test]
    public async Task UserSponsors()
    {
        var json = """
        {
          "data": {
            "user": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "2024-01-15T10:00:00Z",
                    "sponsorEntity": { "__typename": "User", "login": "alice" }
                  },
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "2024-02-15T10:00:00Z",
                    "sponsorEntity": { "__typename": "Organization", "login": "acmecorp" }
                  }
                ]
              }
            },
            "organization": null
          }
        }
        """;
        var page = GitHubSponsorsPlatform.ParseResponse(json);
        await Assert.That(page.UserExists).IsTrue();
        await Assert.That(page.OrgExists).IsFalse();
        await Assert.That(page.UserSponsorships.Select(_ => _.Login)).Contains("alice");
        await Assert.That(page.UserSponsorships.Select(_ => _.Login)).Contains("acmecorp");
        await Assert.That(page.UserHasNextPage).IsFalse();
    }

    [Test]
    public async Task OrgSponsors()
    {
        var json = """
        {
          "data": {
            "user": null,
            "organization": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": true, "endCursor": "abc" },
                "nodes": [
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "2024-03-01T00:00:00Z",
                    "sponsorEntity": { "__typename": "User", "login": "bob" }
                  }
                ]
              }
            }
          }
        }
        """;
        var page = GitHubSponsorsPlatform.ParseResponse(json);
        await Assert.That(page.OrgExists).IsTrue();
        await Assert.That(page.UserExists).IsFalse();
        await Assert.That(page.OrgSponsorships.Select(_ => _.Login)).Contains("bob");
        await Assert.That(page.OrgHasNextPage).IsTrue();
        await Assert.That(page.OrgEndCursor).IsEqualTo("abc");
    }

    [Test]
    public async Task NeitherExists()
    {
        var json = """
                   {
                     "data": {
                       "user": null,
                       "organization": null
                     }
                   }
                   """;
        var page = GitHubSponsorsPlatform.ParseResponse(json);
        await Assert.That(page.UserExists).IsFalse();
        await Assert.That(page.OrgExists).IsFalse();
    }

    [Test]
    public void GraphQLErrorsThrow()
    {
        var json = """
                   {
                     "errors": [
                       { "message": "Bad credentials" }
                     ]
                   }
                   """;
        Assert.Throws<MaintenanceFeeException>(() => GitHubSponsorsPlatform.ParseResponse(json));
    }

    [Test]
    public async Task NotFoundOnOrganizationPathIsIgnoredWhenUserResolves()
    {
        var json = """
        {
          "data": {
            "user": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "2024-01-15T10:00:00Z",
                    "sponsorEntity": { "__typename": "User", "login": "alice" }
                  }
                ]
              }
            },
            "organization": null
          },
          "errors": [
            {
              "type": "NOT_FOUND",
              "path": [ "organization" ],
              "locations": [ { "line": 8, "column": 3 } ],
              "message": "Could not resolve to an Organization with the login of 'someuser'."
            }
          ]
        }
        """;
        var page = GitHubSponsorsPlatform.ParseResponse(json);
        await Assert.That(page.UserExists).IsTrue();
        await Assert.That(page.OrgExists).IsFalse();
        await Assert.That(page.UserSponsorships.Select(_ => _.Login)).Contains("alice");
    }

    [Test]
    public async Task NotFoundOnUserPathIsIgnoredWhenOrganizationResolves()
    {
        var json = """
        {
          "data": {
            "user": null,
            "organization": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "2024-01-15T10:00:00Z",
                    "sponsorEntity": { "__typename": "User", "login": "bob" }
                  }
                ]
              }
            }
          },
          "errors": [
            {
              "type": "NOT_FOUND",
              "path": [ "user" ],
              "message": "Could not resolve to a User with the login of 'someorg'."
            }
          ]
        }
        """;
        var page = GitHubSponsorsPlatform.ParseResponse(json);
        await Assert.That(page.OrgExists).IsTrue();
        await Assert.That(page.UserExists).IsFalse();
        await Assert.That(page.OrgSponsorships.Select(_ => _.Login)).Contains("bob");
    }

    [Test]
    public void NonNotFoundErrorStillThrows()
    {
        var json = """
        {
          "errors": [
            { "type": "NOT_FOUND", "path": [ "organization" ], "message": "..." },
            { "type": "FORBIDDEN", "path": [ "user" ], "message": "Resource not accessible by integration" }
          ]
        }
        """;
        Assert.Throws<MaintenanceFeeException>(() => GitHubSponsorsPlatform.ParseResponse(json));
    }

    [Test]
    public async Task ClassicPatForbiddenSurfacesActionableError()
    {
        var json = """
        {
          "errors": [
            {
              "type": "FORBIDDEN",
              "path": [ "organization" ],
              "extensions": { "saml_failure": false },
              "locations": [ { "line": 8, "column": 3 } ],
              "message": "`VerifyTests` forbids access via a personal access token (classic). Please use a GitHub App, OAuth App, or a personal access token with fine-grained permissions."
            }
          ]
        }
        """;
        var ex = Assert.Throws<MaintenanceFeeException>(() => GitHubSponsorsPlatform.ParseResponse(json));
        await Assert.That(ex.Message).Contains("VerifyTests");
        await Assert.That(ex.Message).Contains("classic PAT");
        await Assert.That(ex.Message).Contains("re-enable classic-PAT access");
    }

    [Test]
    public async Task InsufficientScopesSurfacesActionableError()
    {
        // sponsorshipsAsMaintainer's per-sponsorship fields (isActive, isOneTimePayment, createdAt)
        // require read:user even when the maintainer is an organization. A token with only read:org
        // returns INSUFFICIENT_SCOPES and the bundler should explain how to fix it.
        var json = """
        {
          "errors": [
            {
              "type": "INSUFFICIENT_SCOPES",
              "message": "Your token has not been granted the required scopes to execute this query. The 'isActive' field requires one of the following scopes: ['read:user'], but your token has only been granted the: ['read:org'] scopes."
            }
          ]
        }
        """;
        var ex = Assert.Throws<MaintenanceFeeException>(() => GitHubSponsorsPlatform.ParseResponse(json));
        await Assert.That(ex.Message).Contains("read:user");
        await Assert.That(ex.Message).Contains("sponsorshipsAsMaintainer");
    }

    [Test]
    public void NotFoundOnUnrelatedPathStillThrows()
    {
        var json = """
        {
          "errors": [
            { "type": "NOT_FOUND", "path": [ "viewer" ], "message": "..." }
          ]
        }
        """;
        Assert.Throws<MaintenanceFeeException>(() => GitHubSponsorsPlatform.ParseResponse(json));
    }

    [Test]
    public async Task MissingTokenThrowsTypedMissingCredentialException()
    {
        // GitHub's mandatory token check throws MissingCredentialException specifically (not the
        // base MaintenanceFeeException), so the bundler maps it to SC102. Unauthenticated GitHub
        // API calls hit a low rate limit and cause SC100 failures on shared CI IPs.
        var platform = new GitHubSponsorsPlatform();
        var log = new TaskLoggingHelperFor(new StubBuildEngine());

        MissingCredentialException? caught = null;
        try
        {
            await platform.FetchSponsorAccounts("acmecorp", token: null, log, Cancel.None);
        }
        catch (MissingCredentialException exception)
        {
            caught = exception;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(caught!.Message).Contains("GitHub Sponsors");
    }

    [Test]
    public async Task FetchSponsorAccounts_ToleratesNotFoundOnOrganizationPath()
    {
        var json = $$"""
        {
          "data": {
            "user": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "{{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}}",
                    "sponsorEntity": { "__typename": "User", "login": "alice" }
                  },
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "{{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}}",
                    "sponsorEntity": { "__typename": "Organization", "login": "acmecorp" }
                  }
                ]
              }
            },
            "organization": null
          },
          "errors": [
            { "type": "NOT_FOUND", "path": [ "organization" ], "message": "..." }
          ]
        }
        """;
        using var client = new HttpClient(new StubHandler(json));
        var platform = new GitHubSponsorsPlatform(client);
        var log = new TaskLoggingHelperFor(new StubBuildEngine());
        var sponsors = await platform.FetchSponsorAccounts("alice-the-user", token: "fake", log, Cancel.None);
        await Assert.That(sponsors).Contains("alice");
        await Assert.That(sponsors).Contains("acmecorp");
    }

    [Test]
    public async Task FetchSponsorAccounts_SendsTheQueryAndTheLogin()
    {
        // The tests reference the Release build of the task assembly, which is the trimmed one.
        // When the request body was an anonymous type handed to JsonSerializer, the trimmer
        // removed its getters, the body went out as "{}", and GitHub answered that no query was
        // specified. Nothing that only reads a canned response notices that.
        var capture = new RequestCapturingHandler("""{ "data": { "user": null, "organization": null } }""");
        using var client = new HttpClient(capture);
        var platform = new GitHubSponsorsPlatform(client);
        var log = new TaskLoggingHelperFor(new StubBuildEngine());

        try
        {
            await platform.FetchSponsorAccounts("alice-the-user", token: "fake", log, Cancel.None);
        }
        catch (MaintenanceFeeException)
        {
            // Neither a user nor an organization: the request is what is under test.
        }

        using var body = System.Text.Json.JsonDocument.Parse(capture.LastRequestBody!);
        var query = body.RootElement.GetProperty("query").GetString()!;
        await Assert.That(query).Contains("sponsorshipsAsMaintainer");
        // What a one-time payment is dated by.
        await Assert.That(query).Contains("tierSelectedAt");
        // What it paid, which decides whether it is a declared yearly price.
        await Assert.That(query).Contains("tier { monthlyPriceInCents }");
        var variables = body.RootElement.GetProperty("variables");
        await Assert.That(variables.GetProperty("login").GetString()).IsEqualTo("alice-the-user");
        await Assert.That(variables.GetProperty("cursor").ValueKind).IsEqualTo(System.Text.Json.JsonValueKind.Null);
    }

    [Test]
    public async Task IsValidAt_RecurringActive_Included()
    {
        var entry = new GitHubSponsorsPlatform.SponsorshipEntry(
            Login: "alice",
            IsOneTimePayment: false,
            IsActive: true,
            CreatedAt: new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            IsPrivate: false);
        await Assert.That(GitHubSponsorsPlatform.IsValidAt(entry, new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc))).IsTrue();
    }

    [Test]
    public async Task IsValidAt_RecurringInactive_Excluded()
    {
        // A cancelled recurring sponsor has isActive=false. activeOnly:false on the GraphQL side
        // surfaces them; the verifier must explicitly drop them so a lapsed sponsor doesn't ship
        // in the bundled hash list.
        var entry = new GitHubSponsorsPlatform.SponsorshipEntry(
            Login: "alice",
            IsOneTimePayment: false,
            IsActive: false,
            CreatedAt: new(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc),
            IsPrivate: false);
        await Assert.That(GitHubSponsorsPlatform.IsValidAt(entry, new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc))).IsFalse();
    }

    [Test]
    public async Task IsValidAt_OneTime_WithinOneMonth_Included()
    {
        // One-time sponsors are honoured for one month from the payment — pairs with the OSS author
        // setting "Set minimum amount" on the GitHub Sponsors tier so a one-time payment of at least
        // the min monthly tier value buys an effective month of sponsor status.
        var entry = new GitHubSponsorsPlatform.SponsorshipEntry(
            Login: "carol",
            IsOneTimePayment: true,
            IsActive: false,
            CreatedAt: new(2026, 5, 15, 0, 0, 0, DateTimeKind.Utc),
            IsPrivate: false);
        await Assert.That(GitHubSponsorsPlatform.IsValidAt(entry, new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc))).IsTrue();
    }

    [Test]
    public async Task IsValidAt_OneTime_OlderThanOneMonth_Excluded()
    {
        var entry = new GitHubSponsorsPlatform.SponsorshipEntry(
            Login: "carol",
            IsOneTimePayment: true,
            IsActive: false,
            CreatedAt: new(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
            IsPrivate: false);
        await Assert.That(GitHubSponsorsPlatform.IsValidAt(entry, new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc))).IsFalse();
    }

    [Test]
    public async Task IsValidAt_OneTime_AtExactlyOneMonth_Included()
    {
        // Boundary: createdAt + 30 days == now → still in. Excluding the boundary would silently
        // drop a sponsor on the very last day of their effective month.
        var createdAt = new DateTime(2026, 5, 2, 0, 0, 0, DateTimeKind.Utc);
        var entry = new GitHubSponsorsPlatform.SponsorshipEntry(
            Login: "carol",
            IsOneTimePayment: true,
            IsActive: false,
            CreatedAt: createdAt,
            IsPrivate: false);
        await Assert.That(GitHubSponsorsPlatform.IsValidAt(entry, createdAt + GitHubSponsorsPlatform.OneTimeWindow)).IsTrue();
    }

    // --- A one-time payment is dated by the latest payment ---

    static GitHubSponsorsPlatform.SponsorshipEntry OneTime(DateTime createdAt, DateTime? tierSelectedAt = null) =>
        new(
            Login: "carol",
            IsOneTimePayment: true,
            IsActive: false,
            CreatedAt: createdAt,
            IsPrivate: false,
            TierSelectedAt: tierSelectedAt);

    [Test]
    public async Task IsValidAt_OneTime_RepeatPayment_DatedByTheLatestPayment()
    {
        // A sponsor who pays again keeps the same sponsorship: createdAt stays at the first payment
        // and tierSelectedAt moves to the latest. Dated by createdAt, this sponsor would have been
        // dropped four years ago.
        var entry = OneTime(
            new(2022, 6, 24, 0, 0, 0, DateTimeKind.Utc),
            tierSelectedAt: new(2026, 5, 15, 0, 0, 0, DateTimeKind.Utc));
        await Assert.That(GitHubSponsorsPlatform.IsValidAt(entry, new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc))).IsTrue();
        await Assert.That(GitHubSponsorsPlatform.IsValidAt(entry, new(2026, 6, 16, 0, 0, 0, DateTimeKind.Utc))).IsFalse();
    }

    [Test]
    public async Task PaidAt_TierSelectedJustBeforeCreation_IsTheCreationTime()
    {
        // GitHub records a first payment's tier a second before the sponsorship itself.
        var createdAt = new DateTime(2025, 11, 18, 20, 22, 58, DateTimeKind.Utc);
        var entry = OneTime(createdAt, tierSelectedAt: createdAt.AddSeconds(-1));
        await Assert.That(entry.PaidAt).IsEqualTo(createdAt);
    }

    [Test]
    public async Task ParseResponse_ReadsTierSelectedAt()
    {
        var json = """
        {
          "data": {
            "user": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": false,
                    "isOneTimePayment": true,
                    "createdAt": "2022-06-24T17:49:55Z",
                    "tierSelectedAt": "2026-06-02T18:45:38Z",
                    "sponsorEntity": { "__typename": "User", "login": "carol" }
                  },
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "2024-01-15T10:00:00Z",
                    "sponsorEntity": { "__typename": "User", "login": "alice" }
                  }
                ]
              }
            },
            "organization": null
          }
        }
        """;
        var page = GitHubSponsorsPlatform.ParseResponse(json);
        var carol = page.UserSponsorships.Single(_ => _.Login == "carol");
        await Assert.That(carol.TierSelectedAt).IsEqualTo(new DateTime(2026, 6, 2, 18, 45, 38, DateTimeKind.Utc));
        await Assert.That(carol.PaidAt).IsEqualTo(new DateTime(2026, 6, 2, 18, 45, 38, DateTimeKind.Utc));
        // Not required: an entry without it parses, and is dated, as it was before it was read.
        var alice = page.UserSponsorships.Single(_ => _.Login == "alice");
        await Assert.That(alice.TierSelectedAt).IsNull();
        await Assert.That(alice.PaidAt).IsEqualTo(alice.CreatedAt);
    }

    [Test]
    public async Task ParseResponse_RefusedTierSelectedAt_FallsBackInsteadOfFailing()
    {
        // tierSelectedAt only moves a one-time payment's window later. If GitHub refuses it to the
        // viewer, the pack has to go on dating by createdAt rather than fail with SC100 for an
        // author whose sponsor list read fine before the field was asked for.
        var json = """
        {
          "data": {
            "user": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": false,
                    "isOneTimePayment": true,
                    "createdAt": "2026-05-15T00:00:00Z",
                    "tierSelectedAt": null,
                    "sponsorEntity": { "__typename": "User", "login": "carol" }
                  }
                ]
              }
            },
            "organization": null
          },
          "errors": [
            { "type": "FORBIDDEN", "path": [ "user", "sponsorshipsAsMaintainer", "nodes", 0, "tierSelectedAt" ], "message": "..." }
          ]
        }
        """;
        var page = GitHubSponsorsPlatform.ParseResponse(json);
        var carol = page.UserSponsorships.Single();
        await Assert.That(carol.PaidAt).IsEqualTo(new DateTime(2026, 5, 15, 0, 0, 0, DateTimeKind.Utc));
    }

    [Test]
    public async Task FetchSponsorAccounts_RepeatOneTimePayment_CountsFromTheLatestPayment()
    {
        // Both first paid three years ago. erin paid again ten days ago; frank never did.
        var firstPaid = DateTime.UtcNow.AddYears(-3);
        var paidAgain = DateTime.UtcNow.AddDays(-10);
        var json = $$"""
        {
          "data": {
            "user": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": false,
                    "isOneTimePayment": true,
                    "createdAt": "{{firstPaid:yyyy-MM-ddTHH:mm:ssZ}}",
                    "tierSelectedAt": "{{paidAgain:yyyy-MM-ddTHH:mm:ssZ}}",
                    "sponsorEntity": { "__typename": "User", "login": "erin" }
                  },
                  {
                    "isActive": false,
                    "isOneTimePayment": true,
                    "createdAt": "{{firstPaid:yyyy-MM-ddTHH:mm:ssZ}}",
                    "tierSelectedAt": "{{firstPaid:yyyy-MM-ddTHH:mm:ssZ}}",
                    "sponsorEntity": { "__typename": "User", "login": "frank" }
                  }
                ]
              }
            },
            "organization": null
          }
        }
        """;
        using var client = new HttpClient(new StubHandler(json));
        var platform = new GitHubSponsorsPlatform(client);
        var log = new TaskLoggingHelperFor(new StubBuildEngine());
        var sponsors = await platform.FetchSponsorAccounts("acmecorp", token: "fake", log, Cancel.None);
        await Assert.That(sponsors).Contains("erin");
        await Assert.That(sponsors).DoesNotContain("frank");
    }

    // --- Declared yearly prices ---
    //
    // GitHub Sponsors has no yearly tier, so a year paid up front is a one-time payment. It counts
    // for a year only when the author listed its amount in GitHubSponsorsYearlyPrices; nothing is
    // inferred from an amount that isn't listed. The prices here are Verify's monthly tiers ($5,
    // $20, $30, $100 by company size) times twelve.

    static GitHubYearlyPrices VerifyYearlyPrices()
    {
        GitHubYearlyPrices.TryParse("60;240;360;1200", out var prices, out _);
        return prices;
    }

    static GitHubSponsorsPlatform.SponsorshipEntry Paid(DateTime paidAt, int? priceInCents, bool oneTime = true) =>
        new(
            Login: "carol",
            IsOneTimePayment: oneTime,
            IsActive: !oneTime,
            CreatedAt: paidAt,
            IsPrivate: false,
            TierSelectedAt: paidAt,
            TierPriceInCents: priceInCents);

    [Test]
    [Arguments(6000)]
    [Arguments(24000)]
    [Arguments(36000)]
    [Arguments(120000)]
    public async Task IsValidAt_DeclaredYearlyPrice_LastsTheCalendarYear(int priceInCents)
    {
        var entry = Paid(new(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc), priceInCents);
        var prices = VerifyYearlyPrices();
        await Assert.That(GitHubSponsorsPlatform.PaysForAYear(entry, prices)).IsTrue();
        await Assert.That(GitHubSponsorsPlatform.IsValidAt(entry, prices, new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc))).IsTrue();
        await Assert.That(GitHubSponsorsPlatform.IsValidAt(entry, prices, new(2026, 12, 1, 0, 0, 1, DateTimeKind.Utc))).IsFalse();
    }

    [Test]
    [Arguments(500)]
    [Arguments(12000)]
    [Arguments(100000)]
    [Arguments(240000)]
    public async Task IsValidAt_UndeclaredAmount_IsOneMonthHoweverLarge(int priceInCents)
    {
        // $2,400 could be two years at $100 or forty at $5. It isn't on the list, so it is a month.
        var paidAt = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var entry = Paid(paidAt, priceInCents);
        var prices = VerifyYearlyPrices();
        await Assert.That(GitHubSponsorsPlatform.PaysForAYear(entry, prices)).IsFalse();
        await Assert.That(GitHubSponsorsPlatform.IsValidAt(entry, prices, paidAt + GitHubSponsorsPlatform.OneTimeWindow)).IsTrue();
        await Assert.That(GitHubSponsorsPlatform.IsValidAt(entry, prices, paidAt + GitHubSponsorsPlatform.OneTimeWindow + TimeSpan.FromSeconds(1))).IsFalse();
    }

    [Test]
    public async Task IsValidAt_NoPricesDeclared_EveryOneTimePaymentIsOneMonth()
    {
        var paidAt = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var entry = Paid(paidAt, 120000);
        await Assert.That(GitHubSponsorsPlatform.IsValidAt(entry, GitHubYearlyPrices.None, paidAt.AddDays(31))).IsFalse();
        await Assert.That(GitHubSponsorsPlatform.IsValidAt(entry, paidAt.AddDays(31))).IsFalse();
    }

    [Test]
    public async Task IsValidAt_NoTierOnTheSponsorship_IsOneMonth()
    {
        var paidAt = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var entry = Paid(paidAt, null);
        await Assert.That(GitHubSponsorsPlatform.IsValidAt(entry, VerifyYearlyPrices(), paidAt.AddDays(31))).IsFalse();
    }

    [Test]
    public async Task PaysForAYear_RecurringTierAtADeclaredPrice_IsNot()
    {
        // A $60-a-month tier is paid monthly and counts while it is active, like any other.
        var entry = Paid(new(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 6000, oneTime: false);
        await Assert.That(GitHubSponsorsPlatform.PaysForAYear(entry, VerifyYearlyPrices())).IsFalse();
    }

    [Test]
    public async Task ParseResponse_ReadsTheTierPrice()
    {
        var json = """
        {
          "data": {
            "user": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": false,
                    "isOneTimePayment": true,
                    "createdAt": "2026-06-02T18:45:38Z",
                    "tier": { "monthlyPriceInCents": 24000 },
                    "sponsorEntity": { "__typename": "User", "login": "carol" }
                  },
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "2024-01-15T10:00:00Z",
                    "sponsorEntity": { "__typename": "User", "login": "alice" }
                  }
                ]
              }
            },
            "organization": null
          }
        }
        """;
        var page = GitHubSponsorsPlatform.ParseResponse(json);
        await Assert.That(page.UserSponsorships.Single(_ => _.Login == "carol").TierPriceInCents).IsEqualTo(24000);
        await Assert.That(page.UserSponsorships.Single(_ => _.Login == "alice").TierPriceInCents).IsNull();
    }

    [Test]
    public async Task ParseResponse_RefusedTier_FallsBackInsteadOfFailing()
    {
        // The tier only lengthens a one-time payment's window. If GitHub refuses it to the viewer,
        // the pack has to go on with one month rather than fail with SC100.
        var json = """
        {
          "data": {
            "user": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": false,
                    "isOneTimePayment": true,
                    "createdAt": "2026-05-15T00:00:00Z",
                    "tier": null,
                    "sponsorEntity": { "__typename": "User", "login": "carol" }
                  }
                ]
              }
            },
            "organization": null
          },
          "errors": [
            { "type": "FORBIDDEN", "path": [ "user", "sponsorshipsAsMaintainer", "nodes", 0, "tier" ], "message": "..." }
          ]
        }
        """;
        var carol = GitHubSponsorsPlatform.ParseResponse(json).UserSponsorships.Single();
        await Assert.That(carol.TierPriceInCents).IsNull();
        await Assert.That(GitHubSponsorsPlatform.PaysForAYear(carol, VerifyYearlyPrices())).IsFalse();
    }

    [Test]
    public async Task FetchSponsorAccounts_DeclaredYearlyPrice_CountsForTheYearAndNoLonger()
    {
        // All paid six months ago. erin picked the $240 yearly tier and dave typed $240 in as a
        // custom amount: both paid a declared price, so both are in their year. frank paid $1,000,
        // which is no declared price, so his month is long gone. grace paid $240 thirteen months ago.
        var sixMonthsAgo = DateTime.UtcNow.AddMonths(-6);
        var thirteenMonthsAgo = DateTime.UtcNow.AddMonths(-13);
        var json = $$"""
        {
          "data": {
            "user": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": false,
                    "isOneTimePayment": true,
                    "createdAt": "{{sixMonthsAgo:yyyy-MM-ddTHH:mm:ssZ}}",
                    "tierSelectedAt": "{{sixMonthsAgo:yyyy-MM-ddTHH:mm:ssZ}}",
                    "tier": { "monthlyPriceInCents": 24000 },
                    "sponsorEntity": { "__typename": "User", "login": "erin" }
                  },
                  {
                    "isActive": false,
                    "isOneTimePayment": true,
                    "createdAt": "{{sixMonthsAgo:yyyy-MM-ddTHH:mm:ssZ}}",
                    "tierSelectedAt": "{{sixMonthsAgo:yyyy-MM-ddTHH:mm:ssZ}}",
                    "tier": { "monthlyPriceInCents": 24000 },
                    "sponsorEntity": { "__typename": "Organization", "login": "dave" }
                  },
                  {
                    "isActive": false,
                    "isOneTimePayment": true,
                    "createdAt": "{{sixMonthsAgo:yyyy-MM-ddTHH:mm:ssZ}}",
                    "tierSelectedAt": "{{sixMonthsAgo:yyyy-MM-ddTHH:mm:ssZ}}",
                    "tier": { "monthlyPriceInCents": 100000 },
                    "sponsorEntity": { "__typename": "User", "login": "frank" }
                  },
                  {
                    "isActive": false,
                    "isOneTimePayment": true,
                    "createdAt": "{{thirteenMonthsAgo:yyyy-MM-ddTHH:mm:ssZ}}",
                    "tierSelectedAt": "{{thirteenMonthsAgo:yyyy-MM-ddTHH:mm:ssZ}}",
                    "tier": { "monthlyPriceInCents": 24000 },
                    "sponsorEntity": { "__typename": "User", "login": "grace" }
                  }
                ]
              }
            },
            "organization": null
          }
        }
        """;
        using var client = new HttpClient(new StubHandler(json));
        var platform = new GitHubSponsorsPlatform(client, VerifyYearlyPrices());
        var engine = new StubBuildEngine();
        var log = new TaskLoggingHelperFor(engine);
        var sponsors = await platform.FetchSponsorAccounts("VerifyTests", token: "fake", log, Cancel.None);
        await Assert.That(sponsors).IsEquivalentTo(["erin", "dave"]);
        await Assert.That(engine.Messages.Select(_ => _.Message))
            .Contains("GitHub Sponsors: 2 of them paid one of the yearly prices (GitHubSponsorsYearlyPrices='60;240;360;1200') and count for a year from that payment.");

        // The same response without declared prices: every one of them is past its month.
        using var plainClient = new HttpClient(new StubHandler(json));
        var plain = await new GitHubSponsorsPlatform(plainClient)
            .FetchSponsorAccounts("VerifyTests", token: "fake", new TaskLoggingHelperFor(new StubBuildEngine()), Cancel.None);
        await Assert.That(plain).IsEmpty();
    }

    [Test]
    public async Task Unauthorized_ThrowsInvalidCredentialRatherThanGenericPlatformError()
    {
        // A 401 used to surface as a raw "GitHub GraphQL HTTP 401: {...}" under the SC100 catch-all,
        // which reads like a transient platform fault and invites a pointless re-run. It is always a
        // dead stored credential, so it gets its own type (SC107) and never echoes the response body.
        using var client = new HttpClient(new StatusHandler(HttpStatusCode.Unauthorized, """{"message":"Bad credentials"}"""));
        var platform = new GitHubSponsorsPlatform(client);
        var log = new TaskLoggingHelperFor(new StubBuildEngine());

        InvalidCredentialException? thrown = null;
        try
        {
            await platform.FetchSponsorAccounts("SimonCropp", $"ghp_{new string('x', 36)}", log, Cancel.None);
        }
        catch (InvalidCredentialException exception)
        {
            thrown = exception;
        }

        await Assert.That(thrown).IsNotNull();
        await Assert.That(thrown!.Message).Contains("HTTP 401");
        await Assert.That(thrown.Message).DoesNotContain("xxxx");
    }

    [Test]
    public async Task CredentialRejected_ClassicPat_PointsAtTheStoredValueNotPermissions()
    {
        var message = GitHubSponsorsPlatform.CredentialRejectedMessage($"ghp_{new string('x', 36)}");
        await Assert.That(message).Contains("ghp_…, 40 chars");
        await Assert.That(message).Contains("deleted or regenerated");
        // The failure this replaces sent the author hunting through SSO and org settings.
        await Assert.That(message).Contains("not a scope, SSO, or org-policy failure");
    }

    [Test]
    public async Task CredentialRejected_FineGrainedPat_SaysItCannotWorkAtAll()
    {
        // Fine-grained PATs expose no Sponsorships permission, so no amount of re-issuing helps —
        // the author has to switch token type, which a bare 401 gives no hint of.
        var message = GitHubSponsorsPlatform.CredentialRejectedMessage($"github_pat_{new string('x', 22)}_{new string('y', 59)}");
        await Assert.That(message).Contains("github_pat_…");
        await Assert.That(message).Contains("no Sponsorships permission");
    }

    [Test]
    public async Task CredentialRejected_ActionsToken_NamesTheActionsMistake()
    {
        var message = GitHubSponsorsPlatform.CredentialRejectedMessage($"ghs_{new string('x', 36)}");
        await Assert.That(message).Contains("secrets.GITHUB_TOKEN");
    }

    [Test]
    public async Task CredentialRejected_UnrecognizedValue_FlagsTruncationOrPlaceholder()
    {
        var message = GitHubSponsorsPlatform.CredentialRejectedMessage("not-a-token");
        await Assert.That(message).Contains("no recognized prefix");
        await Assert.That(message).Contains("truncated");
    }

    [Test]
    [Arguments(429)]
    [Arguments(403)]
    public async Task RateLimitExhausted_ThrowsRateLimited(int status)
    {
        // GitHub reports a spent primary budget as 429, or as 403 with the remaining counter at zero.
        var reset = new DateTimeOffset(DateTime.UtcNow.AddMinutes(23), TimeSpan.Zero)
            .ToUnixTimeSeconds()
            .ToString(CultureInfo.InvariantCulture);
        using var client = new HttpClient(
            new StatusHandler(
                (HttpStatusCode) status,
                """{"message":"API rate limit exceeded"}""",
                [("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", reset)]));
        var platform = new GitHubSponsorsPlatform(client);
        var log = new TaskLoggingHelperFor(new StubBuildEngine());

        RateLimitedException? thrown = null;
        try
        {
            await platform.FetchSponsorAccounts("SimonCropp", $"ghp_{new string('x', 36)}", log, Cancel.None);
        }
        catch (RateLimitedException exception)
        {
            thrown = exception;
        }

        await Assert.That(thrown).IsNotNull();
        await Assert.That(thrown!.Message).Contains("The limit resets at");
        await Assert.That(thrown.Message).Contains("re-running the build after the reset");
    }

    [Test]
    public async Task Forbidden_WithoutRateLimitHeaders_StaysOnTheGenericPath()
    {
        // A bare 403 is a permission failure, not a spent budget. Misclassifying it would tell the
        // author to wait for a reset that never arrives.
        using var client = new HttpClient(
            new StatusHandler(HttpStatusCode.Forbidden, """{"message":"Resource not accessible"}"""));
        var platform = new GitHubSponsorsPlatform(client);
        var log = new TaskLoggingHelperFor(new StubBuildEngine());

        MaintenanceFeeException? thrown = null;
        try
        {
            await platform.FetchSponsorAccounts("SimonCropp", $"ghp_{new string('x', 36)}", log, Cancel.None);
        }
        catch (MaintenanceFeeException exception)
        {
            thrown = exception;
        }

        await Assert.That(thrown).IsNotNull();
        await Assert.That(thrown is RateLimitedException).IsFalse();
        await Assert.That(thrown!.Message).Contains("HTTP 403");
    }

    [Test]
    public async Task SecondaryRateLimit_DetectedByRetryAfter()
    {
        using var client = new HttpClient(
            new StatusHandler(
                HttpStatusCode.Forbidden,
                """{"message":"You have exceeded a secondary rate limit"}""",
                [("retry-after", "60")]));
        var platform = new GitHubSponsorsPlatform(client);
        var log = new TaskLoggingHelperFor(new StubBuildEngine());

        RateLimitedException? thrown = null;
        try
        {
            await platform.FetchSponsorAccounts("SimonCropp", $"ghp_{new string('x', 36)}", log, Cancel.None);
        }
        catch (RateLimitedException exception)
        {
            thrown = exception;
        }

        await Assert.That(thrown).IsNotNull();
        await Assert.That(thrown!.Message).Contains("retry after 60 seconds");
    }

    [Test]
    public async Task GraphQlRateLimited_ThrowsRateLimited()
    {
        // GraphQL reports a spent budget as a 200 carrying a RATE_LIMITED error, so the HTTP status
        // check never sees it.
        var json = """
        {
          "errors": [
            { "type": "RATE_LIMITED", "message": "API rate limit exceeded" }
          ]
        }
        """;
        var exception = Assert.Throws<RateLimitedException>(() => GitHubSponsorsPlatform.ParseResponse(json));
        await Assert.That(exception.Message).Contains("5,000 points per hour");
    }

    sealed class StatusHandler(HttpStatusCode status, string body, (string Name, string Value)[]? headers = null) :
        HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            foreach (var (name, value) in headers ?? [])
            {
                response.Headers.TryAddWithoutValidation(name, value);
            }

            return Task.FromResult(response);
        }
    }

    // --- Private sponsors are never bundled ---
    //
    // includePrivate:true is kept on the query so the count stays knowable, which means the filter
    // is entirely on this side. If privacyLevel ever stops being parsed, these are what catches it.

    [Test]
    public async Task ParseResponse_PrivacyLevel_Parsed()
    {
        var json = """
        {
          "data": {
            "user": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "2024-01-15T10:00:00Z",
                    "privacyLevel": "PUBLIC",
                    "sponsorEntity": { "__typename": "User", "login": "alice" }
                  },
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "2024-02-15T10:00:00Z",
                    "privacyLevel": "PRIVATE",
                    "sponsorEntity": { "__typename": "User", "login": "dave" }
                  }
                ]
              }
            },
            "organization": null
          }
        }
        """;
        var page = GitHubSponsorsPlatform.ParseResponse(json);
        await Assert.That(page.UserSponsorships.Single(_ => _.Login == "alice").IsPrivate).IsFalse();
        await Assert.That(page.UserSponsorships.Single(_ => _.Login == "dave").IsPrivate).IsTrue();
    }

    [Test]
    public async Task ParseResponse_MissingPrivacyLevel_ReadsAsPublic()
    {
        // Absent has to mean public: if an unrecognized shape read as private, a field rename on
        // GitHub's side would silently empty the whole bundled list instead of failing loudly.
        var json = """
        {
          "data": {
            "user": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "2024-01-15T10:00:00Z",
                    "sponsorEntity": { "__typename": "User", "login": "alice" }
                  }
                ]
              }
            },
            "organization": null
          }
        }
        """;
        var page = GitHubSponsorsPlatform.ParseResponse(json);
        await Assert.That(page.UserSponsorships.Single().IsPrivate).IsFalse();
    }

    [Test]
    public async Task FetchSponsorAccounts_ExcludesPrivateSponsorsAndReportsTheCount()
    {
        var json = $$"""
        {
          "data": {
            "user": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "{{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}}",
                    "privacyLevel": "PUBLIC",
                    "sponsorEntity": { "__typename": "User", "login": "alice" }
                  },
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "{{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}}",
                    "privacyLevel": "PRIVATE",
                    "sponsorEntity": { "__typename": "User", "login": "dave" }
                  }
                ]
              }
            },
            "organization": null
          }
        }
        """;
        using var client = new HttpClient(new StubHandler(json));
        var platform = new GitHubSponsorsPlatform(client);
        var engine = new StubBuildEngine();
        var sponsors = await platform.FetchSponsorAccounts("acmecorp", token: "fake", new TaskLoggingHelperFor(engine), Cancel.None);
        await Assert.That(sponsors).Contains("alice");
        await Assert.That(sponsors).DoesNotContain("dave");
        // The count is reported but never the login — the point of the exclusion is that the
        // identity doesn't leave the author's machine.
        var notice = engine.Messages.Single(_ => _.Message!.Contains("excluded from the bundled list"));
        await Assert.That(notice.Message!).Contains("1 private sponsor is");
        await Assert.That(notice.Message!).Contains("SponsorshipPrivateUntil");
        await Assert.That(notice.Message!).DoesNotContain("dave");
    }

    [Test]
    public async Task FetchSponsorAccounts_NoPrivateSponsors_ReportsNothing()
    {
        var json = $$"""
        {
          "data": {
            "user": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": true,
                    "isOneTimePayment": false,
                    "createdAt": "{{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}}",
                    "privacyLevel": "PUBLIC",
                    "sponsorEntity": { "__typename": "User", "login": "alice" }
                  }
                ]
              }
            },
            "organization": null
          }
        }
        """;
        using var client = new HttpClient(new StubHandler(json));
        var platform = new GitHubSponsorsPlatform(client);
        var engine = new StubBuildEngine();
        await platform.FetchSponsorAccounts("acmecorp", token: "fake", new TaskLoggingHelperFor(engine), Cancel.None);
        await Assert.That(engine.Messages.Any(_ => _.Message!.Contains("excluded from the bundled list"))).IsFalse();
    }

    [Test]
    public async Task FetchSponsorAccounts_LapsedPrivateSponsor_CountedOnce()
    {
        // A private sponsorship that also fails the validity window is dropped by IsValidAt first,
        // so it must not inflate the private count — the author would be told to chase a sponsor
        // who isn't sponsoring any more.
        var json = """
        {
          "data": {
            "user": {
              "sponsorshipsAsMaintainer": {
                "pageInfo": { "hasNextPage": false, "endCursor": null },
                "nodes": [
                  {
                    "isActive": false,
                    "isOneTimePayment": false,
                    "createdAt": "2020-01-15T10:00:00Z",
                    "privacyLevel": "PRIVATE",
                    "sponsorEntity": { "__typename": "User", "login": "dave" }
                  }
                ]
              }
            },
            "organization": null
          }
        }
        """;
        using var client = new HttpClient(new StubHandler(json));
        var platform = new GitHubSponsorsPlatform(client);
        var engine = new StubBuildEngine();
        var sponsors = await platform.FetchSponsorAccounts("acmecorp", token: "fake", new TaskLoggingHelperFor(engine), Cancel.None);
        await Assert.That(sponsors).IsEmpty();
        await Assert.That(engine.Messages.Any(_ => _.Message!.Contains("excluded from the bundled list"))).IsFalse();
    }

    sealed class RequestCapturingHandler(string body) : HttpMessageHandler
    {
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
        {
            if (request.Content != null)
            {
                LastRequestBody = await request.Content.ReadAsStringAsync(cancel);
            }

            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }
    }

    sealed class StubHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
    }
}
