using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LocalChat;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

/// <summary>
/// A window hosting the chat UI (wwwroot/index.html, embedded in the exe).
/// The page talks to this host via postMessage; the host talks to Ollama,
/// so no CORS / OLLAMA_ORIGINS configuration is needed.
/// </summary>
sealed class MainForm : Form
{
    const string AppOrigin = "https://localchat.app";
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    readonly Dictionary<string, CancellationTokenSource> _running = new();

    public MainForm()
    {
        Text = "LocalChat";
        Size = new Size(1200, 820);
        MinimumSize = new Size(640, 480);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(17, 19, 22);
        Controls.Add(_web);
        Load += async (_, _) => await InitAsync();
        FormClosing += (_, _) => { foreach (var c in _running.Values) c.Cancel(); };
    }

    async Task InitAsync()
    {
        try
        {
            var dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalChat");
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
            await _web.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Could not start WebView2. Install the Microsoft Edge WebView2 Runtime and try again.\n\n" + ex.Message,
                "LocalChat", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }

        var core = _web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;

        // Serve the embedded page from a fake https origin (gives it working localStorage + clipboard).
        core.AddWebResourceRequestedFilter(AppOrigin + "/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            var path = new Uri(e.Request.Uri).AbsolutePath;
            var page = path is "/" or "/index.html"
                ? typeof(MainForm).Assembly.GetManifestResourceStream("index.html")
                : null;
            e.Response = page is null
                ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
                : core.Environment.CreateWebResourceResponse(page, 200, "OK", "Content-Type: text/html; charset=utf-8");
        };

        // Links in model output open in the user's browser, never inside the app.
        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenExternal(e.Uri); };
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith(AppOrigin + "/")) { e.Cancel = true; OpenExternal(e.Uri); }
        };

        core.WebMessageReceived += OnMessage;
        core.Navigate(AppOrigin + "/index.html");
    }

    static void OpenExternal(string uri)
    {
        if (uri.StartsWith("http://") || uri.StartsWith("https://"))
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
    }

    void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonNode? msg;
        try { msg = JsonNode.Parse(e.WebMessageAsJson); } catch { return; }
        if (msg is null) return;

        switch ((string?)msg["type"])
        {
            case "models":
                _ = ListModelsAsync(BaseUrl(msg));
                break;
            case "chat":
                _ = StreamAsync((string)msg["id"]!, BaseUrl(msg) + "/api/chat", msg["body"]!);
                break;
            case "pull":
                _ = StreamAsync((string)msg["id"]!, BaseUrl(msg) + "/api/pull", msg["body"]!);
                break;
            case "stop":
                if (_running.TryGetValue((string)msg["id"]!, out var cts)) cts.Cancel();
                break;
        }
    }

    static string BaseUrl(JsonNode msg) =>
        ((string?)msg["url"] ?? "http://127.0.0.1:11434").Trim().TrimEnd('/');

    void Post(object payload)
    {
        if (IsDisposed || _web.CoreWebView2 is null) return;
        _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(payload));
    }

    async Task ListModelsAsync(string baseUrl)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var json = await Http.GetStringAsync(baseUrl + "/api/tags", cts.Token);
            Post(new { type = "models", data = JsonNode.Parse(json) });
        }
        catch (Exception ex)
        {
            Post(new { type = "models-error", message = ex.Message });
        }
    }

    /// <summary>POSTs to an Ollama streaming endpoint (/api/chat, /api/pull) and relays each JSON line to the page.</summary>
    async Task StreamAsync(string id, string endpoint, JsonNode body)
    {
        var cts = new CancellationTokenSource();
        _running[id] = cts;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!res.IsSuccessStatusCode)
            {
                var text = await res.Content.ReadAsStringAsync(cts.Token);
                Post(new { type = "error", id, message = $"{(int)res.StatusCode}: {text}" });
                return;
            }

            using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(cts.Token));
            while (await reader.ReadLineAsync(cts.Token) is { } line)
            {
                if (line.Length == 0) continue;
                Post(new { type = "chunk", id, data = JsonNode.Parse(line) });
            }
            Post(new { type = "done", id, stopped = false });
        }
        catch (OperationCanceledException)
        {
            Post(new { type = "done", id, stopped = true });
        }
        catch (Exception ex)
        {
            Post(new { type = "error", id, message = ex.Message });
        }
        finally
        {
            _running.Remove(id);
            cts.Dispose();
        }
    }
}
