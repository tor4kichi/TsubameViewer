using CommunityToolkit.Diagnostics;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using DryIoc;
using I18NPortable;
using LiteDB;
using Microsoft.Toolkit.Uwp.Helpers;
using R3.UWP;
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TsubameViewer.Contracts.Navigation;
using TsubameViewer.Contracts.Notification;
using TsubameViewer.Contracts.Services;
using TsubameViewer.Core.Contracts.Maintenance;
using TsubameViewer.Core.Contracts.Models;
using TsubameViewer.Core.Contracts.Services;
using TsubameViewer.Core.Maintenance;
using TsubameViewer.Core.Models;
using TsubameViewer.Core.Models.FolderItemListing;
using TsubameViewer.Core.Models.ImageViewer;
using TsubameViewer.Core.Models.Maintenance;
using TsubameViewer.Core.Models.Migrate;
using TsubameViewer.Core.Models.Navigation;
using TsubameViewer.Core.Models.SourceFolders;
using TsubameViewer.Services;
using TsubameViewer.Services.Navigation;
using TsubameViewer.ViewModels;
using TsubameViewer.ViewModels.PageNavigation;
using TsubameViewer.Views;
using TsubameViewer.Views.Dialogs;
using TsubameViewer.Views.Helpers;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using Windows.Storage;
using Microsoft.UI.Windowing;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Windows.AppLifecycle;
#nullable enable
namespace TsubameViewer;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Application
{
    static readonly Dictionary<WindowId, Window> _windowsById = new();
    static Window? _activeWindow;

#if DEBUG
    static readonly Stopwatch _startupStopwatch = Stopwatch.StartNew();
#endif

    [Conditional("DEBUG")]
    internal static void LogStartupStage(string stage)
    {
#if DEBUG
        Debug.WriteLine($"Startup: {stage} at {_startupStopwatch.Elapsed}");
#endif
    }

    [Conditional("DEBUG")]
    internal static void LogStartupDuration(string stage, TimeSpan duration)
    {
#if DEBUG
        Debug.WriteLine($"Startup: {stage} took {duration}");
#endif
    }

    public new static App Current => (App)Application.Current;

    public static Window MainWindow { get; private set; }

    public Container Container { get; }

    readonly Core.AsyncLock _initializeLock = new();


    /// <summary>
    /// Initializes the singleton application object.  This is the first line of authored code
    /// executed, and as such is the logical equivalent of main() or WinMain().
    /// </summary>
    public App()
    {
#if DEBUG
        var startupPhase = Stopwatch.StartNew();
#endif
        this.InitializeComponent();
#if DEBUG
        LogStartupDuration("Application.InitializeComponent", startupPhase.Elapsed);
        startupPhase.Restart();
#endif
        UnhandledException += App_UnhandledException;
        Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().Activated += OnAppInstanceActivated;

        WinRTProviderInitializer.SetDefaultObservableSystem(HandleException);
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

        ConnectedAnimationService.GetForCurrentView().DefaultDuration = TimeSpan.FromMilliseconds(150);

        Container = ConfigureService();
#if DEBUG
        LogStartupDuration("ConfigureService", startupPhase.Elapsed);
        startupPhase.Restart();
#endif

#if DEBUG
        if (System.Diagnostics.Debugger.IsAttached)
        {
            this.DebugSettings.EnableFrameRateCounter = false;
        }
#endif
        // App.xamlで宣言してるコントロール内でローカライズ処理が走るため、それより先に初期化したい
        InitializeLocalization();
#if DEBUG
        LogStartupDuration("InitializeLocalization", startupPhase.Elapsed);
#endif

        EnsureFavoriteAlbam.FavoriteAlbamTitle = "FavoriteAlbam".Translate();
        RecentlyAccessRepository.MaxRecordCount = 100;        
    }

    readonly StringBuilder _errorTextSb = new();

