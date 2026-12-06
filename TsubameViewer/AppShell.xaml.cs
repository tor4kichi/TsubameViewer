using CommunityToolkit.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using CommunityToolkit.WinUI;
using CommunityToolkit.WinUI.Animations;
using CommunityToolkit.WinUI.Helpers;
using DryIoc;
using DryIoc.ImTools;
using I18NPortable;
using R3;
using Reactive.Bindings;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TsubameViewer.Contracts.Navigation;
using TsubameViewer.Contracts.Notification;
using TsubameViewer.Contracts.Services;
using TsubameViewer.Core.Helpers;
using TsubameViewer.Core.Models;
using TsubameViewer.Core.Models.FolderItemListing;
using TsubameViewer.Core.Models.Navigation;
using TsubameViewer.Core.Models.SourceFolders;
using TsubameViewer.Helpers;
using TsubameViewer.Services;
using TsubameViewer.Services.Navigation;
using TsubameViewer.ViewModels;
using TsubameViewer.ViewModels.PageNavigation;
using TsubameViewer.ViewModels.SourceFolders;
using TsubameViewer.Views.Helpers;
using Windows.ApplicationModel.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Services.Store;
using Windows.Storage;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Markup;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;
#nullable enable
namespace TsubameViewer.Views;

public interface ITitlebarContentAware
{
    DataTemplate? GetContent();
    R3.Observable<string> ObserveTitleChanged();
}

[ObservableObject]
public sealed partial class AppShell : UserControl
{
    

    readonly AppShellViewModel _vm;
    readonly IMessenger _messenger;
    private readonly SecondaryWindowService _secondaryWindowService;
    private readonly ViewerSettings _viewerSettings;
    readonly DispatcherQueue _dispatcherQueue;
    readonly IViewLocator _viewLocator;
    private readonly SelectionContext _selectionContext;
    readonly DispatcherQueueTimer _animationCancelTimer;
    readonly TimeSpan _busyWallDisplayDelayTime = PageNavigationConstants.BusyWallDisplayDelayTime;
    readonly List<object> _footerItemsForTop;
    readonly List<object> _footerItemsForLeft;
    bool _postStartupMaintenanceScheduled;

    Microsoft.UI.Xaml.Controls.NavigationViewPaneDisplayMode ToPaneDisplayMode(bool isAppMenuShowWithLeft)
    {
        return isAppMenuShowWithLeft 
            ? Microsoft.UI.Xaml.Controls.NavigationViewPaneDisplayMode.Left 
            : Microsoft.UI.Xaml.Controls.NavigationViewPaneDisplayMode.Top;
    }

    public AppShell(
        AppShellViewModel viewModel, 
        IMessenger messenger,
        SecondaryWindowService secondaryWindowService,
        ViewerSettings viewerSettings
        )
    {
#if DEBUG
        var startupPhase = Stopwatch.StartNew();
#endif
        this.InitializeComponent();
#if DEBUG
        App.LogStartupDuration("AppShell.InitializeComponent", startupPhase.Elapsed);
        startupPhase.Restart();
#endif

        DataContext = _vm = viewModel;
        _messenger = messenger;
        _secondaryWindowService = secondaryWindowService;
        _viewerSettings = viewerSettings;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _viewLocator = Ioc.Default.GetRequiredService<IViewLocator>();
        _selectionContext = Ioc.Default.GetRequiredService<SelectionContext>();
        InitializeNavigation();
        InitializeViewerFrameNavigation();
        InitializeThemeChangeRequest();
        InitializeSelection();

        _animationCancelTimer = _dispatcherQueue.CreateTimer();
        CancelBusyWorkCommand = new RelayCommand(() => _messenger.Send<BusyWallCanceledMessage>());
        InitializeBusyWorkUI();                    

        _imageCodecService = Ioc.Default.GetRequiredService<IImageCodecService>();
        InitializeImageCodecExtensions();

        InitializeInAppNotification();

        SystemNavigationManager.GetForCurrentView().AppViewBackButtonVisibility = AppViewBackButtonVisibility.Collapsed;

        var coreTitleBar = CoreApplication.GetCurrentView().TitleBar;
        coreTitleBar.ExtendViewIntoTitleBar = true;
        coreTitleBar.IsVisibleChanged += CoreTitleBar_IsVisibleChanged;        

        var appView = ApplicationView.GetForCurrentView();
        appView.VisibleBoundsChanged += AppView_VisibleBoundsChanged;

        ViewerFrame.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, ViewerFrame_VisibilityChanged);
        ThirdaryFrame.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, ViewerFrame_VisibilityChanged);

        Loaded += AppShell_Loaded;


        string startMultiSelectionText = "StartMultiSelection".Translate();
        string addNewFolderText = "AddNewFolder".Translate();
        string refreshLatestText = "RefreshLatest".Translate();
        string settingsText = "Settings".Translate();
        _footerItemsForTop = new()
        {
            new MenuItemInvokeActionViewModel()
            {
                Tooltip = startMultiSelectionText,
                Invoked = () => _vm.StartSelectionCommand.Execute(null),
                Icon = new FluentIcons.Uwp.SymbolIcon() {Symbol = FluentIcons.Common.Symbol.Multiselect },
            },
            new MenuItemInvokeActionViewModel()
            {
                Tooltip = addNewFolderText,
                Invoked = () => _vm.SourceChoiceCommand.Execute(null),
                Icon = new FluentIcons.Uwp.SymbolIcon() {Symbol = FluentIcons.Common.Symbol.ImageAdd },
            },
            new MenuItemInvokeActionViewModel()
            {
                Tooltip = refreshLatestText,
                Invoked = () => _vm.RefreshNavigationCommand.Execute(null),
                Icon = new FluentIcons.Uwp.SymbolIcon() {Symbol = FluentIcons.Common.Symbol.ArrowSync },
            },
            new MenuItemInvokeActionViewModel()
            {
                Tooltip = settingsText,
                Invoked = () => _vm.OpenPageCommand.Execute(nameof(SettingsPage)),
                Icon = new FluentIcons.Uwp.SymbolIcon() {Symbol = FluentIcons.Common.Symbol.Settings },
            }
        };

        _footerItemsForLeft = new()
        {
            new MenuItemInvokeActionViewModel()
            {
                Title = startMultiSelectionText,
                Invoked = () => _vm.StartSelectionCommand.Execute(null),
                Icon = new FluentIcons.Uwp.SymbolIcon() {Symbol = FluentIcons.Common.Symbol.Multiselect },
            },
            new MenuItemInvokeActionViewModel()
            {
                Title = addNewFolderText,
                Invoked = () => _vm.SourceChoiceCommand.Execute(null),
                Icon = new FluentIcons.Uwp.SymbolIcon() {Symbol = FluentIcons.Common.Symbol.ImageAdd },
            },
            new MenuItemInvokeActionViewModel()
            {
                Title = refreshLatestText,
                Invoked = () => _vm.RefreshNavigationCommand.Execute(null),
                Icon = new FluentIcons.Uwp.SymbolIcon() {Symbol = FluentIcons.Common.Symbol.ArrowSync },
            },
            new MenuItemInvokeActionViewModel()
            {
                Title = "SendFeedbackForMsFormAsShort".Translate(),
                Invoked = () => OpenMsFormFeedbackPage(),
                Icon = new FluentIcons.Uwp.SymbolIcon() {Symbol = FluentIcons.Common.Symbol.Comment },
            },
            new MenuItemInvokeActionViewModel()
            {
                Title = settingsText,
                Invoked = () => _vm.OpenPageCommand.Execute(nameof(SettingsPage)),
                Icon = new FluentIcons.Uwp.SymbolIcon() {Symbol = FluentIcons.Common.Symbol.Settings },
            }
        };


#if DEBUG
        App.LogStartupDuration("AppShell constructor setup", startupPhase.Elapsed);
