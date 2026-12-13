using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Product.Azure.Host;
using Xunit;

namespace Product.Azure.Tests;

// The product's web app on the same origin as the API: the built files under /app/, the page for every page route, and
// /app/config.json written from the host's settings. The files here stand in for "npm run build:app" output; the page's
// own tests run in src/ui/harness (npm test).
public sealed class WebAppTests
{
    private const string Page = "<!doctype html><html><head><title>Product</title><script type=\"module\" src=\"/app/assets/index-Ab12Cd34.js\"></script></head><body><div id=\"root\"></div></body></html>";
    private const string Script = "console.log('web app');";
    private const string BridgePage = "<!doctype html><html><head><title>Signing in</title><script type=\"module\" src=\"/app/assets/blank-Ef56Gh78.js\"></script></head><body></body></html>";
    private const string OutsideSecret = "a file next to the web app's folder";

    [Fact]
    public async Task SwitchedOffEveryWebAppPathAnswers404()
    {
        await using ProductTestHost host = ProductTestHost.Start(new HostSettings { Seed = false, WebApp = false });
        foreach (string path in new[] { "/app", "/app/", "/app/config.json", "/app/records/business-application/x" })
        {
            HttpCall call = await host.Get(path);
            Assert.True(call.Status == 404, path + " answered " + call);
            Assert.Equal("no-store", call.Header("Cache-Control"));
        }
    }

