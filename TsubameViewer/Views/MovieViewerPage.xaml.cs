using CommunityToolkit.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.WinUI;
using CommunityToolkit.WinUI.Animations;
using DryIoc;
using FFmpegInteropX;
using I18NPortable;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using R3;
using R3.Extensions;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using TsubameViewer.Contracts.Notification;
using TsubameViewer.Core;
using TsubameViewer.Core.Models;
using TsubameViewer.Core.Models.FolderItemListing;
using TsubameViewer.Services;
using TsubameViewer.ViewModels;
using TsubameViewer.ViewModels.PageNavigation;
using TsubameViewer.ViewModels.SourceFolders.Commands;
using TsubameViewer.Views.Behaviors;
using TsubameViewer.Views.Converters;
using TsubameViewer.Views.Helpers;
using VideoEffects;
using Windows.ApplicationModel.Core;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.Graphics.DirectX;
using Windows.Graphics.Display;
using Windows.Media.Core;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.System.Display;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using ZLinq;
using static TsubameViewer.Core.Models.FolderItemListing.ThumbnailImageManager;

#nullable enable
namespace TsubameViewer.Views;

public sealed class ShortcutKeyInfo
{
    public string Label { get; set; } = "";
    public VirtualKey Key { get; set; }
    public VirtualKeyModifiers Modifier { get; set; }

    public string ToText(VirtualKey key, VirtualKeyModifiers mod)
    {
        if (mod != VirtualKeyModifiers.None)
        {
            return $"{Modifier} + {Key}";
        }
        else
        {
            return key.ToString();
        }
    }
}


interface IFrameExtracter
{
    string CodecName { get; }
    Task<bool> CanExtractFrameAsync(TimeSpan timeout, CancellationToken ct);
    Task<Size> RenderFrameToSourceAsync(TimeSpan time, CancellationToken ct);
    ImageSource Source { get; }
}

internal sealed class MovieChapter
{
    public MovieChapter(string title, TimeSpan start, TimeSpan end)
    {
        Title = title;
        Start = start;
        End = end;
    }

    public string Title { get; }
    public TimeSpan Start { get; }
    public TimeSpan End { get; }
}

internal static class MovieChapterTimeline
{
    public static IReadOnlyList<MovieChapter> Normalize(IEnumerable<MovieChapter> chapters, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) { return Array.Empty<MovieChapter>(); }
        var result = new List<MovieChapter>();
        foreach (var chapter in chapters.Where(x => x.End > x.Start && x.End > TimeSpan.Zero && x.Start < duration).OrderBy(x => x.Start))
        {
            var start = chapter.Start < TimeSpan.Zero ? TimeSpan.Zero : chapter.Start;
            var end = chapter.End > duration ? duration : chapter.End;
            if (result.Count > 0)
            {
                var previous = result[result.Count - 1];
                if (start <= previous.Start) { continue; }
                if (previous.End > start)
                {
                    result[result.Count - 1] = new MovieChapter(previous.Title, previous.Start, start);
                }
            }
            result.Add(new MovieChapter(chapter.Title, start, end));
        }
        return result;
    }

    public static MovieChapter? FindAt(IReadOnlyList<MovieChapter> chapters, TimeSpan position) =>
        chapters.LastOrDefault(x => x.Start <= position && position < x.End);

    public static MovieChapter? FindPrevious(IReadOnlyList<MovieChapter> chapters, TimeSpan position)
    {
        var current = FindAt(chapters, position);
        if (current != null && position - current.Start < TimeSpan.FromSeconds(1))
        {
            position = current.Start;
        }
        return chapters.LastOrDefault(x => x.Start < position);
    }

    public static MovieChapter? FindNext(IReadOnlyList<MovieChapter> chapters, TimeSpan position) =>
        chapters.FirstOrDefault(x => x.Start > position);
}

public class FFmpegFrameGrabberFrameExtracter : IFrameExtracter, IDisposable
{
    public string CodecName => _frameGrabber.CurrentVideoStream.CodecName;
    public ImageSource Source => _source.Source;
    private CanvasVirtualImageSource _source;
    public static async Task<FFmpegFrameGrabberFrameExtracter> CreateAsync(StorageFile movieFile, int decodeHeight, CancellationToken ct = default)
    {
        var stream = await movieFile.OpenReadAsync().AsTask(ct);
        try
        {
            var fg = await FrameGrabber.CreateFromStreamAsync(stream).AsTask();
            try
            {
                ct.ThrowIfCancellationRequested();
                return new FFmpegFrameGrabberFrameExtracter(stream, fg, decodeHeight);
            }
            catch
            {
                fg.Dispose();
                throw;
            }
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private readonly IRandomAccessStreamWithContentType _movieStream;
    private readonly FrameGrabber _frameGrabber;
    private readonly int _decodeHeight;
    private readonly object _disposeLock = new();
    private int _activeOperations;
    private bool _disposeRequested;

    public FFmpegFrameGrabberFrameExtracter(IRandomAccessStreamWithContentType movieStream, FrameGrabber frameGrabber, int decodeHeight)
    {
        _movieStream = movieStream;
        _frameGrabber = frameGrabber;
        _decodeHeight = decodeHeight;
        _source = new CanvasVirtualImageSource(
                CanvasDevice.GetSharedDevice(),
                1,
                1,
                96);
    }

    public void Dispose()
    {
        lock (_disposeLock)
        {
            if (_disposeRequested) { return; }
            _disposeRequested = true;
            if (_activeOperations != 0) { return; }
        }

        DisposeResources();
    }

    void DisposeResources()
    {
        _frameGrabber.Dispose();
        _movieStream.Dispose();
        _canvasBitmap?.Dispose();
    }

    void BeginOperation()
    {
        lock (_disposeLock)
        {
            if (_disposeRequested)
            {
                throw new ObjectDisposedException(nameof(FFmpegFrameGrabberFrameExtracter));
            }
            _activeOperations++;
        }
    }

    void EndOperation()
    {
        bool disposeResources = false;
        lock (_disposeLock)
        {
            _activeOperations--;
            if (_disposeRequested && _activeOperations == 0)
            {
                disposeResources = true;
            }
        }

        if (disposeResources)
        {
            DisposeResources();
        }
    }

    public async Task<bool> CanExtractFrameAsync(TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using (var timeoutCts = new CancellationTokenSource(timeout))
            {
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, ct);
                BeginOperation();
                try
                {
                    using var frame = await _frameGrabber.ExtractVideoFrameAsync(TimeSpan.FromSeconds(1), true).AsTask();
                    linkedCts.Token.ThrowIfCancellationRequested();
                }
                finally
                {
                    EndOperation();
                }
            }

            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
    CanvasBitmap? _canvasBitmap;
    TimeSpan? _lastFrameTime;
    public async Task<Size> RenderFrameToSourceAsync(TimeSpan time, CancellationToken ct)
    {
        BeginOperation();
        try
        {
            // FFmpegInteropX cancellation can outlive native decoding, so await decoding before releasing its resources.
            if (_source.Device.IsDeviceLost())
            {
                _source.Recreate(CanvasDevice.GetSharedDevice());
                _canvasBitmap?.Dispose();
                _canvasBitmap = null;
                _lastFrameTime = null;
            }

            if (_lastFrameTime == time)
            {
                return _source.Size;
            }
            _lastFrameTime = null;

            if (_canvasBitmap == null)
            {
                using (var sample = await _frameGrabber.ExtractVideoFrameAsync(time).AsTask())
                {
                    ct.ThrowIfCancellationRequested();
                    float imageWidth;
                    float imageHeight;
                    float videoWidth = sample.DisplayWidth; // = DAR(Display Aspect Ratio) frame.PixelWidth = PAR (Pixel Aspect Ratio)
                    float videoHeight = sample.DisplayHeight;
                    if (videoWidth > videoHeight)
                    {
                        // 横長
                        imageWidth = _decodeHeight;
                        imageHeight = (float)Math.Ceiling(videoHeight * (imageWidth / videoWidth));
                    }
                    else
                    {
                        // 縦長
                        imageHeight = _decodeHeight;
                        imageWidth = (float)Math.Ceiling(videoWidth * (imageHeight / videoHeight));
                    }

                    _frameGrabber.DecodePixelWidth = (int)imageWidth;
                    _frameGrabber.DecodePixelHeight = (int)imageHeight;

                    _source.Resize(imageWidth, imageHeight);
                }
            }

            using var frame = await _frameGrabber.ExtractVideoFrameAsync(time, true, (int)Math.Round(_frameGrabber.CurrentVideoStream.FramesPerSecond) * 1).AsTask();
            ct.ThrowIfCancellationRequested();
            if (_canvasBitmap == null)
            {
                _canvasBitmap = CanvasBitmap.CreateFromBytes(
                    _source,
                    frame.PixelData,
                    (int)_frameGrabber.DecodePixelWidth,
                    (int)_frameGrabber.DecodePixelHeight,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    96);
            }
            else
            {
                _canvasBitmap.SetPixelBytes(frame.PixelData);
            }

            // Note: ここでキャンセル対応しないと表示反映されずグレーアウトするケースが頻発する
            ct.ThrowIfCancellationRequested();
            using (var ds = _source.CreateDrawingSession(Colors.Transparent, _source.Size.ToRect()))
            {
                ds.Transform = Matrix3x2.CreateScale((float)(_source.Size.Width / _canvasBitmap.Size.Width));
                ds.DrawImage(_canvasBitmap);
            }

            _lastFrameTime = time;
            return _source.Size;
        }
        finally
        {
            EndOperation();
        }
    }
}


public class MediaCompositionFrameExtracter : IFrameExtracter, IDisposable
{
    public string CodecName { get; }    
    public ImageSource Source => _imageSource;
    private BitmapImage _imageSource;
    public double ImageWidth => _imageSource.DecodePixelWidth;
    public double ImageHeight => _imageSource.DecodePixelHeight;
    public static async Task<MediaCompositionFrameExtracter> CreateAsync(StorageFile movieFile, int decodeHeight, CancellationToken ct = default)
    {
        var mc = new MediaComposition();
        var clip = await MediaClip.CreateFromFileAsync(movieFile).AsTask(ct);
        ct.ThrowIfCancellationRequested();
        mc.Clips.Add(clip);
        return new MediaCompositionFrameExtracter(mc, clip, decodeHeight);
    }

    private readonly MediaComposition _mc;
    private readonly MediaClip _clip;
    private readonly int _decodeHeight;
    private readonly int _decodeWidth;

    public MediaCompositionFrameExtracter(MediaComposition mc, MediaClip clip, int decodeHeight)
    {
        _mc = mc;
        _clip = clip;
        var props = _clip.GetVideoEncodingProperties();
        if (props.Width > props.Height)
        {
            _decodeWidth = decodeHeight;
            _decodeHeight = 0;
        }
        else
        {
            _decodeWidth = 0;
            _decodeHeight = decodeHeight;        
        }
        _imageSource = new BitmapImage();
        CodecName = _clip.GetVideoEncodingProperties().Subtype.ToLowerInvariant();
    }


    bool _isDisposed;
    public void Dispose()
    {
        if (_isDisposed) { return; }
        _isDisposed = true;
    }

    public async Task<bool> CanExtractFrameAsync(TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using (var timeoutCts = new CancellationTokenSource(timeout))
            {
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, ct);
                using var frame = await _mc.GetThumbnailAsync(TimeSpan.FromSeconds(1), 0, _decodeHeight, VideoFramePrecision.NearestFrame).AsTask(linkedCts.Token);
            }

            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
    public async Task<Size> RenderFrameToSourceAsync(TimeSpan time, CancellationToken ct)
    {
        using var frame = await _mc.GetThumbnailAsync(time, _decodeWidth, _decodeHeight, VideoFramePrecision.NearestKeyFrame).AsTask(ct);
        await _imageSource.SetSourceAsync(frame).AsTask(ct);
        return new(_imageSource.PixelWidth, _imageSource.PixelHeight);
    }
}


[ObservableObject]
public sealed partial class MovieViewerPage : Page, ITitlebarContentAware
{
    public DataTemplate? GetContent()
    {
        return TitlebarContent;
    }

    public R3.Observable<string> ObserveTitleChanged()
    {
        return _vm.ObservePropertyChanged(x => x.MovieFile).Select(x => x?.Name ?? "");
    }

    internal readonly MovieViewerPageViewModel _vm;
    private readonly ThumbnailImageManager _thumbanilManager;
    readonly IMessenger _messenger;
    private readonly SecondaryWindowService _secondaryWindowService;
    private readonly IWindowManagementAware _windowContext;
    readonly DispatcherQueue _dispatcherQueue;

    private MediaPlayer? _mediaPlayer;

    [ObservableProperty]
    bool _isDisplayControlUI;

    bool ShowFullScreenControls(bool isFullScreen, bool isDisplayControlUI)
        => isFullScreen && isDisplayControlUI;

    bool? _nextIsDisplayControlUI;
    DispatcherQueueTimer? _mouseCursorAutoHideTimer;

    MediaPlayer _audioPlayer = new();

    IPropertySet _myVideoEffectConfig = new PropertySet();

    void ControlUIInteractionWall_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(null);
        if (pt.Properties.IsMiddleButtonPressed)
        {
            _vm.ToggleFullScreenCommand.Execute(null);
        }

        if (pt.Properties.IsLeftButtonPressed)
        {
            if (ShortcutKeyGuideUIContainer.Visibility == Visibility.Visible)
            {
                ShortcutKeyGuideUIContainer.Visibility = Visibility.Collapsed;
                return;
            }
            if (VideoEffectUIContainer.Visibility == Visibility.Visible)
            {
                _vm.NowVideoEffectEdit = false;
                return;
            }
            if (PlayerState == MediaPlaybackState.Paused)
            {
                _nextIsDisplayControlUI = !IsDisplayControlUI;
            }
            else if (pt.PointerDevice.PointerDeviceType == PointerDeviceType.Touch)
            {
                _nextIsDisplayControlUI = !IsDisplayControlUI;
            }
            else
            {
                if (IsDisplayControlUI)
                {
                    _nextIsDisplayControlUI = false;
                }
                else
                {
                    _nextIsDisplayControlUI = true;
                }
                _lastTappedTime = TimeProvider.System.GetTimestamp();                
            }
        }
    }

    void ControlUIInteractionWall_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (MySwipeDistanceBehavior.NowManipulation || _vm.NowEditTransformMode)
        {
            _nextIsDisplayControlUI = null;
        }

        var pt = e.GetCurrentPoint(null);        
        if (_nextIsDisplayControlUI is { } b)
        {
            IsDisplayControlUI = b;
            _nextIsDisplayControlUI = null;

            if (b)
            {
                _mouseCursorAutoHideTimer?.Start();
            }
            else
            {
                _mouseCursorAutoHideTimer?.Stop();                
            }
        }
    }

    long _lastTappedTime;


