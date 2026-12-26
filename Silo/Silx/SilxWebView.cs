using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Serilog;

namespace Silo.Silx;

/// <summary>
///     The web content of a Silx (its <c>app/</c> folder), served from a private virtual host and shown in WebView2. The
///     page gets a small <c>window.silx</c> object to talk to its host:
///     <code>
///     silx.manifest                 the package's silx.json
///     silx.close()                  close the experience
///     silx.setFullscreen(on)        cover the screen, or go back to a window
///     silx.openDocument()           open the Silo inside the package in Silo's main window
///     silx.setTitle(text)           the window title
///     silx.on(name, handler)        host events: "fullscreen" ({ on })
///     </code>
///     Links to other sites open in the person's browser; the page itself cannot navigate away from the package.
/// </summary>
/// <remarks>Composes a <see cref="WebView2" /> rather than deriving from it (a WebView2 subclass breaks the DI startup scan).</remarks>
public sealed class SilxWebView : UserControl, IDisposable
{
    private static readonly string UserDataFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Silo", "silx", "webview2");

    private readonly ILogger      _log = Log.ForContext<SilxWebView>();
    private readonly SilxManifest _manifest;
    private readonly string       _folder;
    private readonly string       _entry;
    private readonly string       _host;
    private readonly WebView2     _web;

    public SilxWebView(SilxManifest manifest, string folder, string entry)
    {
        _manifest = manifest;
        _folder   = folder;
        _entry    = entry.Replace('\\', '/').TrimStart('/');
        _host     = "x" + new string(manifest.Id.Where(char.IsLetterOrDigit).Take(32).ToArray()).ToLowerInvariant() + ".silx";

        _web = new WebView2
               {
                   CreationProperties     = new CoreWebView2CreationProperties { UserDataFolder = UserDataFolder },
                   DefaultBackgroundColor = System.Drawing.Color.Black
               };
        Content =  _web;
        Loaded  += async (_, _) => await StartAsync();
    }

    /// <summary>The page asked to close the experience.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>The page asked to go fullscreen (true) or back to a window (false).</summary>
    public event EventHandler<bool>? FullscreenRequested;

    /// <summary>The page asked to open the package's Silo document.</summary>
    public event EventHandler? OpenDocumentRequested;

    /// <summary>The page set its title.</summary>
    public event EventHandler<string>? TitleChanged;

    private bool _started;

    private async Task StartAsync()
    {
        if (_started) return;
        _started = true;

        try
        {
            Directory.CreateDirectory(UserDataFolder);
            await _web.EnsureCoreWebView2Async();
        }
        catch (Exception ex)
        {
            _log.Error(ex, "WebView2 could not start for the Silx");
            Content = new TextBlock
                      {
                          Text = "This Silx needs the Microsoft Edge WebView2 runtime, which could not be started.\n" + ex.Message,
                          Foreground = System.Windows.Media.Brushes.White, Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap
                      };
            return;
        }

        var core = _web.CoreWebView2;
        var s    = core.Settings;
        s.AreDefaultContextMenusEnabled    = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsStatusBarEnabled               = false;
        s.IsZoomControlEnabled             = false;
        s.AreDevToolsEnabled               = Debugger.IsAttached;

        core.SetVirtualHostNameToFolderMapping(_host, _folder, CoreWebView2HostResourceAccessKind.DenyCors);
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += (_, e) =>
                                   {
                                       e.Handled = true;
                                       OpenOutside(e.Uri);
                                   };
        core.WebMessageReceived += OnWebMessageReceived;
        core.ContainsFullScreenElementChanged += (_, _) => FullscreenRequested?.Invoke(this, core.ContainsFullScreenElement);

        await core.AddScriptToExecuteOnDocumentCreatedAsync(BridgeScript());
        core.Navigate($"https://{_host}/{EntryPage()}");
    }

    /// <summary>The page to open: the entry itself when it is a page, else a generated page that shows the image or video.</summary>
    private string EntryPage()
    {
        string ext = Path.GetExtension(_entry).ToLowerInvariant();
        if (ext is ".html" or ".htm" or "") return Uri.EscapeDataString(_entry).Replace("%2F", "/");

        string src = WebUtility.HtmlEncode(_entry);
        string body = ext is ".mp4" or ".webm" or ".ogv"
                          ? $"<video src=\"{src}\" autoplay controls></video>"
                          : $"<img src=\"{src}\" alt=\"\">";
        string html = "<!doctype html><meta charset=\"utf-8\"><title></title><style>html,body{margin:0;height:100%;background:" +
                      WebUtility.HtmlEncode(_manifest.Experience.Background) +
                      "}body{display:flex;align-items:center;justify-content:center}img,video{max-width:100%;max-height:100%;object-fit:contain}</style>" + body;

        const string wrapper = "__silx_view.html";
        File.WriteAllText(Path.Combine(_folder, wrapper), html);
        return wrapper;
    }

    private string BridgeScript()
    {
        string manifest = _manifest.ToJson();
        return """
               (function () {
                 if (window.silx || !window.chrome || !window.chrome.webview) return;
                 var handlers = {};
                 function post(op, args) { window.chrome.webview.postMessage(JSON.stringify(Object.assign({ op: op }, args || {}))); }
                 window.chrome.webview.addEventListener('message', function (e) {
                   var m = typeof e.data === 'string' ? JSON.parse(e.data) : e.data;
                   (handlers[m.event] || []).forEach(function (h) { try { h(m); } catch (x) { console.error(x); } });
                 });
                 window.silx = Object.freeze({
                   manifest: MANIFEST,
                   close: function () { post('close'); },
                   setFullscreen: function (on) { post('fullscreen', { on: !!on }); },
                   openDocument: function () { post('openDocument'); },
                   setTitle: function (t) { post('title', { title: String(t) }); },
                   on: function (name, h) { (handlers[name] = handlers[name] || []).push(h); }
                 });
               })();
               """.Replace("MANIFEST", manifest);
    }

    /// <summary>Tells the page about something the host did (<c>silx.on(name, ...)</c>).</summary>
    public void Raise(string name, JsonObject? data = null)
    {
        if (_web.CoreWebView2 is not { } core) return;

        var m = data ?? new JsonObject();
        m["event"] = name;
        core.PostWebMessageAsString(m.ToJsonString());
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.TryGetWebMessageAsString());
            var       root = doc.RootElement;
            switch (root.TryGetProperty("op", out var op) ? op.GetString() : null)
            {
                case "close":
                    CloseRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case "fullscreen":
                    FullscreenRequested?.Invoke(this, root.TryGetProperty("on", out var on) && on.GetBoolean());
                    break;
                case "openDocument":
                    OpenDocumentRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case "title":
                    if (root.TryGetProperty("title", out var t) && t.GetString() is { } title) TitleChanged?.Invoke(this, title);
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Ignored a message from the Silx page");
        }
    }

    /// <summary>The page stays inside the package; http(s) links go to the person's browser.</summary>
    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme is "about" or "data" or "blob") return;
        if (string.Equals(uri.Host, _host, StringComparison.OrdinalIgnoreCase)) return;

        e.Cancel = true;
        OpenOutside(e.Uri);
    }

    private void OpenOutside(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Opening {url} failed", url);
        }
    }

    public void Dispose()
    {
        _web.Dispose();
    }
}
