using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.WinUI.Helpers;
using DryIoc;
using R3;
using R3.Extensions;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Security.AccessControl;
using System.Text;
using System.Threading.Tasks;
using TsubameViewer.Core.Models;
using TsubameViewer.Core.Models.ImageViewer;
using TsubameViewer.Core.Models.ImageViewer.ImageSource;
using TsubameViewer.Core.Models.Navigation;
using TsubameViewer.Services.Navigation;
using TsubameViewer.ViewModels;
using TsubameViewer.ViewModels.PageNavigation;
using TsubameViewer.Views;
using TsubameViewer.Views.Helpers;
using Windows.ApplicationModel.Activation;
using Windows.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using ApplicationTheme = TsubameViewer.ViewModels.ApplicationTheme;
#nullable enable
namespace TsubameViewer.Services;

public sealed class SecondaryWindowService
{
    public SecondaryWindowService(
        NavigationStackRepository navigationStackRepository,
        ApplicationSettings applicationSettings)
    {
        _navigationStackRepository = navigationStackRepository;
        _applicationSettings = applicationSettings;
        
        _dispoable = _applicationSettings.ObservePropertyChanged(x => x.Theme)
            .Subscribe(this, (x, s) => 
            {
                var _this = s;
                var elementTheme = x switch
                {
                    ApplicationTheme.Light => ElementTheme.Light,
                    ApplicationTheme.Dark => ElementTheme.Dark,
                    ApplicationTheme.Default => ElementTheme.Default,
                    _ => throw new InvalidOperationException()
                };
                
                foreach (var context in _this._appWindows)
                {
                    RefreshTitleBarButtonColors(context.AppWindow, x);
                    context.AppShell.RequestedTheme = elementTheme;
                }
            });
            
    }


    PrimaryWindowFacade? __primaryWindow;
    PrimaryWindowFacade _primaryWindow => __primaryWindow ??= new PrimaryWindowFacade(App.MainWindow, App.MainWindow.AppWindow);
    readonly NavigationStackRepository _navigationStackRepository;
    private readonly ApplicationSettings _applicationSettings;
    private readonly IDisposable _dispoable;
    SecondaryWindowItem? _defaultWindowItem;
    public IWindowManagementAware GetCurentFocusWindow()
    {
        if (_nowCreatingAppWindow != null) { return _nowCreatingAppWindow; }
        else if (_appWindows.FirstOrDefault(x => x.IsFocused) is { } focusdWindow) { return focusdWindow; }
        else { return _primaryWindow; }
    }

    private List<SecondaryWindowItem> _appWindows = new();

    SecondaryWindowItem? _nowCreatingAppWindow;
    
