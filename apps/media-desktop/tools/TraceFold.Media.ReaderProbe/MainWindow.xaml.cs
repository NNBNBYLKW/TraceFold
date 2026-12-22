using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;

namespace TraceFold.Media.ReaderProbe;

public sealed partial class MainWindow : Window
{
    private const string ShellOrigin = "https://reader-probe.invalid";
    private const string BookOrigin = "https://reader-book.invalid";
    private const string ShellUri = ShellOrigin + "/app/index.html";
    private readonly ProbePaths paths;
    private readonly string session = Guid.NewGuid().ToString("N");
    private readonly Dictionary<string, (Fixture Fixture, EpubBook? Book)> books = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> pdfs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> requests = new(StringComparer.Ordinal);
    private readonly List<Stream> responseStreams = [];
    private readonly WindowInitializationLifetime windowLifetime = new();
    private ProbeReport? report;
    private StaticAssets? assets;
    private CoreWebView2Environment? environment;
    private byte[] config = [];
    private IReadOnlyList<Fixture> loadedFixtures = [];
    private long servedBytes;
    private long requestCount;
    private bool initialized;

    internal MainWindow(ProbePaths paths)
    {
        this.paths = paths; InitializeComponent();
        Closed += (_, _) =>
        {
            windowLifetime.Close();
            report?.Snapshot(new { requests, servedBytes, state = "Closing" });
            Reader.Close();
            foreach (var b in books.Values) b.Book?.Dispose();
            foreach (var s in responseStreams) s.Dispose();
            if (loadedFixtures.Count != 0)
                report?.Bind(loadedFixtures.Select(f => ProbePaths.Below(paths.Fixtures, f.File))
                    .Append(ProbePaths.Below(paths.Fixtures, "fixtures.json")), "fixtures-after");
            report?.Event("closed", new { profileRetained = true, originalWriteOperations = 0,
                note = "No process termination or profile cleanup; OS/browser handle release needs runner observation." });
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!windowLifetime.IsOpen || initialized) return;
        initialized = true;
        try
        {
            var fixtures = FixtureCatalog.Read(paths);
            loadedFixtures = fixtures;
            report = new ProbeReport(paths.Evidence);
            Directory.CreateDirectory(paths.Run);
            report.Event("started", new { paths.Workspace, paths.Run, paths.Evidence, session,
                scope = "Synthetic fixtures only; no product Host/catalog/DB", argv = Environment.GetCommandLineArgs(),
                cwd = Environment.CurrentDirectory, runtimeAcceptance = "NotRun at source handoff" });
            report.Bind(fixtures.Select(f => ProbePaths.Below(paths.Fixtures, f.File))
                .Append(ProbePaths.Below(paths.Fixtures, "fixtures.json")), "fixtures-before");
            assets = new StaticAssets(paths, report);
            var descriptors = new List<object>();
            foreach (var f in fixtures)
            {
                var prefix = "/" + Guid.NewGuid().ToString("N") + "/" + f.Id + "/" + f.Sha256.ToLowerInvariant() + "/";
                var epub = f.Type == "epub" ? new EpubBook(ProbePaths.Below(paths.Fixtures, f.File), BookOrigin + prefix + "manifest.json") : null;
                if (f.Type == "pdf") pdfs.Add(f.Id, File.ReadAllBytes(ProbePaths.Below(paths.Fixtures, f.File)));
                books.Add(prefix, (f, epub));
                descriptors.Add(new { id = f.Id, type = f.Type, title = f.Title, version = f.Sha256.ToLowerInvariant(),
                    url = BookOrigin + prefix + (f.Type == "pdf" ? "document.pdf" : "manifest.json") });
            }
            config = JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 1, sessionId = session, fixtures = descriptors });
            var profile = ProbePaths.Below(paths.Run, "profile");
            if (Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k => k.StartsWith("WEBVIEW2_", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Existing WEBVIEW2_* override rejected; use an explicitly clean runner process.");
            var options = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--disable-background-networking --disable-component-update --no-first-run",
                AreBrowserExtensionsEnabled = false
            };
            // No Source and no default EnsureCoreWebView2Async call may precede this explicit environment.
            CoreWebView2Environment createdEnvironment =
                await CoreWebView2Environment.CreateWithOptionsAsync(
                    null,
                    profile,
                    options);
            if (!windowLifetime.IsOpen) return;
            environment = createdEnvironment;
            if (!string.Equals(Path.GetFullPath(createdEnvironment.UserDataFolder), Path.GetFullPath(profile), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Runtime profile differs from owned path; stop before navigation.");
            await Reader.EnsureCoreWebView2Async(createdEnvironment);
            if (!windowLifetime.TryPublish(
                    () => InitializeReaderCore(createdEnvironment)))
                return;
        }
        catch (Exception ex)
        {
            if (!windowLifetime.IsOpen) return;
            Status.Text = "Failed initialization: " + ex.Message;
            report?.Event("initialization-failed", new { error = ex.ToString() });
        }
    }

    private void InitializeReaderCore(
        CoreWebView2Environment initializedEnvironment)
    {
        ProbeReport activeReport = report
            ?? throw new InvalidOperationException(
                "Probe report is unavailable after initialization.");
        CoreWebView2 core = Reader.CoreWebView2
            ?? throw new InvalidOperationException(
                "WebView2 core is unavailable after initialization.");
        core.Settings.IsScriptEnabled = true;
        core.Settings.IsWebMessageEnabled = true;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsBuiltInErrorPageEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.NewWindowRequested += (_, a) => { a.Handled = true; activeReport.Event("blocked-new-window", new { a.Uri }); };
        core.DownloadStarting += (_, a) => { a.Cancel = true; activeReport.Event("blocked-download", new { state = "Cancelled" }); };
        core.PermissionRequested += (_, a) => { a.State = CoreWebView2PermissionState.Deny; a.Handled = true; };
        core.NavigationStarting += (_, a) => { if (a.Uri != ShellUri) { a.Cancel = true; activeReport.Event("blocked-navigation", new { a.Uri }); } };
        core.FrameNavigationStarting += (_, a) =>
        {
            if (a.Uri != "about:blank" && !a.Uri.StartsWith("blob:" + ShellOrigin + "/", StringComparison.Ordinal))
            { a.Cancel = true; activeReport.Event("blocked-frame-navigation", new { a.Uri }); }
        };
        core.ProcessFailed += (_, a) => { Status.Text = "Failed: WebView2 process; stop this item"; activeReport.Event("process-failed", new { kind = a.ProcessFailedKind.ToString() }); };
        core.WebResourceRequested += (_, a) => Serve(a);
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        // Only the top-level event is subscribed. No Frame.WebMessageReceived subscription exists.
        core.WebMessageReceived += (_, a) => Message(a);
        activeReport.Event("webview-initialized", new { runtime = initializedEnvironment.BrowserVersionString, profile = initializedEnvironment.UserDataFolder,
            browserProcessId = core.BrowserProcessId, sdk = "1.0.3719.77", fullOfflineProof = "NotRun: request interception is not a network trace" });
        Status.Text = "WebView2 initialized; rendering/selection/locator checks await operator";
        core.Navigate(ShellUri);
    }

    private void Serve(CoreWebView2WebResourceRequestedEventArgs args)
    {
        try
        {
            var request = args.Request;
            var uri = new Uri(request.Uri);
            if (request.Uri.Length > 2048 || ++requestCount > 5000) throw new IOException("Request count/URI budget exceeded.");
            var key = uri.GetLeftPart(UriPartial.Path);
            requests[key] = requests.GetValueOrDefault(key) + 1;
            // Some runtime versions can expose generated blob requests. They resolve in memory;
            // no host/disk/network endpoint is granted by leaving these engine URLs to the browser.
            if (request.Method == "GET" && request.Uri.StartsWith("blob:" + ShellOrigin + "/", StringComparison.Ordinal))
            { report?.Event("engine-blob", new { request.Uri }); return; }
            if (request.Method is not ("GET" or "HEAD") || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                uri.UserInfo.Length != 0 || uri.Port != 443 || uri.Scheme != "https" ||
                uri.AbsolutePath.Contains('%') || uri.AbsolutePath.Contains('\\') ||
                uri.AbsolutePath.Split('/').Any(s => s is "." or ".."))
            { Reply(args, [], "text/plain", 403, "Forbidden"); return; }
            (byte[] Bytes, string Mime)? resource = null;
            if (uri.GetLeftPart(UriPartial.Authority) == ShellOrigin)
                resource = uri.AbsolutePath == "/app/config.json" ? (config, "application/json") : assets?.Read(uri.AbsolutePath);
            else if (uri.GetLeftPart(UriPartial.Authority) == BookOrigin)
            {
                var match = books.FirstOrDefault(b => uri.AbsolutePath.StartsWith(b.Key, StringComparison.Ordinal));
                if (match.Key is not null)
                {
                    var name = uri.AbsolutePath[match.Key.Length..];
                    var (f, book) = match.Value;
                    if (book is not null) resource = name switch
                    { "manifest.json" => (book.Manifest, "application/webpub+json"), "positions.json" => (book.Positions, "application/vnd.readium.position-list+json"), _ => book.Read(name) };
                    else if (name == "document.pdf") resource = (pdfs[f.Id], "application/pdf");
                }
            }
            if (resource is null) { Reply(args, [], "text/plain", 403, "Forbidden"); report?.Event("blocked-request", new { request.Uri, request.Method }); return; }
            var (bytes, mime) = resource.Value;
            if (uri.GetLeftPart(UriPartial.Authority) == ShellOrigin && uri.AbsolutePath == "/app/index.html")
                bytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("__PROBE_NONCE__", session, StringComparison.Ordinal));
            var range = request.Headers.Contains("Range") ? request.Headers.GetHeader("Range") : "";
            if (range.Length != 0 && mime == "application/pdf")
            {
                var m = Regex.Match(range, "^bytes=([0-9]+)-([0-9]*)$");
                if (!m.Success || !int.TryParse(m.Groups[1].Value, out var start) || start >= bytes.Length ||
                    (m.Groups[2].Length != 0 && !int.TryParse(m.Groups[2].Value, out _)))
                { Reply(args, [], mime, 416, "Range Not Satisfiable", $"Content-Range: bytes */{bytes.Length}\r\n"); return; }
                var end = m.Groups[2].Length == 0 ? bytes.Length - 1 : Math.Min(int.Parse(m.Groups[2].Value), bytes.Length - 1);
                if (end < start) { Reply(args, [], mime, 416, "Range Not Satisfiable"); return; }
                Reply(args, bytes[start..(end + 1)], mime, 206, "Partial Content", $"Content-Range: bytes {start}-{end}/{bytes.Length}\r\n");
            }
            else Reply(args, bytes, mime, 200, "OK");
        }
        catch (Exception ex)
        { report?.Event("resource-error", new { error = ex.Message, args.Request.Uri }); Reply(args, [], "text/plain", 500, "Probe resource error"); }
    }

