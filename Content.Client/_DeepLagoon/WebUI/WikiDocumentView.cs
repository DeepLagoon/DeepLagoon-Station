using System.IO;
using Robust.Client.UserInterface.Controls;
using Robust.Client.WebView;
using Robust.Client.UserInterface;
using Robust.Shared.ContentPack;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Client._DeepLagoon.WebUI;

/// <summary>The same restricted wiki viewer is used by ordinary help and mandatory rules.</summary>
public sealed class WikiDocumentView : BoxContainer
{
    private readonly WikiRoutingConfiguration _configuration = IoCManager.Resolve<WikiRoutingConfiguration>();
    private readonly IUriOpener _uriOpener = IoCManager.Resolve<IUriOpener>();
    private readonly WebViewControl _web = new() { HorizontalExpand = true, VerticalExpand = true };
    private readonly Label _status = new();
    private readonly BoxContainer _relayActions = new();
    private readonly BoxContainer _confirmation = new() { Orientation = LayoutOrientation.Vertical };
    private string _directOrigin = "";
    private string _initialPath = "";
    private string? _statusKey;
    private readonly HashSet<string> _paths = new();
    private readonly string _treeScript;
    private string _origin = "";
    private string _treeRoot = "";
    private string _treeLocale = "";
    private string? _bookPath;
    private float _loadSeconds;
    private float _treeRefresh;
    private bool _ensureViewport;
    private bool _shuttingDown;

    public WikiDocumentView()
    {
        Orientation = LayoutOrientation.Vertical;
        HorizontalExpand = VerticalExpand = true;
        WebViewLifetime.Register(_web, () => _shuttingDown = true);
        using (var stream = IoCManager.Resolve<IResourceManager>().ContentFileRead(new ResPath("/Web/DeepLagoon/wiki-tree.js")))
        using (var reader = new StreamReader(stream)) _treeScript = reader.ReadToEnd();
        _web.AddBeforeBrowseHandler(BeforeBrowse);
        _web.AddResourceRequestHandler(ResourceRequest);
        AddChild(_status);
        var direct = new Button { Text = Loc.GetString("wiki-direct") };
        direct.OnPressed += _ => ShowConfirmation(true);
        var retry = new Button { Text = Loc.GetString("wiki-relay-retry") };
        retry.OnPressed += _ => Reload();
        _relayActions.AddChild(retry);
        _relayActions.AddChild(direct);
        _relayActions.Visible = false;
        AddChild(_relayActions);

        var warning = new RichTextLabel();
        warning.SetMessage(Loc.GetString("wiki-direct-warning"));
        var cancel = new Button { Text = Loc.GetString("wiki-direct-cancel") };
        cancel.OnPressed += _ => ShowConfirmation(false);
        var confirm = new Button { Text = Loc.GetString("wiki-direct-confirm") };
        confirm.OnPressed += _ => ConfirmDirect();
        _confirmation.AddChild(warning);
        _confirmation.AddChild(new BoxContainer { Children = { cancel, confirm } });
        _confirmation.Visible = false;
        AddChild(_confirmation);
        AddChild(_web);
    }

    private void ShowConfirmation(bool show)
    {
        _relayActions.Visible = !show;
        _confirmation.Visible = show;
    }

    private void ConfirmDirect()
    {
        if (!_confirmation.Visible || _shuttingDown) return;
        var url = _web.Url;
        var path = WikiNavigationPolicy.IsDocumentNavigation(url, _paths, _origin, _treeRoot, _bookPath)
            && WikiNavigationPolicy.TryUri(url, out var uri) ? uri.AbsolutePath + uri.Fragment : _initialPath;
        _confirmation.Visible = false;
        _origin = _directOrigin;
        Navigate(path);
    }