    void App_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        HandleException(e.Exception);
    }

    public SecondaryWindowItem InitializeAppWindow()
    {
        var appShell = Container.Resolve<SecondaryAppShell>();
        var window = new Window
        {
            Content = appShell
        };
        RegisterWindow(window);
        return new SecondaryWindowItem(window.AppWindow, window, appShell);
    }

    static void RegisterWindow(Window window)
    {
        _windowsById[window.AppWindow.Id] = window;
        window.Activated += (sender, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated)
            {
                _activeWindow = window;
            }
        };
        window.Closed += (sender, args) =>
        {
            _windowsById.Remove(window.AppWindow.Id);
            if (ReferenceEquals(_activeWindow, window))
            {
                _activeWindow = null;
            }
        };
    }

    public static XamlRoot GetActiveXamlRoot()
    {
        var window = _activeWindow ?? MainWindow;
        return window?.Content?.XamlRoot
            ?? throw new InvalidOperationException("The active window is not connected to a XAML root.");
    }

    public static IntPtr GetActiveWindowHandle()
    {
        var window = _activeWindow ?? MainWindow;
        return window is not null
            ? WinRT.Interop.WindowNative.GetWindowHandle(window)
            : throw new InvalidOperationException("There is no active window.");
    }

    public static Window GetWindowForElement(FrameworkElement element)
    {
        var xamlRoot = element.XamlRoot
            ?? throw new InvalidOperationException("The element is not connected to a XAML root.");
        var windowId = xamlRoot.ContentIslandEnvironment.AppWindowId;
        return _windowsById.TryGetValue(windowId, out var window)
            ? window
            : throw new InvalidOperationException("The element's WinUI window is not registered.");
    }

    public void HandleException(Exception exception)
    {
        if (exception == null) { return; }
        if (exception is OperationCanceledException) { return; }

        Debug.WriteLine(exception);
        _errorTextSb.Clear();
        _errorTextSb.AppendLine(exception.ToString());
#if DEBUG
        Container.Resolve<IMessenger>().SendShowTextNotificationMessage(_errorTextSb.ToString());
#endif
    }

    public string GetLastErrorText() => _errorTextSb.ToString();

    Container ConfigureService()
    {
        var rules = Rules.Default
            .WithAutoConcreteTypeResolution()
            .With(Made.Of(FactoryMethod.ConstructorWithResolvableArguments))
            .WithoutThrowOnRegisteringDisposableTransient()
            .WithFuncAndLazyWithoutRegistration()
            .WithDefaultIfAlreadyRegistered(IfAlreadyRegistered.Replace);

        var container = new Container(rules);

        RegisterRequiredTypes(container);
        RegisterTypes(container);

        Ioc.Default.ConfigureServices(container);
        return container;
    }

    void RegisterRequiredTypes(Container container)
    {
        container.RegisterInstance<ILiteDatabase>(new LiteDatabase($"Filename={Path.Combine(ApplicationData.Current.LocalFolder.Path, "tsubame.db")}; Async=false;") { Timeout = TimeSpan.FromSeconds(10) });
        container.RegisterInstance<Func<LiteDatabase>>(() => new LiteDatabase($"Filename={Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "tsubame_temp.db")}; Async=false;") { Timeout = TimeSpan.FromSeconds(10) }, serviceKey: "TemporaryDb");

        container.RegisterInstance<IStorageHelper>(new BytesApplicationDataStorageHelper(ApplicationData.Current, new BinaryJsonObjectSerializer()));
        container.Register<IViewLocator, ViewLocator>();
        container.Register<IImageCodecService, ImageCodecService>(made: Parameters.Of.Name("assetUrl", x => new Uri("ms-appx:///Assets/ImageCodecExtensions.json")));
        container.Register<LocalBookmarkRepository>(reuse: Reuse.Singleton);
        container.Register<NavigationStackRepository>(reuse: Reuse.Singleton);
        container.Register<LastIntractItemRepository>(reuse: Reuse.Singleton);
        container.Register<RecentlyAccessRepository>(reuse: Reuse.Singleton);
        container.Register<SearchResultsRepository>(reuse: Reuse.Singleton);
        container.Register<ThumbnailImageManager>(
            reuse: Reuse.Singleton,
            made: Parameters.Of.Type<Func<LiteDatabase>>(serviceKey: "TemporaryDb")
        );
        container.Register<SecondaryWindowService>(reuse: Reuse.Singleton);
        container.RegisterMapping<IThumbnailImageMaintenanceService, ThumbnailImageManager>();
        
        container.Register<AppShell>(reuse: Reuse.Singleton);
        //container.Register<SourceStorageItemsPage>();
        //container.Register<ImageListupPage>();
        //container.Register<FolderListupPage>();
        //container.Register<ImageViewerPage>();
        //container.Register<EBookViewerPage>();
        //container.Register<MovieViewerPage>();
        //container.Register<SettingsPage>();
        //container.Register<SearchResultPage>();
        //container.Register<AlbamListupPage>();
        //container.Register<HistoryPage>();
    }

    void RegisterTypes(Container container)
    {
        container.RegisterInstance<IMessenger>(WeakReferenceMessenger.Default);
        container.Register<Core.Models.ImageViewer.ImageViewerSettings>(reuse: Reuse.Singleton);
        container.Register<ViewerSettings>(reuse: Reuse.Singleton);
        container.Register<Core.Models.FolderItemListing.FolderListingSettings>(reuse: Reuse.Singleton);
        container.Register<ApplicationSettings>(reuse: Reuse.Singleton);
        container.Register<StorageItemSettings>(reuse: Reuse.Singleton);

        container.Register<RemoveSourceStorageItemWhenPathIsEmpty>();
        container.Register<SyncStorageCacheService>(Reuse.Singleton);
        container.Register<EnsureFavoriteAlbam>();
        container.RegisterMapping<ILaunchTimeMaintenanceAsync, RemoveSourceStorageItemWhenPathIsEmpty>(ifAlreadyRegistered: IfAlreadyRegistered.AppendNotKeyed);
        container.RegisterMapping<ILaunchTimeMaintenanceAsync, SyncStorageCacheService>(ifAlreadyRegistered: IfAlreadyRegistered.AppendNotKeyed);
        container.RegisterMapping<ILaunchTimeMaintenance, EnsureFavoriteAlbam>(ifAlreadyRegistered: IfAlreadyRegistered.AppendNotKeyed);
        
        container.Register<IAsyncMigrater, DropSearchIndexDb>(ifAlreadyRegistered: IfAlreadyRegistered.AppendNotKeyed);
        container.Register<IAsyncMigrater, DropPathReferenceCountDb>(ifAlreadyRegistered: IfAlreadyRegistered.AppendNotKeyed);
        container.Register<IAsyncMigrater, DropIgnoreStorageItemDbWhenIdNotString>(ifAlreadyRegistered: IfAlreadyRegistered.AppendNotKeyed);
        container.Register<IAsyncMigrater, MigrateAsyncStorageApplicationPermissionToDb>(ifAlreadyRegistered: IfAlreadyRegistered.AppendNotKeyed);
        container.Register<IAsyncMigrater, MigrateLocalStorageHelperToApplicationDataStorageHelper>(ifAlreadyRegistered: IfAlreadyRegistered.AppendNotKeyed);
        container.Register<IAsyncMigrater, DeleteThumbnailImagesOnTemporaryFolder>(ifAlreadyRegistered: IfAlreadyRegistered.AppendNotKeyed);
        container.Register<IAsyncMigrater, DropFileDisplaySettingsWhenSortTypeAreUpdateTimeDescThenTitleAsc>(ifAlreadyRegistered: IfAlreadyRegistered.AppendNotKeyed);
#if DEBUG
        container.Register<IAsyncMigrater, DummyMigrator>(ifAlreadyRegistered: IfAlreadyRegistered.AppendNotKeyed);
#endif


        container.Register<SourceStorageItemsPageViewModel>(reuse: Reuse.Singleton);
        container.Register<ImageListupPageViewModel>(reuse: Reuse.Singleton);
        container.Register<FolderListupPageViewModel>(reuse: Reuse.Singleton);
        container.Register<ImageViewerPageViewModel>(reuse: Reuse.Singleton);
        container.Register<EBookViewerPageViewModel>(reuse: Reuse.Singleton);
        container.Register<SearchResultPageViewModel>(reuse: Reuse.Singleton);

        // Services
        container.Register<IMessageDialogService, MessageDialogService>();
        container.Register<IFileControlDialogService, FileControlDialogService>();
        container.Register<IAlbamDialogService, AlbamDialogService>();
        container.Register<IStorageItemDeleteConfirmation, StorageItemDeleteConfirmDialog>();
    }