    private void Reply(CoreWebView2WebResourceRequestedEventArgs args, byte[] bytes, string mime, int code, string reason, string extra = "")
    {
        var headers = $"Content-Type: {mime}\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n" +
            $"Access-Control-Allow-Origin: {ShellOrigin}\r\nAccess-Control-Expose-Headers: Content-Length, Content-Range, Accept-Ranges\r\nAccept-Ranges: bytes\r\n" + extra;
        if (mime.StartsWith("text/html", StringComparison.Ordinal)) headers +=
            $"Content-Security-Policy: default-src 'none'; script-src 'self' blob: 'wasm-unsafe-eval' 'nonce-{session}'; style-src 'self' {BookOrigin} blob: 'unsafe-inline'; " +
            $"connect-src 'self' {BookOrigin}; img-src 'self' {BookOrigin} blob: data:; font-src 'self' {BookOrigin} blob:; " +
            $"worker-src 'self' blob:; frame-src blob:; object-src 'none'; base-uri {BookOrigin}; form-action 'none'\r\n";
        if (args.Request.Method == "HEAD") bytes = [];
        if (servedBytes + bytes.Length > 128L * 1024 * 1024)
        { code = 507; reason = "Probe response budget"; bytes = []; headers = "Content-Length: 0\r\nContent-Type: text/plain\r\n"; }
        servedBytes += bytes.Length;
        if (bytes.Length == 0) args.Response = environment!.CreateWebResourceResponse(null, code, reason, headers);
        else
        {
            var content = new MemoryStream(bytes, writable: false);
            responseStreams.Add(content); // bounded; retain until WebView closes so WinRT never reads disposed content
            args.Response = environment!.CreateWebResourceResponse(content.AsRandomAccessStream(), code, reason, headers);
        }
        report?.Event("resource", new { uri = args.Request.Uri, method = args.Request.Method, code, mime, bytes = bytes.Length });
    }