#endif
    }

    StringBuilder GetAppInfoText()
    {
        StringBuilder sb = new StringBuilder();
        sb.Append(Microsoft.Toolkit.Uwp.Helpers.SystemInformation.Instance.ApplicationName)
            .Append(" v").Append(Microsoft.Toolkit.Uwp.Helpers.SystemInformation.Instance.ApplicationVersion.ToFormattedString())
            .Append(" ");
        sb.Append(Microsoft.Toolkit.Uwp.Helpers.SystemInformation.Instance.OperatingSystem).Append(" ").Append(Microsoft.Toolkit.Uwp.Helpers.SystemInformation.Instance.OperatingSystemArchitecture)
            .Append("(").Append(Microsoft.Toolkit.Uwp.Helpers.SystemInformation.Instance.OperatingSystemVersion).Append(")")
            .Append(" ").Append(Microsoft.Toolkit.Uwp.Helpers.SystemInformation.Instance.DeviceFamily);
        return sb;
    }

    void OpenMsFormFeedbackPage()
    {
        var appInfoText = GetAppInfoText().ToString();
        var errorText = App.Current.GetLastErrorText() ?? "";
        var url = $"https://forms.cloud.microsoft/Pages/ResponsePage.aspx?id=DQSIkWdsW0yxEjajBLZtrQAAAAAAAAAAAAZAAObntfNUNVdWMThSTjFGMDhFWjI4TDJLSjUxTTM4SC4u&r8cc009228bff4265bf1eb48b0c408716={appInfoText}&ra63903b1873a45239069389cb4b7e316={errorText}";
        _ = Launcher.LaunchUriAsync(new(url));
    }


    void AppShell_Loaded(object sender, RoutedEventArgs e)
    {
        App.LogStartupStage("AppShell.Loaded");
        CoreApplicationViewTitleBar coreTitleBar =
            CoreApplication.GetCurrentView().TitleBar;
        var appView = ApplicationView.GetForCurrentView();
        UpdateTitleBarDisplay(coreTitleBar.IsVisible, appView.IsFullScreenMode);

        if (!_postStartupMaintenanceScheduled)
        {
            _postStartupMaintenanceScheduled = true;
            CompositionTarget.Rendering += AppShell_FirstFrameRendered;
        }

        CheckAppPackageUpdateAsync().FireAndForgetSafe();
    }

    void AppShell_FirstFrameRendered(object sender, object e)
    {
        CompositionTarget.Rendering -= AppShell_FirstFrameRendered;
        App.LogStartupStage("FirstCompositionFrame");

        bool wasEnqueued = _dispatcherQueue.TryEnqueue(Windows.System.DispatcherQueuePriority.Low, () =>
        {
            App.Current.MaintenanceAsync().FireAndForgetSafe("Launch-time maintenance");

            try
            {
#if DEBUG
                var maintenanceTimer = Stopwatch.StartNew();
                var removedCount = Ioc.Default.GetRequiredService<RecentlyAccessRepository>().TrimToMaxRecordCount();
                App.LogStartupDuration("Deferred recent-access maintenance", maintenanceTimer.Elapsed);
                Debug.WriteLine($"Post-startup maintenance: removed {removedCount} recent-access records");
#else
                Ioc.Default.GetRequiredService<RecentlyAccessRepository>().TrimToMaxRecordCount();
#endif
            }
            catch (Exception ex)
            {
                App.Current.HandleException(ex);
            }
        });

        if (!wasEnqueued)
        {
            App.Current.HandleException(new InvalidOperationException("Failed to enqueue post-startup maintenance."));
        }
    }

    public bool NowShowTitlebarInFullScreen
    {
        get { return (bool)GetValue(NowShowTitlebarInFullScreenProperty); }
        set { SetValue(NowShowTitlebarInFullScreenProperty, value); }
    }

    public static readonly DependencyProperty NowShowTitlebarInFullScreenProperty =
        DependencyProperty.Register(nameof(NowShowTitlebarInFullScreen), typeof(bool), typeof(AppShell), new PropertyMetadata(false));

    public bool NowShowTitlebarInFullScreenAndViewerHidden
    {
        get { return (bool)GetValue(NowShowTitlebarInFullScreenAndViewerHiddenProperty); }
        set { SetValue(NowShowTitlebarInFullScreenAndViewerHiddenProperty, value); }
    }

    public static readonly DependencyProperty NowShowTitlebarInFullScreenAndViewerHiddenProperty =
        DependencyProperty.Register(nameof(NowShowTitlebarInFullScreenAndViewerHidden), typeof(bool), typeof(AppShell), new PropertyMetadata(false));

    public bool NowShowTitlebarInFullScreenAndThirdaryVisible
    {
        get { return (bool)GetValue(NowShowTitlebarInFullScreenAndThirdaryVisibleProperty); }
        set { SetValue(NowShowTitlebarInFullScreenAndThirdaryVisibleProperty, value); }
    }

    public static readonly DependencyProperty NowShowTitlebarInFullScreenAndThirdaryVisibleProperty =
        DependencyProperty.Register(nameof(NowShowTitlebarInFullScreenAndThirdaryVisible), typeof(bool), typeof(AppShell), new PropertyMetadata(false));


    void AppView_VisibleBoundsChanged(ApplicationView sender, object args)
    {
        CoreApplicationViewTitleBar coreTitleBar =
                    CoreApplication.GetCurrentView().TitleBar;
        UpdateTitleBarDisplay(coreTitleBar.IsVisible, sender.IsFullScreenMode);
    }

    void CoreTitleBar_IsVisibleChanged(CoreApplicationViewTitleBar sender, object args)
    {
        var appView = ApplicationView.GetForCurrentView();
        UpdateTitleBarDisplay(sender.IsVisible, appView.IsFullScreenMode);
    }

    void ViewerFrame_VisibilityChanged(DependencyObject sender, DependencyProperty property)
    {
        UpdateFullscreenFrameDisplay(ApplicationView.GetForCurrentView().IsFullScreenMode);
    }



    void UpdateTitleBarDisplay(bool isDisplay, bool isFullScreen)
    {
        NowShowTitlebarInFullScreen = isDisplay && isFullScreen;
        UpdateFullscreenFrameDisplay(isFullScreen);
    }

    void UpdateFullscreenFrameDisplay(bool isFullScreen)
    {
        NowShowTitlebarInFullScreenAndViewerHidden = isFullScreen && ViewerFrame.Visibility == Visibility.Collapsed;
        NowShowTitlebarInFullScreenAndThirdaryVisible = isFullScreen && ThirdaryFrame.Visibility == Visibility.Visible;
    }

    #region InAppNotification

    void InitializeInAppNotification()
    {
        _messenger.Register<InAppNotificationRequestMessage>(this, (r, m) => 
        {            
            ShowNotification(m.Value);
        });

        AnimationBuilder.Create()
            .Opacity(0.0, duration: TimeSpan.FromMilliseconds(1))
            .Start(NotificationContainer);

        TimeSpan animationTuration = TimeSpan.FromSeconds(0.25);
        TimeSpan showingTime = TimeSpan.FromSeconds(3);
        TimeSpan hideTiming = animationTuration + showingTime + animationTuration;
        _notificationAnimationBuilder = AnimationBuilder.Create()
            .Opacity()
                .TimedKeyFrames(b => b
                    .KeyFrame(TimeSpan.FromSeconds(0), 0.0)
                    .KeyFrame(animationTuration, 1.0)
                    .KeyFrame(showingTime, 1.0)
                    .KeyFrame(hideTiming, 0.0)
                    )
            .Translation()
                .TimedKeyFrames(b => b
                    .KeyFrame(TimeSpan.FromSeconds(0), new Vector3(16, 0, 0))
                    .KeyFrame(animationTuration, new Vector3(0, 0, 0))
                    .KeyFrame(showingTime, new Vector3(0, 0, 0))
                    .KeyFrame(hideTiming, new Vector3(-16, 0, 0))                
                    )
            ;                
    }

    AnimationBuilder? _notificationAnimationBuilder;


    readonly Queue<object> _notificationRequestedItems = new Queue<object>();
    void ShowNotification(object content)
    {
        _dispatcherQueue.TryEnqueue(() => 
        {
            if (NotificationContentControl.Content == null
                && string.IsNullOrEmpty(NotificationTextBlock.Text))
            {
                PushShowingNotificationContent(content);
            }
            else
            {
                _notificationRequestedItems.Enqueue(content);
            }
        });
    }

    
    void PushShowingNotificationContent(object content)
    {
        if (content is string str)
        {
            NotificationTextBlock.Text = str;
        }
        else
        {
            NotificationContentControl.Content = content;
        }
        _notificationAnimationBuilder?.Start(NotificationContainer, () => 
        {
            NotificationContentControl.Content = null;
            NotificationTextBlock.Text = "";
            ShowNextNotificationContent();
        });
    }

    void ShowNextNotificationContent()
    {
        if (_notificationRequestedItems.TryDequeue(out object content))
        {
            PushShowingNotificationContent(content);
        }
    }

    #endregion InAppNotification


    #region Navigation

    public readonly static Type HomePageType = typeof(SourceStorageItemsPage);

    public static string HomePageName => HomePageType.Name;

    readonly static ImmutableHashSet<Type> _canGoBackPageTypes = new Type[]
    {
        typeof(FolderListupPage),
        typeof(ImageListupPage),
        typeof(ImageViewerPage),
        typeof(EBookViewerPage),
        typeof(MovieViewerPage),
        typeof(SearchResultPage),
        typeof(SettingsPage),
    }.ToImmutableHashSet();

    readonly static ImmutableHashSet<Type> _uniqueOnNavigtionStackPageTypes = new Type[]
    {
        typeof(ImageViewerPage),
        typeof(EBookViewerPage),
        typeof(MovieViewerPage),
        typeof(SearchResultPage),
    }.ToImmutableHashSet();



    readonly static ImmutableHashSet<Type> _selectionAvairablePageTypes = new Type[]
    {
        typeof(ImageListupPage),
        typeof(FolderListupPage),
    }.ToImmutableHashSet();


    readonly static ImmutableHashSet<Type> _openWithViewerFramePageTypes = new Type[]
    {
        typeof(ImageViewerPage),
        typeof(EBookViewerPage),
        typeof(MovieViewerPage),
    }.ToImmutableHashSet();

    readonly static ImmutableHashSet<Type> _openWithThirdaryFramePageTypes = new Type[]
    {
        typeof(SettingsPage),
    }.ToImmutableHashSet();



    bool IsOpenWithViewerPageType(Type? pageType)
    {
        if (pageType == null) { return false; }
        return _openWithViewerFramePageTypes.Contains(pageType);
    }

    bool IsOpenWithThirdaryPageType(Type? pageType)
    {
        if (pageType == null) { return false; }
        return _openWithThirdaryFramePageTypes.Contains(pageType);
    }

    
    readonly Core.AsyncLock _navigationLock = new ();
    bool _isForgetNavigationRequested = false;
    List<INavigationParameters> _backParametersStack = new List<INavigationParameters>();
    List<INavigationParameters> _forwardParametersStack = new List<INavigationParameters>();
    List<(Type PageType, INavigationParameters Parameters)>? _pendingNavigationBackStack;

    bool _isFirstNavigation = true;
    
    void InitializeNavigation()
    {
        async Task<INavigationResult> NavigationAsyncInternal(NavigationRequestMessage m)
        {
            PerfomanceStopWatch sw = PerfomanceStopWatch.StartNew("NavigationAsyncInternal");
            try
            {
                using var lockReleaser = await _navigationLock.LockAsync(CancellationToken.None);

                var (currentNavParam, prevNavParam) = GetNavigationParametersSet();

                if (m.IsForgetNavigaiton)
                {
                    _isForgetNavigationRequested = true;
                }

                if (IsOpenWithViewerPageType(ViewerFrame.Content.GetType())
                    && _openWithViewerFramePageTypes.Any(x => x.Name.Equals(m.PageName, StringComparison.Ordinal)))
                {                    
                    //throw new InvalidOperationException("ViewerPage can only one exist on app navigation stack.");
                }

                var parameters = m.Parameters ?? new NavigationParameters();
                parameters.SetNavigationMode(NavigationMode.New);
                return await NavigateAsync(m.PageName, parameters, m.TransitionInfo, m.IsForgetNavigaiton is false);
            }
            catch (OperationCanceledException)
            {
                // ロールバックして前のページを表示
                await HandleBackRequestAsync();
                _isForgetNavigationRequested = false;
                throw;
            }
            catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException)
            {
                // ファイルにアクセス出来ない例外の場合はホームページへ遷移
                var navigationParameters = new NavigationParameters();
                navigationParameters.SetNavigationMode(NavigationMode.New);
                await NavigateAsync(HomePageName, navigationParameters, null, false);
                _messenger.SendShowTextNotificationMessage("Notification_SourceStorageItemNotFound".Translate());
                throw;
            }
            sw.ElapsedWrite("Completed");
        }

        _messenger.Register<NavigationRequestMessage>(this, (r, m) => 
        {
            m.Reply(NavigationAsyncInternal(m));
        });

        ContentFrame.Navigated += Frame_Navigated;
        SystemNavigationManager.GetForCurrentView().BackRequested += App_BackRequested;

        // Navigation Handling
        Window.Current.CoreWindow.KeyDown += CoreWindow_KeyDown;
        Window.Current.CoreWindow.PointerPressed += CoreWindow_PointerPressed;

        _messenger.Register<BackNavigationRequestMessage>(this, (r, m) => 
        {                
            if (CanHandleBackRequest())
            {
                HandleBackRequestAsync().FireAndForgetSafe();
            }
        });

        _messenger.Register<RefreshNavigationRequestMessage>(this, (r, m) => 
        {
            RefreshCommand.Execute(null);
        });        
    }

    void RefreshBackButton()
    {

    }

    void InitializeViewerFrameNavigation()
    {
        ViewerFrame.Navigate(typeof(EmptyPage));
        ViewerFrame.Navigated += async (s, e) =>
        {
            Debug.WriteLine($"ViewerFrame Navigate to : {e.SourcePageType.Name}");
            var frame = (Frame)s;
            // 常にEmptyPageに戻るように
            if (e.NavigationMode == NavigationMode.New 
                && frame.BackStack.Count >= 2)
            {
                frame.BackStack.RemoveAt(1);
            }
            frame.ForwardStack.Clear();
            if (IsOpenWithViewerPageType(e.SourcePageType))
            {
                frame.Visibility = Visibility.Visible;
                SetTitleContentForPrimary(frame);
                MyNavigationView.Visibility = Visibility.Collapsed; // Opacity+IsHitTestVisibleだとフォーカスが残るのでVisibilityを操作する
                if (e.Content is Page page)
                {
                    page.Focus(FocusState.Programmatic);
                }
            }
            else
            {
                frame.Visibility = Visibility.Collapsed;
                MyNavigationView.Visibility = Visibility.Visible;
                if (ContentFrame.Content == null)
                {
                    await _messenger.NavigateAsync(HomePageName);
                }
                else
                {
                    SetTitleContentForPrimary(ContentFrame);
                }
            }

            GoBackButton.IsEnabled = CanHandleBackRequest();

            if (ViewerFrame.Content is Page viewerPage
                && viewerPage.GetType() is { } viewerPageType
                && IsOpenWithViewerPageType(viewerPageType)
                && _viewerNavigationParameters != null)
            {
                _vm.RestoreNavigationManager.SetViewerNavigationEntry(
                    MakePageEnetry(viewerPageType, _viewerNavigationParameters));
                Debug.WriteLine($"Save viewer page state: {viewerPageType.Name}");
            }
            else
            {
                _vm.RestoreNavigationManager.ClearViewerNavigationEntry();
                Debug.WriteLine($"Clear viewer page state");
            }
            _messenger.Send(new NavigationCompletedMessage(e));
        };

        ThirdaryFrame.Navigate(typeof(EmptyPage));
        ThirdaryFrame.Navigated += async (s, e) =>
        {
            Debug.WriteLine($"ThirdaryFrame Navigate to : {e.SourcePageType.Name}");
            var frame = (Frame)s;
            // 常にEmptyPageに戻るように
            if (e.NavigationMode == NavigationMode.New
                && frame.BackStack.Count >= 2)
            {
                frame.BackStack.RemoveAt(1);
            }
            frame.ForwardStack.Clear();
            if (IsOpenWithThirdaryPageType(e.SourcePageType))
            {
                frame.Visibility = Visibility.Visible;
                SetTitleContentForPrimary(frame);
            }
            else
            {
                await Task.Delay(150);
                frame.Visibility = Visibility.Collapsed;
                if (IsOpenWithViewerPageType(ViewerFrame.Content?.GetType()))
                {
                    SetTitleContentForPrimary(ViewerFrame);
                }
                else if (ContentFrame.Content == null)
                {
                    await _messenger.NavigateAsync(HomePageName);
                }
                else
                {
                    SetTitleContentForPrimary(ContentFrame);
                }
            }

            GoBackButton.IsEnabled = CanHandleBackRequest();
            _messenger.Send(new NavigationCompletedMessage(e));
        };
    }

    [ObservableProperty]
    string? _title;

    IDisposable? _titlebarContentDisposable;
    void SetTitleContentForPrimary(Frame frame)
    {
        _titlebarContentDisposable?.Dispose();
        _titlebarContentDisposable = null;
        Window.Current.SetTitleBar(null);
        if (frame.Content is ITitlebarContentAware tbContent)
        {
            if (tbContent.GetContent() is { } content)
            {
                TitlebarContent.ContentTemplate = content;
                TitlebarContent.Content = (frame.Content as FrameworkElement)?.DataContext;
                TitlebarContent_Nallow.ContentTemplate = content;
                TitlebarContent_Nallow.Content = (frame.Content as FrameworkElement)?.DataContext;

            }

            if (tbContent.ObserveTitleChanged() is { } observe)
            {
                var page = (Page)frame.Content;
                _titlebarContentDisposable = observe.Subscribe(title =>
                {
                    title ??= "";
                    Title = title;
                    ApplicationView.GetForCurrentView().Title = title;
                });
            }
        }
        else
        {
            TitlebarContent.ContentTemplate = null;
            TitlebarContent.Content = null;
            TitlebarContent_Nallow.ContentTemplate = null;
            TitlebarContent_Nallow.Content = null;
        }
        Window.Current.SetTitleBar(TitlebarBG);
    }


    [ObservableProperty]
    bool _isLoadMyNavigationView;
    [ObservableProperty]
    bool _isLoadTitleBar;

    void Frame_Navigated(object sender, NavigationEventArgs e)
    {        
        if (e.NavigationMode == Windows.UI.Xaml.Navigation.NavigationMode.Refresh) { return; }

        var frame = (Frame)sender;

        if (!IsOpenWithViewerPageType(ViewerFrame.Content?.GetType()))
        {
            SetTitleContentForPrimary(frame);
        }

        IsLoadMyNavigationView = true;

        // アプリメニュー表示の切替
        //MyNavigationView.IsPaneVisible = !MenuPaneHiddenPageTypes.Contains(e.SourcePageType);
        bool isPinnedSearchMenuItemSelected = false;
        if (MyNavigationView.IsPaneVisible)
        {
            var sourcePageTypeName = e.SourcePageType.Name;
            var currentParameters = GetCurrentNavigationParameter();

            static bool IsCurrentPageMatchMenuItem(MenuItemViewModel menuItemVM, string? parametersPath, string? searchId)
            {
                if (searchId is not null)
                {
                    return menuItemVM.Parameters?.TryGetValue("searchId", out string menuItemSearchId) == true
                        && searchId.Equals(menuItemSearchId, StringComparison.Ordinal);
                }

                if (menuItemVM.Parameters == null && parametersPath == null)
                {
                    return true;
                }

                if (!string.IsNullOrEmpty(parametersPath)
                    && (menuItemVM.Parameters?.TryGetValue(PageNavigationConstants.GeneralPathKey, out string menuItemEscapedPath) ?? false))
                {
                    var (menuItemPath, _) = PageNavigationConstants.ParseStorageItemId(Uri.UnescapeDataString(menuItemEscapedPath));
                    return parametersPath!.Equals(menuItemPath, StringComparison.Ordinal);
                }
                else { return false; }
            }

            // 幅優先探索でMenuItemsを走査する
            // 
            Queue<MenuItemViewModel> queue = new((MyNavigationView.MenuItemsSource as IList<object>).Cast<MenuItemViewModel>());
            string? parameterPathEscaped = null;
            bool hasParameters = currentParameters?.TryGetValue(PageNavigationConstants.GeneralPathKey, out parameterPathEscaped) ?? false;
            string searchId = "";
            bool hasSearchId = currentParameters?.TryGetValue("searchId", out searchId) ?? false;
            (string? parametersPath, _) = hasParameters ? PageNavigationConstants.ParseStorageItemId(Uri.UnescapeDataString(parameterPathEscaped)) : (null, null);
            while (queue.TryDequeue(out var menuItemVM))
            {
                if (menuItemVM.PageType == sourcePageTypeName
                    && ((!hasParameters && !hasSearchId) || IsCurrentPageMatchMenuItem(menuItemVM, parametersPath, hasSearchId ? searchId : null))
                    )
                {
                    MyNavigationView.SelectedItem = menuItemVM;
                    isPinnedSearchMenuItemSelected = sourcePageTypeName == nameof(SearchResultPage) && hasSearchId;
                    break;
                }
                
                if (sourcePageTypeName == nameof(ImageListupPage)
                    && hasParameters 
                    && IsCurrentPageMatchMenuItem(menuItemVM, parametersPath, hasSearchId ? searchId : null)
                    )
                {
                    MyNavigationView.SelectedItem = menuItemVM;
                    break;
                }

                if (menuItemVM is MenuSubItemViewModel subItemVM
                    && subItemVM.Items.Any()
                    )
                {
                    foreach (var childMenuItem in subItemVM.Items)
                    {
                        if (childMenuItem is MenuItemViewModel childMenuItemVM)
                        {
                            queue.Enqueue(childMenuItemVM);
                        }
                    }
                }
            }            
        }

        // 選択中として表示するメニュー項目
        if (e.SourcePageType == typeof(SearchResultPage) && !isPinnedSearchMenuItemSelected)
        {
            MyNavigationView.SelectedItem = null;
        }


        // 戻れない設定のページではバックナビゲーションボタンを非表示に切り替え
        GoBackButton.IsEnabled = CanHandleBackRequest();
        

        if (_pendingNavigationBackStack is { } pendingNavigationBackStack)
        {
            _pendingNavigationBackStack = null;
            _isForgetNavigationRequested = false;
            frame.BackStack.Clear();
            frame.ForwardStack.Clear();
            _backParametersStack.Clear();
            _forwardParametersStack.Clear();

            foreach (var entry in pendingNavigationBackStack)
            {
                var parameters = entry.Parameters.Clone();
                frame.BackStack.Add(new PageStackEntry(
                    entry.PageType,
                    parameters,
                    PageTransitionHelper.MakeNavigationTransitionInfoFromPageName(entry.PageType.Name)));
                _backParametersStack.Add(parameters);
            }

            GoBackButton.IsEnabled = CanHandleBackRequest();
            SaveNaviagtionParameters();
        }
        // 戻れない設定のページに到達したら Frame.BackStack から不要なPageEntryを削除する
        else if (_isForgetNavigationRequested)
        {
            _isForgetNavigationRequested = false;

            foreach (var entry in ContentFrame.BackStack.ToArray())
            {
                ContentFrame.BackStack.Remove(entry);
            }
            _backParametersStack.Clear();
            foreach (var entry in ContentFrame.ForwardStack.ToArray())
            {
                ContentFrame.ForwardStack.Remove(entry);
            }
            _forwardParametersStack.Clear();

            ContentFrame.BackStack.Add(new PageStackEntry(HomePageType, null, PageTransitionHelper.MakeNavigationTransitionInfoFromPageName(HomePageName)));
            _backParametersStack.Add(new NavigationParameters());

            SaveNaviagtionParameters();
        }
        else if (!GoBackButton.IsEnabled)
        {
            ContentFrame.BackStack.Clear();
            _backParametersStack.Clear();

            if (e.NavigationMode == Windows.UI.Xaml.Navigation.NavigationMode.New)
            {
                ContentFrame.ForwardStack.Clear();
                _forwardParametersStack.Clear();
            }

            

            SaveNaviagtionParameters();
        }
        else if (!_isFirstNavigation)
        {
            // ここのFrame_Navigatedが呼ばれた後にViewModel側のNavigatingToが呼ばれる
            // 順序重要
            var (currentNavParam, prevNavParam) = GetNavigationParametersSet();

           
            // ナビゲーションスタック上に一つしか存在してはいけないページの場合
            {
                bool rememberBackStack = true;
                if (_uniqueOnNavigtionStackPageTypes.Contains(e.SourcePageType)
                    && frame.BackStack.LastOrDefault() is not null and var lastNavigatedPageEntry
                    && e.SourcePageType == lastNavigatedPageEntry.SourcePageType
                    )
                {
                    frame.BackStack.RemoveAt(frame.BackStackDepth - 1);

                    if (_backParametersStack.Any())
                    {
                        _backParametersStack.RemoveAt(_backParametersStack.Count - 1);
                    }

                    rememberBackStack = false;
                }

                if (e.NavigationMode is not Windows.UI.Xaml.Navigation.NavigationMode.New)
                {
                    rememberBackStack = false;
                }

                if (rememberBackStack)
                {
                    if (e.NavigationMode is Windows.UI.Xaml.Navigation.NavigationMode.New)
                    {
                        _forwardParametersStack.Clear();
                    }

                    var prevParameters = new NavigationParameters();
                    if (prevNavParam != null)
                    {
                        foreach (var pair in prevNavParam)
                        {
                            if (pair.Key == PageNavigationConstants.Restored) { continue; }
                            if (pair.Key == TsubameViewer.Services.Navigation.NavigationParametersExtensions.NavigationModeKey) { continue; }

                            prevParameters.Add(pair.Key, pair.Value);
                        }
                    }

                    _backParametersStack.Add(prevParameters);
                }
            }

            // Listup系ページのみ、同一パスのページをひとつずつまでしか持たせないようにする
            // 同一パスをImageListupPageとFolderListupPageで交互に行き来した場合に
            // FolderListupPageが２回目に現れたタイミングで１回目のImageListupPageとFOlderListupPageのバックスタック要素を削除する
            {
                if (e.NavigationMode == Windows.UI.Xaml.Navigation.NavigationMode.New
                    && frame.BackStack.Count >= 1
                    && (e.SourcePageType == typeof(FolderListupPage) || e.SourcePageType == typeof(ImageListupPage))
                    && frame.BackStack.TakeLast(1).All(x => x.SourcePageType == typeof(FolderListupPage) || x.SourcePageType == typeof(ImageListupPage))
                    && currentNavParam != null && currentNavParam.TryGetValue(PageNavigationConstants.GeneralPathKey, out string currentNavigationPathParameter)
                    && _backParametersStack.TakeLast(1).All(x => x.TryGetValue(PageNavigationConstants.GeneralPathKey, out string backStackEntryPathparameter) && backStackEntryPathparameter == currentNavigationPathParameter)
                    )
                {
                    foreach (var remove in frame.BackStack.TakeLast(1).ToArray())
                    {
                        frame.BackStack.Remove(remove);
                        _backParametersStack.RemoveAt(_backParametersStack.Count - 1);
                    }
                }
            }                

            SaveNaviagtionParameters();
        }

        _isFirstNavigation = false;
        _messenger.Send(new NavigationCompletedMessage(e));
    }

    async Task<INavigationResult> NavigateAsync(string pageName, INavigationParameters parameters, NavigationTransitionInfo? transitionInfo = null,  bool isNavigationStackEnabled = true)
    {
        PerfomanceStopWatch sw = PerfomanceStopWatch.StartNew("NavigateAsync");
        var viewType = _viewLocator.ResolveView(pageName);
        Frame frame;        
        if (IsOpenWithViewerPageType(viewType))
        {
            frame = ViewerFrame;
            _viewerNavigationParameters = parameters;
        }
        else if (IsOpenWithThirdaryPageType(viewType))
        {
            frame = ThirdaryFrame;
            _viewerNavigationParameters = parameters;
        }
        else
        {
            frame = ContentFrame;
            SetCurrentNavigationParameters(parameters);
        }

        if (!IsLoadTitleBar)
        {
            frame.Navigated -= VisibleTitlebarWhen_Frame_Navigated;
            frame.Navigated += VisibleTitlebarWhen_Frame_Navigated;
        }

        frame.Visibility = Visibility.Visible;
        await Observable.NextFrame().WaitAsync();

        sw.ElapsedWrite("Before RotationNextCancellationTokenSource");
        var ct = RotationNextCancellationTokenSource(viewType);
        sw.ElapsedWrite("After RotationNextCancellationTokenSource");
        var prevPage = frame.Content as Page;
        var options = new FrameNavigationOptions() 
        {
            IsNavigationStackEnabled = isNavigationStackEnabled, 
            TransitionInfoOverride = isNavigationStackEnabled ? (transitionInfo ?? PageTransitionHelper.MakeNavigationTransitionInfoFromPageName(pageName)) : new SuppressNavigationTransitionInfo() 
        };
        
        var result = frame.Navigate(viewType, parameters, options.TransitionInfoOverride);

        if (result is false)
        {
            throw new InvalidOperationException($"Failed ContentFrame navigate to {pageName}.");
        }
        sw.ElapsedWrite("Before HandleViewModelNavigation");
        var page = frame.Content;
        var currentPage = page as Page;        
        var handleResult = await HandleViewModelNavigation(prevPage?.DataContext as INavigationAware, currentPage?.DataContext as INavigationAware, parameters, ct);
        sw.ElapsedWrite("After HandleViewModelNavigation");           
        if (handleResult.IsSuccess == false)
        {
            if (frame == ContentFrame)
            {
                frame.Navigate(HomePageType, null);
            }
            else
            {
                frame.Navigate(typeof(EmptyPage), null);
            }
        }
        return handleResult;
    }

    private async void VisibleTitlebarWhen_Frame_Navigated(object sender, NavigationEventArgs e)
    {
        var frame = (Frame)sender;
        frame.Navigated -= VisibleTitlebarWhen_Frame_Navigated;

        await Task.Delay(100);
        IsLoadTitleBar = true;
    }

    CancellationToken RotationNextCancellationTokenSource(Type? pageType)
    {
        if (IsOpenWithViewerPageType(pageType))
        {
            _viewerNavigateCts?.Cancel();
            _viewerNavigateCts?.Dispose();
            _viewerNavigateCts = new CancellationTokenSource();
            return _viewerNavigateCts.Token;
        }
        else if (IsOpenWithThirdaryPageType(pageType))
        {
            _thirdaryNavigateCts?.Cancel();
            _thirdaryNavigateCts?.Dispose();
            _thirdaryNavigateCts = new CancellationTokenSource();
            return _thirdaryNavigateCts.Token;
        }
        else
        {
            _navigateCts?.Cancel();
            _navigateCts?.Dispose();
            _navigateCts = new CancellationTokenSource();
            return _navigateCts.Token;
        }
    }

    CancellationTokenSource? _viewerNavigateCts;
    CancellationTokenSource? _thirdaryNavigateCts;
    CancellationTokenSource? _navigateCts;
    async Task<NavigationResult> HandleViewModelNavigation(INavigationAware? fromPageVM, INavigationAware? toPageVM, INavigationParameters parameters, CancellationToken ct)
    {
        if (fromPageVM != null)
        {
            try
            {
                fromPageVM.OnNavigatedFrom(parameters);
            }
            catch (Exception ex)
            {
                App.Current.HandleException(ex);
            }
        }

        if (toPageVM != null)
        {
            try
            {
                toPageVM.OnNavigatedTo(parameters);
                await toPageVM.OnNavigatedToAsync(parameters, ct);
            }
            catch (Exception ex)
            {
                App.Current.HandleException(ex);
                return NavigationResult.Failed(ex);
            }
        }

        return NavigationResult.Success;
    }

    [RelayCommand]
    async Task Refresh()
    {
        await HandleRefreshReqest();
    }

    #endregion

    #region Back/Forward Navigation



    // デッドロックさせないようにFireAndForgetで実行
    public async Task RestoreNavigationStack()
    {
        var navigationManager = _vm.RestoreNavigationManager;

        PerfomanceStopWatch sw = PerfomanceStopWatch.StartNew("RestoreNavigationStack");
        try
        {
            if (navigationManager.GetViewerNavigationEntry() is { } viewerEntry)
            {
                try
                {
                    var viewerNavigationParameters = MakeNavigationParameter(viewerEntry.Parameters);
                    if (!viewerNavigationParameters.ContainsKey(PageNavigationConstants.Restored))
                    {
                        viewerNavigationParameters.Add(PageNavigationConstants.Restored, string.Empty);
                    }

                    if (!_viewerSettings.IsViewerOpenWithSecondaryWindow)
                    {
                        var viewerResult = await _messenger.NavigateAsync(viewerEntry.PageName, viewerNavigationParameters);
                        if (!viewerResult.IsSuccess)
                        {
                            await Task.Delay(50);
                            Debug.WriteLine("[NavigationRestore] Failed restore CurrentPage: " + viewerEntry.PageName);
                            await ResetNavigationAsync();
                            return;
                        }
                    }
                    else
                    {
                        await _secondaryWindowService.OpenViewerAsync(viewerEntry.PageName, viewerNavigationParameters, false);
                    }

                    sw.ElapsedWrite("Restore Viewer State");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex.ToString());
                }
            }

            //using (await _navigationLock.LockAsync(CancellationToken.None))
            {
                var currentEntry = navigationManager.GetCurrentNavigationEntry();
                if (currentEntry == null)
                {
                    Debug.WriteLine("[NavigationRestore] skip restore page.");
                    await ResetNavigationAsync();
                    return;
                }

                if (_openWithViewerFramePageTypes.Any(x => x.Name == currentEntry.PageName))
                {
                    Debug.WriteLine("[NavigationRestore] skip restore page.");
                    await ResetNavigationAsync();
                    return;
                }

                var backStack = await navigationManager.GetBackNavigationEntriesAsync();
                if (_canGoBackPageTypes.Any(x => x.Name == currentEntry.PageName)
                    && (backStack == null || backStack.Length == 0))
                {
                    // 戻るナビゲーションが必要なページでバックナビゲーションパラメータが存在しなかった場合はホーム画面に戻れるようにしておく
                    backStack = new PageEntry[] { new PageEntry(HomePageName) };
                }

                var currentNavParameters = MakeNavigationParameter(currentEntry.Parameters);
                if (!currentNavParameters.ContainsKey(PageNavigationConstants.Restored))
                {
                    currentNavParameters.Add(PageNavigationConstants.Restored, string.Empty);
                }
                sw.ElapsedWrite("Prev NavigateAsync");
                var result = await _messenger.NavigateAsync(currentEntry.PageName, currentNavParameters);
                if (!result.IsSuccess)
                {
                    await Task.Delay(50);
                    Debug.WriteLine("[NavigationRestore] Failed restore CurrentPage: " + currentEntry.PageName);
                    await ResetNavigationAsync();
                    return;
                }

                sw.ElapsedWrite("After NavigateAsync");

                Debug.WriteLine($"[NavigationRestore] Restored CurrentPage: {currentEntry.PageName} {string.Join(',', currentEntry.Parameters?.Select(x => $"{x.Key}={x.Value}") ?? Enumerable.Empty<string>())}");

                if (currentEntry.PageName == HomePageName)
                {
                    return;
                }

                foreach (var backNavItem in backStack)
                {
                    var pageType = Type.GetType($"TsubameViewer.Views.{backNavItem.PageName}");
                    var parameters = MakeNavigationParameter(backNavItem.Parameters);
                    ContentFrame.BackStack.Add(new PageStackEntry(pageType, parameters, PageTransitionHelper.MakeNavigationTransitionInfoFromPageName(backNavItem.PageName)));
                    _backParametersStack.Add(parameters);

                    Debug.WriteLine($"[NavigationRestore] Restored BackStackPage: {backNavItem.PageName} {string.Join(',', backNavItem.Parameters.Select(x => $"{x.Key}={x.Value}"))}");
                }

                //var forwardStack = await navigationManager.GetForwardNavigationEntriesAsync();
                //{
                //    if (forwardStack != null)
                //    {
                //        foreach (var forwardNavItem in forwardStack)
                //        {
                //            var pageType = Type.GetType($"TsubameViewer.Views.{forwardNavItem.PageName}");
                //            var parameters = MakeNavigationParameter(forwardNavItem.Parameters);
                //            ContentFrame.ForwardStack.Add(new PageStackEntry(pageType, parameters, new SuppressNavigationTransitionInfo()));
                //            ForwardParametersStack.Add(parameters);
                //            Debug.WriteLine("[NavigationRestore] Restored BackStackPage: " + forwardNavItem.PageName);
                //        }
                //    }
                //}

                sw.ElapsedWrite("Completed");
            }
        }
        catch
        {
            Debug.WriteLine("[NavigationRestore] failed restore current page. ");
            throw;
        }            
    }

    async Task ResetNavigationAsync(INavigationParameters? navigationParameters = null)
    {
        ViewerFrame.Navigate(typeof(EmptyPage));
        ThirdaryFrame.Navigate(typeof(EmptyPage));

        _backParametersStack.Clear();
        _forwardParametersStack.Clear();
        ContentFrame.BackStack.Clear();
        ContentFrame.ForwardStack.Clear();
        _isForgetNavigationRequested = false;

        if (navigationParameters is null)
        {
            await _messenger.NavigateAsync(HomePageName);
        }
        else
        {
            await _messenger.NavigateAsync(HomePageName, navigationParameters);
        }
        SaveNaviagtionParameters().FireAndForgetSafe();
    }

    public async Task<INavigationResult> NavigateOpenedStorageItemAsync(
        IStorageItem storageItem,
        string destinationPageName,
        bool openViewerInSecondaryWindow = false)
    {
        var folderRoute = await GetRegisteredFolderRouteAsync(storageItem);
        var isViewerDestination = _openWithViewerFramePageTypes
            .Any(x => x.Name.Equals(destinationPageName, StringComparison.Ordinal));
        var isFolderItem = storageItem is StorageFolder;
        var contentRoute = isFolderItem && isViewerDestination
            ? folderRoute.Take(Math.Max(0, folderRoute.Count - 1)).ToList()
            : folderRoute;

        string contentPageName;
        string? contentPath;
        if (contentRoute.Count > 0)
        {
            var lastFolder = contentRoute[^1];
            contentPageName = isFolderItem && !isViewerDestination
                ? destinationPageName
                : lastFolder.PageName;
            contentPath = lastFolder.Folder.Path;
        }
        else if (isFolderItem && !isViewerDestination)
        {
            contentPageName = destinationPageName;
            contentPath = storageItem.Path;
        }
        else
        {
            contentPageName = HomePageName;
            contentPath = null;
        }

        var backStack = new List<(Type PageType, INavigationParameters Parameters)>();
        if (contentPageName != HomePageName)
        {
            backStack.Add((HomePageType, new NavigationParameters()));
            foreach (var entry in contentRoute.Take(Math.Max(0, contentRoute.Count - 1)))
            {
                backStack.Add((
                    _viewLocator.ResolveView(entry.PageName),
                    CreateStorageItemNavigationParameters(entry.Folder.Path)));
            }
        }

        var destinationParameters = CreateStorageItemNavigationParameters(storageItem.Path);
        INavigationResult viewerResult = NavigationResult.Success;
        var openViewerInPrimaryWindow = isViewerDestination && !openViewerInSecondaryWindow;
        if (openViewerInPrimaryWindow)
        {
            viewerResult = await _messenger.NavigateAsync(destinationPageName, destinationParameters);
            if (!viewerResult.IsSuccess)
            {
                return viewerResult;
            }
        }

        var contentParameters = contentPath is null
            ? new NavigationParameters()
            : CreateStorageItemNavigationParameters(contentPath);
        var contentResult = await NavigateContentPageWithBackStackAsync(contentPageName, contentParameters, backStack);
        if (!contentResult.IsSuccess)
        {
            return contentResult;
        }

        if (!openViewerInPrimaryWindow)
        {
            ViewerFrame.Navigate(typeof(EmptyPage));
        }
        ThirdaryFrame.Navigate(typeof(EmptyPage));

        if (isViewerDestination && openViewerInSecondaryWindow)
        {
            await _secondaryWindowService.OpenViewerAsync(destinationPageName, destinationParameters);
            return NavigationResult.Success;
        }

        return openViewerInPrimaryWindow ? viewerResult : contentResult;
    }

    async Task<INavigationResult> NavigateContentPageWithBackStackAsync(
        string pageName,
        INavigationParameters parameters,
        List<(Type PageType, INavigationParameters Parameters)> backStack)
    {
        _pendingNavigationBackStack = backStack;
        try
        {
            return await _messenger.NavigateAsync(pageName, parameters);
        }
        finally
        {
            _pendingNavigationBackStack = null;
        }
    }

    async Task<bool> IsWithinRegisteredFolderAsync(IStorageItem storageItem)
    {
        var targetFolderPath = storageItem is StorageFolder
            ? storageItem.Path
            : Path.GetDirectoryName(storageItem.Path);
        return !string.IsNullOrEmpty(targetFolderPath)
            && await GetRegisteredFolderAncestorAsync(targetFolderPath) is not null;
    }

    async Task<StorageFolder?> GetRegisteredFolderAncestorAsync(string targetFolderPath)
    {
        var sourceStorageItemsRepository = _vm.SourceStorageItemsRepository;
        var registeredEntries = sourceStorageItemsRepository.GetParsistantItemsFromCache()
            .Where(entry => !string.IsNullOrEmpty(entry.Path)
                && IsSameOrDescendantPath(targetFolderPath, entry.Path))
            .OrderByDescending(entry => entry.Path.Length)
            .ToArray();

        foreach (var entry in registeredEntries)
        {
            if (await sourceStorageItemsRepository.TryGetStorageItemFromPath(entry.Path) is StorageFolder folder
                && IsSameOrDescendantPath(targetFolderPath, folder.Path))
            {
                return folder;
            }
        }

        return null;
    }

    async Task<List<(StorageFolder Folder, string PageName)>> GetRegisteredFolderRouteAsync(IStorageItem storageItem)
    {
        var targetFolderPath = storageItem is StorageFolder
            ? storageItem.Path
            : Path.GetDirectoryName(storageItem.Path);
        if (string.IsNullOrEmpty(targetFolderPath))
        {
            return new List<(StorageFolder, string)>();
        }

        var sourceStorageItemsRepository = _vm.SourceStorageItemsRepository;
        var registeredRoot = await GetRegisteredFolderAncestorAsync(targetFolderPath);
        if (registeredRoot is null)
        {
            return new List<(StorageFolder, string)>();
        }

        var folderPaths = new List<string>();
        var currentPath = targetFolderPath;
        while (true)
        {
            folderPaths.Add(currentPath);
            if (string.Equals(currentPath, registeredRoot.Path, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            var parentPath = Path.GetDirectoryName(currentPath);
            if (string.IsNullOrEmpty(parentPath) || !IsSameOrDescendantPath(parentPath, registeredRoot.Path))
            {
                return new List<(StorageFolder, string)>();
            }

            currentPath = parentPath;
        }
        folderPaths.Reverse();

        var folderContainerTypeManager = Ioc.Default.GetRequiredService<FolderContainerTypeManager>();
        var route = new List<(StorageFolder, string)>(folderPaths.Count);
        foreach (var path in folderPaths)
        {
            var folder = string.Equals(path, registeredRoot.Path, StringComparison.OrdinalIgnoreCase)
                ? registeredRoot
                : await sourceStorageItemsRepository.TryGetStorageItemFromPath(path) as StorageFolder;
            if (folder is null)
            {
                return new List<(StorageFolder, string)>();
            }

            var containerType = await folderContainerTypeManager.GetFolderContainerTypeWithCacheAsync(folder, CancellationToken.None);
            var pageName = containerType == FolderContainerType.OnlyImages
                ? nameof(ImageListupPage)
                : nameof(FolderListupPage);
            route.Add((folder, pageName));
        }

        return route;
    }

    static bool IsSameOrDescendantPath(string path, string parentPath)
    {
        if (string.Equals(path, parentPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var normalizedParentPath = parentPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parentPathPrefix = normalizedParentPath + Path.DirectorySeparatorChar;
        return path.StartsWith(parentPathPrefix, StringComparison.OrdinalIgnoreCase);
    }

    static NavigationParameters CreateStorageItemNavigationParameters(string path)
    {
        return new NavigationParameters((PageNavigationConstants.GeneralPathKey, Uri.EscapeDataString(path)));
    }

    // デッドロックを防ぐために常にFireAndForgetで実行させる
    async Task SaveNaviagtionParameters()
    {
        using (await _navigationLock.LockAsync(CancellationToken.None))
        {
            var currentNavigationParameter = _currentNavigationParameters?.Clone();
            // ナビゲーション状態の保存
#if DEBUG
            if (currentNavigationParameter is not null)
            {
                Debug.WriteLine($"[NavigationRestore] Save CurrentPage: {ContentFrame.CurrentSourcePageType.Name} {string.Join(',', currentNavigationParameter.Select(x => $"{x.Key}={x.Value}"))}");
            }
            else
            {
                Debug.WriteLine($"[NavigationRestore] Save CurrentPage: {ContentFrame.CurrentSourcePageType.Name}");
            }
#endif

            _vm.RestoreNavigationManager.SetCurrentNavigationEntry(MakePageEnetry(ContentFrame.CurrentSourcePageType, currentNavigationParameter));
            {
                PageEntry[] backNavigationPageEntries = new PageEntry[_backParametersStack.Count];
                for (var backStackIndex = 0; backStackIndex < _backParametersStack.Count; backStackIndex++)
                {
                    var parameters = _backParametersStack[backStackIndex];
                    var stackEntry = ContentFrame.BackStack[backStackIndex];
                    backNavigationPageEntries[backStackIndex] = MakePageEnetry(stackEntry.SourcePageType, parameters);
                    Debug.WriteLine($"[NavigationRestore] Save BackStackPage: {backNavigationPageEntries[backStackIndex].PageName} {string.Join(',', backNavigationPageEntries[backStackIndex].Parameters.Select(x => $"{x.Key}={x.Value}"))}");
                }
                await _vm.RestoreNavigationManager.SetBackNavigationEntriesAsync(backNavigationPageEntries);
            }

            /*
            {
                PageEntry[] forwardNavigationPageEntries = new PageEntry[ForwardParametersStack.Count];
                for (var forwardStackIndex = 0; forwardStackIndex < ForwardParametersStack.Count; forwardStackIndex++)
                {
                    var parameters = ForwardParametersStack[forwardStackIndex];
                    var stackEntry = ContentFrame.ForwardStack[forwardStackIndex];
                    forwardNavigationPageEntries[forwardStackIndex] = MakePageEnetry(stackEntry.SourcePageType, parameters);
                    Debug.WriteLine("[NavigationRestore] Save ForwardStackPage: " + forwardNavigationPageEntries[forwardStackIndex].PageName);
                }
                await _viewModel.RestoreNavigationManager.SetForwardNavigationEntriesAsync(forwardNavigationPageEntries);
            }
            */
        }
    }



    static INavigationParameters MakeNavigationParameter(IEnumerable<KeyValuePair<string, string>> parameters)
    {
        var np = new NavigationParameters();
        if (parameters == null) { return np; }
        foreach (var item in parameters)
        {
            np.Add(item.Key, item.Value);
        }

        return np;
    }
    
    void SetCurrentNavigationParameters(INavigationParameters? parameters)
    {
        if (parameters?.GetNavigationMode() == NavigationMode.Refresh) { return; }

        _prevNavigationParameters = _currentNavigationParameters;
        _currentNavigationParameters = parameters;
    }

    private (INavigationParameters? Current, INavigationParameters? Prev) GetNavigationParametersSet()
    {
        return (_currentNavigationParameters, _prevNavigationParameters);
    }

    INavigationParameters? _viewerNavigationParameters;


    INavigationParameters? _prevNavigationParameters;
    INavigationParameters? _currentNavigationParameters;

    public NavigationParameters GetCurrentNavigationParameter()
    {
        return _currentNavigationParameters?.Clone() ?? new NavigationParameters();
    }


    static PageEntry MakePageEnetry(Type pageType, INavigationParameters? parameters)
    {
        return new PageEntry(pageType.Name, parameters ?? Enumerable.Empty<KeyValuePair<string, object>>());
    }

    bool CanHandleBackRequest()
    {
        if (NowShowingBusyWork)
        {
            CancelBusyWorkCommand.Execute(null);
            return false;
        }

        if (ViewerFrame.Content?.GetType() is { } viewerPageType
            && IsOpenWithViewerPageType(viewerPageType))
        {
            return true;
        }
        else if (ThirdaryFrame.Content?.GetType() is { } thirdaryPageType
            && IsOpenWithThirdaryPageType(thirdaryPageType))
        {
            return true;
        }
        else
        {
            var currentPageType = ContentFrame.Content.GetType();
            if (!_canGoBackPageTypes.Contains(currentPageType))
            {
                Debug.WriteLine($"{currentPageType.Name} からの戻る操作をブロック");
                return false;
            }

            var data = new BackNavigationRequestingMessageData();
            _messenger.Send<BackNavigationRequestingMessage>(new(data));
            if (data.IsHandled) { return false; }

            return true;
        }
    }

    async Task HandleBackRequestAsync()
    {
        bool isRequestReset = false;
        {
            var lockReleaser = await _navigationLock.LockAsync(CancellationToken.None);
            try
            {
                if (ThirdaryFrame.Content?.GetType() is { } thirdaryPageType
                    && IsOpenWithThirdaryPageType(thirdaryPageType))
                {
                    var prevPage = ThirdaryFrame.Content as Page;
                    try
                    {
                        ThirdaryFrame.GoBack();
                        var currentPage = ThirdaryFrame.Content as Page;
                        var np = new NavigationParameters();
                        np.SetNavigationMode(NavigationMode.Back);
                        var ct = RotationNextCancellationTokenSource(thirdaryPageType);
                        await HandleViewModelNavigation(prevPage?.DataContext as INavigationAware, currentPage?.DataContext as INavigationAware, np, ct);
                    }
                    catch
                    {
                        isRequestReset = true;
                    }
                }
                else if (ViewerFrame.Content?.GetType() is { } viewerPageType
                    && IsOpenWithViewerPageType(viewerPageType))
                {
                    var prevPage = ViewerFrame.Content as Page;
                    try
                    {
                        ViewerFrame.GoBack();
                        var currentPage = ViewerFrame.Content as Page;
                        var np = new NavigationParameters();
                        np.SetNavigationMode(NavigationMode.Back);
                        var ct = RotationNextCancellationTokenSource(viewerPageType);
                        await HandleViewModelNavigation(prevPage?.DataContext as INavigationAware, currentPage?.DataContext as INavigationAware, np, ct);
                    }
                    catch
                    {
                        isRequestReset = true;
                    }
                }
                else if (ContentFrame.CanGoBack)
                {
                    if (_isForgetNavigationRequested)
                    {
                        _isForgetNavigationRequested = false;
                    }
                    var lastNavigationParameters = _backParametersStack.LastOrDefault();

                    if (lastNavigationParameters != null)
                    {
                        var lastNavigationParametersSet = GetNavigationParametersSet();
                        var parameters = GetCurrentNavigationParameter();    // GoBackAsyncを呼ぶとCurrentNavigationParametersが入れ替わる。呼び出し順に注意。

                        _currentNavigationParameters = lastNavigationParameters;
                        _prevNavigationParameters = _backParametersStack.Count >= 2 ? _backParametersStack.TakeLast(2).FirstOrDefault() : null;

                        _backParametersStack.Remove(lastNavigationParameters);
                        _forwardParametersStack.Add(parameters);
                        var prevPage = ContentFrame.Content as Page;
                        try
                        {
                            ContentFrame.GoBack();
                            lastNavigationParameters.SetNavigationMode(NavigationMode.Back);
                            var currentPage = ContentFrame.Content as Page;
                            var ct = RotationNextCancellationTokenSource(null);
                            await HandleViewModelNavigation(prevPage?.DataContext as INavigationAware, currentPage?.DataContext as INavigationAware, lastNavigationParameters, ct);
                        }
                        catch
                        {
                            _currentNavigationParameters = lastNavigationParametersSet.Current;
                            _prevNavigationParameters = lastNavigationParametersSet.Prev;
                            throw;
                        }
                    }
                    else
                    {
                        isRequestReset = true;
                    }
                }
                else
                {
                    isRequestReset = true;
                }
            }
            catch
            {
                isRequestReset = true;
            }
            finally
            {
                lockReleaser.Dispose();
            }
        }
        
        if (isRequestReset)
        {
            await ResetNavigationAsync();
        }
    }

    bool CanHandleForwardRequest()
    {
        if (NowShowingBusyWork)
        {
            CancelBusyWorkCommand.Execute(null);
            return false;
        }

        return ContentFrame.CanGoForward;
    }

    async Task HandleForwardRequest()
    {
        using var lockReleaser = await _navigationLock.LockAsync(CancellationToken.None);

        if (ContentFrame.CanGoForward)
        {
            var forwardNavigationParameters = _forwardParametersStack.Last();
            var lastNavigationParametersSet = GetNavigationParametersSet();
            var parameters = GetCurrentNavigationParameter(); // GoForwardAsyncを呼ぶとCurrentNavigationParametersが入れ替わる。呼び出し順に注意。

            {
                _forwardParametersStack.Remove(forwardNavigationParameters);
                _backParametersStack.Add(parameters);
            }

            _currentNavigationParameters = forwardNavigationParameters;
            _prevNavigationParameters = lastNavigationParametersSet.Current;

            var prevPage = ContentFrame.Content as Page;
            try
            {
                ContentFrame.GoForward();
                forwardNavigationParameters.SetNavigationMode(NavigationMode.Forward);
                var currentPage = ContentFrame.Content as Page;
                var ct = RotationNextCancellationTokenSource(null);
                await HandleViewModelNavigation(prevPage?.DataContext as INavigationAware, currentPage?.DataContext as INavigationAware, forwardNavigationParameters, ct);
            }
            catch
            {
                _currentNavigationParameters = lastNavigationParametersSet.Current;
                _prevNavigationParameters = lastNavigationParametersSet.Prev;
                throw;
            }
        }
    }



    async Task HandleRefreshReqest()
    {
        var parameters = _currentNavigationParameters?.Clone() ?? new NavigationParameters();
        parameters.SetNavigationMode(NavigationMode.Refresh);
        var currentPage = ContentFrame.Content as Page;
        var pageViewModel = currentPage?.DataContext as INavigationAware;
        var ct = RotationNextCancellationTokenSource(null);
        await HandleViewModelNavigation(pageViewModel, pageViewModel, parameters, ct);
    }

    void CoreWindow_PointerPressed(CoreWindow sender, PointerEventArgs args)
    {
        if (args.KeyModifiers == Windows.System.VirtualKeyModifiers.None
            && args.CurrentPoint.Properties.IsXButton1Pressed
            )
        {
            if (CanHandleBackRequest())
            {
                args.Handled = true;
                Debug.WriteLine("back navigated with Pointer Back pressed");

                HandleBackRequestAsync().FireAndForgetSafe();
            }
        }
        else if (args.KeyModifiers == Windows.System.VirtualKeyModifiers.None
            && args.CurrentPoint.Properties.IsXButton2Pressed
            )
        {
            if (CanHandleForwardRequest())
            {
                args.Handled = true;
                Debug.WriteLine("forward navigated with Pointer Forward pressed");

                HandleForwardRequest().FireAndForgetSafe();
            }
        }
    }

    void CoreWindow_KeyDown(CoreWindow sender, KeyEventArgs args)
    {
        if (args.VirtualKey == Windows.System.VirtualKey.GoBack)
        {
            if (CanHandleBackRequest())
            {
                args.Handled = true;
                Debug.WriteLine("back navigated with VirtualKey.Back pressed");

                HandleBackRequestAsync().FireAndForgetSafe();
            }
        }
        else if (args.VirtualKey == Windows.System.VirtualKey.GoForward)
        {
            if (CanHandleForwardRequest())
            {
                args.Handled = true;
                Debug.WriteLine("forward navigated with VirtualKey.Back pressed");

                HandleForwardRequest().FireAndForgetSafe();
            }
        }
    }

    void App_BackRequested(object sender, BackRequestedEventArgs e)
    {
        if (CanHandleBackRequest())
        {
            Debug.WriteLine("back navigated with SystemNavigationManager.BackRequested");
            
            HandleBackRequestAsync().FireAndForgetSafe();
        }

        // Note: 強制的にハンドルしないとXboxOneやタブレットでアプリを閉じる動作に繋がってしまう
        e.Handled = true;
    }





    #endregion

    #region Busy Work

    void InitializeBusyWorkUI()
    {
        var dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _messenger.Register<BusyWallStartRequestMessage>(this, async (r, m) =>
        {
            _animationCancelTimer.Start();
            if (m.Value.IsCanCancel)
            {
                VisualStateManager.GoToState(this, VS_ShowBusyWall.Name, true);
            }
            else
            {
                VisualStateManager.GoToState(this, VS_ShowBusyWall_WithoutCancel.Name, true);
            }
        });

        _messenger.Register<BusyWallExitRequestMessage>(this, (r, m) =>
        {
            VisualStateManager.GoToState(this, VS_HideBusyWall.Name, true);
        });

        // 
        _animationCancelTimer.IsRepeating = false;
        _animationCancelTimer.Interval = _busyWallDisplayDelayTime;
        _animationCancelTimer.Tick += (_, _) =>
        {
            var animation = ConnectedAnimationService.GetForCurrentView().GetAnimation(PageTransitionHelper.ImageJumpConnectedAnimationName);
            if (animation != null)
            {
                animation.Cancel();
            }
        };
    }



    private bool NowShowingBusyWork => BusyWall.IsHitTestVisible;

    private RelayCommand CancelBusyWorkCommand { get; }



    #endregion

    #region Theme

    void InitializeThemeChangeRequest()
    {
        _messenger.Register<ThemeChangeRequestMessage>(this, (r, m) => 
        {
            SetTheme(m.Value);
        });

        SetTheme(_vm.ApplicationSettings.Theme);
    }

    public void SetTheme(ViewModels.ApplicationTheme applicationTheme)
    {
#if WINDOWS_UWP
        if (applicationTheme == ViewModels.ApplicationTheme.Default)
        {
            applicationTheme = SystemThemeHelper.GetSystemTheme();
        }
#endif

        this.RequestedTheme = applicationTheme switch
        {
            ViewModels.ApplicationTheme.Light => ElementTheme.Light,
            ViewModels.ApplicationTheme.Dark => ElementTheme.Dark,
            ViewModels.ApplicationTheme.Default => ElementTheme.Default,
            _ => throw new NotSupportedException(),
        };

        var titleBar = ApplicationView.GetForCurrentView().TitleBar;
        if ((this.RequestedTheme == ElementTheme.Default && GetWindowsTheme() == Windows.UI.Xaml.ApplicationTheme.Light)
            || this.RequestedTheme is ElementTheme.Light
            )
        {
            titleBar.ButtonBackgroundColor = Color.FromArgb(0x00, 0xF6, 0xF8, 0xFB);
            titleBar.ButtonForegroundColor = Color.FromArgb(0xFF, 0x00, 0x00, 0x00);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0xFF, 0xF6, 0xF8, 0xFB);
            titleBar.ButtonHoverForegroundColor = Color.FromArgb(0xFF, 0x00, 0x00, 0x00);
            titleBar.ButtonInactiveBackgroundColor = Color.FromArgb(0x33, 0xF6, 0xF8, 0xFB);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0xFF, 0x79, 0x79, 0x79);
        }
        else
        {
            titleBar.ButtonBackgroundColor = Color.FromArgb(0x00, 0x1F, 0x1F, 0x1F);
            titleBar.ButtonForegroundColor = Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0xFF, 0x2D, 0x2D, 0x2D);
            titleBar.ButtonHoverForegroundColor = Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonInactiveBackgroundColor = Color.FromArgb(0xFF, 0x20, 0x20, 0x20);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0xFF, 0x79, 0x79, 0x79);
        }
    }

    public static Windows.UI.Xaml.ApplicationTheme GetWindowsTheme()
    {
        var DefaultTheme = new Windows.UI.ViewManagement.UISettings();
        var uiTheme = DefaultTheme.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background).ToString();
        if (uiTheme == "#FF000000")
        {
            return Windows.UI.Xaml.ApplicationTheme.Dark;
        }
        else if (uiTheme == "#FFFFFFFF")
        {
            return Windows.UI.Xaml.ApplicationTheme.Light;
        }
        else
        {
            return Windows.UI.Xaml.ApplicationTheme.Light;
        }
    }

    #endregion


    #region Drop Action

    void Grid_DragEnter(object sender, DragEventArgs e)
    {
        var deferral = Disposable.Create(e.GetDeferral(), deferral => deferral.Complete());
        AsyncTaskErrorHandler.Handle((this, e, deferral), static async (s) =>
        {
            var (_this, e, deferral) = s;
            using (deferral)
            {
                if (e.DataView.Contains(StandardDataFormats.StorageItems))
                {
                    var items = await e.DataView.GetStorageItemsAsync();
                    var imageFileCount = items.OfType<StorageFile>()
                        .Count(file => SupportedFileTypesHelper.IsSupportedImageFileExtension(file.FileType));
                    if (imageFileCount > 1)
                    {
                        e.AcceptedOperation = DataPackageOperation.None;
                        return;
                    }

                    var isAllAcceptableItem = items.All(item => item is StorageFolder
                        || (item is StorageFile file && string.IsNullOrEmpty(file.Path) is false && SupportedFileTypesHelper.IsSupportedFileExtension(file.FileType))
                        );
                    if (isAllAcceptableItem)
                    {
                        e.AcceptedOperation = DataPackageOperation.Link;
                    }
                }
            }
        });
    }

    void Grid_Drop(object sender, DragEventArgs e)
    {
        var deferral = Disposable.Create(e.GetDeferral(), deferral => deferral.Complete());
        AsyncTaskErrorHandler.Handle((this, e, deferral), static async (s) =>
        {
            var (_this, e, deferral) = s;
            var _messenger = _this._messenger;
            using (deferral)
            {
                string? token = null;
                IStorageItem? openStorageItem = null;
                if (!e.DataView.Contains(StandardDataFormats.StorageItems)) { return; }

                var dropItems = await e.DataView.GetStorageItemsAsync();
                var isAllAcceptableItem = dropItems.Count > 0 && dropItems.All(item => item is StorageFolder
                    || (item is StorageFile file && string.IsNullOrEmpty(file.Path) is false && SupportedFileTypesHelper.IsSupportedFileExtension(file.FileType))
                    );
                if (isAllAcceptableItem)
                {
                    await ApplicationViewSwitcher.TryShowAsStandaloneAsync(ApplicationView.GetForCurrentView().Id);
                }

                var folders = dropItems.OfType<StorageFolder>().ToList();
                var foldersRequiringConfirmation = new List<StorageFolder>();
                foreach (var folder in folders)
                {
                    if (!await _this.IsWithinRegisteredFolderAsync(folder))
                    {
                        foldersRequiringConfirmation.Add(folder);
                    }
                }

                var shouldRegisterFolders = false;
                if (folders.Count > 1)
                {
                    var dialogContent = new StackPanel();
                    dialogContent.Children.Add(new ScrollViewer
                    {
                        MaxHeight = 200,
                        Content = new TextBlock
                        {
                            Text = string.Join(Environment.NewLine, folders.Select(folder => folder.Path)),
                            TextWrapping = TextWrapping.Wrap,
                        },
                    });

                    var dialog = new ContentDialog
                    {
                        Title = "DropFoldersRegisterTitle".Translate(),
                        Content = dialogContent,
                        PrimaryButtonText = "DropFoldersRegisterToAppMenu".Translate(),
                        CloseButtonText = "Cancel".Translate(),
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    shouldRegisterFolders = await dialog.ShowAsync() == ContentDialogResult.Primary;
                }
                else if (foldersRequiringConfirmation.Count > 0)
                {
                    var registerFoldersCheckBox = new CheckBox
                    {
                        Content = "DropFoldersRegisterToAppMenu".Translate(),
                        IsChecked = true,
                        Margin = new Thickness(0, 12, 0, 0),
                    };
                    var dialogContent = new StackPanel();
                    dialogContent.Children.Add(new ScrollViewer
                    {
                        MaxHeight = 200,
                        Content = new TextBlock
                        {
                            Text = string.Join(Environment.NewLine, foldersRequiringConfirmation.Select(folder => folder.Path)),
                            TextWrapping = TextWrapping.Wrap,
                        },
                    });
                    dialogContent.Children.Add(registerFoldersCheckBox);

                    var dialog = new ContentDialog
                    {
                        Title = "DropFoldersOpenTitle".Translate(),
                        Content = dialogContent,
                        PrimaryButtonText = "Open".Translate(),
                        CloseButtonText = "Cancel".Translate(),
                        DefaultButton = ContentDialogButton.Primary,
                    };
                    if (await dialog.ShowAsync() != ContentDialogResult.Primary) { return; }

                    shouldRegisterFolders = registerFoldersCheckBox.IsChecked is true;
                }

                if (shouldRegisterFolders)
                {
                    foreach (var folder in foldersRequiringConfirmation)
                    {
                        if (!_this._vm.SourceStorageItemsRepository.GetParsistantItemsFromCache()
                            .Any(entry => entry.Path == folder.Path))
                        {
                            await _this._vm.SourceStorageItemsRepository.AddItemPersistantAsync(folder, SourceOriginConstants.DragAndDrop);
                        }
                    }
                }

                if (folders.Count > 1) { return; }

                foreach (var storageItem in dropItems)
                {
                    token = await _this._vm.SourceStorageItemsRepository.AddFileTemporaryAsync(storageItem, SourceOriginConstants.DragAndDrop);

                    openStorageItem = storageItem;
                }

                if (folders.Count == 0
                    && dropItems.Count > 1
                    && dropItems.All(item => item is StorageFile file
                        && (SupportedFileTypesHelper.IsSupportedImageFileExtension(file.FileType)
                            || SupportedFileTypesHelper.IsSupportedArchiveFileExtension(file.FileType))))
                {
                    await _this.ResetNavigationAsync(new NavigationParameters(
                        (SourceStorageItemsPage.ShowAccessHistoryParameterKey, true)));
                    return;
                }

                if (folders.Count > 0)
                {
                    openStorageItem = folders[0];
                }

                if (dropItems.Count == 1 || folders.Count > 0)
                {
                    string pageName = "";
                    bool isListupPage = false;
                    if (openStorageItem is StorageFolder folder)
                    {
                        FolderContainerTypeManager folderContainerTypeManager = Ioc.Default.GetRequiredService<FolderContainerTypeManager>();
                        var containerType = await _messenger.WorkWithBusyWallAsync(async ct => await folderContainerTypeManager.GetFolderContainerTypeWithCacheAsync(folder, ct), CancellationToken.None);
                        if (containerType == FolderContainerType.Other)
                        {
                            pageName = nameof(FolderListupPage);
                            isListupPage = true;
                        }
                        else
                        {
                            pageName = nameof(ImageListupPage);
                            isListupPage = true;
                        }
                    }
                    else if (openStorageItem is StorageFile fileItem)
                    {
                        if (SupportedFileTypesHelper.IsSupportedArchiveFileExtension(fileItem.FileType)
                            || SupportedFileTypesHelper.IsSupportedImageFileExtension(fileItem.FileType)
                            )
                        {
                            pageName = nameof(ImageViewerPage);
                        }
                        else if (SupportedFileTypesHelper.IsSupportedEBookFileExtension(fileItem.FileType))
                        {
                            pageName = nameof(EBookViewerPage);
                        }
                        else if (SupportedFileTypesHelper.IsSupportedMovieFileExtension(fileItem.FileType))
                        {
                            pageName = nameof(MovieViewerPage);
                        }
                    }
                    if (!string.IsNullOrEmpty(pageName))
                    {
                        var openViewerInSecondaryWindow = !isListupPage
                            && _this._viewerSettings.IsViewerOpenWithSecondaryWindow;
                        await _this.NavigateOpenedStorageItemAsync(openStorageItem, pageName, openViewerInSecondaryWindow);

                    }
                }
            }
        });
    }

    #endregion


    #region Selection

    object? _lastSelectedMenuItem = null;
    void InitializeSelection()
    {
        //_messenger.Register<MenuDisplayMessage>(this, (r, m) => 
        //{
        //    MyNavigationView.IsPaneVisible = m.Value == Visibility.Visible;
        //});

        //_selectionContext.ObservePropertyChanged(x => x.IsSelectionModeEnabled).Where(x => !x)
        //    .SubscribeAwait(async (isEnabled, ct) =>
        //    {
        //        await Task.Delay(150);
        //        MyNavigationView.SelectedItem = _lastSelectedMenuItem;
        //    })
        //    .RegisterTo(this.GetCancellationTokenOnUnloaded());

        MyNavigationView.SelectionChanged += MyNavigationView_SelectionChanged;
    }

    bool IsMultiSelectionMenuItem(object menuItem)
    {
        return _footerItemsForLeft.IndexOf(menuItem) == 0;
    }

    private async void MyNavigationView_SelectionChanged(Microsoft.UI.Xaml.Controls.NavigationView sender, Microsoft.UI.Xaml.Controls.NavigationViewSelectionChangedEventArgs args)
    {
        if (_footerItemsForLeft.Contains(args.SelectedItem) || args.SelectedItem is MenuSubItemViewModel)
        {
            await Task.Delay(50);
            MyNavigationView.SelectedItem = _lastSelectedMenuItem;
        }
        else if (args.SelectedItem is not null)
        {
            _lastSelectedMenuItem = args.SelectedItem;
        }
    }

    private void NavigationViewItem_DragEnter(object sender, DragEventArgs e)
    {
        var hostUI = (FrameworkElement)sender;
        if (e.DataView.Properties.TryGetValue("MyCustomDroppedItems", out object itemsRaw) is false) { return; }
        var items = (itemsRaw as List<object>);
        if (items is null or {Count: 0 }) { return; }
        var deferral = R3.Disposable.Create(e.GetDeferral(), deferral => deferral.Complete());
        AsyncTaskErrorHandler.Handle((this, hostUI, e, deferral, items), static async (s) =>
        {
            var (_this, hostUI, e, deferral, items) = s;
            using (deferral)
            {
                foreach (var item in items)
                {
                    if (item is not IStorageItemViewModel myItem)
                    {
                        System.Diagnostics.Debug.WriteLine($"処理できないドラッグされたアイテム: {item?.GetType().Name}");
                        return;
                    }
                }

                if (hostUI.DataContext is MenuItemViewModel menuItemVM)
                {
                    e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                    e.DragUIOverride.Caption = "MoveToFolder_WithFolderName".Translate(menuItemVM.Title);
                }
            }
        });
    }

    private void NavigationViewItem_Drop(object sender, DragEventArgs e)
    {
        var hostUI = (FrameworkElement)sender;
        if (e.DataView.Properties.TryGetValue("MyCustomDroppedItems", out object itemsRaw) is false) { return; }
        var items = (itemsRaw as List<object>).ToList();
        AsyncTaskErrorHandler.Handle((this, hostUI, e, items), static async (s) =>
        {
            var (_this, hostUI, e, items) = s;
            if (items is null or { Count: 0 }) { return; }

            if (hostUI.DataContext is MenuItemViewModel menuItemVM
                && (menuItemVM.Parameters?.TryGetValue(PageNavigationConstants.GeneralPathKey, out var pathValue) ?? false)
                && pathValue is string escapedPath)                
            {
                var path = Uri.UnescapeDataString(escapedPath);
                // 2. ドラッグ開始時にパッケージされたデータを非同期で取得
                var (token, storageItem) = await _this._vm.SourceStorageItemsRepository.GetSourceStorageItem(path);
                if (storageItem is not StorageFolder hostFolder) { return; }

                var sourceItems = items.Cast<IStorageItemViewModel>().ToList();
                if (!FolderListupPage.CanMoveItemsToFolder(hostFolder, sourceItems)) { return; }

                var messenger = Ioc.Default.GetRequiredService<IMessenger>();
                messenger.SendShowTextNotificationMessage("MoveToFolder_Started_WithFolderName".Translate());
                var storageItems = sourceItems.Select(x => x.Item.StorageItem).ToList();
                foreach (var item in sourceItems)
                {
                    messenger.Send(new StorageItemNotFoundMessage(item.Path));
                }
                await _this.MoveItemsToAsync(hostFolder, storageItems, default);
                messenger.SendShowTextNotificationMessage(items.Count == 1 
                    ? "MoveToFolder_Completed_Single".Translate(((IStorageItemViewModel)items[0]).Name, hostFolder.Name)
                    : "MoveToFolder_Completed_Multi".Translate(items.Count, hostFolder.Name));

                foreach (var item in sourceItems)
                {
                    messenger.Send(new StorageItemNotFoundMessage(item.Path));
                }
            }

        });

        // TODO: インスタントな「元に戻す」UIの表示
    }

    private async Task MoveItemsToAsync(Windows.Storage.StorageFolder targetFolder, IEnumerable<Windows.Storage.IStorageItem> items, CancellationToken ct)
    {
        foreach (var item in items)
        {
            Debug.WriteLine($"Move to {targetFolder.Path}: {item.Name}");
            List<Windows.Storage.IStorageItem> failedItems = [];
            if (item is Windows.Storage.StorageFile file)
            {
                try
                {
                    await file.MoveAsync(targetFolder, file.Name, Windows.Storage.NameCollisionOption.FailIfExists).AsTask(ct);
                }
                catch
                {
                    failedItems.Add(item);
                }
            }
            else if (item is Windows.Storage.StorageFolder folder)
            {
                await MoveFolderToOhterFolderHelper.MoveAsync(folder, targetFolder, Windows.Storage.CreationCollisionOption.OpenIfExists, Windows.Storage.NameCollisionOption.FailIfExists, ct);
            }
        }
    }

    #endregion




    #region Image codec Extension


    readonly IImageCodecService _imageCodecService;


    bool _nowShowingCodecExtentionAnnounce;
    void InitializeImageCodecExtensions()
    {
        _messenger.Register<RequireInstallImageCodecExtensionMessage>(this, async (r, m) =>
        {
            // zip内に対応可能な拡張子のファイルがあった場合に大量にツールチップが表示されないようにする
            if (_nowShowingCodecExtentionAnnounce) { return; }

            _nowShowingCodecExtentionAnnounce = true;

            var codecSupportInfo = await _imageCodecService.GetSupportedCodecsAsync();
            if (!SupportedFileTypesHelper.IsSupportedFileExtension(m.Value) 
                || !codecSupportInfo.Any(x => x.IsContainFileType(m.Value))
            )
            {
                return;
            }

            void TeachTooltip_Closed(Microsoft.UI.Xaml.Controls.TeachingTip sender, Microsoft.UI.Xaml.Controls.TeachingTipClosedEventArgs args)
            {
                sender.Closed -= TeachTooltip_Closed;
                sender.ActionButtonClick -= TeachTooltip_ActionButtonClick;
                RootGrid.Children.Remove(sender);
                _nowShowingCodecExtentionAnnounce = false;
            }

            async void TeachTooltip_ActionButtonClick(Microsoft.UI.Xaml.Controls.TeachingTip sender, object args)
            {
                sender.IsOpen = false;

                if (await _imageCodecService.OpenImageCodecExtensionStorePageAsync(m.Value))
                {
                    _nowShowingCodecExtentionAnnounce = true;
                    var teachTooltip = new Microsoft.UI.Xaml.Controls.TeachingTip()
                    {
                        PreferredPlacement = Microsoft.UI.Xaml.Controls.TeachingTipPlacementMode.Top
                    };
                    teachTooltip.Content = new TextBlock()
                    {
                        Text = "RefreshAfterCodecExtensionInstalled".Translate(m.Value),
                        Margin = new Thickness(16),
                        TextWrapping = TextWrapping.Wrap,
                    };
                    teachTooltip.Closed += (s, e) => RootGrid.Children.Remove(s);
                    teachTooltip.ActionButtonClick += (s, e) => 
                    {
                        s.IsOpen = false;
                        HandleRefreshReqest().FireAndForgetSafe(); 
                    };
                    teachTooltip.ActionButtonContent = "Refresh".Translate();
                    teachTooltip.CloseButtonContent = "Cancel".Translate();
                    RootGrid.Children.Add(teachTooltip);
                    teachTooltip.IsOpen = true;
                }                
            }

            var teachTooltip = new Microsoft.UI.Xaml.Controls.TeachingTip()
            {
                PreferredPlacement = Microsoft.UI.Xaml.Controls.TeachingTipPlacementMode.Top
            };
            teachTooltip.Content = new TextBlock()
            {
                Text = "OpenImageCodecExtensionStorePageWithFileType".Translate(m.Value),
                Margin = new Thickness(16),
                TextWrapping = TextWrapping.Wrap,
            };
            teachTooltip.Closed += TeachTooltip_Closed;
            teachTooltip.ActionButtonClick += TeachTooltip_ActionButtonClick;
            teachTooltip.ActionButtonContent = "Open".Translate();
            teachTooltip.CloseButtonContent = "Cancel".Translate();
            RootGrid.Children.Add(teachTooltip);
            teachTooltip.IsOpen = true;
            
        });
    }

    #endregion

    void NavigationViewItem_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is Microsoft.UI.Xaml.Controls.NavigationViewItemBase menuItem)
        {
            if (menuItem.DataContext is MenuSubItemViewModel)
            {
                return;
            }

            if (menuItem.DataContext is MenuItemViewModel itemVM)
            {
                OpenMenuItemAsync(itemVM).FireAndForgetSafe();
            }
            else if(menuItem.DataContext is MenuItemInvokeActionViewModel invokedItemVM)
            {
                invokedItemVM.Invoked?.Invoke();
            }
        }
    }



    [RelayCommand]
    async Task OpenMenuItemAsync(object item)
    {
        if (item is MenuItemViewModel menuItem)
        {
            // Note: メニューから選択したページはフォルダ管理ページに戻るようにしたい
            // Note: ハック気味で壊れやすそう。
            _isForgetNavigationRequested = true;
            if (await _messenger.NavigateAsync(menuItem.PageType, menuItem.Parameters) is { } result
            && result.IsSuccess)
            {
                
            }
        }
    }

    void RefreshPageKeyboardAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!IsOpenWithViewerPageType(ViewerFrame.Content?.GetType())
            && !IsOpenWithThirdaryPageType(ThirdaryFrame.Content?.GetType()))
        {
            _vm.RefreshNavigationCommand.Execute(null);
        }
    }

    void ToggleFullScreenKeyboardAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        try
        {
            var appView = ApplicationView.GetForCurrentView();
            if (appView.IsFullScreenMode)
            {
                appView.ExitFullScreenMode();
            }
            else
            {
                appView.TryEnterFullScreenMode();
            }
        }
        catch { }
    }

    void ExitViewerKeyboardAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        try
        {
            if (IsOpenWithViewerPageType(ViewerFrame.Content?.GetType())
                || IsOpenWithThirdaryPageType(ThirdaryFrame.Content?.GetType()))
            {
                _messenger.Send<BackNavigationRequestMessage>();
            }
        }
        catch { }
    }

    void MyNavigationView_ItemInvoked(Microsoft.UI.Xaml.Controls.NavigationView sender, Microsoft.UI.Xaml.Controls.NavigationViewItemInvokedEventArgs args)
    {
        if (args.IsSettingsInvoked)
        {
            _vm.OpenPageCommand.Execute(nameof(SettingsPage));
        }
    }


    #region App PackageUpdate

    [ObservableProperty]
    bool _nowAvairableUpdate;


    async Task CheckAppPackageUpdateAsync()
    {
        UpdatedNotify();
        Update = await CheckUpdateAsync();
        NowAvairableUpdate = Update.HasAppUpdate;
    }

    [ObservableProperty]
    CheckUpdateResult? _update;

    public async Task<CheckUpdateResult> CheckUpdateAsync(CancellationToken ct = default)
    {
        var storeContext = StoreContext.GetDefault();
        IReadOnlyList<StorePackageUpdate> updates = await storeContext.GetAppAndOptionalStorePackageUpdatesAsync();
        return new CheckUpdateResult(storeContext, updates);
    }

    void UpdatedNotify()
    {        
        var systemInfo = Microsoft.Toolkit.Uwp.Helpers.SystemInformation.Instance;
        if (systemInfo .IsAppUpdated)
        {
            _messenger.SendShowTextNotificationMessage("ApplicationUpdated".Translate(systemInfo.ApplicationVersion.ToFormattedString(3)));
        }
    }

    [RelayCommand]
    async Task ShowPackageUpdateUI()
    {
        try
        {
            PackageUpdateDialogBGWall.Visibility = Visibility.Visible;
            PackageUpdateProgressRing.IsActive = true;
            var result= await PackageUpdateDialog.ShowAsync(ContentDialogPlacement.InPlace);
            if (result == ContentDialogResult.Primary)
            {
                var context = StoreContext.GetDefault();
                IReadOnlyList<StorePackageUpdate> updates =
                    await context.GetAppAndOptionalStorePackageUpdatesAsync();
                var dlResult = await Update!.DownloadAndInstallAllUpdatesAsync();
            }
        }
        finally
        {
            PackageUpdateDialogBGWall.Visibility = Visibility.Collapsed;
            PackageUpdateProgressRing.IsActive = false;
        }
    }

    void PackageUpdateDialogBGWall_Tapped(object sender, TappedRoutedEventArgs e)
    {
        PackageUpdateDialog.Hide();
    }

    #endregion

    private void ThirdaryFrame_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (e.Handled) { return; }
        if (e.OriginalSource is not FrameworkElement fe) { return; }
        if (fe.BaseUri.OriginalString.EndsWith("AppShell.xaml") is false) { return; }
        _messenger.Send<BackNavigationRequestMessage>();
    }
}



