/// <summary>
/// Shared plumbing for browser-based tests: serves the published Blazor output
/// (bin/&lt;Configuration&gt;/blazor-publish) from an in-memory Kestrel host and provides a Chromium
/// instance, exercising the actual WASM runtime (which the bunit tests do not).
/// </summary>
public sealed class PublishedWizard : IAsyncDisposable
{
    WebApplication app;
    IPlaywright playwright;

    public IBrowser Browser { get; }
    public int Port { get; }

    static PublishedWizard? shared;

    /// <summary>
    /// One Kestrel host and one Chromium for the whole assembly. Every browser-based test class hangs
    /// off this: a per-class instance meant two cold WASM boots racing each other on a two-core CI
    /// agent, and the losers blew Playwright's 30s default before the runtime finished starting.
    /// </summary>
    public static PublishedWizard Shared =>
        shared ?? throw new("PublishedWizard has not been started.");

    [Before(HookType.Assembly)]
    public static async Task StartShared() => shared = await Start();

    [After(HookType.Assembly)]
    public static async Task StopShared()
    {
        if (shared != null)
        {
            await shared.DisposeAsync();
            shared = null;
        }
    }

    /// <summary>
    /// The one context every page opens in. <see cref="IBrowser.NewPageAsync"/> creates a fresh context
    /// per page, and a context is an isolated profile with its own HTTP cache — so each test re-fetched
    /// and re-compiled the WASM runtime from cold, all of them at once, and <see cref="WarmUp"/> warmed a
    /// cache nothing else read. The wizard keeps no browser storage, so sharing the context leaks no
    /// state between tests. Routes stay page-level (<see cref="FakeNuGetFeed"/>).
    /// </summary>
    IBrowserContext context;

    PublishedWizard(WebApplication app, IPlaywright playwright, IBrowser browser, IBrowserContext context, int port)
    {
        this.app = app;
        this.playwright = playwright;
        this.context = context;
        Browser = browser;
        Port = port;
    }

    public string Url(string path = "/") => $"http://localhost:{Port}{path}";

    public Task<IPage> NewPage() =>
        context.NewPageAsync();

    public static async Task<PublishedWizard> Start()
    {
        var installExitCode = Program.Main(["install", "chromium"]);
        if (installExitCode != 0)
        {
            throw new($"Playwright Chromium install failed with exit code {installExitCode}.");
        }

        var port = GetAvailablePort();

        var testAssemblyDirectory = Path.GetDirectoryName(typeof(PublishedWizard).Assembly.Location)!;
        var wwwroot = Path.Combine(testAssemblyDirectory, "..", "blazor-publish", "wwwroot");

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls($"http://localhost:{port}");
        builder.Logging.ClearProviders();
        var app = builder.Build();

        var contentTypes = new FileExtensionContentTypeProvider
        {
            Mappings =
            {
                [".wasm"] = "application/wasm"
            }
        };
        var files = new PhysicalFileProvider(wwwroot);

        app.UseDefaultFiles(new DefaultFilesOptions {FileProvider = files});
        app.UseStaticFiles(
            new StaticFileOptions
            {
                FileProvider = files,
                ContentTypeProvider = contentTypes,
                ServeUnknownFileTypes = true
            });
        // The pattern-less MapFallbackToFile registers {*path:nonfile}, which treats a dotted last
        // segment such as /package/Verify.Xunit as a file request and 404s it. GitHub Pages serves
        // 404.html for any missing path, so the host matches that with an unconstrained pattern. That
        // pattern also matches every asset url, and the static file middleware steps aside once routing
        // has picked an endpoint, so routing has to run after the static files rather than at the start
        // of the pipeline where WebApplication would otherwise put it.
        app.UseRouting();
        app.MapFallbackToFile(
            "{*path}",
            "index.html",
            new()
            {
                FileProvider = files
            });

        await app.StartAsync();

        var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.LaunchAsync();
        // Fixed viewport so screenshots are deterministic across machines.
        var context = await browser.NewContextAsync(
            viewportSize: new()
            {
                Width = 1280,
                Height = 900
            });
        var wizard = new PublishedWizard(app, playwright, browser, context, port);
        await wizard.WarmUp();
        return wizard;
    }

    /// <summary>
    /// Boot the app once, serially, before any test runs. The first load downloads and initializes the
    /// WASM runtime — on a cold CI agent that alone can outlast Playwright's 30s default, and doing it
    /// concurrently in several pages only makes each one slower. After this the shared context's HTTP
    /// cache is warm, so the pages the tests open start against an already-fetched runtime (except pages
    /// that register a route: Playwright disables the HTTP cache for those).
    /// </summary>
    async Task WarmUp()
    {
        var page = await NewPage();
        await page.GotoAsync(Url());
        await page.WaitForSelectorAsync(
            ".role-cards",
            timeout: 120_000);
        await page.CloseAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await context.CloseAsync();
        await Browser.CloseAsync();
        playwright.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
    }

    static int GetAvailablePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint) listener.LocalEndpoint).Port;
    }
}