#if DEBUG
    class DummyMigrator : IAsyncMigrater
    {
        Version IAsyncMigrater.TargetVersion { get; } = new Version(1, 8, 6);

        ValueTask IAsyncMigrater.MigrateAsync()
        {
            return new ValueTask();
        }
    }
#endif

    void OnAppInstanceActivated(object sender, AppActivationArguments args)
    {
        if (args.Data is not IActivatedEventArgs activatedEventArgs)
        {
            return;
        }

        AsyncTaskErrorHandler.Handle(this, async (s) => 
        {
            await s.InitializeAsync();
            await s.OnActivationAsync(activatedEventArgs);
        });
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        LogStartupStage("OnLaunched");

        AsyncTaskErrorHandler.Handle(this, async (s) =>
        {
            await s.InitializeAsync();
            if (Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs().Data is IActivatedEventArgs activatedEventArgs)
            {
                await s.OnActivationAsync(activatedEventArgs);
            }
            else
            {
                ((AppShell)MainWindow.Content).RestoreNavigationStack().FireAndForgetSafe();
            }
        });
    }

    void InitializeLocalization()
    {
        // ローカリゼーション用のライブラリを初期化
        try
        {
            I18NPortable.I18N.Current
#if DEBUG
                //.SetLogger(text => System.Diagnostics.Debug.WriteLine(text))
                .SetNotFoundSymbol("🍣")
#endif
                .SetFallbackLocale("en")
                .Init(GetType().Assembly);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex.ToString());
        }

        try
        {
            I18NPortable.I18N.Current.Locale = ApplicationSettings.GetDefaultLocale() ?? I18NPortable.I18N.Current.Languages.FirstOrDefault(x => x.Locale.StartsWith(CultureInfo.CurrentCulture.Name))?.Locale;
        }
        catch
        {
            I18NPortable.I18N.Current.Locale = "en-US";
        }
    }        

    bool _isRestored = false;
    public async Task OnActivationAsync(IActivatedEventArgs args)
    {
        using var releaser = await _initializeLock.LockAsync(default);

        if (args is IActivatedEventArgs activated)
        {
            SystemInformation.Instance.TrackAppUse(activated);
        }

        if (args is FileActivatedEventArgs fileActivatedEventArgs)
        {
            try
            {
                if (await FileActivatedNavigationAsync(fileActivatedEventArgs) is not null and var result && result.IsSuccess)
                {
                    _isRestored = true;
                }
            }
            catch 
            {
                return;
            }
        }       

        if (_isRestored is false)
        {
            ((AppShell)MainWindow.Content).RestoreNavigationStack().FireAndForgetSafe();
        }
    }


    async ValueTask UpdateMigrationAsync()
    {
        if (SystemInformation.Instance.IsAppUpdated)
        {
            // Note: IsFirstRunを条件とした場合、設定をクリアされた結果として次回起動時が必ずIsFirstRunに引っかかってしまうことに注意
            // Note: Task.Runで処理囲むと初期化シーケンス中に固まることがあった
            List<Exception> exceptions = new List<Exception>();
            Version prevVersion = new Version(SystemInformation.Instance.PreviousVersionInstalled.ToFormattedString(3));
            foreach (var migrater in Container.ResolveMany<IAsyncMigrater>())
            {
                try
                {
                    var migratorType = migrater.GetType();
                    if (migrater.TargetVersion == null || migrater.TargetVersion >= prevVersion)
                    {
                        Debug.WriteLine($"Start migrate: {migratorType.Name}");

                        await migrater.MigrateAsync();

                        Debug.WriteLine($"Done migrate: {migratorType.Name}");
                    }
                    else
                    {
                        Debug.WriteLine($"Skip migrate: {migratorType.Name}");
                    }
                }
                catch (Exception ex)
                {
                    exceptions.Add(ex);
                }
            }

            if (exceptions.Any())
            {
                throw new AggregateException(exceptions);
            }
        }
    }

    public async Task MaintenanceAsync()
    {
        foreach (var maintenanceInst in Container.ResolveMany<ILaunchTimeMaintenance>())
        {
#if DEBUG
            long time = TimeProvider.System.GetTimestamp();
#endif
            var maintenanceType = maintenanceInst.GetType();
            Debug.WriteLine($"Start maintenance: {maintenanceType.Name}");

            try
            {
                maintenanceInst.Maintenance();
#if DEBUG
                Debug.WriteLine($"Done maintenance: {maintenanceType.Name} ({TimeProvider.System.GetElapsedTime(time)})");
#endif
            }
            catch
            {
                Debug.WriteLine($"Failed maintenance: {maintenanceType.Name}");
            }
        }

        // Note: Task.Runで囲むと初回インストール時にハングアップしていた
        foreach (var maintenanceInst in Container.ResolveMany<ILaunchTimeMaintenanceAsync>())
        {
#if DEBUG
            long time = TimeProvider.System.GetTimestamp();
#endif
            var maintenanceType = maintenanceInst.GetType();
            Debug.WriteLine($"Start maintenance: {maintenanceType.Name}");

            try
            {
                await maintenanceInst.MaintenanceAsync();
#if DEBUG
                Debug.WriteLine($"Done maintenance: {maintenanceType.Name} ({TimeProvider.System.GetElapsedTime(time)})");
#endif
            }
            catch
            {
                Debug.WriteLine($"Failed maintenance: {maintenanceType.Name}");
            }
        }
    }

    bool _isInitialized = false;

    async Task InitializeAsync()
    {
        using var releaser = await _initializeLock.LockAsync(default);

        if (_isInitialized) { return; }

        _isInitialized = true;

        MainWindow = new Window();
        RegisterWindow(MainWindow);

#if DEBUG
        Resources["DebugTVMode"] = Ioc.Default.GetRequiredService<ApplicationSettings>().ForceXboxAppearanceModeEnabled;
#else
        Resources["DebugTVMode"] = false;
#endif

#if DEBUG
        foreach (var collectionName in Ioc.Default.GetRequiredService<ILiteDatabase>().GetCollectionNames())
        {
            Debug.WriteLine(collectionName);
        }
#endif
        if (SystemInformation.Instance.IsFirstRun)
        {
            // 初回だけサムネイル画像ローカルDBのwrite lockが閉じられない問題があるため再オープン
            Container.Resolve<ThumbnailImageManager>().ReOpenInsideDb();
            try
            {
                using var db = new LiteDatabase(new ConnectionString() { Filename = Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "folder_structure.litedb")}) { Timeout = TimeSpan.FromSeconds(1) };
                var collection = db.GetCollection<FolderStructureFileEntry>();
                collection.EnsureIndex(x => x.DateCreated);
                var dummy = new FolderStructureFileEntry()
                {
                    Path = "0"
                };
                collection.Insert(dummy);
                db.Checkpoint();
                collection.Delete(dummy.Path);
                db.Checkpoint();
            }
            catch { }
        }