    [Fact]
    public async Task ThePageAndItsFilesAreServedWithTheirCachingAndPolicy()
    {
        string root = BuiltApp();
        await using ProductTestHost host = ProductTestHost.Start(Enabled(root));

        HttpCall bare = await host.Get("/app");
        Assert.Equal(308, bare.Status);
        Assert.Equal("/app/", bare.Header("Location"));

        // The page: never cached, framed by no one, scripts and calls only to this origin and the sign-in host.
        HttpCall page = await host.Get("/app/");
        Assert.Equal(200, page.Status);
        Assert.Equal(Page, page.Body);
        Assert.StartsWith("text/html", page.Header("Content-Type"), StringComparison.Ordinal);
        Assert.Equal("no-store", page.Header("Cache-Control"));
        Assert.Equal("nosniff", page.Header("X-Content-Type-Options"));
        Assert.Equal("DENY", page.Header("X-Frame-Options"));
        string policy = page.Header("Content-Security-Policy")!;
        Assert.Equal(ProductWebApp.ContentSecurityPolicy("https://login.microsoftonline.com"), policy);
        Assert.Contains("default-src 'self'", policy, StringComparison.Ordinal);
        Assert.Contains("script-src 'self';", policy, StringComparison.Ordinal);
        Assert.Contains("connect-src 'self' https://login.microsoftonline.com;", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-eval", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("script-src 'self' 'unsafe-inline'", policy, StringComparison.Ordinal);

        // Every page route is the page: the record links the MCP answers carry open Application 360.
        foreach (string route in new[] { "/app/records/business-application/" + Personas.InspectionScheduler, "/app/map", "/app/timeline" })
        {
            HttpCall deep = await host.Get(route);
            Assert.True(deep.Status == 200 && deep.Body == Page, route + " answered " + deep);
            Assert.Equal("no-store", deep.Header("Cache-Control"));
        }

        // Hashed files are cached for a year; other files revalidate.
        HttpCall script = await host.Get("/app/assets/index-Ab12Cd34.js");
        Assert.Equal(200, script.Status);
        Assert.Equal(Script, script.Body);
        Assert.Contains("javascript", script.Header("Content-Type"), StringComparison.Ordinal);
        Assert.Equal("public, max-age=31536000, immutable", script.Header("Cache-Control"));
        Assert.Null(script.Header("Content-Security-Policy"));
        HttpCall icon = await host.Get("/app/favicon.svg");
        Assert.Equal(200, icon.Status);
        Assert.Equal("no-cache", icon.Header("Cache-Control"));

        // A file that is not there is not answered with the page.
        HttpCall missing = await host.Get("/app/assets/index-Missing1.js");
        Assert.Equal(404, missing.Status);
        Assert.DoesNotContain("<html", missing.Body, StringComparison.Ordinal);

        // The silent sign-in page: the page's own policy, never cached, and framed by this origin only, so MSAL's
        // silent renewal can load it in a hidden frame of the web app; the web app's page stays framed by no one.
        HttpCall bridge = await host.Get("/app/" + ProductWebApp.SilentSignInPage);
        Assert.Equal(200, bridge.Status);
        Assert.Equal(BridgePage, bridge.Body);
        Assert.Equal("no-store", bridge.Header("Cache-Control"));
        Assert.Equal("SAMEORIGIN", bridge.Header("X-Frame-Options"));
        string bridgePolicy = bridge.Header("Content-Security-Policy")!;
        Assert.Equal(ProductWebApp.ContentSecurityPolicy("https://login.microsoftonline.com", frameableBySelf: true), bridgePolicy);
        Assert.Contains("frame-ancestors 'self'", bridgePolicy, StringComparison.Ordinal);
        Assert.Contains("script-src 'self';", bridgePolicy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", (await host.Get("/app/")).Header("Content-Security-Policy"), StringComparison.Ordinal);

        // Only the page at the web app's root is the bridge: the same name deeper down is an ordinary file, or none.
        Assert.Equal(404, (await host.Get("/app/assets/" + ProductWebApp.SilentSignInPage)).Status);
    }

    [Fact]
    public async Task TheBareRootRedirectsToThePageOnlyWithTheWebAppOn()
    {
        HostSettings on = Enabled(BuiltApp());
        on.Seed = true;
        await using (ProductTestHost host = ProductTestHost.Start(on))
        {
            // GET and HEAD of the bare root: a temporary redirect to the page's own address.
            foreach (HttpMethod method in new[] { HttpMethod.Get, HttpMethod.Head })
            {
                HttpCall call = await host.Send(method, "/");
                Assert.True(call.Status == 302, method + " / answered " + call);
                Assert.Equal("/app/", call.Header("Location"));
                Assert.Equal("no-store", call.Header("Cache-Control"));
            }

            // The web app's paths and the API answer as before.
            Assert.Equal(308, (await host.Get("/app")).Status);
            HttpCall page = await host.Get("/app/");
            Assert.Equal(200, page.Status);
            Assert.Equal(Page, page.Body);
            Assert.Equal(200, (await host.Get("/app/config.json")).Status);
            Assert.Equal(200, (await host.Get("/api/me", Personas.Emily)).Status);
            Assert.Equal(200, (await host.Get("/health/live")).Status);

            // No other unknown path is redirected.
            foreach (string path in new[] { "/index.html", "/no/such/path", "/api", "/api/" })
            {
                HttpCall call = await host.Get(path);
                Assert.True(call.Status == 404 && call.Header("Location") == null, path + " answered " + call);
            }
        }

        await using (ProductTestHost off = ProductTestHost.Start(new HostSettings { WebApp = false }))
        {
            // Switched off, the root answers 404 with no body, as an unknown path does.
            foreach (HttpMethod method in new[] { HttpMethod.Get, HttpMethod.Head })
            {
                HttpCall call = await off.Send(method, "/");
                Assert.True(call.Status == 404 && call.Header("Location") == null, method + " / answered " + call);
                Assert.Equal(string.Empty, call.Body);
            }

            Assert.Equal(200, (await off.Get("/api/me", Personas.Emily)).Status);
        }
    }

    [Fact]
    public async Task NothingOutsideTheBuiltFolderIsServed()
    {
        string root = BuiltApp();
        await using ProductTestHost host = ProductTestHost.Start(Enabled(root));
        string[] probes =
        {
            "/app/../outside.txt",
            "/app/%2e%2e/outside.txt",
            "/app/%2E%2E%2Foutside.txt",
            "/app/assets/..%2F..%2Foutside.txt",
            "/app/..%5Coutside.txt",
            "/app/.hidden",
            "/app/assets/.hidden",
            "/app/C:%5Cwindows%5Cwin.ini",
        };
        foreach (string probe in probes)
        {
            HttpCall call = await host.Get(probe);
            Assert.DoesNotContain(OutsideSecret, call.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("hidden file", call.Body, StringComparison.Ordinal);
            Assert.True(call.Status == 404 || (call.Status == 200 && call.Body == Page), probe + " answered " + call);
        }

        // config.json in the folder is never read: the host writes the page's configuration itself.
        HttpCall config = await host.Get("/app/config.json");
        Assert.DoesNotContain("from-disk", config.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheConfigurationNamesEntraSignInWithTheWebAppsClientAndTheApiScope()
    {
        string root = BuiltApp();
        HostSettings settings = Enabled(root);
        settings.DevIdentity = false;
        settings.Settings["Product:Auth:ClientId"] = Personas.Audience;
        await using ProductTestHost host = ProductTestHost.Start(settings);

        HttpCall call = await host.Get("/app/config.json");
        Assert.Equal(200, call.Status);
        Assert.Equal("no-store", call.Header("Cache-Control"));
        JsonNode config = call.Json!;
        Assert.Equal(1, config["schemaVersion"]!.GetValue<int>());
        Assert.Equal("/api", config["apiBase"]!.GetValue<string>());
        Assert.Equal("entra", config["auth"]!["mode"]!.GetValue<string>());
        Assert.Equal("https://login.microsoftonline.com/" + Personas.Tenant, config["auth"]!["authority"]!.GetValue<string>());
        Assert.Equal(Personas.WebApp, config["auth"]!["clientId"]!.GetValue<string>());
        Assert.Equal("api://" + Personas.Audience + "/api.access", config["auth"]!["apiScope"]!.GetValue<string>());
        Assert.Empty(config["development"]!["personas"]!.AsArray());
        Assert.False(config["demo"]!.GetValue<bool>());

        // The demo personas (D-39) are listed only in the Demo environment.
        Assert.Empty(config["demoPersonas"]!.AsArray());

        // Nothing in it is a secret or a token: only these members.
        Assert.Equal(new[] { "apiBase", "auth", "demo", "demoPersonas", "development", "schemaVersion" }, config.AsObject().Select(m => m.Key).OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(new[] { "apiScope", "authority", "clientId", "mode" }, config["auth"]!.AsObject().Select(m => m.Key).OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public async Task ADemoInstallsConfigSaysItIsADemoInstall()
    {
        // D-33: a demo install holds the fictional demo estate, and config.json says so. The page shows no data label for it
        // (D-51); src/ui/harness/src/app/TopBarMarks.test.ts checks the top bar.
        string root = BuiltApp();
        HostSettings settings = Enabled(root);
        settings.DevIdentity = false;
        settings.Settings["Product:Auth:ClientId"] = Personas.Audience;
        settings.Settings["Product:WebApp:Demo"] = "true";
        await using ProductTestHost host = ProductTestHost.Start(settings);

        JsonNode config = (await host.Get("/app/config.json")).Json!;
        Assert.True(config["demo"]!.GetValue<bool>());
        Assert.Equal("entra", config["auth"]!["mode"]!.GetValue<string>());
    }

    [Fact]
    public async Task ALocalRunOffersTheDevelopmentPersonasOnlyWithTheDevelopmentIdentityOn()
    {
        // The local server's Development settings (appsettings.Development.json) name the web app's personas.
        string root = BuiltApp();
        HostSettings settings = Enabled(root);
        await using (ProductTestHost host = ProductTestHost.Start(settings))
        {
            JsonNode config = (await host.Get("/app/config.json")).Json!;
            Assert.Equal("development", config["auth"]!["mode"]!.GetValue<string>());
            Assert.Null(config["auth"]!["clientId"]);
            string[] names = config["development"]!["personas"]!.AsArray().Select(p => p!["name"]!.GetValue<string>()).ToArray();
            // Fix round 1 (product review): the seventeen demo personas in the persona file's order (Marcus Reed after Brian
            // Cooper, wave 4b), then the harness logins, which the sign-in page lists only with ?all=1.
            Assert.Equal(new[] { "demo-laura", "demo-emily", "demo-sarah", "demo-kevin", "demo-rachel", "demo-greg", "demo-brian", "demo-marcus", "demo-jason", "demo-daniel", "demo-nicole", "demo-mike", "demo-ryan", "demo-amanda", "demo-tyler", "demo-jennifer", "demo-chris", "sarah-web", "emily-web", "mike-web", "jason-web", "config-admin-web" }, names);
            Assert.Equal(new[] { "sarah-web", "emily-web", "mike-web", "jason-web", "config-admin-web" }, config["development"]!["personas"]!.AsArray().Where(p => p!["harness"]?.GetValue<bool>() == true).Select(p => p!["name"]!.GetValue<string>()));
        }

        HostSettings off = Enabled(root);
        off.DevIdentity = false;
        await using (ProductTestHost host = ProductTestHost.Start(off))
        {
            JsonNode config = (await host.Get("/app/config.json")).Json!;
            Assert.Equal("entra", config["auth"]!["mode"]!.GetValue<string>());
            Assert.Empty(config["development"]!["personas"]!.AsArray());
        }
    }

    [Fact]
    public async Task TheFunctionsDelegateServesThePageAsTheLocalServerDoes()
    {
        string root = BuiltApp();
        HostSettings settings = Enabled(root);
        settings.Settings["Product:Auth:ClientId"] = Personas.Audience;
        await using ProductTestHost host = ProductTestHost.Start(settings);
        RequestDelegate functions = ProductPipeline.Build(host.Services);
        foreach (string path in new[] { "/", "/app/", "/app/config.json", "/app/records/business-application/x", "/app/assets/index-Ab12Cd34.js", "/app/assets/none.js" })
        {
            HttpCall local = await host.Get(path);
            using var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateScope(host.Services);
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Request.Method = "GET";
            context.Request.Scheme = "http";
            context.Request.Host = new HostString("localhost");
            context.Request.Path = path;
            context.Connection.RemoteIpAddress = IPAddress.Loopback;
            var body = new MemoryStream();
            context.Response.Body = body;
            context.SetEndpoint(null);
            await functions(context);
            string answer = Encoding.UTF8.GetString(body.ToArray());
            Assert.True(local.Status == context.Response.StatusCode, path + ": " + local.Status + " and " + context.Response.StatusCode);
            Assert.Equal(local.Header("Location"), string.IsNullOrEmpty(context.Response.Headers.Location.ToString()) ? null : context.Response.Headers.Location.ToString());
            if (path == "/")
            {
                // The root's policy is the default one, set as the answer starts, which a bare context never does.
                continue;
            }

            Assert.Equal(local.Header("Content-Security-Policy"), string.IsNullOrEmpty(context.Response.Headers.ContentSecurityPolicy.ToString()) ? null : context.Response.Headers.ContentSecurityPolicy.ToString());
            if (path != "/app/config.json")
            {
                Assert.Equal(local.Body, answer);
            }
        }
    }

    [Fact]
    public void TheWebAppSettingsAreCheckedAtStartup()
    {
        string root = BuiltApp();
        HostSettings noClient = Production(("Product:WebApp:Enabled", "true"), ("Product:WebApp:RootPath", root));
        noClient.WebAppClient = false;
        Assert.Contains("Product:WebApp:ClientIds", Message(StartFails(noClient)), StringComparison.Ordinal);
        Assert.Contains("DevelopmentPersonas", Message(StartFails(Production(
            ("Product:WebApp:Enabled", "true"),
            ("Product:WebApp:RootPath", root),
            ("Product:WebApp:ClientIds:0", Personas.WebApp),
            ("Product:WebApp:DevelopmentPersonas:0:Name", "sarah-web"),
            ("Product:WebApp:DevelopmentPersonas:0:Label", "Sarah")))), StringComparison.Ordinal);
        Assert.Contains("API's own client ID", Message(StartFails(Production(("Product:WebApp:ClientIds:0", Personas.Audience)))), StringComparison.Ordinal);
        Assert.Contains("GUID", Message(StartFails(Production(("Product:WebApp:ClientIds:0", "web-app")))), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AProductionHostServesThePageWithEntraSignIn()
    {
        string root = BuiltApp();
        HostSettings settings = Production(("Product:WebApp:Enabled", "true"), ("Product:WebApp:RootPath", root), ("Product:WebApp:ClientIds:0", Personas.WebApp));
        settings.DatabaseFile = Path.Combine(TestPaths.NewScratchFolder(), "product.db");
        await using ProductTestHost host = ProductTestHost.Start(settings);
        JsonNode config = (await host.Get("/app/config.json")).Json!;
        Assert.Equal("entra", config["auth"]!["mode"]!.GetValue<string>());
        Assert.Equal(Personas.WebApp, config["auth"]!["clientId"]!.GetValue<string>());
        HttpCall page = await host.Get("/app/records/business-application/" + Personas.InspectionScheduler);
        Assert.Equal(200, page.Status);
        Assert.Contains("frame-ancestors 'none'", page.Header("Content-Security-Policy"), StringComparison.Ordinal);

        // The API next to it still needs a token.
        HttpCall me = await host.Get("/api/me");
        Assert.Equal(401, me.Status);

        // Outside Development, with an https public URL, the browser is told to use https only: the page keeps its
        // sign-in in session storage and must never load over plain HTTP.
        foreach (HttpCall call in new[] { page, me, await host.Get("/app/config.json"), await host.Get("/health/live") })
        {
            Assert.Equal(ProductPipeline.StrictTransportSecurity, call.Header("Strict-Transport-Security"));
        }
    }

    // ---- Helpers ----

    // A built web app in a scratch folder, with a secret file next to it and a config.json and a hidden file in it that
    // must never be served.
    private static string BuiltApp()
    {
        string folder = TestPaths.NewScratchFolder();
        string root = Path.Combine(folder, "app");
        Directory.CreateDirectory(Path.Combine(root, "assets"));
        File.WriteAllText(Path.Combine(root, "index.html"), Page);
        File.WriteAllText(Path.Combine(root, ProductWebApp.SilentSignInPage), BridgePage);
        File.WriteAllText(Path.Combine(root, "assets", "index-Ab12Cd34.js"), Script);
        File.WriteAllText(Path.Combine(root, "favicon.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        File.WriteAllText(Path.Combine(root, "config.json"), "{\"from-disk\":true}");
        File.WriteAllText(Path.Combine(root, ".hidden"), "hidden file");
        File.WriteAllText(Path.Combine(root, "assets", ".hidden"), "hidden file");
        File.WriteAllText(Path.Combine(folder, "outside.txt"), OutsideSecret);
        return root;
    }

    private static HostSettings Enabled(string root)
    {
        var settings = new HostSettings { Seed = false, WebApp = true };
        settings.Settings["Product:WebApp:RootPath"] = root;
        return settings;
    }

    private static HostSettings Production(params (string Key, string Value)[] more)
    {
        var settings = new HostSettings { Environment = "Production", DevIdentity = false, Seed = false, Inventory = false };
        settings.Settings["Product:Auth:ClientId"] = Personas.Audience;
        foreach ((string key, string value) in more)
        {
            settings.Settings[key] = value;
        }

        return settings;
    }

    private static Exception StartFails(HostSettings settings)
    {
        settings.DatabaseFile = Path.Combine(TestPaths.NewScratchFolder(), "product.db");
        return Assert.ThrowsAny<Exception>(() =>
        {
            ProductTestHost host = ProductTestHost.Start(settings);
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
        });
    }

    private static string Message(Exception exception)
    {
        var messages = new List<string>();
        for (Exception? e = exception; e != null; e = e.InnerException)
        {
            messages.Add(e.Message);
            if (e is AggregateException aggregate)
            {
                messages.AddRange(aggregate.InnerExceptions.Select(i => i.Message));
            }
        }

        return string.Join("\n", messages);
    }
}