    void RefreshTitleBarButtonColors(AppWindow appWindow, ApplicationTheme theme)
    {
        var actualTheme = theme switch
        {
            ApplicationTheme.Default => SystemThemeHelper.GetSystemTheme(),
            _ => theme,
        };

        var titleBar = appWindow.TitleBar;
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }
        if (actualTheme == ApplicationTheme.Light)
        {
            titleBar.ButtonBackgroundColor = Color.FromArgb(0x55, 0xF6, 0xF8, 0xFB);
            titleBar.ButtonForegroundColor = Color.FromArgb(0xFF, 0x00, 0x00, 0x00);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0xFF, 0xF6, 0xF8, 0xFB);
            titleBar.ButtonHoverForegroundColor = Color.FromArgb(0xFF, 0x00, 0x00, 0x00);
            titleBar.ButtonInactiveBackgroundColor = Color.FromArgb(0x33, 0xF6, 0xF8, 0xFB);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0xFF, 0x79, 0x79, 0x79);
        }
        else
        {
            titleBar.ButtonBackgroundColor = Color.FromArgb(0x55, 0x1F, 0x1F, 0x1F);
            titleBar.ButtonForegroundColor = Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(0xFF, 0x2D, 0x2D, 0x2D);
            titleBar.ButtonHoverForegroundColor = Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
            titleBar.ButtonInactiveBackgroundColor = Color.FromArgb(0x33, 0x20, 0x20, 0x20);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(0xFF, 0x79, 0x79, 0x79);
        }
    }

    async Task<SecondaryWindowItem> CreateNewWindowAsync(string pageName, INavigationParameters navigationParameters)
    {
        SecondaryWindowItem context = App.Current.InitializeAppWindow();
        var appWindow = context.AppWindow;

        const int defaultWidth = 1280;
        const int defaultHeight = 720;
        appWindow.Resize(new Windows.Graphics.SizeInt32(defaultWidth, defaultHeight));
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            appWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        }
        RefreshTitleBarButtonColors(appWindow, _applicationSettings.Theme);        
        context.AppShell._secondaryWindowService = this;
        context.AppShell._windowContext = context;
        context.AppShell.RequestedTheme = _applicationSettings.Theme switch
        {
            ApplicationTheme.Light => ElementTheme.Light,
            ApplicationTheme.Dark => ElementTheme.Dark,
            ApplicationTheme.Default => ElementTheme.Default,
            _ => throw new InvalidOperationException()
        }; ;
        _nowCreatingAppWindow = context;
        try
        {
            if (_applicationSettings.IsFullScreenOnAppLaunch)
            {
                context.TryEnterFullScreenMode();
            }
            navigationParameters.SetNavigationMode(Microsoft.UI.Xaml.Navigation.NavigationMode.New);
            context.IsDisplay = true;
            context.Window.Closed += (s, e) =>
            {                
                _ = context.ClearNavigationAsync();
                context.IsDisplay = false;
                _appWindows.Remove(context);
                if (_appWindows.Count == 0
                    && _defaultWindowItem != null
                    && !context.IsCloseRequestedByService)
                {
                    _defaultWindowItem = null;
                    _navigationStackRepository.ClearViewerNavigationEntry();
                    Debug.WriteLine("_navigationStackRepository.ClearViewerNavigationEntry");
                    _ = _primaryWindow.ShowAsync();
                }
            };

            _appWindows.Add(context);

            await context.ShowAsync();
            await Observable.NextFrame().WaitAsync(); // ウィンドウのレイアウト完了まで待機したい
            await context.NavigateAsync(pageName, navigationParameters);

            return context;
        }
        finally
        {
            _nowCreatingAppWindow = null;
        }
    }

    async Task<bool> TryNavigatingToWithExistWindowAsync(string pageName, INavigationParameters parameters)
    {
        if (_appWindows.FirstOrDefault() is not { } context) { return false; }
        await context.ClearNavigationAsync();
        parameters.SetNavigationMode(Microsoft.UI.Xaml.Navigation.NavigationMode.New);
        _nowCreatingAppWindow = context;
        try
        {
            await context.NavigateAsync(pageName, parameters);
        }
        finally
        {
            _nowCreatingAppWindow = null;
        }
        return true;
    }
    
    public async Task OpenViewerAsync(string pageName, INavigationParameters parameters, bool alwaysOpenNewWindow = true)
    {
        if (string.IsNullOrEmpty(pageName)) { throw new InvalidOperationException(); }
        if (!alwaysOpenNewWindow)
        {
            _navigationStackRepository.SetViewerNavigationEntry(new PageEntry(pageName, parameters));
            if (await TryNavigatingToWithExistWindowAsync(pageName, parameters))
            {
                _defaultWindowItem = _appWindows.First();
                await _defaultWindowItem.ShowAsync();
                return;
            }
        }

        var context = await CreateNewWindowAsync(pageName, parameters);
        if (!alwaysOpenNewWindow)
        {
            _defaultWindowItem = context;
        }
    }

    public async Task OpenViewerAsync(IImageSource imageSource, bool alwaysOpenNewWindow = true)
    {
        var itemType = imageSource is ArchiveDirectoryImageSource
            ? StorageItemTypes.ArchiveFolder
            : SupportedFileTypesHelper.FileExtensionToStorageItemType(imageSource.Path);
        string pageName = "";
        if ((itemType is StorageItemTypes.Image
            or StorageItemTypes.Archive
            or StorageItemTypes.ArchiveFolder
            or StorageItemTypes.Folder)
            || imageSource.StorageItem is Windows.Storage.StorageFolder)
        {
            pageName = nameof(ImageViewerPage);
        }
        else if (itemType is StorageItemTypes.EBook)
        {
            pageName = nameof(EBookViewerPage);
        }
        else if (itemType is StorageItemTypes.Movie)
        {
            pageName = nameof(MovieViewerPage);
        }

        var parameters = PageTransitionHelper.CreatePageParameter(imageSource);
        await OpenViewerAsync(pageName, parameters, alwaysOpenNewWindow);
    }

    public async Task CloseAsync(IWindowManagementAware context)
    {
        if (context is SecondaryWindowItem secondaryWindow)
        {
            secondaryWindow.Close();
            await _primaryWindow.ShowAsync();
        }
    }
}

public interface IWindowManagementAware : INotifyPropertyChanged
{
    Window Window { get; }
    AppWindow AppWindow { get; }
    bool IsPrimary { get; }
    bool IsSecondary { get; }
    bool IsActive { get; }
    bool TryEnterFullScreenMode();
    void ExitFullScreenMode();
    bool IsFullScreenMode { get; }
    bool NowDisplayTitleBar { get; }

    Task ShowAsync();

    Observable<bool> CreateVisibilityObserver();
}