    private void Message(CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            if (args.Source != ShellUri || args.WebMessageAsJson.Length > 65536) throw new InvalidDataException("Bridge source/size rejected.");
            using var json = JsonDocument.Parse(args.WebMessageAsJson, new JsonDocumentOptions { MaxDepth = 16 });
            var m = json.RootElement;
            var kind = m.GetProperty("kind").GetString();
            if (m.GetProperty("schemaVersion").GetInt32() != 1 || m.GetProperty("sessionId").GetString() != session ||
                kind is not ("ready" or "locator" or "selection")) throw new InvalidDataException("Bridge schema/session/kind rejected.");
            var id = m.GetProperty("contentId").GetString();
            if (id != "shell")
            {
                var fixture = books.Values.Select(b => b.Fixture).SingleOrDefault(f => f.Id == id);
                if (fixture is null || !fixture.Sha256.Equals(m.GetProperty("version").GetString(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Bridge content version rejected.");
            }
            else if (kind != "ready") throw new InvalidDataException("Shell message kind rejected.");
            // Data is inert report JSON. It is never dispatched as code, a path, SQL or a host operation.
            report?.Event("reader-" + kind, m.Clone());
        }
        catch (Exception ex) { report?.Event("bridge-rejected", new { error = ex.Message }); }
    }

    private void CaptureSnapshot(object sender, RoutedEventArgs args) => report?.Snapshot(new { requests, requestCount, servedBytes,
        responseBudgetBytes = 128L * 1024 * 1024, retainedResponseStreams = responseStreams.Count });
}
