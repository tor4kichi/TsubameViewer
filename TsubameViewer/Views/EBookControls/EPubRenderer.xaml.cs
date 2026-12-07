using R3;
using R3.Extensions;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using TsubameViewer.Core.Helpers;
using TsubameViewer.Core.Models.EBook;
using TsubameViewer.Views.Helpers;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ZLinq;
using CommunityToolkit.WinUI;

#nullable enable
namespace TsubameViewer.Views.EBookControls;

public sealed partial class EPubRenderer : UserControl
{


    public bool IsVerticalLayout
    {
        get { return (bool)GetValue(IsVerticalLayoutProperty); }
        private set { SetValue(IsVerticalLayoutProperty, value); }
    }

    public static readonly DependencyProperty IsVerticalLayoutProperty =
        DependencyProperty.Register("IsVerticalLayout", typeof(bool), typeof(EPubRenderer), new PropertyMetadata(false));





    public bool NowRightToLeftReadingMode
    {
        get { return (bool)GetValue(NowRightToLeftReadingModeProperty); }
        set { SetValue(NowRightToLeftReadingModeProperty, value); }
    }

    public static readonly DependencyProperty NowRightToLeftReadingModeProperty =
        DependencyProperty.Register("NowRightToLeftReadingMode", typeof(bool), typeof(EPubRenderer), new PropertyMetadata(false));


    public bool NowOnlyImageView
    {
        get { return (bool)GetValue(NowOnlyImageViewProperty); }
        private set { SetValue(NowOnlyImageViewProperty, value); }
    }

    public static readonly DependencyProperty NowOnlyImageViewProperty =
        DependencyProperty.Register("NowOnlyImageView", typeof(bool), typeof(EPubRenderer), new PropertyMetadata(false));



    public Color PageBackgroundColor
    {
        get { return (Color)GetValue(PageBackgroundColorProperty); }
        set { SetValue(PageBackgroundColorProperty, value); }
    }

    public static readonly DependencyProperty PageBackgroundColorProperty =
        DependencyProperty.Register("PageBackgroundColor", typeof(Color), typeof(EPubRenderer), new PropertyMetadata(Windows.UI.Color.FromArgb(0, 0, 0, 0), OnSomeStylePropertyChanged));




    public int TotalInnerPageCount
    {
        get { return (int)GetValue(TotalInnerPageCountProperty); }
        private set { SetValue(TotalInnerPageCountProperty, value); }
    }

    public static readonly DependencyProperty TotalInnerPageCountProperty =
        DependencyProperty.Register("TotalInnerPageCount", typeof(int), typeof(EPubRenderer), new PropertyMetadata(0));




    public int CurrentInnerPage
    {
        get { return (int)GetValue(CurrentInnerPageProperty); }
        private set { SetValue(CurrentInnerPageProperty, value); }
    }

    public static readonly DependencyProperty CurrentInnerPageProperty =
        DependencyProperty.Register("CurrentInnerPage", typeof(int), typeof(EPubRenderer), new PropertyMetadata(0));





    public int FirstApproachingPageIndex
    {
        get { return (int)GetValue(FirstApproachingPageIndexProperty); }
        set { SetValue(FirstApproachingPageIndexProperty, value); }
    }

    public static readonly DependencyProperty FirstApproachingPageIndexProperty =
        DependencyProperty.Register("FirstApproachingPageIndex", typeof(int), typeof(EPubRenderer), new PropertyMetadata(0));



    public int PreservedCurrentInnerPageIndex
    {
        get { return (int)GetValue(PreservedCurrentInnerPageIndexProperty); }
        set { SetValue(PreservedCurrentInnerPageIndexProperty, value); }
    }

    public static readonly DependencyProperty PreservedCurrentInnerPageIndexProperty =
        DependencyProperty.Register("PreservedCurrentInnerPageIndex", typeof(int), typeof(EPubRenderer), new PropertyMetadata(0));







    public int ColumnCount
    {
        get { return (int)GetValue(ColumnCountProperty); }
        set { SetValue(ColumnCountProperty, value); }
    }

    public static readonly DependencyProperty ColumnCountProperty =
        DependencyProperty.Register("ColumnCount", typeof(int), typeof(EPubRenderer), new PropertyMetadata(1, OnSomeStylePropertyChanged));


    public string ContentsFontFamily
    {
        get { return (string)GetValue(ContentsFontFamilyProperty); }
        set { SetValue(ContentsFontFamilyProperty, value); }
    }

    public static readonly DependencyProperty ContentsFontFamilyProperty =
        DependencyProperty.Register("ContentsFontFamily", typeof(string), typeof(EPubRenderer), new PropertyMetadata(null, OnSomeStylePropertyChanged));



    public string RubyFontFamily
    {
        get { return (string)GetValue(RubyFontFamilyProperty); }
        set { SetValue(RubyFontFamilyProperty, value); }
    }

    public static readonly DependencyProperty RubyFontFamilyProperty =
        DependencyProperty.Register("RubyFontFamily", typeof(string), typeof(EPubRenderer), new PropertyMetadata(null, OnSomeStylePropertyChanged));





    public double LetterSpacingInPixel
    {
        get { return (double)GetValue(LetterSpacingInPixelProperty); }
        set { SetValue(LetterSpacingInPixelProperty, value); }
    }