#if DEBUG
        var startupPhase = Stopwatch.StartNew();
#endif
        await UpdateMigrationAsync();
#if DEBUG
        LogStartupDuration("UpdateMigrationAsync", startupPhase.Elapsed);
        startupPhase.Restart();
#endif

        Resources["Strings"] = I18NPortable.I18N.Current;

        Resources["SmallImageWidth"] = ListingImageConstants.SmallFileThumbnailImageWidth;
        Resources["SmallImageHeight"] = ListingImageConstants.SmallFileThumbnailImageHeight;
        Resources["SmallImageRect"] = new Rect(new Point(), new Point(ListingImageConstants.SmallFileThumbnailImageWidth, ListingImageConstants.SmallFileThumbnailImageHeight));
        Resources["MidiumImageWidth"] = ListingImageConstants.MidiumFileThumbnailImageWidth;
        Resources["MidiumImageHeight"] = ListingImageConstants.MidiumFileThumbnailImageHeight;
        Resources["MidiumImageRect"] = new Rect(new Point(), new Point(ListingImageConstants.MidiumFileThumbnailImageWidth, ListingImageConstants.MidiumFileThumbnailImageHeight));
        Resources["LargeImageWidth"] = ListingImageConstants.LargeFileThumbnailImageWidth;
        Resources["LargeImageHeight"] = ListingImageConstants.LargeFileThumbnailImageHeight;
        Resources["LargeImageRect"] = new Rect(new Point(), new Point(ListingImageConstants.LargeFileThumbnailImageWidth, ListingImageConstants.LargeFileThumbnailImageHeight));

        UpdateFolderItemSizingResourceValues();

        MainWindow.Content = Ioc.Default.GetService<AppShell>();