    public void LoadPath(string path, bool book = false)
    {
        _bookPath = book ? path : null;
        _status.Visible = true;
        _confirmation.Visible = _relayActions.Visible = false;
        _directOrigin = _configuration.Origin;
        _origin = _configuration.ViewerOrigin;
        _treeRoot = _configuration.TreeRoot;
        _treeLocale = _configuration.TreeLocale;
        _paths.Clear();
        var routes = _configuration.Read();
        foreach (var key in routes.Routes.Keys)
        {
            var destination = routes.Resolve(new[] { key });
            if (WikiNavigationPolicy.IsPath(destination)) _paths.Add(destination);
        }
        if (!WikiNavigationPolicy.IsOrigin(_origin) || !WikiNavigationPolicy.IsPath(path))
        {
            _web.Visible = false;
            SetStatus("wiki-page-unmapped");
            return;
        }
        _paths.Add(path);
        _initialPath = path;
        _relayActions.Visible = _origin != _directOrigin;
        _web.Visible = true;
        _ensureViewport = true;
        Navigate(path);
    }

    private void Navigate(string path)
    {
        _loadSeconds = 0;
        _treeRefresh = 0;
        SetStatus("wiki-loading");
        _web.Url = _origin + path;
    }

    private void SetStatus(string key)
    {
        if (_statusKey == key) return;
        _statusKey = key;
        _status.Text = Loc.GetString(key);
    }

    public void Reload() { _loadSeconds = 0; _web.Reload(); }

    private void BeforeBrowse(IBeforeBrowseContext context)
    {
        if (context.Method != "GET" || !WikiNavigationPolicy.IsDocumentNavigation(context.Url, _paths, _origin, _treeRoot, _bookPath))
        {
            context.DoCancel();
            if (_bookPath == null && context.Method == "GET" && context.UserGesture && !context.IsRedirect &&
                WikiNavigationPolicy.IsExternalLink(context.Url, _origin) &&
                WikiNavigationPolicy.IsExternalLink(context.Url, _directOrigin))
                _uriOpener.OpenUri(context.Url);
        }
    }

    private void ResourceRequest(IRequestHandlerContext context)
    {
        // Prototype portraits tint their RSI layers with embedded SVG filters.
        if (!context.IsDownload && !context.IsNavigation && context.Method == "GET" &&
            context.Url.StartsWith("data:image/", StringComparison.Ordinal)) return;
        if (!context.IsDownload && !context.IsNavigation && context.Method == "POST" &&
            WikiNavigationPolicy.IsTreeRequest(context.Url, _origin)) return;
        if (context.IsDownload || context.Method != "GET" ||
            (context.IsNavigation ? !WikiNavigationPolicy.IsDocumentNavigation(context.Url, _paths, _origin, _treeRoot, _bookPath) :
                !WikiNavigationPolicy.IsAsset(context.Url, _origin) &&
                !WikiNavigationPolicy.IsPage(context.Url, _paths, _origin, _treeRoot)))
            context.DoCancel();
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        if (_shuttingDown || !_web.Visible) return;
        _loadSeconds += args.DeltaSeconds;
        if (_ensureViewport && WebViewLifetime.InitializeViewport(_web))
        {
            _ensureViewport = false;
        }
        _treeRefresh -= args.DeltaSeconds;
        if (!_web.IsLoading && _treeRefresh <= 0)
        {
            _treeRefresh = 1;
            _web.ExecuteJavaScript("window.__deepLagoonWikiConfig=" + new TguiData()
                .String("root", _treeRoot).String("locale", _treeLocale).Bool("book", _bookPath != null) + ";" + _treeScript);
        }
        SetStatus(_web.IsLoading
            ? (_loadSeconds >= 30 ? "wiki-load-timeout" : "wiki-loading") : "wiki-load-hint");
        _status.Visible = _bookPath == null || _web.IsLoading;
    }

    protected override void EnteredTree()
    {
        base.EnteredTree();
        _ensureViewport = true;
    }

    [Obsolete("Controls should only be removed from UI tree instead of being disposed")]
    protected override void Dispose(bool disposing)
    {
        _web.RemoveBeforeBrowseHandler(BeforeBrowse);
        _web.RemoveResourceRequestHandler(ResourceRequest);
        WebViewLifetime.Close(_web);
        WebViewLifetime.DetachClosingChildren(this);
        base.Dispose(disposing);
    }
}