    public static readonly DependencyProperty LetterSpacingInPixelProperty =
        DependencyProperty.Register("LetterSpacingInPixel", typeof(double), typeof(EPubRenderer), new PropertyMetadata(0.0, OnSomeStylePropertyChanged));





    public double LineHeightInNoUnit
    {
        get { return (double)GetValue(LineHeightInNoUnitProperty); }
        set { SetValue(LineHeightInNoUnitProperty, value); }
    }

    public static readonly DependencyProperty LineHeightInNoUnitProperty =
        DependencyProperty.Register("LineHeightInNoUnit", typeof(double), typeof(EPubRenderer), new PropertyMetadata(1.5, OnSomeStylePropertyChanged));




    public double RubyFontSizeInPixel
    {
        get { return (double)GetValue(RubyFontSizeInPixelProperty); }
        set { SetValue(RubyFontSizeInPixelProperty, value); }
    }

    public static readonly DependencyProperty RubyFontSizeInPixelProperty =
        DependencyProperty.Register("RubyFontSizeInPixel", typeof(double), typeof(EPubRenderer), new PropertyMetadata(10.0, OnSomeStylePropertyChanged));




    public Color FontColor
    {
        get { return (Color)GetValue(FontColorProperty); }
        set { SetValue(FontColorProperty, value); }
    }

    public static readonly DependencyProperty FontColorProperty =
        DependencyProperty.Register("FontColor", typeof(Color), typeof(EPubRenderer), new PropertyMetadata(Windows.UI.Color.FromArgb(0, 0, 0, 0), OnSomeStylePropertyChanged));




    public WritingMode OverrideWritingMode
    {
        get { return (WritingMode)GetValue(OverrideWritingModeProperty); }
        set { SetValue(OverrideWritingModeProperty, value); }
    }

    public static readonly DependencyProperty OverrideWritingModeProperty =
        DependencyProperty.Register("OverrideWritingMode", typeof(WritingMode), typeof(EPubRenderer), new PropertyMetadata(WritingMode.Inherit, OnSomeStylePropertyChanged));

    public XmlDocument PageHtml
    {
        get { return (XmlDocument)GetValue(PageHtmlProperty); }
        set { SetValue(PageHtmlProperty, value); }
    }

    public static readonly DependencyProperty PageHtmlProperty =
        DependencyProperty.Register("PageHtml", typeof(XmlDocument), typeof(EPubRenderer), new PropertyMetadata(null, OnPageHtmlPropertyChanged ));

    static async void OnPageHtmlPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var _this = (EPubRenderer)d;
        using var _ = await _domUpdateLock.LockAsync(default);
        await _this.EnsureWebViewInitializedAsync();