public class CheckUpdateResult
{
    readonly StoreContext _storeContext;
    readonly IReadOnlyList<StorePackageUpdate> _updates;

    public CheckUpdateResult(StoreContext storeContext, IReadOnlyList<StorePackageUpdate> updates)
    {
        _storeContext = storeContext;
        _updates = updates;
    }

    public bool HasAppUpdate
    {
        get
        {
            if (AppUpdate is { } appUpdate)
            {
                var currentAppVersion = Windows.ApplicationModel.AppInfo.Current.Package.Id.Version;
                var updateVer = appUpdate.Package.Id.Version;
                return currentAppVersion.Major < updateVer.Major
                || currentAppVersion.Minor < updateVer.Minor
                || currentAppVersion.Build < updateVer.Build
                || currentAppVersion.Revision < updateVer.Revision
                ;
            }
            else
            {
                return false;
            }
        }
    }

    public bool CanDownloadSilently => _storeContext.CanSilentlyDownloadStorePackageUpdates;

    public StorePackageUpdate? AppUpdate => _updates.FirstOrDefault(x => x.Package.DisplayName == nameof(TsubameViewer));

    public IAsyncOperationWithProgress<StorePackageUpdateResult, StorePackageUpdateStatus> DownloadAndInstallAllUpdatesAsync()
    {
        if (CanDownloadSilently)
        {
            return _storeContext.TrySilentDownloadAndInstallStorePackageUpdatesAsync(_updates);
        }
        else
        {
            return _storeContext.RequestDownloadAndInstallStorePackageUpdatesAsync(_updates);
        }
    }
}