    void ControlUIInteractionWall_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_vm.NowEditTransformMode) { return; }

        var pt = e.GetCurrentPoint(null);
        VolumeChange(pt.Properties.MouseWheelDelta > 0 ? 0.05 : -0.05);
    }

    public MovieViewerPage()
    {
        this.InitializeComponent();

        DataContext = _vm = Ioc.Default.GetRequiredService<MovieViewerPageViewModel>();
        _thumbanilManager = Ioc.Default.GetRequiredService<ThumbnailImageManager>();
        _messenger = Ioc.Default.GetRequiredService<IMessenger>();
        _secondaryWindowService = Ioc.Default.GetRequiredService<SecondaryWindowService>();
        _windowContext = _secondaryWindowService.GetCurentFocusWindow();
        Loaded += MovieViewerPage_Loaded;
        Unloaded += MovieViewerPage_Unloaded;
        _audioPlayer.PlaybackSession.PlaybackStateChanged += SyncPlayingPosition_PlaybackSession_PlaybackStateChanged;                
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _soundVolumeChangingTimer = _dispatcherQueue.CreateTimer();
    }

    DirectConnectedAnimationConfiguration _animConfig = new();
    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        CancelMediaLoad();

        if (_playPauseToggleAnimationCts != null)
        {
            _playPauseToggleAnimationCts.Cancel();
            _playPauseToggleAnimationCts.Dispose();
            _playPauseToggleAnimationCts = null;
        }        

        try
        {
            _mediaPlayer?.Pause();
            _audioPlayer.Pause();
            _mouseCursorAutoHideTimer?.Stop();
            _mouseCursorAutoHideTimer = null;
            ShowMouseCursor();

            if (_windowContext.IsPrimary)
            {
                d().FireAndForgetSafe();
            }
        }
        finally
        {
            // 動画の破棄動作が重い場合に、UI要素が先にUnloadedになってしまうとアニメーションに失敗する
            _mediaPlayer?.Source = null;
            _audioPlayer.Source = null;
        }

        async Task d()
        {
            bool isRotate = _vm.PageSettings.IsPlayerRotateEnabled && _mediaPlayer.PlaybackSession.PlaybackRotation is MediaRotation.Clockwise90Degrees or MediaRotation.Clockwise270Degrees;
            bool isStretchAsFill = PlayerScale.ScaleX != 1;
            var imageContainer = PlayerContainer;
            if (imageContainer .IsLoaded
                && _vm.MovieFile?.Path is { } itemPath
                && !isRotate
                && !isStretchAsFill)
            {
                RefreshPlayerContainerSize(_mediaPlayer, PlayerContainer, PageRoot);
                var connectedAnimationService = ConnectedAnimationService.GetForCurrentView();
                var anim = connectedAnimationService.PrepareToAnimate(PageTransitionHelper.BackToImageListConnectedAnimationName, imageContainer);
                try
                {
                    var res = await _messenger.Send(new RequestConnectedAnimationMessage(nameof(FolderListupPage), itemPath));
                    if (res is { } target)
                    {
                        anim.Configuration = _animConfig;
                        anim.TryStart(target);
                    }
                    else { anim.Cancel(); }
                }
                catch
                {
                    anim.Cancel();
                }
            }
            base.OnNavigatingFrom(e);
        }
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        await Task.Delay(500);
        var result = await FocusManager.TryFocusAsync(HiddenPlayPauseButton, FocusState.Keyboard);
        base.OnNavigatedTo(e);
    }

    void MovieViewerPage_Unloaded(object sender, RoutedEventArgs e)
    {
        CancelMediaLoad();
        _chapterGeneration++;
        ClearChapters();
        _mediaPlayer.CommandManager.IsEnabled = false;
        _mediaPlayer.PlaybackSession.PlaybackStateChanged -= PlaybackSession_PlaybackStateChanged;
        _mediaPlayer.PlaybackSession.NaturalDurationChanged -= PlaybackSession_NaturalDurationChanged;
        _mediaPlayer.MediaFailed -= MediaPlayer_MediaFailed;
        _mediaPlayer.MediaEnded -= MediaPlayer_MediaEnded;

        _frameGrabber = null;
        _seekbarFrameReady = false;
        _playbackResources?.Dispose();
        _playbackResources = null;        

        ClearExternalAudioTracks();

        PlayerContainer.Width = double.NaN;
        PlayerContainer.Height = double.NaN;
    }

    internal class DisplayRequestFacade : IDisposable
    {
        readonly DisplayRequest _req;

        bool _isActive = false;
        public DisplayRequestFacade()
        {
            _req = new DisplayRequest();            
        }

        public bool IsActive
        {
            get { return _isActive; }
            set
            {
                if (_isActive != value)
                {
                    if (value)
                    {
                        _req.RequestActive();
                    }
                    else
                    {
                        _req.RequestRelease();
                    }
                }
            }
        }

        bool _isDisposed;
        public void Dispose()
        {
            if (_isDisposed) { return; }
            _isDisposed = true;

            if (_isActive)
            {
                _req.RequestRelease();
            }
        }
    }

    bool IsPointerInsideWindow()
    {
        return Window.Current.CoreWindow.Bounds.Contains(Window.Current.CoreWindow.PointerPosition);
    }

    IDisposable? _playbackResources;
    CancellationTokenSource? _mediaLoadCts;

    void CancelMediaLoad()
    {
        var cts = _mediaLoadCts;
        _mediaLoadCts = null;
        if (cts != null)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    void MovieViewerPage_Loaded(object sender, RoutedEventArgs e)
    {
        var uiSettings = new UISettings();
        if (!uiSettings.AnimationsEnabled)
        {
            NeighborsContentButtonsContainer.Opacity = 1;
            ImageSelectorContainer.Opacity = 1;
        }
        
        PlayerContainer.Width = double.NaN;
        PlayerContainer.Height = double.NaN;
        PlayerContainer.Opacity = 0.0001;　// FFmpeg利用時にゼロ位置の映像フレームが表示されないように        
        MovieSeekbarTooltipContainer.Visibility = Visibility.Collapsed;
        _initializePlayIconAnimation.Start(Notification_PlayPause);
        _initialiLiteNotificationAnimation.Start(LiteNotificationContainer);
        DisposableBuilder db = new();

        _mediaPlayer = MyMediaPlayerElement.MediaPlayer;
        _mediaPlayer.CommandManager.IsEnabled = true;
        _mediaPlayer.PlaybackSession.PlaybackStateChanged += PlaybackSession_PlaybackStateChanged;
        _mediaPlayer.PlaybackSession.NaturalDurationChanged += PlaybackSession_NaturalDurationChanged;
        _mediaPlayer.MediaFailed += MediaPlayer_MediaFailed;
        _mediaPlayer.MediaEnded += MediaPlayer_MediaEnded;

        var insideWindowRp = Observable.Merge(
                this.ObservePointerEntered().Select(x => x.Pointer.PointerDeviceType == PointerDeviceType.Mouse), 
                this.ObservePointerExited().Select(x => false))
#if DEBUG
            .Do(x => Debug.WriteLine($"inside window: {x}"))
#endif
            .ToReadOnlyReactiveProperty(IsPointerInsideWindow())
            .AddTo(ref db);

        var insideControlUIRp = Observable.Merge(
                ImageSelectorContainer.ObservePointerEntered().Select(x => true),
                ImageSelectorContainer.ObservePointerExited().Select(x => false),
                OpenPrevFileButton.ObservePointerEntered().Select(x => true),
                OpenPrevFileButton.ObservePointerExited().Select(x => false),
                OpenNextFileButton.ObservePointerEntered().Select(x => true),
                OpenNextFileButton.ObservePointerExited().Select(x => false))
#if DEBUG
            .Do(x => Debug.WriteLine($"inside ControlUI: {x}"))
#endif
            .ToReadOnlyReactiveProperty(false)
            .AddTo(ref db);        

        _mouseCursorAutoHideTimer?.Stop();
        _mouseCursorAutoHideTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _mouseCursorAutoHideTimer.Tick += MouseCursorMonitorTimer_Tick;
        _mouseCursorAutoHideTimer.Interval = TimeSpan.FromSeconds(2.25);
        _mouseCursorAutoHideTimer.IsRepeating = false;

        Disposable.Create(_mouseCursorAutoHideTimer, s => s.Stop());
        void MouseCursorMonitorTimer_Tick(DispatcherQueueTimer sender, object args)
        {
            if (insideWindowRp.CurrentValue
                && PlayerState == MediaPlaybackState.Playing                
                && !IsFlyoutOpen
                && ShortcutKeyGuideUIContainer.Visibility == Visibility.Collapsed
                && VideoEffectUIContainer.Visibility == Visibility.Collapsed
                && _windowContext.IsActive)
            {
                HideMouseCursor();  
            }

            if (PlayerState == MediaPlaybackState.Playing
                && !insideControlUIRp.CurrentValue
                && !IsFlyoutOpen
                && ShortcutKeyGuideUIContainer.Visibility == Visibility.Collapsed
                && VideoEffectUIContainer.Visibility == Visibility.Collapsed)
            {
                IsDisplayControlUI = false;
            }
        }

        var bookmarkRp = _vm.ObservePropertyChanged(x => x.MovieFile)
            .Select(_vm, (x, vm) => x != null ? vm.BookmarkManager.GetBookmarkFacade(x.Path) : null)
            .ToReadOnlyReactiveProperty()
            .AddTo(ref db);

        SubscribeSeekbarFrameRendering(ref db);

        _vm.ObservePropertyChanged(x => x.MovieFile)
            .SubscribeAwait((this, bookmarkRp, _mouseCursorAutoHideTimer), static async (x, state, ct) =>
            {
                var (s, bookmarkRp, mouseHideTimer) = state;
                s.CancelMediaLoad();
                var mediaLoadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                s._mediaLoadCts = mediaLoadCts;
                var loadCt = mediaLoadCts.Token;
                if (loadCt.IsCancellationRequested)
                {
                    s.CancelMediaLoad();
                    return;
                }
                var chapterGeneration = ++s._chapterGeneration;
                s.ClearChapters();
                s._frameGrabber = null;
                s._seekbarFrameReady = false;
                s._seekbarFrameRequests.OnNext(null);
                var isFirstPlay = s._playbackResources == null;
                s._playbackResources?.Dispose();
                s._playbackResources = null;
                s.PlayerContainer.Opacity = 0.0001;
                var isLastPlaying = s.PlayerState == MediaPlaybackState.Playing;
                var lastPlayPosition = s.VideoPosition;
                s._mediaPlayer.Source = null;
                s._audioPlayer.Source = null;
                s.SeekbarFrameTime = null;
                s.MovieSeekbarTooltipImage.Source = null;
                s.MovieSeekbarTooltipImage.Visibility = Visibility.Collapsed;
                s.MovieSeekbarTooltipNotSupported.Visibility = Visibility.Collapsed;
                if (x == null)
                {
                    s.CancelMediaLoad();
                    return;
                }

                CompositeDisposable db = new();
                IReadOnlyList<MovieChapter> chapters = Array.Empty<MovieChapter>();
                try
                {
                    bool firstTryFFmpeg = s._vm.PageSettings.IsFFmpegUseFirstToMediaSourceFactory 
                        || (!x.FileType.Equals(SupportedFileTypesHelper.Movie_Mp4FileType, StringComparison.Ordinal));
                    try
                    {
                        if (firstTryFFmpeg)
                        {
                            chapters = await s.OpenMediaWithFFmpegAsync(x, db, loadCt);
                            s.NowPlayingWithFFmpegMediaSource = true;
                        }
                        else
                        {
                            await s.OpenMediaWithDefaultAsync(x, db, loadCt);
                            s.NowPlayingWithFFmpegMediaSource = false;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        db.Dispose();
                        db = new CompositeDisposable();
                        loadCt.ThrowIfCancellationRequested();
                        if (firstTryFFmpeg)
                        {
                            await s.OpenMediaWithDefaultAsync(x, db, loadCt);
                            s.NowPlayingWithFFmpegMediaSource = false;
                        }
                        else
                        {
                            chapters = await s.OpenMediaWithFFmpegAsync(x, db, loadCt);
                            s.NowPlayingWithFFmpegMediaSource = true;
                        }
                    }                    
                }
                catch (OperationCanceledException) when (loadCt.IsCancellationRequested)
                {
                    db.Dispose();
                    if (ReferenceEquals(s._mediaLoadCts, mediaLoadCts))
                    {
                        s._mediaLoadCts = null;
                        mediaLoadCts.Dispose();
                    }
                    return;
                }
                catch (OperationCanceledException)
                {
                    db.Dispose();
                    if (ReferenceEquals(s._mediaLoadCts, mediaLoadCts))
                    {
                        s._mediaLoadCts = null;
                        mediaLoadCts.Dispose();
                    }
                    return;
                }
                catch (Exception ex)
                {
                    db.Dispose();
                    if (ReferenceEquals(s._mediaLoadCts, mediaLoadCts))
                    {
                        s._mediaLoadCts = null;
                        mediaLoadCts.Dispose();
                    }
                    Debug.WriteLine($"Movie media initialization failed: {ex}");
                    s._messenger.SendShowTextNotificationMessage(ex.Message);
                    return;
                }

                if (!s.NowPlayingWithFFmpegMediaSource)
                {
                    try
                    {
                        chapters = await s.ReadChaptersAsync(x, loadCt);
                    }
                    catch (OperationCanceledException)
                    {
                        db.Dispose();
                        if (ReferenceEquals(s._mediaLoadCts, mediaLoadCts))
                        {
                            s._mediaLoadCts = null;
                            mediaLoadCts.Dispose();
                        }
                        return;
                    }
                }
                if (loadCt.IsCancellationRequested || chapterGeneration != s._chapterGeneration)
                {
                    db.Dispose();
                    if (ReferenceEquals(s._mediaLoadCts, mediaLoadCts))
                    {
                        s._mediaLoadCts = null;
                        mediaLoadCts.Dispose();
                    }
                    return;
                }
                s._sourceChapters = chapters;
                s.RefreshChapters();

                string codecName = "";
                bool nowFailed = false;
                try
                {
                    s._vm.PageSettings.VideoFrameThumbnailSize = 240;
                    var ffmepgExt = await FFmpegFrameGrabberFrameExtracter.CreateAsync(x, s._vm.PageSettings.VideoFrameThumbnailSize, loadCt);
                    db.Add(ffmepgExt);
                    codecName = ffmepgExt.CodecName;
                    var status = s._thumbanilManager.GetThumbanilGenerationStatusIfProgressAsFailed(ffmepgExt.CodecName, out nowFailed);
                    Debug.WriteLine($"ThumbnailGenerationStatus: {status }");
                    if (status == ThumbnailGenerationStatus.Checked_FFmpeg)
                    {
                        s._frameGrabber = ffmepgExt;
                    }
                    else if (status == ThumbnailGenerationStatus.Checked_MediaComposition)
                    {
                        ffmepgExt.Dispose();
                        var mcExt = await MediaCompositionFrameExtracter.CreateAsync(x, s._vm.PageSettings.VideoFrameThumbnailSize, loadCt);
                        loadCt.ThrowIfCancellationRequested();
                        s._frameGrabber = mcExt;
                        db.Add(mcExt);
                        s.NotSupportedCodec_OnceClear_MenuItem.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        s._thumbanilManager.SetThumbnailGenerationProgress(ffmepgExt.CodecName);
                        if (await ffmepgExt.CanExtractFrameAsync(TimeSpan.FromSeconds(1), loadCt))
                        {
                            s._thumbanilManager.SetThumbnailGenerationCheckedFFmpeg(ffmepgExt.CodecName);
                            s._frameGrabber = ffmepgExt;
                            Debug.WriteLine("ThumbGeneration use FFmpegFrameGrabber");
                        }
                        else
                        {
                            ffmepgExt.Dispose();
                            var mcExt = await MediaCompositionFrameExtracter.CreateAsync(x, s._vm.PageSettings.VideoFrameThumbnailSize, loadCt);
                            db.Add(mcExt);
                            if (await mcExt.CanExtractFrameAsync(TimeSpan.FromSeconds(3), loadCt))
                            {
                                loadCt.ThrowIfCancellationRequested();
                                Guard.IsEqualTo(mcExt.CodecName.ToLowerInvariant(), ffmepgExt.CodecName.ToLowerInvariant());
                                s._thumbanilManager.SetThumbnailGenerationCheckedMediaComposition(ffmepgExt.CodecName);
                                s._frameGrabber = mcExt;                                
                                Debug.WriteLine("ThumbGeneration use MediaComposition");
                                s.NotSupportedCodec_OnceClear_MenuItem.Visibility = Visibility.Visible;
                            }
                            else
                            {
                                Debug.WriteLine("ThumbGeneration not supported");
                                mcExt.Dispose();
                            }
                        }
                    }
                }
                catch (Exception) when (loadCt.IsCancellationRequested)
                {
                    db.Dispose();
                    if (ReferenceEquals(s._mediaLoadCts, mediaLoadCts))
                    {
                        s._mediaLoadCts = null;
                        mediaLoadCts.Dispose();
                    }
                    return;
                }
                catch { }

                if (loadCt.IsCancellationRequested)
                {
                    db.Dispose();
                    if (ReferenceEquals(s._mediaLoadCts, mediaLoadCts))
                    {
                        s._mediaLoadCts = null;
                        mediaLoadCts.Dispose();
                    }
                    return;
                }

                if (s._frameGrabber == null)
                {
                    if (!string.IsNullOrEmpty(codecName))
                    {
                        s._thumbanilManager.ThumbnailGenerationFailed(codecName);
                        string notifyText = $"MovieViewer_NotSupportedCodec".Translate(codecName);
                        if (nowFailed)
                        {
                            s._messenger.SendShowTextNotificationMessage(notifyText);
                        }
                        s.MovieSeekbarTooltipNotSupported.Text = notifyText;
                    }
                    s.MovieSeekbarTooltipImage.Visibility = Visibility.Collapsed;
                    s.MovieSeekbarTooltipNotSupported.Visibility = Visibility.Visible;
                    s.NotSupportedCodec_OnceClear_MenuItem.Visibility = Visibility.Visible;
                    s.MovieSeekbarTooltipImage.Source = null;
                }
                else
                {
                    s.MovieSeekbarTooltipImage.Source = s._frameGrabber.Source;
                    // プレビュー表示の位置が初回ズレる問題があるので一旦生成しておきたい
                    if (s.SeekbarFrameTime == null)
                    {
                        s.SeekbarFrameTime = TimeSpan.Zero;
                    }
                    s._seekbarFrameRequests.OnNext(s.SeekbarFrameTime);
                }

                ObservableEventExtensions.FromTypedEvent<MediaPlaybackSession, object>(
                    h => s._mediaPlayer.PlaybackSession.PositionChanged += h,
                    h => s._mediaPlayer.PlaybackSession.PositionChanged -= h
                    )
                    .ObserveOnCurrentSynchronizationContext()
                    .Debounce(TimeSpan.FromSeconds(0.1))
                    .Subscribe((s, bookmarkRp), static (e, state) =>
                    {
                        var (s, bookmarkRp) = state;
                        if (e.Sender != null)
                        {
                            s.UpdateChapterControls(e.Sender.Position);
                        }
                        if (s._videoPositionChangingFromCode)
                        {
                            s._videoPositionChangingFromCode = false;
                            return;
                        }

                        if (e.Sender == null) { return; }
                        
                        var ts = e.Sender.Position;
                        s.SetVideoPositionFromCode(ts);

                        if (e.Sender.NaturalDuration != TimeSpan.Zero
                            && e.Sender.CanSeek
                            && bookmarkRp.CurrentValue is { } bkmk)
                        {
                            var pos = e.Sender.Position;
                            var duration = e.Sender.NaturalDuration;
                            NormalizedPagePosition v = new((float)(pos.TotalSeconds / duration.TotalSeconds));
                            bkmk.ReadPosition = v;
                            if (!bkmk.IsFinishedReading
                                && v.Value > s._vm.StorageItemSettings.ReadingFinishedThresholdForMovieViewer)
                            {
                                bkmk.IsFinishedReading = true;
                                Debug.WriteLine($"Mark as Finished: {v.Value:F2}");
                            }
                        }
                    })
                    .AddTo(db);

                s._playbackResources = db;

                if (s.IsDisplayControlUI)
                {
                    mouseHideTimer.Start();                    
                }

                s._nowRequestPlayStart = isLastPlaying || isFirstPlay;
                s.ObservePropertyChanged(x => x.PlayerState)
                    .Where(x => x == MediaPlaybackState.Paused)
                    .Take(1)
                    .SubscribeAwait((s, bookmarkRp, lastPlayPosition, isFirstPlay), static async (x, s, ct) =>
                    {
                        var (_this, bookmarkRp, lastPlayPosition, isFirstPlay) = s;
                        if (bookmarkRp.CurrentValue is not { } bkmk) { return; }

                        if (_this._mediaPlayer.PlaybackSession.CanSeek)
                        {
                            TimeSpan ts;
                            if (isFirstPlay)
                            {
                                if (float.IsNaN(bkmk.ReadPosition.Value))
                                {
                                    bkmk.ReadPosition = new Core.Models.FolderItemListing.NormalizedPagePosition();
                                }
                                ts = _this._mediaPlayer.PlaybackSession.NaturalDuration * bkmk.ReadPosition.Value;
                                if (ts > _this._mediaPlayer.PlaybackSession.NaturalDuration - TimeSpan.FromSeconds(1))
                                {
                                    ts = TimeSpan.Zero;
                                }
                            }
                            else
                            {
                                ts = lastPlayPosition;
                            }
                            _this._mediaPlayer.PlaybackSession.Position = ts;
                            _this._audioPlayer.PlaybackSession.Position = ts;
                        }

                        // Note: 再生後に速度変更する。そうしないと動き出し数フレームが２回再生される症状がでるため。
                        _this._mediaPlayer.PlaybackSession.PlaybackRate = _this._vm.PageSettings.PlaybackRate;
                        _this._audioPlayer.PlaybackSession.PlaybackRate = _this._vm.PageSettings.PlaybackRate;

                        if (_this._nowRequestPlayStart)
                        {
                            _this._nowRequestPlayStart = false;
                            _this._mediaPlayer.Play();
                            _this._audioPlayer.Play();
                            _this.StartSmoothSoundVolumeChanging();
                        }

                        // FFmpeg利用時にゼロ位置の映像フレームが表示されないように
                        if (_this.NowPlayingWithFFmpegMediaSource)
                        {
                            await Task.Delay(200);
                        }

                        // FFmpeg利用時にゼロ位置の映像フレームが表示されないように
                        _this.PlayerContainer.Opacity = 1;

                        // 字幕の表示設定を反映
                        _this.RefreshSubtitleDisplay();

                        // ループ再生の自動有効化
                        if (!_this._vm.PageSettings.IsRepeat 
                            && _this._vm.PageSettings.IsAutoRepeatEnablingEnabled)
                        {
                            var duration = _this._mediaPlayer.PlaybackSession.NaturalDuration;
                            if (duration > TimeSpan.Zero
                                && duration < TimeSpan.FromHours(24)
                                && duration < _this._vm.PageSettings.AutoRepeatEnablingTimeInSeconds)
                            {
                                _this._mediaPlayer.IsLoopingEnabled = true;
                                _this.StartLiteNotification("AutoRepeatEnabling".Translate());
                            }
                        }

                        // 1フレームの時間を求める
                        if (_this._mediaPlayer.Source is MediaPlaybackItem playbackItem 
                            && playbackItem.VideoTracks.ElementAtOrDefault(0) is { } track
                            && track.GetEncodingProperties() is { } encProps)
                        {
                            var fps = encProps.FrameRate.Numerator / (float)encProps.FrameRate.Denominator;
                            _this._oneFrameTime = TimeSpan.FromSeconds(1 / fps);
                        }
                        else
                        {
                            _this._oneFrameTime = TimeSpan.Zero;
                        }
                    });                   
            })
            .AddTo(ref db);
               

        _vm.PageSettings.ObservePropertyChanged(x => x.IsFFmpegUseFirstToMediaSourceFactory, false)
            .Subscribe(this, static (x, s) => 
            {
                var file = s._vm.MovieFile;
                s._vm.MovieFile = null;
                s._vm.MovieFile = file;
            })
            .AddTo(ref db);

        _vm.PageSettings.ObservePropertyChanged(x => x.IsSubtitleDisplayEnabled, false)
            .Subscribe(this, static (x, s) => s.RefreshSubtitleDisplay())
            .AddTo(ref db);

        this.ObservePropertyChanged(x => x.PlayerState)
            .Subscribe(new DisplayRequestFacade(), static (state, s)  => 
            {
                s.IsActive = state == MediaPlaybackState.Playing;
            }, (result, s) => s.Dispose())
            .AddTo(ref db);

        Observable.Merge(
            MouseDevice.GetForCurrentView().ObserveMouseMoved().AsUnitObservable(),
            insideWindowRp.AsUnitObservable(),
            Window.Current.ObserveActivated().AsUnitObservable()
            )
            .DebounceFrame(1)
            .Subscribe((this, insideWindowRp, insideControlUIRp, _mouseCursorAutoHideTimer), static (x, s) =>
            {
                var (_this, insideWindowRp, insideControlUIRp, timer) = s;                
                _this.ShowMouseCursor();
                timer.Stop();

                if (_this._vm.NowEditTransformMode)
                {
                    return;
                }
                
                if (TimeProvider.System.GetElapsedTime(_this._lastTappedTime) < TimeSpan.FromMilliseconds(250))
                {
                    // タップ動作中はスキップ
                    Debug.WriteLine("skip");
                    if (_this.IsDisplayControlUI)
                    {
                        _this.ShowMouseCursor();
                    }
                    else
                    {
                        _this.HideMouseCursor();
                    }
                    return;
                }
                if (!s.insideWindowRp.CurrentValue
                    && !s.Item1.IsFlyoutOpen
                    && s.Item1.PlayerState == MediaPlaybackState.Playing)
                {
                    _this.IsDisplayControlUI = false;
                }
                else if (!insideControlUIRp.CurrentValue
                    && s.Item1.PlayerState == MediaPlaybackState.Playing
                    && !s.Item1.MySwipeDistanceBehavior.NowManipulation)
                {
                    _this.IsDisplayControlUI = true;
                    timer.Start();
                }                
                
                if (insideControlUIRp.CurrentValue)
                {
                    timer.Stop();
                }
            })
            .AddTo(ref db);        


        _vm.PageSettings.ObservePropertyChanged(x => x.IsPlayerStretchEnabled)
            .SubscribeAwait(this, static async (x, s, ct) => 
            {
                await s.SetPlayerStretch_Internal(x ? s._vm.PageSettings.PlayerStretch : Stretch.Uniform);                
            })
            .AddTo(ref db);

        _vm.PageSettings.ObservePropertyChanged(x => x.IsPlayerRotateEnabled)
            .SubscribeAwait(this, static async (x, s, ct) =>
            {
                await s.SetPlayerRotate_Internal(x ? s._vm.PageSettings.PlayerRotate : MediaRotation.None);
            })
            .AddTo(ref db);

        HandleSoundVolumeChanged(ref db);
        HandleLoopingChanged(ref db);
        HandlePlaybackRateChanged(ref db);
        SubscribeTransformEdit(ref db);

        db.Build().RegisterTo(this.GetCancellationTokenOnUnloaded());
    }

    private readonly Subject<TimeSpan?> _seekbarFrameRequests = new();

    private void SubscribeSeekbarFrameRendering(ref DisposableBuilder db)
    {
        Observable.Merge(this.ObservePropertyChanged(x => x.SeekbarFrameTime, false), _seekbarFrameRequests)
            .Debounce(TimeSpan.FromMilliseconds(10))
            .IgnoreOnErrorResume()
            .SubscribeAwait((this, new AsyncLock()), static async (videoPos, state, ct) =>
            {
                var (s, asyncLock) = state;
                using var _ = await asyncLock.LockAsync(ct);

                var frameGrabber = s._frameGrabber;
                if (frameGrabber == null || videoPos is not { } pos)
                {
                    return; 
                }

                using CancellationTokenSource timeoutCts = new CancellationTokenSource(5000);
                using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, ct);
                var linkedCt = linkedCts.Token;

                try
                {
                    long ts = TimeProvider.System.GetTimestamp();
                    linkedCt.ThrowIfCancellationRequested();
                    var size = await frameGrabber.RenderFrameToSourceAsync(pos, linkedCt);
                    linkedCt.ThrowIfCancellationRequested();
                    if (s._frameGrabber == frameGrabber)
                    {
                        // Note: Width=1920の映像が元は1440となっているケースに対応する
                        s.MovieSeekbarTooltipImage.Width = size.Width;
                        s.MovieSeekbarTooltipImage.Height = size.Height;
                        s._seekbarFrameReady = true;
                        if (!s._videoPositionsliderPointerPressed
                            || (s._lastPointerDeviceType == PointerDeviceType.Touch && s._seekbarTouchInside))
                        {
                            s.MovieSeekbarTooltipImage.Visibility = Visibility.Visible;
                        }
                        Debug.WriteLine($"SeekBarFrameRenderTime: {pos} {TimeProvider.System.GetElapsedTime(ts)}");
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested || s._frameGrabber != frameGrabber)
                {
                }
                catch (Exception ex)
                {
                    if (s._frameGrabber == frameGrabber)
                    {
                        Debug.WriteLine($"Seekbar frame rendering failed: {ex}");
                        s._seekbarFrameReady = false;
                        s.MovieSeekbarTooltipImage.Visibility = Visibility.Collapsed;
                        s._thumbanilManager.ThumbnailGenerationFailed(frameGrabber.CodecName);
                        s.MovieSeekbarTooltipNotSupported.Text = "MovieViewer_NotSupportedCodec".Translate(frameGrabber.CodecName);
                        s.MovieSeekbarTooltipNotSupported.Visibility = Visibility.Visible;
                        s.NotSupportedCodec_OnceClear_MenuItem.Visibility = Visibility.Visible;
                        (frameGrabber as IDisposable)?.Dispose();
                        s._frameGrabber = null;
                        throw;
                    }
                    Debug.WriteLine($"Seekbar frame rendering stopped after source change: {ex}");
                }
            }, AwaitOperation.ThrottleFirstLast)
            .AddTo(ref db);
    }

    private void CloseButton_VideoEffectUIContainerUIContainer_Tapped(object sender, TappedRoutedEventArgs e)
    {
        ToggleVideoEffectEditUI();
    }

    private void ShowVideoEffectEditButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleVideoEffectEditUI();
    }

    [RelayCommand]
    void ToggleVideoEffectEditUI()
    {
        _vm.NowVideoEffectEdit = !_vm.NowVideoEffectEdit;
    }

    void ReOpenMediaPlayerSource()
    {
        var file = _vm.MovieFile;
        _vm.MovieFile = null;
        _vm.MovieFile = file;
    }

    void EnsureVideoEffect()
    {
        var brightness = (float)BrightnessSlider.Value;
        var contrast = (float)ContrastSlider.Value;
        var saturation = (float)SaturationSlider.Value;
        if (!PropertySetExtensionsForColorAdjustmentEffect.IsDefaultBrightness(brightness)
            || !PropertySetExtensionsForColorAdjustmentEffect.IsDefaultContrast(contrast)
            || !PropertySetExtensionsForColorAdjustmentEffect.IsDefaultSaturation(saturation))
        {
            if (!_isColorAdjustmentEffectAdded)
            {
                _isColorAdjustmentEffectAdded = true;
                _mediaPlayer.RemoveAllEffects();
                _mediaPlayer.AddVideoEffect(typeof(ColorAdjustmentEffect).FullName, false, _myVideoEffectConfig);
                ReOpenMediaPlayerSource();
            }
        }
    }

    bool _isColorAdjustmentEffectAdded;
    private void BrightnessSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (((FrameworkElement)sender).IsLoaded is false) { return; }

        _myVideoEffectConfig.SetBrightness((float)e.NewValue);
        EnsureVideoEffect();
    }


    private void ContrastSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (((FrameworkElement)sender).IsLoaded is false) { return; }

        _myVideoEffectConfig.SetContrast((float)e.NewValue);
        EnsureVideoEffect();
    }

    private void SaturationSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (((FrameworkElement)sender).IsLoaded is false) { return; }

        _myVideoEffectConfig.SetSaturation((float)e.NewValue);
        EnsureVideoEffect();
    }

    [RelayCommand]
    void ResetVideoEffect()
    {
        if (_isColorAdjustmentEffectAdded)
        {
            _mediaPlayer.RemoveAllEffects();
            _isColorAdjustmentEffectAdded = false;

            BrightnessSlider.ValueChanged -= BrightnessSlider_ValueChanged;
            ContrastSlider.ValueChanged -= ContrastSlider_ValueChanged;
            SaturationSlider.ValueChanged -= SaturationSlider_ValueChanged;

            BrightnessSlider.Value = 0;
            ContrastSlider.Value = 1;
            SaturationSlider.Value = 1;

            BrightnessSlider.ValueChanged += BrightnessSlider_ValueChanged;
            ContrastSlider.ValueChanged += ContrastSlider_ValueChanged;
            SaturationSlider.ValueChanged += SaturationSlider_ValueChanged;

            ReOpenMediaPlayerSource();
        }
    }

    private void MediaPlayer_MediaEnded(MediaPlayer sender, object args)
    {
        if (_vm.NextImageSource != null
            && _vm.ViewerSettings.IsAutoMoveToNextEnabled
            && !sender.IsLoopingEnabled)
        {
            Observable.NextFrame()
                .SubscribeAwait(async (_, ct) =>
                {                    
                    var imageSource = _vm.NextImageSource;
                    var bkmk = _vm.BookmarkManager.GetBookmarkFacade(_vm.MovieFile!.Path);
                    await _vm.OpenMovieFileAsync(imageSource);
                    _messenger.SendShowTextNotificationMessage("AutoMoveToNext_Notice".Translate(imageSource.Name));
                    bkmk.ReadPosition = default;
                });
        }
    }

    async Task OpenMediaWithDefaultAsync(StorageFile x, ICollection<IDisposable> db, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var mediaSource = MediaSource.CreateFromStorageFile(x);
        db.Add(mediaSource);
        
        var playbackItem = new MediaPlaybackItem(mediaSource);
        // 字幕の追加        
        foreach (var subsFile in await LoadSameNameSubtitleFilesAsync(x, ct))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using (var stream = await subsFile.OpenReadAsync().AsTask(ct))
                {
                    var parser = await FFmpegInteropX.SubtitleParser.ReadSubtitleAsync(stream, subsFile.Name, null, null);
                    db.Add(parser);
                    ct.ThrowIfCancellationRequested();
                    mediaSource.ExternalTimedMetadataTracks.Add(parser.SubtitleTrack.SubtitleTrack);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }
        }

        ct.ThrowIfCancellationRequested();
        _mediaPlayer.Source = playbackItem;
        ct.ThrowIfCancellationRequested();

        var extenrnalAudio = await LoadSameNameAudioTrackAsync(x, db, ct);
        ct.ThrowIfCancellationRequested();
        if (playbackItem.AudioTracks.Count == 0)
        {
            Debug.WriteLine($"video NO AUDIO. TRY find alt audio source.");
            _audioPlayer.Source = extenrnalAudio;
            Debug.WriteLine($"vidoe ALT AUDIO: {_audioPlayer.Source != null}");
        }
        else
        {
            _audioPlayer.Source = null;
        }
        

        var props = playbackItem.GetDisplayProperties();
        props.Type = Windows.Media.MediaPlaybackType.Video;
        props.VideoProperties.Title = x.DisplayName;

        try
        {
            var stream = await _vm.ThumbnailManager.GetThumbnailImageFromPathAsync(x.Path, ct);
            ct.ThrowIfCancellationRequested();
            if (stream != null 
                && stream != Stream.Null
                && stream.Length != 0)
            {
                var memoryStream = new MemoryStream((int)stream.Length);
                stream.CopyTo(memoryStream);
                memoryStream.Seek(0, SeekOrigin.Begin);
                props.Thumbnail = RandomAccessStreamReference.CreateFromStream(memoryStream.AsRandomAccessStream());
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }

        ct.ThrowIfCancellationRequested();
        playbackItem.ApplyDisplayProperties(props);
    }


    [ObservableProperty]
    bool _nowPlayingWithFFmpegMediaSource;

    TimeSpan _oneFrameTime;

    string? _currentCodecName;

    async Task<IReadOnlyList<MovieChapter>> OpenMediaWithFFmpegAsync(StorageFile x, ICollection<IDisposable> db, CancellationToken ct)
    {
        var fileStream = await x.OpenReadAsync().AsTask(ct);
        FFmpegMediaSource ms;
        try
        {
            ct.ThrowIfCancellationRequested();
            ms = await FFmpegMediaSource.CreateFromStreamAsync(fileStream, new MediaSourceConfig());
            try
            {
                ct.ThrowIfCancellationRequested();
                db.Add(Disposable.Create((ms, fileStream), static resources =>
                {
                    resources.ms.Dispose();
                    resources.fileStream.Dispose();
                }));
            }
            catch
            {
                ms.Dispose();
                throw;
            }
        }
        catch
        {
            fileStream.Dispose();
            throw;
        }
        // Note: PlaybackSession 設定するとむしろ壊れる
        //ms.PlaybackSession = MediaPlayer.PlaybackSession;

        // 字幕の追加
        foreach (var subsFile in await LoadSameNameSubtitleFilesAsync(x, ct))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using (var stream = await subsFile.OpenReadAsync().AsTask(ct))
                {
                    await ms.AddExternalSubtitleAsync(stream, subsFile.Name);
                    ct.ThrowIfCancellationRequested();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }
        }
        
        ct.ThrowIfCancellationRequested();
        var playbackItem = ms.CreateMediaPlaybackItem();
        await ms.OpenWithMediaPlayerAsync(_mediaPlayer);
        ct.ThrowIfCancellationRequested();

        var extenrnalAudio = await LoadSameNameAudioTrackAsync(x, db, ct);
        ct.ThrowIfCancellationRequested();
        if (ms.AudioStreams.Count == 0 && ms.Duration != TimeSpan.Zero && ms.Duration != TimeSpan.MaxValue)
        {
            Debug.WriteLine($"video NO AUDIO. TRY find alt audio source.");
            _audioPlayer.Source = extenrnalAudio;
            Debug.WriteLine($"vidoe ALT AUDIO: {_audioPlayer.Source != null}");
        }
        else
        {
            _audioPlayer.Source = null;
        }

        // ウィンドウが表示されない状況（最小化や仮想デスクトップの切替など）で
        // バッファ再読み込みのタイミングで再生レートが1.0になってしまう問題を解消
        // （このワークアラウンド無しでも、ウィンドウが再表示されると設定済みの再生レートに戻る）
        var timer = _dispatcherQueue.CreateTimer();
        timer.Tick += Timer_Tick;
        timer.Interval = TimeSpan.FromSeconds(.5);
        timer.IsRepeating = true;        
        _windowContext.CreateVisibilityObserver()
            .Subscribe((timer), (visible, s) =>
            {
                if (visible)
                {
                    timer.Stop();
                }
                else
                {
                    timer.Start();
                }
            })
            .AddTo(db);

        Disposable.Create(timer, (timer) => timer.Tick -= Timer_Tick)
            .AddTo(db);

        void Timer_Tick(DispatcherQueueTimer sender, object args)
        {
            if (_mediaPlayer?.PlaybackSession.PlaybackRate != _vm.PageSettings.PlaybackRate)
            {
                _mediaPlayer?.PlaybackSession.PlaybackRate = _vm.PageSettings.PlaybackRate;
            }
        }

        return ReadChapters(ms);
    }

    void ClearExternalAudioTracks()
    {
        foreach (var (item, file) in _externalAudioTrackFiles)
        {
            (item.Source as IDisposable)?.Dispose();
        }
        _externalAudioTrackFiles.Clear();
    }

    List<(MediaPlaybackItem PlaybackItem, StorageFile SourceFile)> _externalAudioTrackFiles = [];
    async Task<MediaPlaybackItem?> LoadSameNameAudioTrackAsync(
        StorageFile videoFile,
        ICollection<IDisposable> db,
        CancellationToken ct)
    {
        try
        {
            var folder = await videoFile.GetParentAsync().AsTask(ct);
            string[] fileTypes = [".mp3", ".m4a", ".wma", ".wav", ".aac", ".adts", ".flac", ".ogg", ".oga", ".opus", ".weba"];
            var query = folder.CreateFileQueryWithOptions(
                new Windows.Storage.Search.QueryOptions(Windows.Storage.Search.CommonFileQuery.DefaultQuery, fileTypes));
            var fileName = Path.GetFileNameWithoutExtension(videoFile.Name);
            ClearExternalAudioTracks();
            foreach (var audioFile in (await query.GetFilesAsync().AsTask(ct)).Where(audioFile => audioFile.Name.StartsWith(fileName, StringComparison.Ordinal)))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var audioMediaSource = MediaSource.CreateFromStorageFile(audioFile);
                    db.Add(audioMediaSource);
                    Debug.WriteLine($"video ALT AUDIO use: {audioFile.Name}");
                    _externalAudioTrackFiles.Add((new MediaPlaybackItem(audioMediaSource), audioFile));
                }
                catch
                {
                    try
                    {
                        var fileStream = await audioFile.OpenReadAsync().AsTask(ct);
                        try
                        {
                            var ms = await FFmpegMediaSource.CreateFromStreamAsync(fileStream);
                            try
                            {
                                ct.ThrowIfCancellationRequested();
                                db.Add(Disposable.Create((ms, fileStream), static resources =>
                                {
                                    resources.ms.Dispose();
                                    resources.fileStream.Dispose();
                                }));
                                _externalAudioTrackFiles.Add((ms.CreateMediaPlaybackItem(), audioFile));
                            }
                            catch
                            {
                                ms.Dispose();
                                throw;
                            }
                        }
                        catch
                        {
                            fileStream.Dispose();
                            throw;
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch { }
                }
            }

            return _externalAudioTrackFiles.ElementAtOrDefault(0).PlaybackItem;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    async Task<List<StorageFile>> LoadSameNameSubtitleFilesAsync(
        StorageFile videoFile,
        CancellationToken ct)
    {
        try
        {
            var folder = await videoFile.GetParentAsync().AsTask(ct);
            string[] fileTypes = [".srt", ".vtt", ".ass", ".ssa", ".txt", ".lrc"];
            var query = folder.CreateFileQueryWithOptions(
                new Windows.Storage.Search.QueryOptions(Windows.Storage.Search.CommonFileQuery.DefaultQuery, fileTypes));
            var fileName = Path.GetFileNameWithoutExtension(videoFile.Name);
            return (await query.GetFilesAsync().AsTask(ct)).Where(subsFile => subsFile.Name.StartsWith(fileName, StringComparison.Ordinal)).ToList();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }



    void MediaPlayer_MediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        Debug.WriteLine(args.Error);
        Debug.WriteLine(args.ErrorMessage);
        Debug.WriteLine(args.ExtendedErrorCode.ToString());
    }

    void RefreshPlayerContainerSizeWithCurrentState()
    {
        RefreshPlayerContainerSize(
            _mediaPlayer, 
            PlayerContainer, 
            PageRoot);
    }

    [RelayCommand]
    async Task ClearThumnailGenerationIssue()
    {
        if (_vm.MovieFile == null) { return; }
        if (_frameGrabber is FFmpegFrameGrabberFrameExtracter) { return; }

        _messenger.SendShowTextNotificationMessage("MovieViewer_NotSupportedCodec_OnceClear".Translate());
        var ct = this.GetCancellationTokenOnUnloaded();
        var ffmepgExt = await FFmpegFrameGrabberFrameExtracter.CreateAsync(_vm.MovieFile, _vm.PageSettings.VideoFrameThumbnailSize);
        CompositeDisposable cd = new();
        try
        {
            var codecName = ffmepgExt.CodecName;
            _thumbanilManager.SetThumbnailGenerationProgress(codecName);
            if (await ffmepgExt.CanExtractFrameAsync(TimeSpan.FromSeconds(3), ct))
            {
                _frameGrabber = ffmepgExt;
                _thumbanilManager.SetThumbnailGenerationCheckedFFmpeg(codecName);
            }
            else
            {
                cd.Add(ffmepgExt);
                var mcExt = await MediaCompositionFrameExtracter.CreateAsync(_vm.MovieFile, _vm.PageSettings.VideoFrameThumbnailSize);
                try
                {
                    if (await mcExt.CanExtractFrameAsync(TimeSpan.FromSeconds(3), ct))
                    {
                        Guard.IsEqualTo(mcExt.CodecName, ffmepgExt.CodecName);
                        _thumbanilManager.SetThumbnailGenerationCheckedMediaComposition(ffmepgExt.CodecName);
                        _frameGrabber = mcExt;
                    }
                    else
                    {
                        _thumbanilManager.ThumbnailGenerationFailed(codecName);
                        cd.Add(mcExt);
                    }
                }
                catch
                {
                    cd.Add(mcExt);
                    throw;
                }
            }
        }
        finally
        {
            cd.Dispose();
        }

        if (_frameGrabber != null)
        {
            if (_playbackResources is CompositeDisposable disposable)
            {
                (_frameGrabber as IDisposable)?.AddTo(disposable);
            }
            else
            {
                (_frameGrabber as IDisposable)?.RegisterTo(ct);
            }
            MovieSeekbarTooltipImage.Source = _frameGrabber.Source;
            _seekbarFrameReady = false;
            MovieSeekbarTooltipImage.Visibility = Visibility.Collapsed;
            MovieSeekbarTooltipNotSupported.Visibility = Visibility.Collapsed;
            _seekbarFrameRequests.OnNext(SeekbarFrameTime ?? TimeSpan.Zero);
            if (_frameGrabber is FFmpegFrameGrabberFrameExtracter)
            {
                NotSupportedCodec_OnceClear_MenuItem.Visibility = Visibility.Collapsed;
            }
            _messenger.SendShowTextNotificationMessage("MovieViewer_CheckCodec_ReEnabled".Translate());
        }
        else
        {
            string notifyText = $"MovieViewer_NotSupportedCodec".Translate(ffmepgExt.CodecName);
            _messenger.SendShowTextNotificationMessage(notifyText);
        }
    }


    void RefreshPlayerContainerSize(MediaPlayer mediaPlayer, 
        Grid container, 
        Grid pageRoot)
    {
        // 1. 動画の本来の解像度（幅と高さ）を取得
        double videoWidth = mediaPlayer.PlaybackSession.NaturalVideoWidth;
        double videoHeight = mediaPlayer.PlaybackSession.NaturalVideoHeight;

        if (videoWidth == 0 || videoHeight == 0) return;

        // 2. アプリ側の表示領域（最大で広げられるサイズ）の基準を決める
        // 例として、現在のウィンドウサイズ（または親コンテナのサイズ）を取得
        double maxAllowedWidth = pageRoot.ActualWidth;
        double maxAllowedHeight = pageRoot.ActualHeight;

        // 3. アスペクト比を維持したまま、最大のサイズを計算
        double aspectRatio = videoWidth / videoHeight;
        double targetWidth = maxAllowedWidth;
        double targetHeight = maxAllowedWidth / aspectRatio;

        if (targetHeight > maxAllowedHeight)
        {
            targetHeight = maxAllowedHeight;
            targetWidth = maxAllowedHeight * aspectRatio;
        }

        // 4. 親コンテナ（またはプレイヤー自体）のサイズをジャストサイズに変更
        container.Width = targetWidth;
        container.Height = targetHeight;
    }

    [RelayCommand]
    void ExitPlayer()
    {
        if (ShortcutKeyGuideUIContainer.Visibility == Visibility.Visible)
        {
            ShortcutKeyGuideUIContainer.Visibility = Visibility.Collapsed;
        }
        else if (_vm.NowVideoEffectEdit)
        {
            _vm.NowVideoEffectEdit = false;
        }
        else
        {
            _messenger.Send(new BackNavigationRequestMessage());
        }
    }


    long _lastAnimationStartTime;
    void StartLiteNotification(string text, double refeneceValueForAnimationDirection = 0)
    {
        LiteNotificationTextBlock.Text = text;
        _liteNotificationAnimation.Start(LiteNotificationContainer);
        if (TimeProvider.System.GetElapsedTime(_lastAnimationStartTime) < TimeSpan.FromSeconds(1.925)
            && refeneceValueForAnimationDirection != 0)
        {
            int sign = (int)Math.Clamp(refeneceValueForAnimationDirection, -1, 1);
            AnimationBuilder.Create()
                .RotationInDegrees()
                .TimedKeyFrames(
                    d => d.KeyFrame(TimeSpan.FromMilliseconds(0), 0)
                    .KeyFrame(TimeSpan.FromMilliseconds(250), 50 * sign)
                    .KeyFrame(TimeSpan.FromMilliseconds(100), 0)
                )
                .Start(LiteNotificationContainer);
        }

        _lastAnimationStartTime = TimeProvider.System.GetTimestamp();
    }

    readonly AnimationBuilder _initialiLiteNotificationAnimation = AnimationBuilder.Create()
        .TimedKeyFrames<double>("Opacity",
            d => d.KeyFrame(TimeSpan.FromSeconds(0.01), 0));

    readonly AnimationBuilder _liteNotificationAnimation = AnimationBuilder.Create()
        .TimedKeyFrames<double>("Opacity",
            d => d.KeyFrame(TimeSpan.FromSeconds(0.0), 0.7)
            .KeyFrame(TimeSpan.FromSeconds(0.125), 1)
            .KeyFrame(TimeSpan.FromSeconds(1.80), 1)
            .KeyFrame(TimeSpan.FromSeconds(1.925), 0));


    #region ShortcutKey

    [ObservableProperty]
    ShortcutKeyInfo[]? _shortcutKeys;

    [RelayCommand]
    void ToggleDisplayShortcutKeyGuideUI()
    {
        if (ShortcutKeys == null)
        {
            var shortcuts = ShortcutKeyButtonsContainer.Children
                .AsValueEnumerable()
                .Cast<Button>()
                .Where(x => x.Tag is string s && !string.IsNullOrEmpty(s))
                .Select(static x => new ShortcutKeyInfo
                {
                    Label = (string)x.Tag,
                    Key = x.KeyboardAccelerators[0].Key,
                    Modifier = x.KeyboardAccelerators[0].Modifiers
                })
                .ToArray();
            ShortcutKeys = shortcuts;
        }
        ShortcutKeyGuideUIContainer.Visibility = (ShortcutKeyGuideUIContainer.Visibility == Visibility.Collapsed).TrueToVisible();
    }

    void CloseButton_ShortcutKeyGuideUIContainer_Tapped(object sender, TappedRoutedEventArgs e)
    {
        ShortcutKeyGuideUIContainer.Visibility = Visibility.Collapsed;
    }

    #endregion

    #region Display Style

    // マウスカーソルを非表示にする
    void HideMouseCursor()
    {
        if (!IsPointerInsideWindow()) { return; }
        
        if (Window.Current.CoreWindow.PointerCursor != null)
        {
            _lastCursor = Window.Current.CoreWindow.PointerCursor;
            // 現在のウィンドウのカーソルに null を設定
            Window.Current.CoreWindow.PointerCursor = null;
        }
    }

    // マウスカーソルを再表示する（通常の矢印カーソル）
    CoreCursor? _lastCursor;
    void ShowMouseCursor()
    {
        if (Window.Current.CoreWindow.PointerCursor == null)
        {
            // Arrow（矢印）タイプを指定して再設定
            Window.Current.CoreWindow.PointerCursor = _lastCursor;
        }
    }

    [ObservableProperty]
    bool _isFlyoutOpen;

    // フライアウトが開いている間は自動非表示を止める
    void MenuFlyout_Opened(object sender, object e)
    {
        IsFlyoutOpen = true;
    }

    void MenuFlyout_Closed(object sender, object e)
    {
        IsFlyoutOpen = false;
        _mouseCursorAutoHideTimer?.Stop();
        _mouseCursorAutoHideTimer?.Start();
    }

    #endregion

    #region Playback

    bool _nowRequestPlayStart;

    void PlaybackSession_PlaybackStateChanged(MediaPlaybackSession sender, object args)
    {
        Observable.NextFrame()
            .Subscribe((this, sender), (_, s) =>
            {
                s.Item1.PlayerState = s.sender.PlaybackState;
                s.Item1.UpdateChapterControls(s.sender.Position);
            });
    }

    [ObservableProperty]
    MediaPlaybackState _playerState;

    public Visibility IsPalyerPreparing(MediaPlaybackState state)
    {
        return (state is MediaPlaybackState.Opening or MediaPlaybackState.Buffering).TrueToVisible();
    }

    public bool TrueToPlayerPlaying(MediaPlaybackState state)
    {
        return state is MediaPlaybackState.Playing;
    }


    readonly AnimationBuilder _initializePlayIconAnimation = AnimationBuilder.Create()
        .Opacity()
            .TimedKeyFrames(d => d
                .KeyFrame(TimeSpan.FromSeconds(0.001), 0)
            )
        .CenterPoint(new Vector3(58, 58, 0))
        .Scale()
            .TimedKeyFrames(d => d
                .KeyFrame(TimeSpan.FromSeconds(0.001), new Vector3(0.7f, 0.7f, 1f))
            );
    readonly AnimationBuilder _playIconAnimation = AnimationBuilder.Create()
        .Opacity()
            .TimedKeyFrames(d => d
                .KeyFrame(TimeSpan.FromSeconds(0.000), 0)
                .KeyFrame(TimeSpan.FromSeconds(0.125), 1)
                .KeyFrame(TimeSpan.FromSeconds(0.950), 1)
                .KeyFrame(TimeSpan.FromSeconds(1.075), 0)
            )
        .CenterPoint(new Vector3(58, 58, 0))
        .Scale()
            .TimedKeyFrames(d => d
                .KeyFrame(TimeSpan.FromSeconds(0.001), new Vector3(0.7f, 0.7f, 1f))
                .KeyFrame(TimeSpan.FromSeconds(0.125), new Vector3(1f, 1f, 1f))
                .KeyFrame(TimeSpan.FromSeconds(0.950), new Vector3(1f, 1f, 1f))
                .KeyFrame(TimeSpan.FromSeconds(1.075), new Vector3(0.7f, 0.7f, 1f))
            );


    [RelayCommand]
    void TogglePlayPauseWoAnimation()
    {
        if (_mediaPlayer == null) { return; }
        if (_mediaPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Paused)
        {
            var ps = _mediaPlayer.PlaybackSession;
            if (ps.Position > ps.NaturalDuration - TimeSpan.FromSeconds(1))
            {
                ps.Position = TimeSpan.Zero;
            }
            _mediaPlayer.Play();
            _audioPlayer.Play();
            _audioPlayer.PlaybackSession.Position = _mediaPlayer.PlaybackSession.Position;
        }
        else if (_mediaPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            _mediaPlayer.Pause();
            _audioPlayer.Pause();
            _audioPlayer.PlaybackSession.Position = _mediaPlayer.PlaybackSession.Position;
        }
    }

    CancellationTokenSource? _playPauseToggleAnimationCts;
    [RelayCommand]
    void TogglePlayPause()
    {
        if (_mediaPlayer == null) { return; }
        var prevPlaybackState = _mediaPlayer.PlaybackSession.PlaybackState;
        TogglePlayPauseWoAnimation();
        if (prevPlaybackState == MediaPlaybackState.Paused)
        {
            StartIconNotification(FluentIcons.Common.Symbol.Play);
        }
        else if (prevPlaybackState == MediaPlaybackState.Playing)
        {
            StartIconNotification(FluentIcons.Common.Symbol.Pause);
        }
    }

    void StartIconNotification(FluentIcons.Common.Symbol symbol, bool mirror = false)
    {
        if (_playPauseToggleAnimationCts != null)
        {
            _playPauseToggleAnimationCts.Cancel();
            _playPauseToggleAnimationCts.Dispose();
            _playPauseToggleAnimationCts = null;
        }

        var scale = Math.Abs(Notification_PlayPause_Icon_Transform.ScaleX);
        Notification_PlayPause_Icon_Transform.ScaleX = !mirror ? scale : -scale;
        _playPauseToggleAnimationCts = new CancellationTokenSource();
        Notification_PlayPause_Icon.Symbol = symbol;
        Notification_PlayPause_Icon.IconVariant = FluentIcons.Common.IconVariant.Filled;
        _playIconAnimation.Start(Notification_PlayPause, _playPauseToggleAnimationCts.Token);
    }

    void HandleLoopingChanged(ref DisposableBuilder db)
    {
        _vm.PageSettings.ObservePropertyChanged(x => x.IsRepeat)
            .Subscribe(this, (x, s) => s._mediaPlayer.IsLoopingEnabled = x)
            .AddTo(ref db);
    }

    [RelayCommand]
    void ToggleLooping()
    {
        var nextLooping = !_mediaPlayer.IsLoopingEnabled;
        _mediaPlayer.IsLoopingEnabled = nextLooping;
        _vm.PageSettings.IsRepeat = nextLooping;
    }


    #endregion


    #region Position and Duration

    int _chapterGeneration;
    IReadOnlyList<MovieChapter> _sourceChapters = Array.Empty<MovieChapter>();
    IReadOnlyList<MovieChapter> _chapters = Array.Empty<MovieChapter>();

    static IReadOnlyList<MovieChapter> ReadChapters(FFmpegMediaSource source)
    {
        var result = new List<MovieChapter>();
        foreach (var chapter in source.ChapterInfos)
        {
            if (chapter.Duration <= TimeSpan.Zero) { continue; }
            var end = chapter.StartTime.Ticks > TimeSpan.MaxValue.Ticks - chapter.Duration.Ticks
                ? TimeSpan.MaxValue : chapter.StartTime + chapter.Duration;
            result.Add(new MovieChapter(chapter.Title ?? string.Empty, chapter.StartTime, end));
        }
        return result;
    }

    async Task<IReadOnlyList<MovieChapter>> ReadChaptersAsync(StorageFile file, CancellationToken ct)
    {
        try
        {
            using var stream = await file.OpenReadAsync().AsTask(ct);
            ct.ThrowIfCancellationRequested();
            using var source = await FFmpegMediaSource.CreateFromStreamAsync(stream);
            ct.ThrowIfCancellationRequested();
            return ReadChapters(source);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Chapter metadata could not be read: {ex}");
            return Array.Empty<MovieChapter>();
        }
    }

    void ClearChapters()
    {
        _sourceChapters = Array.Empty<MovieChapter>();
        _chapters = Array.Empty<MovieChapter>();
        ChapterRangesCanvas.Children.Clear();
        ChapterButtons.Visibility = Visibility.Collapsed;
        MovieSeekbarTooltipChapter.Text = string.Empty;
        MovieSeekbarTooltipChapter.Visibility = Visibility.Collapsed;
        UpdateChapterControls(TimeSpan.Zero);
    }

    void RefreshChapters()
    {
        _chapters = IsDurationAvairable
            ? MovieChapterTimeline.Normalize(_sourceChapters, VideoDuration)
            : Array.Empty<MovieChapter>();
        ChapterButtons.Visibility = _chapters.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DrawChapterRanges();
        UpdateChapterControls(_mediaPlayer?.PlaybackSession.Position ?? TimeSpan.Zero);
    }

    void ChapterRangesCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawChapterRanges();

    void DrawChapterRanges()
    {
        ChapterRangesCanvas.Children.Clear();
        if (VideoDuration <= TimeSpan.Zero || ChapterRangesCanvas.ActualWidth <= 0) { return; }
        var width = ChapterRangesCanvas.ActualWidth;
        var boundaries = _chapters
            .SelectMany(chapter => new[] { chapter.Start, chapter.End })
            .Where(time => time > TimeSpan.Zero && time < VideoDuration)
            .Distinct();
        foreach (var time in boundaries)
        {
            var separator = new Windows.UI.Xaml.Shapes.Rectangle
            {
                Style = (Style)ImageSelectorContainer.Resources["ChapterSeparatorStyle"],                
            };
            Canvas.SetLeft(separator, width * (time.TotalSeconds / VideoDuration.TotalSeconds) - 1);
            ChapterRangesCanvas.Children.Add(separator);
        }
    }

    void UpdateChapterControls(TimeSpan position)
    {
        CurrentChapterName.Text = MovieChapterTimeline.FindAt(_chapters, position)?.Title ?? string.Empty;
        var canSeek = IsDurationAvairable && _mediaPlayer?.PlaybackSession.CanSeek == true;
        PreviousChapterButton.IsEnabled = canSeek && MovieChapterTimeline.FindPrevious(_chapters, position) != null;
        NextChapterButton.IsEnabled = canSeek && MovieChapterTimeline.FindNext(_chapters, position) != null;
    }

    void PreviousChapterButton_Click(object sender, RoutedEventArgs e) => SeekToChapter(false);
    void NextChapterButton_Click(object sender, RoutedEventArgs e) => SeekToChapter(true);

    void SeekToChapter(bool next)
    {
        if (_mediaPlayer == null || !IsDurationAvairable || !_mediaPlayer.PlaybackSession.CanSeek) { return; }
        var position = _mediaPlayer.PlaybackSession.Position;
        var chapter = next ? MovieChapterTimeline.FindNext(_chapters, position) : MovieChapterTimeline.FindPrevious(_chapters, position);
        if (chapter == null) { return; }
        var isPlaying = PlayerState == MediaPlaybackState.Playing;
        _mediaPlayer.PlaybackSession.Position = chapter.Start;
        _audioPlayer.PlaybackSession.Position = chapter.Start;
        SetVideoPositionFromCode(chapter.Start);
        UpdateChapterControls(chapter.Start);
        if (!isPlaying)
        {
            _mediaPlayer.StepForwardOneFrame();
            _audioPlayer.Pause();
            _audioPlayer.PlaybackSession.Position += _oneFrameTime;
        }
    }

    [ObservableProperty]
    bool _isDurationAvairable = true;

    void PlaybackSession_NaturalDurationChanged(MediaPlaybackSession sender, object args)
    {
        Observable.NextFrame()
            .Subscribe((this, sender), (_, s) =>
            {
                if (s.sender.NaturalDuration != default
                    && s.sender.NaturalDuration.TotalDays < 1)
                {
                    s.Item1.IsDurationAvairable = true;
                    VideoPositionSlider.Maximum = s.sender.NaturalDuration.TotalSeconds;
                }
                else
                {
                    s.Item1.IsDurationAvairable = false;
                    VideoPositionSlider.Maximum = TimeSpan.FromDays(1).TotalSeconds;
                }
                s.Item1.VideoDuration = s.sender.NaturalDuration;
                s.Item1.RefreshChapters();
            });
    }


    [ObservableProperty]
    TimeSpan _videoDuration;

    [ObservableProperty]
    TimeSpan _videoPosition;

    string ToHHMMSSString(TimeSpan t)
    {
        return t.ToString("hh\\:mm\\:ss");
    }

    double ToTotalSeconds(TimeSpan t)
    {
        var oneDay = TimeSpan.FromDays(1);
        if (t > oneDay)
        {
            return oneDay.TotalSeconds;
        }
        else
        {
            return t.TotalSeconds;
        }
    }

    bool _videoPositionChangingFromCode;
    void SetVideoPositionFromCode(TimeSpan ts)
    {
        if (_videoPositionChangingFromCode) { return; }
        _videoPositionChangingFromCode = true;
        try
        {
            VideoPosition = ts;
            if (IsDurationAvairable)
            {
                VideoPositionSlider.Value = ToTotalSeconds(ts);
            }
        }
        finally
        {
            _videoPositionChangingFromCode = false;
        }
    }

    void VideoPositionSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        //if (((FrameworkElement)sender).IsLoaded == false) { return; }
        //if (_videoPositionChangingFromCode) 
        //{
        //    return; 
        //}

        //var ts = TimeSpan.FromSeconds((double)e.NewValue);
        //_videoPositionChangingFromCode = true;
        //MediaPlayer.PlaybackSession.Position = ts;
        //_audioPlayer.PlaybackSession.Position = ts;
    }
    
    IFrameExtracter? _frameGrabber;
    bool _seekbarFrameReady;
    bool _seekbarTouchInside;
    Vector2 _lastPointerPosition;
    [ObservableProperty]
    TimeSpan? _seekbarFrameTime;

    bool _prevPlaying;
    bool _videoPositionsliderPointerPressed;
    PointerDeviceType _lastPointerDeviceType;

    private void RefreshMovieSeekbarTooltipContainerPosition(Vector2 pos)
    {
        if (VideoPositionSliderWall.ActualWidth == 0) { return; }        

        _lastPointerPosition = pos;
        var ts = PageRoot.TransformToVisual(VideoPositionSliderWall);
        var offset = ts.TransformPoint(new Point()).ToVector2();
        var posRatio = Math.Clamp(pos.X / VideoPositionSliderWall.ActualWidth, 0, 1);
        var videoPos =  VideoDuration * posRatio;
        var videoPosAligned = TimeSpan.FromSeconds(Math.Round(videoPos.TotalSeconds));

        var title = MovieChapterTimeline.FindAt(_chapters, videoPos)?.Title;
        MovieSeekbarTooltipChapter.Text = title ?? string.Empty;
        MovieSeekbarTooltipChapter.Visibility = string.IsNullOrWhiteSpace(title) ? Visibility.Collapsed : Visibility.Visible;

        var halfContainerWidth = MovieSeekbarTooltipContainer.ActualWidth * 0.5;
        var maxPosX = Math.Max(halfContainerWidth + 8, ImageSelectorContainer.ActualWidth - halfContainerWidth - 8);
        var clampedPosX = Math.Clamp(pos.X - offset.X,
            halfContainerWidth + 8,
            maxPosX);
        MovieSeekbarTooltipContainerTransform.TranslateX = clampedPosX - (float)halfContainerWidth;
        MovieSeekbarTooltipContainerTransform.TranslateY = -offset.Y - (float)MovieSeekbarTooltipContainer.ActualHeight;

        if (SeekbarFrameTime != videoPosAligned)
        {
            if (_videoPositionsliderPointerPressed
                && _lastPointerDeviceType != PointerDeviceType.Touch)
            {
                _videoPositionChangingFromCode = true;
                _mediaPlayer.PlaybackSession.Position = videoPos;
                _audioPlayer.PlaybackSession.Position = videoPos;
                VideoPosition = videoPos;
                UpdateChapterControls(videoPos);
            }

            SeekbarFrameTime = videoPosAligned;
        }
    }

    private void VideoPositionSliderWall_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_mediaPlayer.Source == null) { return; }
        if ((e.IsContactUIElement(VideoPositionSliderWall, out Vector2 pos)
            || _videoPositionsliderPointerPressed)
                && IsDisplayControlUI
                && !IsFlyoutOpen
                && ShortcutKeyGuideUIContainer.Visibility == Visibility.Collapsed
                && (VideoEffectUIContainer.Visibility == Visibility.Collapsed || !e.IsContactUIElement(VideoEffectUIContainer)))
        {
            _mouseCursorAutoHideTimer?.Stop();
            _lastPointerDeviceType = e.Pointer.PointerDeviceType;
            _seekbarTouchInside = _lastPointerDeviceType == PointerDeviceType.Touch
                && e.IsContactUIElement(VideoPositionSliderWall);

            RefreshMovieSeekbarTooltipContainerPosition(pos);

            MovieSeekbarTooltipContainer.Visibility = Visibility.Visible;

            if (_frameGrabber == null || !_seekbarFrameReady)
            {
                MovieSeekbarTooltipImage.Visibility = Visibility.Collapsed;
            }           
            else if (!_videoPositionsliderPointerPressed)
            {
                MovieSeekbarTooltipImage.Visibility = Visibility.Visible;
            }
            else if (_lastPointerDeviceType == PointerDeviceType.Touch)
            {
                if (_seekbarTouchInside)
                {
                    MovieSeekbarTooltipImage.Visibility = Visibility.Visible;
                }
                else
                {
                    MovieSeekbarTooltipImage.Visibility = Visibility.Collapsed;
                }
            }
        }
        else
        {
            MovieSeekbarTooltipContainer.Visibility = Visibility.Collapsed;
        }
    }

    private void VideoPositionSliderWall_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_mediaPlayer.Source == null) { return; }
        if (e.IsContactUIElement(VideoPositionSliderWall, out var pos)
            && !IsFlyoutOpen
            && ShortcutKeyGuideUIContainer.Visibility == Visibility.Collapsed
            && (VideoEffectUIContainer.Visibility == Visibility.Collapsed || !e.IsContactUIElement(VideoEffectUIContainer)))
        {
            VideoPositionSliderWall.CapturePointer(e.Pointer);
            _lastPointerDeviceType = e.Pointer.PointerDeviceType;
            _seekbarTouchInside = _lastPointerDeviceType == PointerDeviceType.Touch;
            Debug.WriteLine("IsContactUIElement(PlaybackRateSlider)");
            _prevPlaying = PlayerState is MediaPlaybackState.Playing;
            _mediaPlayer.Pause();
            _audioPlayer.Pause();
            _videoPositionsliderPointerPressed = true;

            RefreshMovieSeekbarTooltipContainerPosition(pos);
            MovieSeekbarTooltipContainer.Visibility = Visibility.Visible;
            if (_lastPointerDeviceType != PointerDeviceType.Touch || !_seekbarFrameReady)
            {
                MovieSeekbarTooltipImage.Visibility = Visibility.Collapsed;
            }
            else
            {
                MovieSeekbarTooltipImage.Visibility = Visibility.Visible;
            }
        }
        else
        {
            _videoPositionsliderPointerPressed = false;
        }
    }

    private void VideoPositionSliderWall_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_mediaPlayer.Source == null) { return; }
        if (_videoPositionsliderPointerPressed)
        {
            VideoPositionSliderWall.ReleasePointerCapture(e.Pointer);
            if (e.IsContactUIElement(VideoPositionSliderWall, out Vector2 pos))
            {
                var ts = PageRoot.TransformToVisual(VideoPositionSliderWall);
                var offset = ts.TransformPoint(new Point()).ToVector2();
                var posRatio = Math.Clamp(pos.X / VideoPositionSliderWall.ActualWidth, 0, 1);
                var videoPos = VideoDuration * posRatio;
                //var videoPosAligned = TimeSpan.FromSeconds(Math.Round(videoPos.TotalSeconds));

                _videoPositionChangingFromCode = true;
                _mediaPlayer.PlaybackSession.Position = videoPos;
                _audioPlayer.PlaybackSession.Position = videoPos;
                VideoPosition = videoPos;
                UpdateChapterControls(videoPos);

                if (_lastPointerDeviceType != PointerDeviceType.Touch && _seekbarFrameReady)
                {
                    MovieSeekbarTooltipImage.Visibility = Visibility.Visible;
                }
                else if (_lastPointerDeviceType == PointerDeviceType.Touch)
                {
                    MovieSeekbarTooltipContainer.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                MovieSeekbarTooltipContainer.Visibility = Visibility.Collapsed;
            }

            if (_prevPlaying)
            {
                _prevPlaying = false;
                _mediaPlayer.Play();
                _audioPlayer.Play();
            }
            else
            {
                // おまじない：一時停止中の再生位置移動後にフレームが更新されない問題への対処
                _mediaPlayer.StepForwardOneFrame();
                //RenderFrame();
            }
        }

        _videoPositionsliderPointerPressed = false;
    }

    private void VideoPositionSliderWall_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_videoPositionsliderPointerPressed)
        {
            MovieSeekbarTooltipContainer.Visibility = Visibility.Collapsed;
        }
    }

    private void MovieSeekbarTooltipContainer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (MovieSeekbarTooltipContainer.Visibility == Visibility.Visible)
        {
            RefreshMovieSeekbarTooltipContainerPosition(_lastPointerPosition);
        }
    }

    [RelayCommand]
    void BackwardOneFrameWoAnimation()
    {
        if (_mediaPlayer == null) { return; }
        _mediaPlayer.Pause();
        // Step~OneFrame()を利用すると再生再開した時により手前のキーフレーム？から早回しで再生される問題が起きていた
        // _mediaPlayer.StepBackwardOneFrame(); 
        _mediaPlayer.PlaybackSession.Position -= _oneFrameTime;        
        _audioPlayer.Pause();
        _audioPlayer.PlaybackSession.Position = _mediaPlayer.PlaybackSession.Position;
        // Note: FFmpeg利用時に前フレーム移動後に表示更新されないことがある。仕方なくスルーすることに。
    }

    [RelayCommand]
    void ForwardOneFrameWoAnimation()
    {
        if (_mediaPlayer == null) { return; }
        _mediaPlayer.Pause();
        _mediaPlayer.PlaybackSession.Position += _oneFrameTime;
        _audioPlayer.Pause();
        _audioPlayer.PlaybackSession.Position = _mediaPlayer.PlaybackSession.Position;
    }


    [RelayCommand]
    void BackwardOneFrame()
    {
        BackwardOneFrameWoAnimation();
        StartLiteNotification($"-1F");
    }

    [RelayCommand]
    void ForwardOneFrame()
    {
        ForwardOneFrameWoAnimation();
        StartLiteNotification($"+1F");
    }


    void SeekPlaybackPosition(TimeSpan relativeTime)
    {
        var time = _mediaPlayer.PlaybackSession.Position + relativeTime;
        _mediaPlayer.PlaybackSession.Position = time;
        _audioPlayer.PlaybackSession.Position = time;

        string text;
        if (relativeTime.TotalSeconds > 0)
        {
            text = "MovieViewer_SC_PlaybackPositionChangeForward".Translate(relativeTime.TotalSeconds);
        }
        else
        {
            text = "MovieViewer_SC_PlaybackPositionChangeBackward".Translate(relativeTime.TotalSeconds * -1);
        }
        StartLiteNotification(text, relativeTime.TotalSeconds);
    }

    void MySwipeDistanceBehavior_Invoked(Behaviors.SwipeDistanceBehavior sender, Behaviors.SwipeDistanceInvokedEventArgs args)
    {
        if (!IsDurationAvairable) { return; }

        _nextIsDisplayControlUI = null;

        if (args.X != 0)
        {
            bool isPlaying = PlayerState == MediaPlaybackState.Playing;
            var ts = _mediaPlayer.PlaybackSession.Position + TimeSpan.FromSeconds(args.X);
            _mediaPlayer.PlaybackSession.Position = ts;
            _audioPlayer.PlaybackSession.Position = ts;

            // おまじない：一時停止中の再生位置移動後にフレームが更新されない問題への対処
            if (!isPlaying)
            {
                _mediaPlayer.StepForwardOneFrame();
                _audioPlayer.Pause();
                _audioPlayer.PlaybackSession.Position += _oneFrameTime;
            }
        }
        if (args.Y != 0)
        {
            _vm.PageSettings.SoundVolume = _mediaPlayer.Volume;
            VolumeChange(0);
        }
    }

    string _lastProgressXText = "";
    string ProgressXToTimeText(double progressX)
    {
        if (progressX != 0)
        {
            return _lastProgressXText = TimeSpanHelper.FormatTimeSpan(TimeSpan.FromSeconds(progressX));
        }
        else { return _lastProgressXText; }
    }

    double EmptyProgressAsOpacity(double progressX, bool isEnabled)
    {
        if (!isEnabled) { return 0; }
        if (Math.Abs(progressX) <= 1) { return 0; }
        
        return 1;
    }

    TimeSpan PlaybackPositionChangeBackward { get; } = TimeSpan.FromSeconds(-5);
    TimeSpan PlaybackPositionChangeForward { get; } = TimeSpan.FromSeconds(5);

    [RelayCommand]
    void PlaybackPositionChange(TimeSpan relativeTime)
    {
        SeekPlaybackPosition(relativeTime);
    }


    [RelayCommand]
    void SetPlaybackPositionWithPercent(double videoPositionInPercent)
    {
        if (!IsDurationAvairable) { return; }
        var ts = (VideoDuration * (videoPositionInPercent * 0.01));
        _mediaPlayer.PlaybackSession.Position = ts;
        _audioPlayer.PlaybackSession.Position = ts;
    }


    #endregion

    #region Playback Rate



    void HandlePlaybackRateChanged(ref DisposableBuilder db)
    {
    }

    string ToPlaybackRateString(double rate)
    {
        return $"x{rate:F2}";
    }

    readonly double _minPlaybackRate = 0.1;
    readonly double _maxPlaybackRate = 4;

    bool _nowPlaybackRateChangingFromCode;
    void SetPlaybackRateFromCode(double playbackRate)
    {
        _nowPlaybackRateChangingFromCode = true;
        try
        {
            _vm.PageSettings.PlaybackRate = Math.Clamp(playbackRate, _minPlaybackRate, _maxPlaybackRate);
        }
        finally
        {
            _nowPlaybackRateChangingFromCode = false;
        }
    }
    
    void PlaybackRateSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (((FrameworkElement)sender).IsLoaded is false) { return; }
        if (_nowPlaybackRateChangingFromCode) { return; }

        SetPlaybackRateFromCode((double)e.NewValue);
        _mediaPlayer.PlaybackSession.PlaybackRate = _vm.PageSettings.PlaybackRate;
        _audioPlayer.PlaybackSession.PlaybackRate = _vm.PageSettings.PlaybackRate;
        _audioPlayer.PlaybackSession.Position = _mediaPlayer.PlaybackSession.Position;
    }


    [RelayCommand]
    void SetPlaybackRate(double d)
    {
        SetPlaybackRateFromCode(d);
        _mediaPlayer.PlaybackSession.PlaybackRate = _vm.PageSettings.PlaybackRate;
        _audioPlayer.PlaybackSession.PlaybackRate = _vm.PageSettings.PlaybackRate;
        _audioPlayer.PlaybackSession.Position = _mediaPlayer.PlaybackSession.Position;
    }

    [RelayCommand]
    void SetPlaybackRateToNext()
    {
        var rate = _mediaPlayer.PlaybackSession.PlaybackRate;
        float roundedRate = Math.DivRem((int)(rate*100), 25, out var _) * 0.25f;
        var nextRate = Math.Min(roundedRate + 0.25f, _maxPlaybackRate);
        SetPlaybackRateFromCode(nextRate);
        _mediaPlayer.PlaybackSession.PlaybackRate = nextRate;
        _audioPlayer.PlaybackSession.PlaybackRate = nextRate;
        _audioPlayer.PlaybackSession.Position = _mediaPlayer.PlaybackSession.Position;
        StartLiteNotification($"x{nextRate:F2}");
        StartIconNotification(FluentIcons.Common.Symbol.FastForward);
    }

    void Button_Tapped(object sender, TappedRoutedEventArgs e)
    {
        SetPlaybackRateToNext();
    }


    [RelayCommand]
    void SetPlaybackRateToPrev()
    {
        var rate = _mediaPlayer.PlaybackSession.PlaybackRate;
        float roundedRate = Math.DivRem((int)(rate * 100), 25, out var _) * 0.25f;
        var prevRate = Math.Max(roundedRate - 0.25f, _minPlaybackRate);
        SetPlaybackRateFromCode(prevRate);
        _mediaPlayer.PlaybackSession.PlaybackRate = prevRate;
        _audioPlayer.PlaybackSession.PlaybackRate = prevRate;
        _audioPlayer.PlaybackSession.Position = _mediaPlayer.PlaybackSession.Position;
        StartLiteNotification($"x{prevRate:F2}");
        StartIconNotification(FluentIcons.Common.Symbol.FastForward, true);
    }

    #endregion


    #region Sound Volume

    AnimationBuilder _fadeInAnimation = AnimationBuilder.Create()
        .Opacity(1, duration: TimeSpan.FromMilliseconds(125));

    AnimationBuilder _fadeOutAnimation = AnimationBuilder.Create()
        .Opacity(0, delay: TimeSpan.FromMilliseconds(2000), duration: TimeSpan.FromMilliseconds(75));


    void StartSmoothSoundVolumeChanging()
    {       
        Debug.WriteLine($"volume change start: {_mediaPlayer.Volume * 100:F0}%");
        _soundVolumeChangingTimer.Start();
    }

    DispatcherQueueTimer _soundVolumeChangingTimer;
    double _soundIncrementUnit = 1 / 45d;
    void HandleSoundVolumeChanged(ref DisposableBuilder db)
    {
        SetSoundVolumeDisplay(_vm.PageSettings.SoundVolume);
        _mediaPlayer.IsMuted = _vm.PageSettings.IsMuted;
        _audioPlayer.IsMuted = _vm.PageSettings.IsMuted;
        _mediaPlayer.Volume = 0;
        _audioPlayer.Volume = 0;
        var timer = _soundVolumeChangingTimer;
        timer.Interval = TimeSpan.FromMilliseconds(16);
        timer.Tick += (s, e) =>
        {
            var delta = _vm.PageSettings.SoundVolume - _mediaPlayer.Volume;            
            if (_vm.PageSettings.SoundVolume == 0 || Math.Abs(delta) <= _soundIncrementUnit)
            {
                s.Stop();
                _mediaPlayer.Volume = _vm.PageSettings.SoundVolume;
                _audioPlayer.Volume = _vm.PageSettings.SoundVolume;
                Debug.WriteLine($"volume change Done: {_mediaPlayer.Volume * 100:F0}%");
            }
            else
            {
                var nextVolume = Math.Clamp(_mediaPlayer.Volume + (delta > 0 ? _soundIncrementUnit : -_soundIncrementUnit), 0, 1);
                _mediaPlayer.Volume = nextVolume;
                _audioPlayer.Volume = nextVolume;
                Debug.WriteLine($"volume : {_mediaPlayer.Volume * 100:F0}%");
            }
        };
        
        Disposable.Create(timer, s => s.Stop())
            .AddTo(ref db);
        ControlUI_SoundVolumeSlider.ValueChanged -= ControlUI_SoundVolumeSlider_ValueChanged;
        ControlUI_SoundVolumeSlider.ValueChanged += ControlUI_SoundVolumeSlider_ValueChanged;
        Disposable.Create(this, s => s.ControlUI_SoundVolumeSlider.ValueChanged -= s.ControlUI_SoundVolumeSlider_ValueChanged)
            .AddTo(ref db);

        this.ObservePropertyChanged(x => x.SoundVolume_Display, false)
            .Subscribe((this), (x, s) =>
            {
                s.StartLiteNotification($"{"MovieViewer_SoundVolume".Translate()}: {x * 100:F0}%");
            })
            .AddTo(ref db);

        MySwipeDistanceBehavior.ObserveDependencyProperty(SwipeDistanceBehavior.ProgressYProperty)
            .Select(MySwipeDistanceBehavior, (_, s) => Math.Abs(s.ProgressY) >= 1)
            .Subscribe(this, (pair, s) => 
            {

                s.SetSoundVolumeDisplay(Math.Clamp(_vm.PageSettings.SoundVolume + s.MySwipeDistanceBehavior.ProgressY * -0.05, 0, 1));
            })
            .AddTo(ref db);

        MySwipeDistanceBehavior.ObserveDependencyProperty(SwipeDistanceBehavior.ProgressXProperty)
            .Subscribe(this, (pair, s) =>
            {
                if (Math.Abs(s.MySwipeDistanceBehavior.ProgressX) >= 1)
                {
                    s.StartLiteNotification($"{ProgressXToTimeText(s.MySwipeDistanceBehavior.ProgressX)}", s.MySwipeDistanceBehavior.ProgressX);
                }
            })
            .AddTo(ref db);
    }


    [ObservableProperty]
    double _soundVolume_Display = 0.5;

    [RelayCommand]
    void ToggleIsMuted()
    {
        bool isMuted = !_vm.PageSettings.IsMuted;
        _vm.PageSettings.IsMuted = isMuted;
        _mediaPlayer.IsMuted = isMuted;
        _audioPlayer.IsMuted = isMuted;
        SetSoundVolumeFromCode(isMuted ? 0 : _vm.PageSettings.SoundVolume);
    }


    void SetSoundVolumeDisplay(double vol)
    {
        _nowSoundVolumeChanging = true;
        try
        {
            SoundVolume_Display = vol;
        }
        finally
        {
            _nowSoundVolumeChanging = false;
        }
    }



    bool _nowSoundVolumeChanging;
    void ControlUI_SoundVolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (((FrameworkElement)sender).IsLoaded is false) { return; }
        if (_nowSoundVolumeChanging) { return; }

        double volume = Math.Clamp((double)e.NewValue, 0.0, 1.0);
        _vm.PageSettings.SoundVolume = volume;
        SetSoundVolumeFromCode(volume);
    }

    void SetSoundVolumeFromCode(double volume)
    {
        _nowSoundVolumeChanging = true;
        try
        {
            SoundVolume_Display = volume;            
            //_mediaPlayer.Volume = volume;
            //_audioPlayer.Volume = volume;
            StartSmoothSoundVolumeChanging();
        }
        finally
        {
            _nowSoundVolumeChanging = false;
        }
    }

    void ControlUI_SoundVolumeSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _vm.PageSettings.SoundVolume = SoundVolume_Display;
    }

    [RelayCommand]
    void VolumeChange(double normalizedRelativeValue)
    {
        double vol = Math.Clamp(SoundVolume_Display + normalizedRelativeValue, 0.0, 1.0);
        _vm.PageSettings.SoundVolume = vol;
        SetSoundVolumeFromCode(vol);
    }



    #endregion




    void Page2MenuFlyout_Opening(object sender, object e)
    {

    }

    void ForceClosePage(object sender, RoutedEventArgs e)
    {        
        _messenger.Send(new BackNavigationRequestMessage());
    }

    [RelayCommand]
    void BackNavigationRequest()
    {
        _mediaPlayer.Pause();
        _audioPlayer.Pause();
        if (_windowContext.IsPrimary)
        {
            _messenger.Send(new BackNavigationRequestMessage());
        }
        else
        {
            _ = _secondaryWindowService.CloseAsync(_windowContext);            
        }
    }

    [RelayCommand]
    void TogglePlayerMirror()
    {
        _vm.PageSettings.IsHorizontalMirror = !_vm.PageSettings.IsHorizontalMirror;
    }

    async Task SetPlayerStretch_Internal(Stretch stretch)
    {
        if (_mediaPlayer == null) { return; }
        //if (MyMediaPlayerElement.Stretch == stretch) { return; }

        //MyMediaPlayerElement.Stretch = stretch;
    }

    [RelayCommand]
    async Task SetPlayerStretch(Stretch stretch)
    {
        if (stretch != Stretch.Uniform)
        {
            _vm.PageSettings.PlayerStretch = stretch;
            _vm.PageSettings.IsPlayerStretchEnabled = true;
        }
        else
        {
            _vm.PageSettings.IsPlayerStretchEnabled = false;
        }
        await SetPlayerStretch_Internal(stretch);
    }


    [RelayCommand]
    void TogglePlayerStretch()
    {
        _vm.PageSettings.IsPlayerStretchEnabled = !_vm.PageSettings.IsPlayerStretchEnabled;
    }

    Windows.Media.MediaProperties.MediaRotation GetNextRotate(Windows.Media.MediaProperties.MediaRotation rotate)
    {
        return rotate switch
        {
            Windows.Media.MediaProperties.MediaRotation.None => Windows.Media.MediaProperties.MediaRotation.Clockwise90Degrees,
            Windows.Media.MediaProperties.MediaRotation.Clockwise90Degrees => Windows.Media.MediaProperties.MediaRotation.Clockwise180Degrees,
            Windows.Media.MediaProperties.MediaRotation.Clockwise180Degrees => Windows.Media.MediaProperties.MediaRotation.Clockwise270Degrees,
            Windows.Media.MediaProperties.MediaRotation.Clockwise270Degrees => Windows.Media.MediaProperties.MediaRotation.None,
            _ => throw new NotSupportedException(),
        };
    }

    async Task SetPlayerRotate_Internal(MediaRotation rotate)
    {
        if (_mediaPlayer == null) { return; }
        if (_mediaPlayer.PlaybackSession.PlaybackRotation == rotate) { return; }

        _mediaPlayer.PlaybackSession.PlaybackRotation = rotate;
    }

    [RelayCommand]
    async Task SetPlayerRotate(MediaRotation rotate)
    {
        if (rotate != Windows.Media.MediaProperties.MediaRotation.None)
        {
            _vm.PageSettings.PlayerRotate = rotate;
            _vm.PageSettings.IsPlayerRotateEnabled = true;
        }        
        else
        {
            _vm.PageSettings.IsPlayerRotateEnabled = false;
        }
        await SetPlayerRotate_Internal(rotate);
    }

    [RelayCommand]
    void TogglePlayerRotate()
    {
        _vm.PageSettings.IsPlayerRotateEnabled = !_vm.PageSettings.IsPlayerRotateEnabled;
    }


    [RelayCommand]
    async Task SetThumbnailImageAsync()
    {
        if (_mediaPlayer == null) { return; }
        if (_vm.MovieFile is not { } movieFile) { return; }

        var ct = this.GetCancellationTokenOnUnloaded();
        var videoPosition = _mediaPlayer.PlaybackSession.Position;
        using (var stream = new MemoryStream().AsRandomAccessStream())
        {
            if (!IsDurationAvairable)
            {
                var videoSize = new Size(_mediaPlayer.PlaybackSession.NaturalVideoWidth, _mediaPlayer.PlaybackSession.NaturalVideoHeight);
                var renderSize = MyMediaPlayerElement.RenderSize;
                double videoAspect = videoSize.Width / videoSize.Height;
                double renderAspect = renderSize.Width / renderSize.Height;
                Rect sourceRect;
                double scaledWidth = renderSize.Height * videoAspect;
                double scaledHeight = renderSize.Width / videoAspect;
                sourceRect = videoAspect < renderAspect
                    ? new Rect(0, 0, scaledWidth, renderSize.Height)
                    : new Rect(0, 0, renderSize.Width, scaledHeight);
                using CanvasRenderTarget crt = new(CanvasDevice.GetSharedDevice(), (float)sourceRect.Width, (float)sourceRect.Height, DisplayInformation.GetForCurrentView().LogicalDpi);
                _mediaPlayer.CopyFrameToVideoSurface(crt, sourceRect);
                await crt.SaveAsync(stream, CanvasBitmapFileFormat.Jpeg); // JpegXR is can not decode skiasharp
            }
            else
            {
                if (NowPlayingWithFFmpegMediaSource)
                {
                    await Task.Run(async () =>
                    {
                        using var movieStream = await movieFile.OpenReadAsync().AsTask(ct);
                        using var fg = await FrameGrabber.CreateFromStreamAsync(movieStream).AsTask();
                        ct.ThrowIfCancellationRequested();
                        fg.DecodePixelHeight = 200;
                        using var frame = await fg.ExtractVideoFrameAsync(videoPosition, true, 0).AsTask();
                        ct.ThrowIfCancellationRequested();
                        await frame.EncodeAsJpegAsync(stream).AsTask();
                        ct.ThrowIfCancellationRequested();
                    }, ct);
                }
                else
                {
                    var clip = await MediaClip.CreateFromFileAsync(movieFile);
                    var mc = new MediaComposition()
                    {
                        Clips = { clip },
                    };
                    using var frame = await mc.GetThumbnailAsync(videoPosition, 0, 200, VideoFramePrecision.NearestFrame);
                    using var bitmap = await CanvasBitmap.LoadAsync(CanvasDevice.GetSharedDevice(), frame);
                    await bitmap.SaveAsync(stream, CanvasBitmapFileFormat.Jpeg);  // JpegXR is can not decode skiasharp
                }
            }
            stream.Seek(0);
            //await _vm.ThumbnailManager.SetThumbnailAsync(_vm.MovieFile, stream.AsStreamForRead(), true, ct);
        }
            
            
        _messenger.Send(new ThumbnailImageUpdateRequestMessage(_vm.MovieFile.Path));
        _messenger.SendShowTextNotificationMessage("ThumbnailImageChanged".Translate());
    }

    [RelayCommand]
    async Task LaunchMovieFileAsync()
    {
        if (_vm.MovieFile == null) { return; }
        bool isPlaying = PlayerState == MediaPlaybackState.Playing;
        _mediaPlayer.Pause();
        _audioPlayer.Pause();
        await Launcher.LaunchFileAsync(_vm.MovieFile);
    }

    [RelayCommand]
    async Task OpenMovieFileWithExplorerAsync()
    {
        if (_vm.MovieFile == null) { return; }
        _mediaPlayer.Pause();
        _audioPlayer.Pause();
        await Launcher.LaunchFolderPathAsync(
            Path.GetDirectoryName(_vm.MovieFile.Path),
            new() { ItemsToSelect = { _vm.MovieFile } });
    }


    [RelayCommand]
    async Task SaveCurrentFrameAsync()
    {
        if (_mediaPlayer == null) { return; }
        if (_vm.MovieFile is not { } movieFile) { return; }
        bool prevPlaying = false;
        var ct = this.GetCancellationTokenOnUnloaded();
        try
        {
            if (_mediaPlayer.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing)
            {
                _mediaPlayer.Pause();
                _audioPlayer.Pause();
                prevPlaying = true;
            }
            
            var picker = new FileSavePicker()
            {                
                FileTypeChoices = {
                    { ".jpg", [".jpg"] },
                    { ".png", [".png"] },
                },
                SuggestedFileName = $"tv_{Path.GetFileNameWithoutExtension(_vm.MovieFile?.Name)}_{_mediaPlayer.PlaybackSession.Position.TotalMilliseconds:F0}",
                DefaultFileExtension = ".jpg",
            };

            if (await picker.PickSaveFileAsync() is not { } file) { return; }


            CanvasBitmapFileFormat outputFormat = file.FileType switch
            {
                ".jpg" => CanvasBitmapFileFormat.Jpeg,
                ".png" => CanvasBitmapFileFormat.Png,
                _ => CanvasBitmapFileFormat.Jpeg,
            };

            var videoPosition = _mediaPlayer.PlaybackSession.Position;
            {
                using (var fileStream = await file.OpenAsync(Windows.Storage.FileAccessMode.ReadWrite))
                {
                    if (!IsDurationAvairable)
                    {
                        var videoSize = new Size(_mediaPlayer.PlaybackSession.NaturalVideoWidth, _mediaPlayer.PlaybackSession.NaturalVideoHeight);
                        var renderSize = MyMediaPlayerElement.RenderSize;
                        double videoAspect = videoSize.Width / videoSize.Height;
                        double renderAspect = renderSize.Width / renderSize.Height;
                        Rect sourceRect;
                        double scaledWidth = renderSize.Height * videoAspect;
                        double scaledHeight = renderSize.Width / videoAspect;
                        sourceRect = videoAspect < renderAspect
                            ? new Rect(0, 0, scaledWidth, renderSize.Height)
                            : new Rect(0, 0, renderSize.Width, scaledHeight);
                        using CanvasRenderTarget crt = new(CanvasDevice.GetSharedDevice(), (float)sourceRect.Width, (float)sourceRect.Height, DisplayInformation.GetForCurrentView().LogicalDpi);
                        _mediaPlayer.CopyFrameToVideoSurface(crt, sourceRect);
                        await crt.SaveAsync(fileStream, CanvasBitmapFileFormat.Jpeg);
                    }
                    else
                    {
                        if (NowPlayingWithFFmpegMediaSource)
                        {
                            await Task.Run(async () =>
                            {
                                using var movieStream = await movieFile.OpenReadAsync().AsTask(ct);
                                using var fg = await FrameGrabber.CreateFromStreamAsync(movieStream).AsTask();
                                ct.ThrowIfCancellationRequested();
                                using var frame = await fg.ExtractVideoFrameAsync(videoPosition, true, 0).AsTask();
                                ct.ThrowIfCancellationRequested();
                                if (outputFormat == CanvasBitmapFileFormat.Png)
                                {
                                    await frame.EncodeAsPngAsync(fileStream).AsTask();
                                }
                                else
                                {
                                    await frame.EncodeAsJpegAsync(fileStream).AsTask();
                                }
                                ct.ThrowIfCancellationRequested();
                            }, ct);
                        }
                        else
                        {
                            var clip = await MediaClip.CreateFromFileAsync(movieFile);
                            var mc = new MediaComposition()
                            {
                                Clips = { clip },
                            };
                            using var frame = await mc.GetThumbnailAsync(videoPosition, 0, 0, VideoFramePrecision.NearestFrame);
                            using var bitmap = await CanvasBitmap.LoadAsync(CanvasDevice.GetSharedDevice(), frame);
                            await bitmap.SaveAsync(fileStream, outputFormat);
                        }
                    }
                }
            }

            SavedVideoFrameFile = file;            
            FrameSavedNotification.Visibility = Visibility.Visible;

            using (var fs = await file.OpenReadAsync())
            {
                var source = new BitmapImage();
                await source.SetSourceAsync(fs).AsTask(ct);
                FrameSavedImage.Source = source;
            }
        }
        finally
        {
            if (prevPlaying)
            {
                _mediaPlayer.Play();
                _audioPlayer.Play();
            }
        }
    }

    [RelayCommand]
    void CloseFrameSavedNotification()
    {
        FrameSavedNotification.Visibility = Visibility.Collapsed;
    }

    [ObservableProperty]
    StorageFile? _savedVideoFrameFile;


    [RelayCommand]
    async Task OpenSavedFrameImageFileAsync()
    {
        if (SavedVideoFrameFile == null) { return; }
        await Launcher.LaunchFileAsync(SavedVideoFrameFile, new LauncherOptions { DisplayApplicationPicker = true });
    }

    [RelayCommand]
    async Task OpenSavedFrameImageFileWithExplorerAsync()
    {
        if (SavedVideoFrameFile == null) { return; }
        await Launcher.LaunchFolderPathAsync(
            Path.GetDirectoryName(SavedVideoFrameFile.Path),
            new () { ItemsToSelect = { SavedVideoFrameFile } });
    }


    string? _initializeForFilePath;

    private void MovieSettingsFlyout_Opening(object sender, object e)
    {
        if (_mediaPlayer == null) { return; }
        IsRepeat_MenuItem.IsChecked = _mediaPlayer.IsLoopingEnabled;
    }
    ToggleMenuFlyoutItem? _setNonSubtitleMenuItem;
    private void TracksAndSubtitleSelectFlyout_Opening(object sender, object e)
    {
        if (_mediaPlayer == null) { return; }
        if (_vm.MovieFile == null) { return; }
        if (_mediaPlayer.Source is not MediaPlaybackItem playbackItem) { return; }
        if (_initializeForFilePath != null && _initializeForFilePath == _vm.MovieFile.Path) 
        {
            foreach (var (index, menuItem) in SubtitleSettingsFlyout.Items.AsValueEnumerable().Where(x => x.DataContext is VideoTrack).Index())
            {
                (menuItem as ToggleMenuFlyoutItem)?.IsChecked = playbackItem.VideoTracks.SelectedIndex == index;
            }

            foreach (var (index, menuItem) in SubtitleSettingsFlyout.Items.AsValueEnumerable().Where(x => x.DataContext is AudioTrack).Index())
            {
                (menuItem as ToggleMenuFlyoutItem)?.IsChecked = playbackItem.AudioTracks.SelectedIndex == index 
                    ||  _audioPlayer.Source == menuItem.DataContext;
            }

            bool anySubstitleDisplay = false;
            foreach (var (index, menuItem) in SubtitleSettingsFlyout.Items.AsValueEnumerable().Where(x => x.DataContext is TimedMetadataTrack).Index())
            {
                var mode = playbackItem.TimedMetadataTracks.GetPresentationMode((uint)index);
                (menuItem as ToggleMenuFlyoutItem)?.IsChecked = mode is TimedMetadataTrackPresentationMode.PlatformPresented or TimedMetadataTrackPresentationMode.ApplicationPresented;
                anySubstitleDisplay |= mode is TimedMetadataTrackPresentationMode.PlatformPresented or TimedMetadataTrackPresentationMode.ApplicationPresented;
            }

            _setNonSubtitleMenuItem?.IsChecked = !anySubstitleDisplay;
            return; 
        }

        _initializeForFilePath = _vm.MovieFile.Path;

        SubtitleSettingsFlyout.Items.Clear();

        int headerFontSize = 13;
        // 動画ファイル内の映像        
        var nextContentInsertPos = 0;
        if (playbackItem.VideoTracks.Count >= 2)
        {
            SubtitleSettingsFlyout.Items.Add(new MenuFlyoutItem()
            {
                Text = "MovieViewer_VideoTrack".Translate(playbackItem.VideoTracks.Count),
                FontSize = headerFontSize,
                IsEnabled = false
            });
            nextContentInsertPos++;
            foreach (var (index, videoTrack) in playbackItem.VideoTracks.AsValueEnumerable().Index())
            {
                var menuItem = new ToggleMenuFlyoutItem()
                {
                    Text = !string.IsNullOrWhiteSpace(videoTrack.Language) ? $"{videoTrack.Id}. {videoTrack.Name} ({videoTrack.Language})" : $"{videoTrack.Id}. {videoTrack.Name}",
                    DataContext = videoTrack,
                    IsChecked = playbackItem.VideoTracks.SelectedIndex == index,
                    Command = SetVideoTrackCommand,
                    CommandParameter = videoTrack,
                };

                SubtitleSettingsFlyout.Items.Insert(nextContentInsertPos++, menuItem);
            }
        }
        
        // 動画ファイル内の音声
        if (playbackItem.AudioTracks.Count + _externalAudioTrackFiles.Count >= 2)
        {
            SubtitleSettingsFlyout.Items.Add(new MenuFlyoutItem()
            {
                Text = "MovieViewer_AudioTrack".Translate(playbackItem.AudioTracks.Count + _externalAudioTrackFiles.Count),
                FontSize = headerFontSize,
                IsEnabled = false
            });
            nextContentInsertPos++;
            foreach (var (index, audioTrack) in playbackItem.AudioTracks.AsValueEnumerable().Index())
            {
                var menuItem = new ToggleMenuFlyoutItem()
                {
                    Text = !string.IsNullOrEmpty(audioTrack.Language) ? $"{audioTrack.Id}. {audioTrack.Name} ({audioTrack.Language})" : $"{audioTrack.Id}. {audioTrack.Name}",
                    DataContext = audioTrack,
                    IsChecked = playbackItem.AudioTracks.SelectedIndex == index,
                    Command = SetAudioTrackCommand,
                    CommandParameter = audioTrack,
                };

                SubtitleSettingsFlyout.Items.Insert(nextContentInsertPos++, menuItem);
            }

            // 外部音声
            foreach (var (audioItem, file) in _externalAudioTrackFiles)
            {
                var audioTrack = audioItem.AudioTracks.ElementAtOrDefault(0);
                var menuItem = new ToggleMenuFlyoutItem()
                {
                    Text = $"{file.Name}",
                    DataContext = audioItem,
                    IsChecked = _audioPlayer.Source == audioItem,
                    Command = SetExternalAudioTrackCommand,
                    CommandParameter = audioItem,
                };

                SubtitleSettingsFlyout.Items.Insert(nextContentInsertPos++, menuItem);
            }
        }

        if (playbackItem.TimedMetadataTracks.Count >= 1)
        {
            // 字幕
            SubtitleSettingsFlyout.Items.Add(new MenuFlyoutItem()
            {
                Text = "MovieViewer_SubtitlesMenuTitleWithCount".Translate(playbackItem.TimedMetadataTracks.Count),
                FontSize = headerFontSize,
                IsEnabled = false
            });
            nextContentInsertPos++;            
            SubtitleSettingsFlyout.Items.Add(_setNonSubtitleMenuItem = new ToggleMenuFlyoutItem()
            {
                Text = "MovieViewer_Subtitles_HideAll".Translate(),
                DataContext = null,
                Command = SetTimedMetadataTrackCommand,
                CommandParameter = null,
            });
            nextContentInsertPos++;

            bool anyChecked = false;
            foreach (var (index, subtitle) in playbackItem.TimedMetadataTracks.AsValueEnumerable().Index())
            {
                if (subtitle.Id.StartsWith("ReferenceTrack", StringComparison.Ordinal)) { continue; }

                var mode = playbackItem.TimedMetadataTracks.GetPresentationMode((uint)index);
                var menuItem = new ToggleMenuFlyoutItem()
                {
                    Text = !string.IsNullOrWhiteSpace(subtitle.Language) ? $"{subtitle.Id} ({subtitle.Language})" : $"{subtitle.Id}",
                    DataContext = subtitle,
                    IsChecked = mode is TimedMetadataTrackPresentationMode.PlatformPresented or TimedMetadataTrackPresentationMode.ApplicationPresented,
                    Command = SetTimedMetadataTrackCommand,
                    CommandParameter = subtitle,
                };
                anyChecked |= menuItem.IsChecked;
                SubtitleSettingsFlyout.Items.Insert(nextContentInsertPos++, menuItem);
            }
            _setNonSubtitleMenuItem.IsChecked = !anyChecked;

            SubtitleSettingsFlyout.Items.Add(new MenuFlyoutSeparator());
            SubtitleSettingsFlyout.Items.Add(new MenuFlyoutItem()
            {
                Text = "MovieViewer_Subtitles_OpenSettings".Translate(playbackItem.TimedMetadataTracks.Count),
                Command = OpenSubstitleSettingsCommand,
                CommandParameter = null,
            });
        }
    }

    [RelayCommand]
    void SetVideoTrack(VideoTrack videoTrack)
    {
        if (_mediaPlayer.Source is MediaPlaybackItem playbackItem)
        {
            var index = playbackItem.VideoTracks.AsValueEnumerable().Index().FirstOrDefault(x => x.Item.Id == videoTrack.Id).Index;
            playbackItem.VideoTracks.SelectedIndex = index;
            _messenger.SendShowTextNotificationMessage("MovieViewer_VideoTrackChanged".Translate($"{index+1}. {videoTrack.Name}"));
        }
    }

    [RelayCommand]
    void SetAudioTrack(AudioTrack audioTrack)
    {
        if (_mediaPlayer.Source is MediaPlaybackItem playbackItem)
        {
            // 1倍速以上の再生速度と音声トラック変更が重なると音声が乱れるため
            // 速度の再指定と音量がぶつ切りになる不快さ軽減の音量スムーズに変更している
            double rate = _mediaPlayer.PlaybackSession.PlaybackRate;
            _mediaPlayer.PlaybackSession.PlaybackRate = 1;
            _mediaPlayer.Volume = 0;
            _audioPlayer.Source = null;
            var index = playbackItem.AudioTracks.AsValueEnumerable().Index().FirstOrDefault(x => x.Item.Id == audioTrack.Id).Index;
            playbackItem.AudioTracks.SelectedIndex = index;
            _messenger.SendShowTextNotificationMessage("MovieViewer_AudioTrackChanged".Translate($"{index+1}. {audioTrack.Name}"));
            Observable.TimerFrame(10)
                .Take(1)
                .Subscribe(_ =>
                {
                    _mediaPlayer.PlaybackSession.PlaybackRate = rate;
                    StartSmoothSoundVolumeChanging();
                });
        }
    }

    [RelayCommand]
    void SetExternalAudioTrack(MediaPlaybackItem audioPlaybackItem)
    {
        if (_mediaPlayer.Source is MediaPlaybackItem playbackItem
            && playbackItem.AudioTracks.SelectedIndex >= 0)
        {
            playbackItem.AudioTracks.SelectedIndex = -1;
        }
        _audioPlayer.Source = audioPlaybackItem;
        _audioPlayer.Volume = 0;
        if (_mediaPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            _audioPlayer.Play();
        }
        
        if (_externalAudioTrackFiles.FirstOrDefault(x => x.PlaybackItem == audioPlaybackItem).SourceFile is { } file)
        _messenger.SendShowTextNotificationMessage($"音声トラックを変更：{file.Name}");
    }

    private void SyncPlayingPosition_PlaybackSession_PlaybackStateChanged(MediaPlaybackSession sender, object args)
    {
        if (sender.PlaybackState == MediaPlaybackState.Playing)
        {
            Observable.NextFrame()
                .Subscribe((this, sender), (_, s) =>
                {
                    s.Item1._audioPlayer.PlaybackSession.PlaybackRate = s.Item1._mediaPlayer.PlaybackSession.PlaybackRate;
                    s.sender.Position = s.Item1._mediaPlayer.PlaybackSession.Position;
                    s.Item1._audioPlayer.Volume = s.Item1._mediaPlayer.Volume;
                });
        }
    }


    [RelayCommand]
    void SetTimedMetadataTrack(TimedMetadataTrack? subtitle)
    {
        if (_mediaPlayer?.Source is MediaPlaybackItem playbackItem)
        {
            bool isDisplay = _vm.PageSettings.IsSubtitleDisplayEnabled;
            if (subtitle == null)
            {
                foreach (var (index, timed) in playbackItem.TimedMetadataTracks.AsValueEnumerable().Index())
                {
                    var mode = playbackItem.TimedMetadataTracks.GetPresentationMode((uint)index);
                    if (mode is TimedMetadataTrackPresentationMode.PlatformPresented or TimedMetadataTrackPresentationMode.ApplicationPresented)
                    {
                        playbackItem.TimedMetadataTracks.SetPresentationMode((uint)index, TimedMetadataTrackPresentationMode.Hidden);
                        if (!string.IsNullOrEmpty(timed.Id))
                        {
                            _vm.PageSettings.SetSubtitleLanguageEnabled(timed.Id, false);
                        }
                        _vm.PageSettings.SetSubtitleLanguageEnabled(GetSubtitleKey(timed), false);
                    }
                }
            }
            else
            {
                foreach (var (index, timed) in playbackItem.TimedMetadataTracks.AsValueEnumerable().Index())
                {
                    if (subtitle.Id == timed.Id)
                    {
                        var mode = playbackItem.TimedMetadataTracks.GetPresentationMode((uint)index);
                        var nextMode = mode is TimedMetadataTrackPresentationMode.PlatformPresented or TimedMetadataTrackPresentationMode.ApplicationPresented
                            ? TimedMetadataTrackPresentationMode.Hidden
                            : (isDisplay ? TimedMetadataTrackPresentationMode.PlatformPresented : TimedMetadataTrackPresentationMode.ApplicationPresented);
                        playbackItem.TimedMetadataTracks.SetPresentationMode((uint)index, nextMode);
                        bool nextIsEnabled = nextMode is TimedMetadataTrackPresentationMode.PlatformPresented or TimedMetadataTrackPresentationMode.ApplicationPresented;
                        if (!string.IsNullOrEmpty(timed.Id))
                        {
                            _vm.PageSettings.SetSubtitleLanguageEnabled(timed.Id, nextIsEnabled);
                        }
                        _vm.PageSettings.SetSubtitleLanguageEnabled(GetSubtitleKey(subtitle), nextIsEnabled);

                        if (nextIsEnabled)
                        {
                            _vm.PageSettings.IsSubtitleDisplayEnabled = true;
                        }
                        break;
                    }
                }

                if (!string.IsNullOrEmpty(subtitle.Language))
                {
                    foreach (var (index, timed) in playbackItem.TimedMetadataTracks.AsValueEnumerable().Index())
                    {
                        if (timed.Id != subtitle.Id
                            && timed.Language.Equals(subtitle.Language, StringComparison.Ordinal))
                        {
                            playbackItem.TimedMetadataTracks.SetPresentationMode((uint)index, TimedMetadataTrackPresentationMode.Hidden);
                        }
                    }
                }                
            }
        }
    }    


    void RefreshSubtitleDisplay()
    {
        if (_mediaPlayer.Source is not MediaPlaybackItem playbackItem) { return; }

        bool isDisplay = _vm.PageSettings.IsSubtitleDisplayEnabled;
        HashSet<string> _enabeldTracks = [];
        foreach (var (index, subtitle) in playbackItem.TimedMetadataTracks.AsValueEnumerable().Index())
        {
            var key = subtitle.Id;
            if (string.IsNullOrEmpty(key)) { continue; }
            if (_enabeldTracks.Contains(key)) { continue; }

            var isEnabeld = _vm.PageSettings.GetSubtitleLanguageEnabled(key);
            playbackItem.TimedMetadataTracks.SetPresentationMode((uint)index,
                isEnabeld
                ? (isDisplay ? TimedMetadataTrackPresentationMode.PlatformPresented : TimedMetadataTrackPresentationMode.ApplicationPresented)
                : TimedMetadataTrackPresentationMode.Hidden);
            if (isEnabeld)
            {
                _enabeldTracks.Add(key);
                if (!string.IsNullOrEmpty(subtitle.Language))
                {
                    _enabeldTracks.Add(subtitle.Language);
                }
            }
        }

        foreach (var (index, subtitle) in playbackItem.TimedMetadataTracks.AsValueEnumerable().Index())
        {
            var key = GetSubtitleKey(subtitle);
            if (_enabeldTracks.Contains(key)) { continue; }

            var isEnabeld = _vm.PageSettings.GetSubtitleLanguageEnabled(key);
            playbackItem.TimedMetadataTracks.SetPresentationMode((uint)index,
                isEnabeld
                ? (isDisplay ? TimedMetadataTrackPresentationMode.PlatformPresented : TimedMetadataTrackPresentationMode.ApplicationPresented)
                : TimedMetadataTrackPresentationMode.Hidden);
            if (isEnabeld)
            {
                _enabeldTracks.Add(key);
            }
        }
    }

    string GetSubtitleKey(TimedMetadataTrack subtitle)
    {
        return !string.IsNullOrEmpty(subtitle.Language) ? subtitle.Language : subtitle.Id;
    }
  
    [RelayCommand]
    async Task OpenSubstitleSettingsAsync()
    {
        var uri = new Uri("ms-settings:easeofaccess-closedcaptioning");
        await Launcher.LaunchUriAsync(uri);        
    }


    [RelayCommand]
    void ToggleRepeatMode()
    {
        _vm.PageSettings.IsRepeat = !_vm.PageSettings.IsRepeat;
        StartLiteNotification($"{"MovieViewer_IsRepeat".Translate()}: {(_vm.PageSettings.IsRepeat ? "Enabled" : "Disabled").Translate()}");
    }

    [RelayCommand]
    void ToggleEditTransformMode()
    {
        _vm.NowEditTransformMode = !_vm.NowEditTransformMode;
    }

    [RelayCommand]
    void ResetPlayerTransform()
    {
        PlayerScale.ScaleX = 1;
        PlayerTranslate.X = 0;
        PlayerTranslate.Y = 0;
    }

    void SubscribeTransformEdit(ref DisposableBuilder db)
    {
        this.ObservePointerWheelChanged()
            .Where(this, (x, s) => s._vm.NowEditTransformMode)
            .Subscribe(this, (e, s) => 
            {
                var halfSize = s.PlayerContainer.ActualSize * 0.5f;
                // ポインタ位置（PlayerContainer座標系）
                var pt = e.GetCurrentPoint(s.PlayerContainer).Position.ToVector2() - halfSize;

                // 現在のスケール（X/Yは同じ前提）
                var oldScale = s.PlayerScale.ScaleX;
                if (oldScale <= 0) oldScale = 1.0;

                // ホイール方向でスケールを決定
                var wheel = e.GetCurrentPoint(null).Properties.MouseWheelDelta;
                var newScale = Math.Clamp((wheel > 0 ? GetNextScale(oldScale) : GetPrevScale(oldScale)), 0.5, 8.0);

                if (Math.Abs(newScale - oldScale) < double.Epsilon) return;
                
                if (newScale == 1d)
                {
                    s.PlayerTranslate.X = 0;
                    s.PlayerTranslate.Y = 0;
                }
                else if (newScale < 1d && newScale > oldScale)
                {
                    var factor = (oldScale - newScale) / (1 - _playerScaleItems[0]);
                    // 1に近づく場合に
                    s.PlayerTranslate.X = Math.Round(Math.Clamp(s.PlayerTranslate.X + s.PlayerTranslate.X * factor, -halfSize.X, halfSize.X));
                    s.PlayerTranslate.Y = Math.Round(Math.Clamp(s.PlayerTranslate.Y + s.PlayerTranslate.Y * factor, -halfSize.Y, halfSize.Y));
                }
                else if (newScale > 1d && newScale < oldScale)
                {
                    // ポインタ位置を固定するための平行移動を計算
                    // T_new = T_old + P * (1/S_new - 1/S_old)
                    var invOld = 1.0 / oldScale;
                    var invNew = 1.0 / newScale;
                    var dx = _lastZoomUpPos.X * (invNew - invOld);
                    var dy = _lastZoomUpPos.Y * (invNew - invOld);

                    s.PlayerTranslate.X = Math.Round(Math.Clamp(s.PlayerTranslate.X + dx, -halfSize.X, halfSize.X));
                    s.PlayerTranslate.Y = Math.Round(Math.Clamp(s.PlayerTranslate.Y + dy, -halfSize.Y, halfSize.Y));
                }
                else
                {
                    // ポインタ位置を固定するための平行移動を計算
                    // T_new = T_old + P * (1/S_new - 1/S_old)
                    var invOld = 1.0 / oldScale;
                    var invNew = 1.0 / newScale;
                    var dx = pt.X * (invNew - invOld);
                    var dy = pt.Y * (invNew - invOld);
                    
                    s.PlayerTranslate.X = Math.Round(Math.Clamp(s.PlayerTranslate.X + dx, -halfSize.X, halfSize.X));
                    s.PlayerTranslate.Y = Math.Round(Math.Clamp(s.PlayerTranslate.Y + dy, -halfSize.Y, halfSize.Y));
                    _lastZoomUpPos = new(pt.X, pt.Y);
                }
                s.PlayerScale.ScaleX = newScale;
                //s.PlayerScale.ScaleY = newScale;

                //Debug.WriteLine($"Scale: {oldScale:F2} -> {newScale:F2}");
                Debug.WriteLine($"Pos: {s.PlayerTranslate.X:F2} -> {s.PlayerTranslate.Y:F2}");
            })
            .AddTo(ref db);
    }

    Vector2 _lastZoomUpPos;

    double[] _playerScaleItems { get; } = 
        [0.5, 0.75, 1, 1.125, 1.25, 1.5, 2, 4, 8, 16, 32];

    double GetNextScale(double current)
    {
        foreach (var f in _playerScaleItems)
        {
            if (f > current)
            {
                return f;
            }
        }

        return _playerScaleItems.Last();
    }

    double GetPrevScale(double current)
    {
        foreach (var f in _playerScaleItems.AsValueEnumerable().Reverse())
        {
            if (f < current)
            {
                return f;
            }
        }

        return _playerScaleItems.First();
    }

    double HalfDouble(double d) => d * 0.5d;
    double HalfDoubleNegation(double d) => d * -0.5d;
    double InverseDouble(double d) => 1 / d;
}

public class SecondsToVideoTimeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is double d)
        {
            var timeSpan = TimeSpan.FromSeconds(d);
            int hours = (int)timeSpan.TotalHours;
            int minutes = timeSpan.Minutes;
            int seconds = timeSpan.Seconds;

            if (hours > 0)
            {
                return $"{hours:D2}:{minutes:D2}:{seconds:D2}";
            }
            else
            {
                return $"{minutes:D2}:{seconds:D2}";
            }
        }

        ThrowHelper.ThrowInvalidOperationException();
        return null;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}


public class ToPlaybackRateConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is double d)
        {
            return $"x{d:F1}";
        }

        ThrowHelper.ThrowInvalidOperationException();
        return null;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotImplementedException();
    }
}