        _this._sw.Restart();
        if (e.NewValue is XmlDocument newPageHtml)
        {
            _this._innerCurrentPage = 0;
            _this._innerPageCount = 0;
            _this.ContentRefreshStarting?.Invoke(_this, EventArgs.Empty);
            _this.WebView.NavigateToString(_this.ToStyleEmbedHtml(newPageHtml));
        }
        else
        {
            _this.WebView.NavigateToString(string.Empty);
        }

    }

    readonly Stopwatch _sw = new Stopwatch();

    static void OnSomeStylePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((EPubRenderer)d).ResetEmbedStyleText();
    }


    string? _embedStyleText;

    void ResetEmbedStyleText()
    {
        _embedStyleText = null;
    }
    string GetOrCreateEmbedStyleText()
    {
        return _embedStyleText ??= MakeEmbedStyleText();
    }
    string MakeEmbedStyleText()
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("html, body {");
        if (OverrideWritingMode == WritingMode.Horizontal_TopToBottom)
        {
            sb.Append($"writing-mode: horizontal-tb !important;");
        }
        else if (OverrideWritingMode == WritingMode.Vertical_RightToLeft)
        {
            sb.Append($"writing-mode: vertical-rl !important;");
        }
        else if (OverrideWritingMode == WritingMode.Vertical_LeftToRight)
        {
            sb.Append($"writing-mode: vertical-lr !important;");
        }
        else
        {
            sb.Append($"writing-mode: inherit !important;");
        }
        var backgroundColor = PageBackgroundColor;
        var themeColor = ((SolidColorBrush)PageBackground.Background).Color;
        var alpha = backgroundColor.A;
        var red = (backgroundColor.R * alpha + themeColor.R * (255 - alpha) + 127) / 255;
        var green = (backgroundColor.G * alpha + themeColor.G * (255 - alpha) + 127) / 255;
        var blue = (backgroundColor.B * alpha + themeColor.B * (255 - alpha) + 127) / 255;
        sb.Append($"background-color: #{red:X2}{green:X2}{blue:X2} !important;");
        sb.Append("}");

        sb.Append("body, p, span, strong, small, h1, h2, h3, h4, h5, h6{");
        sb.Append($"letter-spacing: {LetterSpacingInPixel}px !important;");
        var lineHeight = LineHeightInNoUnit.ToString(CultureInfo.InvariantCulture);
        var rubyFontSize = RubyFontSizeInPixel.ToString(CultureInfo.InvariantCulture);
        sb.Append($"line-height: calc({lineHeight}em + {rubyFontSize}px) !important;");
        if (ContentsFontFamily != null)
        {
            sb.Append($"font-family: \"{ContentsFontFamily}\" !important;");
        }
        if (FontColor.A != 0x00)
        {
            var color = FontColor;
            color.A = 0xff;
            sb.Append($"color: rgba({color.R},{color.G},{color.B},{color.A}) !important;");
        }
        else 
        {
            sb.Append($"color: inherit !important;");
        }

        sb.Append("}");

        if (FontColor.A != 0x00)
        {
            var color = FontColor;
            color.A = 0xff;
            sb.Append($"a:link {{ color: rgba({color.R},{color.G},{color.B},{color.A}) !important; }}");
            sb.Append($"a:visited {{ color: rgba({color.R},{color.G},{color.B},{color.A}) !important; }}");
            sb.Append($"a:hover {{ color: rgba({color.R},{color.G},{color.B},{color.A}) !important; }}");
            sb.Append($"a:active {{ color: rgba({color.R},{color.G},{color.B},{color.A}) !important; }}");
        }
        else
        {
            sb.Append($"a:link {{ color: inherit !important; }}");
            sb.Append($"a:visited {{ color: inherit !important; }}");
            sb.Append($"a:hover {{ color: inherit !important; }}");
            sb.Append($"a:active {{ color: inherit !important; }}");
        }

        if (ColumnCount > 1)
        {
            sb.Append(@"
                   img, image {
                    max-height: 100%!important;
                    max-width: 100%!important;
                    margin-left: 32px!important;
                    margin-right: 32px!important;

                    display: block!important;
                    break-before: always!important;
                    break-after: always!important;
                    break-inside: avoid!important;
                }
                ");
        }
        else // if (ColumnCount == 1)
        {
            sb.Append(@"
                   img, image {
                    max-height: 100vh!important;
                    max-width: 100%!important;
                    margin-left: 32px!important;
                    margin-right: 32px!important;

                    display: block!important;
                    break-before: always!important;
                    break-after: always!important;
                    break-inside: avoid!important;
                }
                ");
        }


        sb.Append("ruby {");
        sb.Append($"line-height: {lineHeight}em !important;");
        sb.Append("}");

        sb.Append("rt {");
        sb.Append($"font-size: {rubyFontSize}px !important;");
        if (RubyFontFamily != null)
        {
            sb.Append($"font-family: \"{RubyFontFamily}\" !important;");
        }
        else if (ContentsFontFamily != null)
        {
            sb.Append($"font-family: \"{ContentsFontFamily}\" !important;");
        }
        sb.Append("}");
        return sb.ToString();
    }

    StringBuilder _htmlSb = new();
    // evalでdocument.headにstyleタグを追加しても反映されないため
    // html文字列に直接埋め込む
    string ToStyleEmbedHtml(XmlDocument pageHtml)
    {
        if (pageHtml == null) { return ""; }

        string ePubRendererCss = GetOrCreateEmbedStyleText();

        var xmlDoc = pageHtml;

        var head = xmlDoc.DocumentElement["head"];
        var cssItems = new[] { ePubRendererCss };
        foreach (var css in cssItems)
        {
            var cssNode = xmlDoc.CreateElement("style");
            var typeAttr = xmlDoc.CreateAttribute("type");
            typeAttr.Value = "text/css";
            cssNode.Attributes.Append(typeAttr);
            cssNode.InnerText = css;
            head.AppendChild(cssNode);
        }

        //{
        //    StringBuilder sb = new StringBuilder();
        //    AppendAllScript(sb);
        //    var scriptNode = xmlDoc.CreateElement("script");
        //    var typeAttr = xmlDoc.CreateAttribute("type");
        //    typeAttr.Value = "text/javascript";
        //    scriptNode.Attributes.Append(typeAttr);
        //    scriptNode.InnerText = sb.ToString();
        //    head.AppendChild(scriptNode);
        //}
        StringBuilder sb = new StringBuilder();
        foreach (var appendScript in _scriptsAppender)
        {
            sb.Clear();
            appendScript(sb);
            var scriptNode = xmlDoc.CreateElement("script");
            var typeAttr = xmlDoc.CreateAttribute("type");
            typeAttr.Value = "text/javascript";
            scriptNode.Attributes.Append(typeAttr);
            scriptNode.InnerText = sb.ToString();
            head.AppendChild(scriptNode);
        }

        // 末尾にスクロール領域を拡張するための空白要素を追加
        var body = xmlDoc.DocumentElement["body"];
        var spacer = xmlDoc.CreateElement("strong"); // 各ページの高さ計算に引っかからない要素を利用したい
        spacer.SetAttribute("id", "tv_tail_spacer");
        string spacerStyle;
        float factor = 1.5f;
        if (OverrideWritingMode == WritingMode.Vertical_RightToLeft || OverrideWritingMode == WritingMode.Vertical_LeftToRight)
        {
            spacerStyle = $"display:block; width:calc(100vw * {factor:F1}); height:1px; background:transparent;";
        }
        else
        {
            spacerStyle = $"display:block; height:calc(100vh * {factor:F1}); width:1px; background:transparent;";
        }
        spacer.SetAttribute("style", spacerStyle);
        body.AppendChild(spacer);

        using (var stringWriter = new StringWriter())
        using (var xmlTextWriter = XmlWriter.Create(stringWriter))
        {
            xmlDoc.WriteTo(xmlTextWriter);
            xmlTextWriter.Flush();
            return stringWriter.GetStringBuilder().ToString();
        }
    }

    public EPubRenderer()
    {
        this.InitializeComponent();

        WebView.CoreWebView2Initialized += WebView_CoreWebView2Initialized;
        Loaded += EPubRenderer_Loaded;
        Unloaded += EPubRenderer_Unloaded;
        ActualThemeChanged += EPubRenderer_ActualThemeChanged;
    }

    void WebView_CoreWebView2Initialized(WebView2 sender, CoreWebView2InitializedEventArgs args)
    {
        if (args.Exception != null)
        {
            Debug.WriteLine($"WebView2 initialization event failed (HRESULT 0x{args.Exception.HResult:X8}): {args.Exception}");
        }
    }

    void EPubRenderer_ActualThemeChanged(FrameworkElement sender, object args)
    {
        ResetEmbedStyleText();
        if (_compositeDisposable != null && PageHtml != null)
        {
            ReloadPageHtml();
        }
    }



    IDisposable? _compositeDisposable;
    Task? _webViewInitializationTask;
    bool _navigationEventsAttached;
    static readonly Lazy<Task<CoreWebView2Environment>> _webViewEnvironment = new(CreateWebViewEnvironmentAsync);

    static async Task<CoreWebView2Environment> CreateWebViewEnvironmentAsync()
    {
        CoreWebView2EnvironmentOptions environmentOptions = new CoreWebView2EnvironmentOptions();
        environmentOptions.AdditionalBrowserArguments = "--disable-features=msSmartScreenProtection";
        
        string browserExecutableFolder = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "Browser");
        string userDataFolder = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "WebView2");
        return await CoreWebView2Environment.CreateWithOptionsAsync(browserExecutableFolder, userDataFolder, environmentOptions);
    }

    Task EnsureWebViewInitializedAsync()
    {
        return _webViewInitializationTask ??= InitializeWebViewAsync();
    }

    async Task InitializeWebViewAsync()
    {
        string initializationStage = "environment creation";
        try
        {
            CoreWebView2Environment environment = await _webViewEnvironment.Value;
            initializationStage = "WebView2 control initialization";
            await WebView.EnsureCoreWebView2Async();
            var coreWebView2 = WebView.CoreWebView2
                ?? throw new InvalidOperationException("EnsureCoreWebView2Async returned, but CoreWebView2 is null. See the CoreWebView2Initialized event output for the initialization exception.");
            coreWebView2.AddWebResourceRequestedFilter("https://dummy.com/*", CoreWebView2WebResourceContext.All);
            coreWebView2.WebResourceRequested += WebView_WebResourceRequested;
            AttachNavigationEvents();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WebView2 {initializationStage} failed (HRESULT 0x{ex.HResult:X8}): {ex}");
            throw;
        }
    }

    void AttachNavigationEvents()
    {
        if (_navigationEventsAttached) { return; }

        WebView.NavigationStarting += WebView_NavigationStarting;
        WebView.NavigationCompleted += WebView_NavigationCompleted;
        WebView.CoreWebView2.DOMContentLoaded += WebView_DOMContentLoaded;
        _navigationEventsAttached = true;
    }

    void DetachNavigationEvents()
    {
        if (!_navigationEventsAttached) { return; }

        WebView.NavigationStarting -= WebView_NavigationStarting;
        WebView.NavigationCompleted -= WebView_NavigationCompleted;
        WebView.CoreWebView2.DOMContentLoaded -= WebView_DOMContentLoaded;
        _navigationEventsAttached = false;
    }

    async void EPubRenderer_Loaded(object sender, RoutedEventArgs e)
    {
        DisposableBuilder db = new();
        var dispatcher = Dispatcher;
        
        _isFirstContent = true;

        R3.Observable.Merge(
            this.GetWindow().ObserveSizeChanged().AsUnitObservable(),
            this.ObserveSizeChanged().AsUnitObservable()
            )
            .DebounceFrame(1)
            .Where(x => !_isFirstContent)            
            .Do(_ => ContentRefreshStarting?.Invoke(this, EventArgs.Empty))
            .ThrottleFirstFrame(5)
            .Where(x => !_isFirstContent)
            .Where(x => this.Visibility == Visibility.Visible)
            .SubscribeAwait(async (args, ct) =>
            {
                WebView.Reload();
            }, AwaitOperation.Sequential)
            .AddTo(ref db);

        new[]
        {
            this.ObserveDependencyProperty(PageBackgroundColorProperty),
            this.ObserveDependencyProperty(FontSizeProperty),
            this.ObserveDependencyProperty(LetterSpacingInPixelProperty),
            this.ObserveDependencyProperty(LineHeightInNoUnitProperty),
            this.ObserveDependencyProperty(RubyFontSizeInPixelProperty),
            this.ObserveDependencyProperty(ContentsFontFamilyProperty),
            this.ObserveDependencyProperty(RubyFontFamilyProperty),
            this.ObserveDependencyProperty(FontColorProperty),
            this.ObserveDependencyProperty(OverrideWritingModeProperty),
            this.ObserveDependencyProperty(ColumnCountProperty),
        }
        .Merge()
        .ThrottleFirstLast(TimeSpan.FromMilliseconds(50))
        .Subscribe(_ => ReloadPageHtml())
        .AddTo(ref db);

        _compositeDisposable = db.Build();

    }

    void EPubRenderer_Unloaded(object sender, RoutedEventArgs e)
    {
        DetachNavigationEvents();

        _compositeDisposable?.Dispose();
        _compositeDisposable = null;

        if (WebView.CoreWebView2 != null)
        {
            WebView.NavigateToString(string.Empty);
        }
        _innerPageCount = 0;
        _innerCurrentPage = 0;
    }



    void WebView_WebResourceRequested(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        WebResourceRequested?.Invoke(sender, args);
    }

    public event TypedEventHandler<CoreWebView2, CoreWebView2WebResourceRequestedEventArgs>? WebResourceRequested;




    void WebView_NavigationStarting(WebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        //using var _ = await _domUpdateLock.LockAsync(default);
    }

    void WebView_NavigationCompleted(WebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        d().FireAndForgetSafe(); 
        async Task d()
        {
            using var _ = await _domUpdateLock.LockAsync(default);
            ContentRefreshComplete?.Invoke(this, EventArgs.Empty);
        }
        
    }

    public event EventHandler? ContentRefreshStarting;
    public event EventHandler? ContentRefreshComplete;

    static Core.AsyncLock _domUpdateLock = new ();

    bool _isFirstContent = true;
    int _innerCurrentPage;
    int _innerPageCount;
    int _webViewScrollableSize;
    double _onePageScrollSize;


    public bool CanGoNext()
    {
        return _innerCurrentPage + 1 < _innerPageCount;
    }

    public void GoNext()
    {
        d().FireAndForgetSafe();
        async Task d()
        {
            using var _ = await _domUpdateLock.LockAsync(default);

            if (!CanGoNext()) { return; }

            _innerCurrentPage++;
            CurrentInnerPage = _innerCurrentPage;
            Debug.WriteLine($"InnerPage: {_innerCurrentPage}/{_innerPageCount}");
            await SetScrollPositionAsync();
        }
    }


    public bool CanGoPreview()
    {
        return _innerCurrentPage > 0;
    }

    public void GoPreview()
    {
        d().FireAndForgetSafe();
        async Task d()
        {
            using var _ = await _domUpdateLock.LockAsync(default);

            if (!CanGoPreview()) { return; }

            _innerCurrentPage--;
            CurrentInnerPage = _innerCurrentPage;
            Debug.WriteLine($"InnerPage: {_innerCurrentPage}/{_innerPageCount}");
            await SetScrollPositionAsync();
        }
    }


    public void Refresh()
    {
        WebView.Reload();
    }


    void ReloadPageHtml()
    {
        ContentRefreshStarting?.Invoke(this, EventArgs.Empty);
        WebView.NavigateToString(this.ToStyleEmbedHtml(PageHtml));
    }


    public void PrepareTocSelectionChange()
    {
        PreservedCurrentInnerPageIndex = 0;
        _isGoNextOrPreview = true;
    }


    public void PrepareGoNext()
    {
        PreservedCurrentInnerPageIndex = 0;
        _isGoNextOrPreview = true;
    }

    public void PrepareGoPreview()
    {
        PreservedCurrentInnerPageIndex = int.MaxValue;
        _isGoNextOrPreview = true;
    }

    private bool _isGoNextOrPreview;


    static Action<StringBuilder>[] _scriptsAppender = new[] 
    { 
        AppendGetWritingModeScript,
        AppendSetVerticalBodyStyleScript,
        AppendSetHorizontalBodyStyleScript,
        AppendGetSizeListScript,
        PushEmptyParagraphScript,
        GetWindowWidthScript,
        GetWindowHeightScript,
        SetScrollPositionScript
    };

    private StringBuilder AppendAllScript(StringBuilder sb)
    {
        foreach (var appendScript in _scriptsAppender)
        {
            appendScript(sb);            
        }
        return sb;
    }


    // javascript のテンプレートリテラルを利用する場合は バッククオート ` で 文字列を囲み、変数は ${} で囲む
    // see@ https://developer.mozilla.org/ja/docs/Web/JavaScript/Reference/Template_literals

    static void AppendGetWritingModeScript(StringBuilder sb)
    {
        sb.AppendLine(@"function GetWritingMode() { return window.getComputedStyle(document.body).getPropertyValue('writing-mode'); }");
    }
    async Task<string> InvokeScriptAsync(string functionName, string[]? arguments)
    {
        var argumentsJson = JsonSerializer.Serialize(arguments ?? Array.Empty<string>());
        var script = $"window[{JsonSerializer.Serialize(functionName)}].apply(window, {argumentsJson})";
        var resultJson = await WebView.ExecuteScriptAsync(script);
        using var result = JsonDocument.Parse(resultJson);
        return result.RootElement.ValueKind == JsonValueKind.String
            ? result.RootElement.GetString()!
            : result.RootElement.ToString();
    }

    async Task<string> GetWritingModeAsync()
    {
        return await InvokeScriptAsync("GetWritingMode", null);
    }

    static void AppendSetVerticalBodyStyleScript(StringBuilder sb)
    {
        sb.AppendLine(
@"function SetVerticalBodyStyle(webViewWidth, webViewHeight, columnCount, fontSize) {
document.body.style = `width: 100vw; overflow: hidden; max-width: ${webViewWidth}; max-height: ${webViewHeight}px; column-count: ${columnCount}; column-rule-width: 0px; column-gap: 1em; font-size: ${fontSize}px;`;
}"
);        
    }

    async Task SetVerticalBodyStyleAsync(double webViewWidth, double height, int columnCount, double fontSize)
    {
        await InvokeScriptAsync("SetVerticalBodyStyle", new [] { webViewWidth.ToString("F0"), height.ToString("F0"), columnCount.ToString(), fontSize.ToString("F0") });
    }

    static void AppendSetHorizontalBodyStyleScript(StringBuilder sb)
    {
        sb.AppendLine(
@"function SetHorizontalBodyStyle(webViewWidth, webViewHeight, columnCount, fontSize){
document.body.style = `overflow: hidden; max-width: ${webViewWidth}; max-height: ${webViewHeight}px; column-count: ${columnCount}; column-rule-width: 0px; column-gap: 1em; font-size:${fontSize}px; margin-bottom:48px;`;
};"
);
    }

    async Task SetHorizontalBodyStyleAsync(double webViewWidth, double webViewHeight, int columnCount, double fontSize)
    {
        await InvokeScriptAsync("SetHorizontalBodyStyle", new[] { webViewWidth.ToString("F0"), webViewHeight.ToString("F0"), columnCount.ToString(), fontSize.ToString("F0") });
    }


    static void AppendGetSizeListScript(StringBuilder sb)
    {        
        sb.AppendLine(
@"function GetSizeList(isVerticalString)
{
let isVertical = JSON.parse(isVerticalString.toLowerCase()) == true;
var heightArray = [];
var count = 0;    
let set = new Set();
// Inline ExtractCommonHeight for all element types
let elements = [
    document.body.getElementsByTagName('p'),
    document.body.getElementsByTagName('div'),
    document.body.getElementsByTagName('span'),
    document.body.getElementsByTagName('img'),
    document.body.getElementsByTagName('td')
];

for (let elemList of elements) {
    for (let item of elemList) {
        let elementScrollTop = isVertical ? item.offsetTop : item.offsetLeft;
        if (elementScrollTop == null) { continue; }
        set.add(elementScrollTop);
    }
}
return JSON.stringify(Array.from(set));
};");
    }
    static void PushEmptyParagraphScript(StringBuilder sb)
    {
        sb.AppendLine(
"""            
            function PushEmptyParagraph()
            {
                for (var i = 0; i != 50; i++)
                {
                    document.body.appendChild(document.createElement(`p`));
                }
            }
            """);
    }

    static void GetWindowWidthScript(StringBuilder sb)
    {
        sb.AppendLine(
"""            
            function GetWindowWidth()
            {
                return window.innerWidth.toString();
            }
            """);
    }

    static void GetWindowHeightScript(StringBuilder sb)
    {
        sb.AppendLine(
"""            
            function GetWindowHeight()
            {
                return window.innerHeight.toString();
            }
            """);
    }

    static void SetScrollPositionScript(StringBuilder sb)
    {
        sb.AppendLine(
"""            
            function SetScrollPosition(scrollPositionString, isVerticalString)
            {
                let pos = parseInt(scrollPositionString, 10);
                let isVertical = JSON.parse(isVerticalString.toLowerCase());
                window.scrollTo(isVertical ? 0 : pos, isVertical ? pos : 0);
            }
            """);
    }
    async Task<int[]> GetSizeListAsync(bool isVertical)
    {
        var sizeList = await InvokeScriptAsync("GetSizeList", new[] { isVertical.ToString() });
        //Debug.WriteLine(sizeList);
        return JsonSerializer.Deserialize<int[]>(sizeList)!;        
    }

    void WebView_DOMContentLoaded(CoreWebView2 sender, CoreWebView2DOMContentLoadedEventArgs args)
    {
        if (PageHtml == null) { return; }
#if DEBUG
        PerfomanceStopWatch sw = PerfomanceStopWatch.StartNew("DOMContentLoaded");
#endif
        d().FireAndForgetSafe();
        async Task d()
        {
            using var _ = await _domUpdateLock.LockAsync(default);

            var oldPageCount = _innerPageCount == 0 ? 1 : _innerPageCount;
            var oldCurrentPageIndex = _innerCurrentPage;
            //
            // 段組みレイアウトについて
            // column-countを1以上に指定してやると単純にそれだけの段に分かれた表示にできるが
            // 例えば縦書きなら横幅をViewPortサイズに限定することで縦長の段組みを描画できる
            // 縦に等間隔に並んだページに対してページ高さと同等のスクロール量をページ毎に設定することで
            // ページ送りを表現している。
            //

            {
                // 縦書きかをチェック
                var writingModeString = await GetWritingModeAsync();
                IsVerticalLayout = writingModeString switch
                {
                    "vertical-rl" => true,
                    "vertical-lr" => true,
                    "sideways-rl" => true,
                    "sideways-lr" => true,
                    _ => false,
                };

                NowRightToLeftReadingMode = writingModeString.EndsWith("rl");

                Debug.WriteLine($"writingModeString: {writingModeString}, IsVerticalLayout: {IsVerticalLayout}");
            }

#if DEBUG
        sw.ElapsedWrite("check vertical writting");
#endif
            var columnCount = ColumnCount;
            if (IsVerticalLayout)
            {
                // heightを指定しないと overflow: hidden; が機能しない
                // width: 100vwとすることで表示領域に幅を限定する。段組みをビューポートの高さを越えて縦長に描画させるために必要。
                // column-countは表示領域に対して分割数の上限。段組み描画のために必要。
                // column-rule-widthはデフォルトでmidium。アプリ側での細かい高さ計算の省略ために0pxに指定。
                await SetVerticalBodyStyleAsync(
                    WebView.ActualWidth,
                    WebView.ActualHeight + 4,
                    columnCount,
                    FontSize);
            }
            else
            {
                // Note: -8は下側と右側の見切れ対策
                await SetHorizontalBodyStyleAsync(WebView.ActualWidth - 8, WebView.ActualHeight - 128, columnCount, FontSize);
            }

#if DEBUG
        sw.ElapsedWrite("check content width/height limitation.");
#endif
            //
            // １ページの高さを求める
            // ページの各要素のoffsetが各ページごとのスクロール基準位置の候補となる。
            // 章のタイトルなどズレているものもあるため、
            // アプリ側でスクロール基準位置として使えない値を切り落とす。
            // 先頭からいくつか候補の値をピックアップして、
            // ある値がより多くの他のスクロール基準位置の値を割り切れた(X mod value == 0)場合に１ページの高さとして扱う。
            // 
            {
                // 1ページの高さを求める
                // ページ全体の高さを求める
                // ページ数を求める
                // 現状は重すぎる、特にquerySelectorAllが激重、eval関係なくこれが原因

                using var sizeItems = (await GetSizeListAsync(IsVerticalLayout))!.AsValueEnumerable().Distinct().Order().ToArrayPool();
                var sizeItemsSpan = sizeItems.ArraySegment;
#if DEBUG
            sw.ElapsedWrite("check page sizeList.");
#endif
                var offset = sizeItemsSpan.ElementAtOrDefault(0);
                using var relSizeItems = sizeItems.AsValueEnumerable().Select(x => x - offset).ToArrayPool();
                var relSizeItemsSpan = relSizeItems.ArraySegment;
                Debug.WriteLine($"offset: {offset}");
                Debug.WriteLine(relSizeItemsSpan.AsValueEnumerable().JoinToString(','));
                var pageRealSize = IsVerticalLayout ? await GetPageHeight() : await GetPageWidth();

                int heroPageHeight = relSizeItemsSpan.FirstOrDefault(x => x + 12 > pageRealSize);
#if DEBUG
            sw.ElapsedWrite("culc hero page size.");
#endif
                if (heroPageHeight == -1)
                {
                    heroPageHeight = relSizeItemsSpan.ElementAtOrDefault(1);
                }
                if (ActualHeight > relSizeItemsSpan[^1])
                {
                    _innerPageCount = relSizeItemsSpan.Where(x => x == 0 || x > ActualHeight).Count();
                    _onePageScrollSize = heroPageHeight;
                    _webViewScrollableSize = heroPageHeight;

                    // 1ページに収まってる場合は画像のみのページかどうかをチェックする
                    var pCount = int.Parse(await InvokeScriptAsync("eval", new[] { "document.querySelectorAll('p').length.toString();" }));
                    NowOnlyImageView = pCount <= 2;
                    if (NowOnlyImageView)
                    {
                        _innerPageCount = 1;
                    }

                    _innerPageScrollPositions.Clear();
                    _innerPageScrollPositions.AddRange(relSizeItemsSpan.Where(x => x == 0 || x > pageRealSize - 8));
                    if (_innerPageCount == 1 && heroPageHeight != 0 && relSizeItemsSpan[^1] == heroPageHeight)
                    {
                        _innerPageCount++;
                        _innerPageScrollPositions.Add(heroPageHeight);
                    }
                }
                else
                {
                    int _lastSize = -1;
                    float _allowableError = heroPageHeight / 1.05f;
                    float invHeroPageHeight = 1 / (float)heroPageHeight;
                    using var pageScrollPositions = relSizeItemsSpan.AsValueEnumerable().Where(x =>
                        {
                            if (x != 0 && x < heroPageHeight) { return false; }
                            var div = x * invHeroPageHeight;
                            var small = div - (long)div;
                            return small > 0.90 || small < 0.10; // 緩い分にはOK、誤差0.03にするとむしろ漏れる
                        })
                        .Where(x =>
                        {
                            // ページサイズより小さいページ位置はスキップ
                            if (x == 0 || x - _lastSize > _allowableError)
                            {
                                _lastSize = x;
                                return true;
                            }
                            else { return false; }
                        })
                        .ToArrayPool();
                    /* Note1: 画面上部に前ページの情報が映らないようにする補正 */ 
                    /* Note2: 補正を追加すると通常のページの上下がズレるので取りやめ */

                    Debug.WriteLine(pageScrollPositions.AsValueEnumerable().JoinToString(','));

                    _innerPageScrollPositions.Clear();
                    _innerPageScrollPositions.AddRange(pageScrollPositions.ArraySegment);
                    _innerPageCount = _innerPageScrollPositions.Count;
                    _onePageScrollSize = heroPageHeight;
                    if (pageScrollPositions.Span.Length != 0)
                    {
                        _webViewScrollableSize = pageScrollPositions.Span[^1] + heroPageHeight;
                    }
                    else
                    {
                        _webViewScrollableSize = heroPageHeight;
                    }

                    NowOnlyImageView = false;
                }
                Debug.WriteLine($"NowOnlyImageView: {NowOnlyImageView}");

                TotalInnerPageCount = _innerPageCount;

                Debug.WriteLine($"WebViewSize: {_webViewScrollableSize}, pageCount: {_innerPageCount}, onePageScrollSize: {_onePageScrollSize}");
#if DEBUG
            sw.ElapsedWrite("culc page counts.");
#endif

                // ページ最後尾にスクロール用の余白を作る
                // 最後のページのスクロール位置が前ページを含んだ形になってしまう問題を回避する
                if (!NowOnlyImageView)
                {
                    await InvokeScriptAsync("PushEmptyParagraph", []);
                }

#if DEBUG
            sw.ElapsedWrite("add padding at last page.");
#endif
            }

            if (_isFirstContent)
            {
                _isFirstContent = false;

                _innerCurrentPage = Math.Clamp(FirstApproachingPageIndex, 0, _innerPageCount - 1);
            }
            else if (!_isGoNextOrPreview) // Refresh
            {
                var newPageCount = _innerPageCount;
                var newCurrentPageIndex = _innerCurrentPage;

                double oldPageInPercentage = (oldCurrentPageIndex) / (double)oldPageCount;
                _innerCurrentPage = Math.Min(_innerPageCount - 1, (int)Math.Round(_innerPageCount * oldPageInPercentage));

                Debug.WriteLine($"{oldCurrentPageIndex}/{oldPageCount} -> {_innerCurrentPage}/{newPageCount}");
            }
            else
            {
                _innerCurrentPage = Math.Min(PreservedCurrentInnerPageIndex, _innerPageCount - 1);
            }

            _isGoNextOrPreview = false;
            CurrentInnerPage = _innerCurrentPage;


#if DEBUG
        sw.ElapsedWrite("set innerCurrentPage");
#endif

            await SetScrollPositionAsync();

#if DEBUG
        sw.ElapsedWrite("set scroll position");
#endif
            _sw.Stop();
            Debug.WriteLine($"EPub loading time: {_sw.Elapsed.TotalSeconds:F3}");
        }
    }


    List<int> _innerPageScrollPositions = [];

    async Task SetScrollPositionAsync()
    {
        if (_innerPageScrollPositions.Count == 0) { return; }

        double position = _innerPageScrollPositions[_innerCurrentPage];
        Debug.WriteLine(position);
        // +1してるのはColumn==1かつ縦書き表示時に画像が次ページの上部にはみ出て表示されないようにするため
        await InvokeScriptAsync("SetScrollPosition", new[] { $"{position+1:F0}", IsVerticalLayout.ToString() });

#if DEBUG
        //if (IsVerticalLayout)
        //{
        //    Debug.WriteLine("ScrollPosition: " + await GetScrollTop());
        //}
        //else
        //{
        //    Debug.WriteLine("ScrollPosition: " + await GetScrollLeft());
        //}
#endif
    }

    async Task<double> GetScrollableWidth()
    {
        var widthText = await InvokeScriptAsync("eval", new[] { "Math.max(document.body.scrollWidth, document.documentElement.scrollWidth,document.body.offsetWidth, document.documentElement.offsetWidth,document.body.clientWidth, document.documentElement.clientWidth).toString();" });
        return double.TryParse(widthText, out var value) ? value : 0;
    }

    async Task<double> GetScrollableHeight()
    {
        var heightText = await InvokeScriptAsync("eval", new[] { "Math.max(document.body.scrollHeight, document.documentElement.scrollHeight,document.body.offsetHeight, document.documentElement.offsetHeight,document.body.clientHeight, document.documentElement.clientHeight).toString();" });
        return double.TryParse(heightText, out var value) ? value : 0;
    }

    async Task<double> GetPageWidth()
    {
        var widthText = await InvokeScriptAsync("GetWindowWidth", []);
        return double.TryParse(widthText, out var value) ? value : 0;
    }

    async Task<double> GetPageHeight()
    {
        var heightText = await InvokeScriptAsync("GetWindowHeight", []);
        return double.TryParse(heightText, out var value) ? value : 0;
    }

    async Task<double> GetScrollLeft()
    {
        var XOffsetText = await InvokeScriptAsync("eval", new[] { "window.pageXOffset.toString()" });
        return double.TryParse(XOffsetText, out var value) ? value : 0;
    }

    async Task<double> GetScrollTop()
    {
        // Note: writing-mode:vertical-rlが指定されてるとページオフセットの値が上下左右で入れ替わる挙動があるのでpageXOffsetから取得している
        var scrollTop = await InvokeScriptAsync("eval", new[] { "window.pageYOffset.toString()" });
        return double.TryParse(scrollTop, out var value) ? value : 0;
    }

    void WebView_GettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        args.TryCancel();
    }
}