public sealed partial class PrimaryWindowFacade : ObservableObject, IWindowManagementAware
{
    readonly Window _window;
    readonly AppWindow _appWindow;

    public Window Window => _window;
    public AppWindow AppWindow => _appWindow;

    public PrimaryWindowFacade(Window window, AppWindow appWindow)
    {
        _window = window;
        _appWindow = appWindow;
        _appWindow.Changed += AppWindow_Changed;
        _window.SizeChanged += Current_SizeChanged;
        _window.Activated += Current_Activated;
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        OnPropertyChanged(nameof(IsFullScreenMode));
        OnPropertyChanged(nameof(NowDisplayTitleBar));
    }

    private void Current_SizeChanged(object sender, Microsoft.UI.Xaml.WindowSizeChangedEventArgs e)
    {
        OnPropertyChanged(nameof(IsFullScreenMode));
    }

    private void Current_Activated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs e)
    {
        IsActive = e.WindowActivationState != WindowActivationState.Deactivated;
    }

    [ObservableProperty]
    bool _isActive = true;

    public bool NowDisplayTitleBar => _appWindow.IsVisible && !IsFullScreenMode;

    public bool IsPrimary => true;
    public bool IsSecondary => false;

    public bool IsFullScreenMode => _appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
    
    public bool TryEnterFullScreenMode()
    {
        _appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        var result = IsFullScreenMode;
        OnPropertyChanged(nameof(IsFullScreenMode));
        return result;
    }

    public void ExitFullScreenMode()
    {
        _appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
        OnPropertyChanged(nameof(IsFullScreenMode));
    }

    public async Task ShowAsync()
    {
        _window.Activate();
        await Task.CompletedTask;
    }

    public Observable<bool> CreateVisibilityObserver()
    {
        return _appWindow.ObserveChanged()
            .Where(x => x.EventArgs.DidVisibilityChange)
            .Select(x => x.Sender.IsVisible);
    }
}

public sealed partial class SecondaryWindowItem : ObservableObject, IWindowManagementAware
{
    #region Impl IWindowManagementAware

    public bool IsPrimary => false;
    public bool IsSecondary => true;
    public bool IsActive => true;

    [ObservableProperty]
    bool _isFullScreenMode = false;

    public bool TryEnterFullScreenMode()
    {
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        IsFullScreenMode = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        return IsFullScreenMode;
    }

    public void ExitFullScreenMode()
    {
        AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
        IsFullScreenMode = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
    }

    #endregion
    private bool _isFocused;
    public bool IsFocused => _isFocused && IsDisplay;

    public SecondaryWindowItem(AppWindow appWindow, Window window, SecondaryAppShell appShell)
    {
        AppWindow = appWindow;
        Window = window;
        AppShell = appShell;
        AppWindow.Changed += AppWindow_Changed;
        _isFullScreenMode = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        NowDisplayTitleBar = AppWindow.IsVisible && !_isFullScreenMode;
        if (appShell != null)
        {
            appShell.GotFocus += (s, e) =>
            {
                _isFocused = true;                
            };

            appShell.LostFocus += (s, e) =>
            {
                _isFocused = false;
            };
        }
    }

    public bool NowDisplayTitleBar { get; private set; }
    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        NowDisplayTitleBar = sender.IsVisible && sender.Presenter.Kind != AppWindowPresenterKind.FullScreen;
        OnPropertyChanged(nameof(NowDisplayTitleBar));
        IsFullScreenMode = sender.Presenter.Kind == AppWindowPresenterKind.FullScreen;
    }

    public void ForceUpdateDisplayStatus()
    {
        NowDisplayTitleBar = AppWindow.IsVisible && AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen;
        OnPropertyChanged(nameof(NowDisplayTitleBar));
        IsFullScreenMode = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
    }

    public bool IsDisplay { get; set; }
    public AppWindow AppWindow { get; }
    public Window Window { get; }
    public SecondaryAppShell AppShell { get; }
    public bool IsCloseRequestedByService { get; private set; }

    public void Close()
    {
        IsCloseRequestedByService = true;
        Window.Close();
    }

    [ObservableProperty]
    string _title = "";

    partial void OnTitleChanged(string value)
    {
        AppWindow.Title = value;
    }

    internal async Task NavigateAsync(string pageName, INavigationParameters navigationParameters)
    {
        await AppShell.NavigateAsync(pageName, navigationParameters);
    }

    internal async Task ClearNavigationAsync()
    {
        await AppShell.ClearNavigationAsync();
    }

    public async Task ShowAsync()
    {
        Window.Activate();
        await Task.CompletedTask;
    }

    public Observable<bool> CreateVisibilityObserver()
    {
        return AppWindow.ObserveChanged()
            .Where(x => x.EventArgs.DidVisibilityChange)
            .Select(x => x.Sender.IsVisible);
    }
}