public static class NavigationParametersExtensions
{
    public static NavigationParameters Clone(this INavigationParameters parameters)
    {
        var clone = new NavigationParameters();
        foreach (var pair in parameters)
        {
            clone.Add(pair.Key, pair.Value);
        }

        return clone;
    }
}

public sealed class MenuItemDateTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Item { get; set; }
    public DataTemplate? ItemInvoke { get; set; }
    public DataTemplate? SubItem { get; set; }
    public DataTemplate? Separator { get; set; }

    protected override DataTemplate SelectTemplateCore(object item)
    {
        return this.SelectTemplateCore(item, null!);
    }
    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container)
    {
        if (item is MenuSubItemViewModel)
        {
            return SubItem ?? base.SelectTemplateCore(item, container);
        }        
        else if (item is MenuItemViewModel)
        {
            return Item ?? base.SelectTemplateCore(item, container);
        }
        else if (item is MenuItemInvokeActionViewModel)
        {
            return ItemInvoke ?? base.SelectTemplateCore(item, container);
        }
        else if (item is MenuSeparatorViewModel)
        {
            return Separator ?? base.SelectTemplateCore(item, container);
        }
        else
        {
            return base.SelectTemplateCore(item, container);
        }
    }
}

public sealed class MenuItemTemplateSelector : DataTemplateSelector
{
    public DataTemplate? MenuSeparator { get; set; }
    public DataTemplate? MenuItem { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item)
    {
        return SelectTemplateCore(item, null!);
    }
    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container)
    {
        return item switch
        {
            MenuItemViewModel _ => MenuItem,
            MenuSeparatorViewModel _ => MenuSeparator,
            _ => throw new NotSupportedException(),
        };
    }
}

public sealed class InPageSearchRequestMessage : ValueChangedMessage<string>
{
    public InPageSearchRequestMessage(string value) : base(value)
    {

    }
}

public sealed class SearchQuerySubmitedRequestMessage : ValueChangedMessage<string>
{
    public SearchQuerySubmitedRequestMessage(string value) : base(value)
    {

    }
}

public sealed class CurrentInPageSearchTextRequestMessage : RequestMessage<string>
{

}