#if DEBUG
        LogStartupDuration("AppShell construction", startupPhase.Elapsed);
#endif
        MainWindow.Activate();
        LogStartupStage("Window.Activated");
    }

    public void UpdateFolderItemSizingResourceValues()
    {
        var folderListingSettings = Ioc.Default.GetRequiredService<Core.Models.FolderItemListing.FolderListingSettings>();
        Resources["FolderItemTitleHeight"] = folderListingSettings.FolderItemTitleHeight;
        Resources["FolderGridViewItemWidth"] = folderListingSettings.FolderItemThumbnailImageSize.Width;
        Resources["FolderGridViewItemHeight"] = folderListingSettings.FolderItemThumbnailImageSize.Height;
    }



    /// <summary>
    /// Invoked when application execution is being suspended.  Application state is saved
    /// without knowing whether the application will be terminated or resumed with the contents
    /// of memory still intact.
    /// </summary>
    /// <param name="sender">The source of the suspend request.</param>
    /// <param name="e">Details about the suspend request.</param>
    void OnSuspending(object sender, SuspendingEventArgs e)
    {
        var deferral = e.SuspendingOperation.GetDeferral();
        deferral.Complete();
    }


    static async Task<INavigationResult> NavigateAsync(string path, string pageName, IMessenger? messenger = null)
    {
        Guard.IsNotNullOrEmpty(path, nameof(path));

        messenger ??= Ioc.Default.GetRequiredService<IMessenger>();
        var sourceFolderRepository = Ioc.Default.GetRequiredService<SourceStorageItemsRepository>();

        NavigationParameters parameters = new NavigationParameters();
        
        if (!string.IsNullOrEmpty(pageName))
        {
            parameters.Add(PageNavigationConstants.GeneralPathKey, Uri.EscapeDataString(PageNavigationConstants.MakeStorageItemIdWithPage(path, pageName)));
        }
        else
        {
            parameters.Add(PageNavigationConstants.GeneralPathKey, Uri.EscapeDataString(path));
        }

        var item = await sourceFolderRepository.TryGetStorageItemFromPath(path);
        if (item is StorageFolder itemFolder)
        {
            var containerTypeManager = Ioc.Default.GetRequiredService<FolderContainerTypeManager>();
            if (await containerTypeManager.GetFolderContainerTypeWithCacheAsync(itemFolder, CancellationToken.None) == FolderContainerType.OnlyImages)
            {
                return await messenger.NavigateAsync(nameof(Views.ImageViewerPage), parameters, isForgetNavigation: true);
            }
            else
            {
                return await messenger.NavigateAsync(nameof(Views.FolderListupPage), parameters, isForgetNavigation: true);
            }
        }
        else if  (item is StorageFile file)
        {
            // ファイル
            if (SupportedFileTypesHelper.IsSupportedImageFileExtension(file.FileType)
                || SupportedFileTypesHelper.IsSupportedArchiveFileExtension(file.FileType)
                )
            {
                return await messenger.NavigateAsync(nameof(Views.ImageViewerPage), parameters, isForgetNavigation: true);
            }
            else if (SupportedFileTypesHelper.IsSupportedEBookFileExtension(file.FileType))
            {
                return await messenger.NavigateAsync(nameof(Views.EBookViewerPage), parameters, isForgetNavigation: true);
            }
            else if (SupportedFileTypesHelper.IsSupportedMovieFileExtension(file.FileType))
            {
                return await messenger.NavigateAsync(nameof(Views.MovieViewerPage), parameters, isForgetNavigation: true);
            }
        }

        return NavigationResult.Failed();
    }

    static async Task<INavigationResult> NavigateAsync(IStorageItem storageItem)
    {
        string? pageName = null;
        if (storageItem is StorageFolder folder)
        {
            var containerTypeManager = Ioc.Default.GetRequiredService<FolderContainerTypeManager>();
            pageName = await containerTypeManager.GetFolderContainerTypeWithCacheAsync(folder, CancellationToken.None) == FolderContainerType.OnlyImages
                ? nameof(Views.ImageViewerPage)
                : nameof(Views.FolderListupPage);
        }
        else if (storageItem is StorageFile file)
        {
            if (SupportedFileTypesHelper.IsSupportedArchiveFileExtension(file.FileType)
                || SupportedFileTypesHelper.IsSupportedImageFileExtension(file.FileType))
            {
                pageName = nameof(Views.ImageViewerPage);
            }
            else if (SupportedFileTypesHelper.IsSupportedEBookFileExtension(file.FileType))
            {
                pageName = nameof(Views.EBookViewerPage);
            }
            else if (SupportedFileTypesHelper.IsSupportedMovieFileExtension(file.FileType))
            {
                pageName = nameof(Views.MovieViewerPage);
            }
        }

        if (pageName is null)
        {
            return NavigationResult.Failed();
        }

        if (MainWindow.Content is not AppShell appShell)
        {
            throw new InvalidOperationException("The primary application shell is not initialized.");
        }

        return await appShell.NavigateOpenedStorageItemAsync(storageItem, pageName);
    }

    static async Task<INavigationResult> FileActivatedNavigationAsync(FileActivatedEventArgs args)
    {
        var imageFileCount = 0;
        foreach (var item in args.Files)
        {
            if (item is StorageFile file
                && SupportedFileTypesHelper.IsSupportedImageFileExtension(file.FileType)
                && ++imageFileCount > 1)
            {
                return NavigationResult.Failed();
            }
        }

        // 渡されたストレージアイテムをアプリ内部の管理ファイル・フォルダとして登録する
        var sourceStroageItemsRepo = Ioc.Default.GetRequiredService<SourceStorageItemsRepository>();
        IStorageItem? firstItem = null;
        foreach (var item in args.Files)
        {
            if (item is StorageFile file)
            {
                if (string.IsNullOrEmpty(file.Path)
                    || !SupportedFileTypesHelper.IsSupportedFileExtension(file.FileType))
                {
                    continue;
                }

                await sourceStroageItemsRepo.AddFileTemporaryAsync(file, SourceOriginConstants.FileActivation);
                firstItem ??= file;
                break;
            }           
        }

        // 渡された先頭のストレージアイテムのみを画像ビューワーページで開く
        if (firstItem != null)
        {
            return await NavigateAsync(firstItem);
        }
        else
        {
            return NavigationResult.Failed();
        }
    }
}
