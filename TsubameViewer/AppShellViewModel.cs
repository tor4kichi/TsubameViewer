using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using I18NPortable;
using Microsoft.Toolkit.Uwp.Helpers;
using R3;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TsubameViewer.Core.Models;
using TsubameViewer.Core.Models.FolderItemListing;
using TsubameViewer.Core.Models.Navigation;
using TsubameViewer.Core.Models.SourceFolders;
using TsubameViewer.Services;
using TsubameViewer.Services.Navigation;
using TsubameViewer.ViewModels.PageNavigation;
using TsubameViewer.ViewModels.PageNavigation.Commands;
using TsubameViewer.ViewModels.SourceFolders.Commands;
using TsubameViewer.Views;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using Microsoft.UI.Xaml.Media;
using ZLinq;
using static TsubameViewer.Core.Models.SourceFolders.SourceStorageItemsRepository;
#nullable enable

namespace TsubameViewer.ViewModels;

public sealed partial class AppShellViewModel 
    : ObservableRecipient    
    , IRecipient<SourceStorageItemAddedMessage>
    , IRecipient<SourceStorageItemRemovedMessage>
    , IRecipient<SourceStorageItemMovedOrRenameMessage>
    , IRecipient<SourceStorageItemIgnoringRequestMessage>
    , IRecipient<SourceStorageItemReorderedMessage>
    , IRecipient<SearchPinsChangedMessage>
{
    readonly IMessenger _messenger;
    readonly FolderContainerTypeManager _folderContainerTypeManager;
    readonly DispatcherQueue _dispatcherQueue;
    readonly SearchResultsRepository _searchResultsRepository;
    readonly ApplicationSettings _applicationSettings;
    int _folderSubItemsRefreshPending;

    public List<object> HeaderMenuItems { get; }
    public ObservableCollection<object> MenuItems { get;  }

    R3.CompositeDisposable _disposables = new R3.CompositeDisposable();

    public AppShellViewModel(
        IMessenger messenger,
        ApplicationSettings applicationSettings,
        NavigationStackRepository restoreNavigationManager,
        SourceStorageItemsRepository sourceStorageItemsRepository,
        SearchResultsRepository searchResultsRepository,
        FolderContainerTypeManager folderContainerTypeManager,
        SourceChoiceCommand sourceChoiceCommand,
        RefreshNavigationCommand refreshNavigationCommand,
        OpenPageCommand openPageCommand,
        StartSelectionCommand startSelectionCommand,
        BackNavigationCommand backNavigationCommand
        )
    {                        
        _messenger = messenger;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        ApplicationSettings = applicationSettings;
        _applicationSettings = applicationSettings;
        RestoreNavigationManager = restoreNavigationManager;
        SourceStorageItemsRepository = sourceStorageItemsRepository;
        _searchResultsRepository = searchResultsRepository;
        _folderContainerTypeManager = folderContainerTypeManager;
        SourceChoiceCommand = sourceChoiceCommand;
        SourceChoiceCommand.OpenAfterChoice = true;
        RefreshNavigationCommand = refreshNavigationCommand;
        OpenPageCommand = openPageCommand;
        StartSelectionCommand = startSelectionCommand;
        BackNavigationCommand = backNavigationCommand;

        HeaderMenuItems = [
            new MenuItemViewModel() { PageType = nameof(Views.SourceStorageItemsPage), Title = "Folders".Translate(), AccessKey = "1", KeyboardAceseralator = VirtualKey.Number1 },
            new MenuItemViewModel() { PageType = nameof(Views.FolderListupPage), Parameters = new NavigationParameters() { { PageNavigationConstants.AlbamPathKey, Uri.EscapeDataString(FavoriteAlbam.FavoriteAlbamId.ToString()) }}, Title = "FavoriteAlbam".Translate(), AccessKey = "2", KeyboardAceseralator = VirtualKey.Number2 },
            new MenuItemViewModel() { PageType = nameof(Views.HistoryPage), Title = "HistoryPage_Title".Translate(), AccessKey = "3", KeyboardAceseralator = VirtualKey.Number3 },
        ];
        MenuItems = [];
        RefreshFolderSubItemsCore();
        IsActive= true;
    }



    void IRecipient<SourceStorageItemRemovedMessage>.Receive(SourceStorageItemRemovedMessage message)
    {
        RefreshFolderSubItems();
    }

    void IRecipient<SourceStorageItemAddedMessage>.Receive(SourceStorageItemAddedMessage message)
    {
        RefreshFolderSubItems();
    }

    void IRecipient<SourceStorageItemMovedOrRenameMessage>.Receive(SourceStorageItemMovedOrRenameMessage message)
    {
        RefreshFolderSubItems();
    }

    void IRecipient<SourceStorageItemIgnoringRequestMessage>.Receive(SourceStorageItemIgnoringRequestMessage message)
    {
        RefreshFolderSubItems();
    }

    void IRecipient<SourceStorageItemReorderedMessage>.Receive(SourceStorageItemReorderedMessage message)
    {
        RefreshFolderSubItems();
    }

    void IRecipient<SearchPinsChangedMessage>.Receive(SearchPinsChangedMessage message)
    {
        RefreshFolderSubItems();
    }

    public void RefreshFolderSubItems()
    {
        if (Interlocked.Exchange(ref _folderSubItemsRefreshPending, 1) != 0)
        {
            return;
        }

        if (!_dispatcherQueue.TryEnqueue(() => CompositionTarget.Rendering += AppShellViewModel_CompositionTargetRendering))
        {
            Interlocked.Exchange(ref _folderSubItemsRefreshPending, 0);
            throw new InvalidOperationException("Could not schedule app menu refresh.");
        }
    }

    void AppShellViewModel_CompositionTargetRendering(object sender, object e)
    {
        CompositionTarget.Rendering -= AppShellViewModel_CompositionTargetRendering;
        Interlocked.Exchange(ref _folderSubItemsRefreshPending, 0);
        RefreshFolderSubItemsCore();
    }


    void RefreshFolderSubItemsCore()
    {
        var menuItems = new List<object>();
        foreach (var headerItem in HeaderMenuItems)
        {
            menuItems.Add(headerItem);
        }

        var pinnedSearches = _searchResultsRepository.GetPinned();
        if (pinnedSearches.Count > 0)
        {
            var pinnedSearchesMenu = new MenuSubItemViewModel(_applicationSettings)
            {
                Title = "Search_Pinned".Translate(),
            };
            foreach (var search in pinnedSearches)
            {
                pinnedSearchesMenu.Items.Add(new MenuItemViewModel
                {
                    PageType = nameof(Views.SearchResultPage),
                    Parameters = new NavigationParameters(("searchId", search.Id)),
                    Title = $"\"{search.Query}\"",
                });
            }
            menuItems.Add(pinnedSearchesMenu);
        }

        foreach (var entry in SourceStorageItemsRepository.GetParsistantItemsFromCache().AsValueEnumerable().OrderBy(x => x.Order))
        {
            menuItems.Add(new MenuItemViewModel()
            {
                PageType = nameof(Views.FolderListupPage),
                Parameters = new NavigationParameters((PageNavigationConstants.GeneralPathKey, Uri.EscapeDataString(entry.Path))),
                Title = Path.GetFileName(entry.Path),
            }); ;
        }

        while (MenuItems.Count > 0)
        {
            MenuItems.RemoveAt(MenuItems.Count - 1);
        }
        foreach (var menuItem in menuItems)
        {
            MenuItems.Add(menuItem);
        }
    }

    [ObservableProperty]
    bool _isDisplayMenu = true;

    public ApplicationSettings ApplicationSettings { get; }
    public NavigationStackRepository RestoreNavigationManager { get; }
    public SourceStorageItemsRepository SourceStorageItemsRepository { get; }
    public SourceChoiceCommand SourceChoiceCommand { get; }
    public RefreshNavigationCommand RefreshNavigationCommand { get; }
    public BackNavigationCommand BackNavigationCommand { get; }
    public OpenPageCommand OpenPageCommand { get; }
    public StartSelectionCommand StartSelectionCommand { get; }


    public RelayCommand SendFeedbackWithMashmallowCommand { get; } = 
        new RelayCommand(async () => 
        {
            var assem = App.Current.GetType().Assembly;
            StringBuilder sb = new StringBuilder();
            sb.Append(SystemInformation.Instance.ApplicationName)
                .Append(" v").Append(SystemInformation.Instance.ApplicationVersion.ToFormattedString())
                .AppendLine();
            sb.Append(SystemInformation.Instance.OperatingSystem).Append(" ").Append(SystemInformation.Instance.OperatingSystemArchitecture)
                .Append("(").Append(SystemInformation.Instance.OperatingSystemVersion).Append(")")
                .Append(" ").Append(SystemInformation.Instance.DeviceFamily);
            var data = new DataPackage();
            data.SetText(sb.ToString());
            Clipboard.SetContent(data);
            await Windows.System.Launcher.LaunchUriAsync(new Uri("https://marshmallow-qa.com/tor4kichi"));
        });


    public RelayCommand SendFeedbackWithStoreReviewCommand { get; } =
        new RelayCommand(async () =>
        {
            await Microsoft.Toolkit.Uwp.Helpers.SystemInformation.LaunchStoreForReviewAsync();
        });



}

public sealed partial class InPageSearchContext : IDisposable
{
    public InPageSearchContext(
        IMessenger messenger,
        SourceStorageItemsRepository sourceStorageItemsRepository,
        FolderContainerTypeManager folderContainerTypeManager,
        SecondaryWindowService secondaryWindowService,
        ViewerSettings viewerSettings)
    {
        _messenger = messenger;
        SourceStorageItemsRepository = sourceStorageItemsRepository;
        _folderContainerTypeManager = folderContainerTypeManager;
        _secondaryWindowService = secondaryWindowService;
        _viewerSettings = viewerSettings;
        DisposableBuilder db = new();
        UpdateAutoSuggestCommand = new R3.ReactiveCommand<string>()
            .AddTo(ref db);

        UpdateAutoSuggestCommand
            .AsObservable()
            .Debounce(TimeSpan.FromSeconds(0.250))
            .Where(_ => _onceSkipSuggestUpdate is false)
            .SubscribeAwait(async (x, ct) => await UpdateAutoSuggestAsync(x, ct))
            .AddTo(ref db);

        _disposable = db.Build();

        AutoSuggestBoxItems = new[]
        {
            _autoSuggestItemsGroup,
        };
    }


    public void Dispose()
    {
        _disposable.Dispose();
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    #region Search

    IDisposable _disposable;
    AutoSuggestBoxGroupBase _autoSuggestItemsGroup = new AutoSuggestBoxGroupBase();
    public object[] AutoSuggestBoxItems { get; }
    public R3.ReactiveCommand<string> UpdateAutoSuggestCommand { get; }
    public SourceStorageItemsRepository SourceStorageItemsRepository { get; }
    bool _onceSkipSuggestUpdate = false;
    readonly Core.AsyncLock _suggestUpdateLock = new();
    readonly IMessenger _messenger;
    readonly FolderContainerTypeManager _folderContainerTypeManager;
    private readonly SecondaryWindowService _secondaryWindowService;
    private readonly ViewerSettings _viewerSettings;
    CancellationTokenSource? _cts;

    async Task UpdateAutoSuggestAsync(string parameter, CancellationToken ct)
    {
        CancellationTokenSource cts;
        CancellationToken updateCt;
        using (await _suggestUpdateLock.LockAsync(default))
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;

            _autoSuggestItemsGroup.Items.Clear();

            if (_onceSkipSuggestUpdate)
            {
                _onceSkipSuggestUpdate = false;
                return;
            }
            if (string.IsNullOrWhiteSpace(parameter)) { return; }

            _cts = cts = new CancellationTokenSource();
            updateCt = cts.Token;
        }

        object recipentObject = new object();

        try
        {
            List<IStorageItem> result = await Task.Run(async () => await SourceStorageItemsRepository.SearchAsync(parameter.Trim(), updateCt).Take(3).ToListAsync(updateCt), updateCt);

            ct.ThrowIfCancellationRequested();
            updateCt.ThrowIfCancellationRequested();

            using (await _suggestUpdateLock.LockAsync(default))
            {
                foreach (var item in result)
                {
                    _autoSuggestItemsGroup.Items.Add(item);
                }
                _cts = null;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            cts.Dispose();
        }
    }

    [RelayCommand]
    async Task SuggestChosenAsync(IStorageItem entry)
    {
        using (await _suggestUpdateLock.LockAsync(default))
        {
            _onceSkipSuggestUpdate = true;
            _cts?.Cancel();
            _cts = null;
        }

        var path = entry.Path;
        var storageItem = await SourceStorageItemsRepository.TryGetStorageItemFromPath(entry.Path);
        string pageName = "";
        bool isListupPage = false;
        if (storageItem is StorageFolder itemFolder)
        {
            var containerType = await _messenger.WorkWithBusyWallAsync(async ct => await _folderContainerTypeManager.GetFolderContainerTypeWithCacheAsync(itemFolder, ct), CancellationToken.None);
            if (containerType == FolderContainerType.OnlyImages)
            {
                pageName = nameof(ImageViewerPage);
            }
            else
            {
                pageName = nameof(FolderListupPage);
                isListupPage = true;
            }
        }
        else if (storageItem is StorageFile file)
        {
            // ファイル
            if (SupportedFileTypesHelper.IsSupportedImageFileExtension(file.FileType)
                || SupportedFileTypesHelper.IsSupportedArchiveFileExtension(file.FileType)
                )
            {
                pageName = nameof(ImageViewerPage);
            }
            else if (SupportedFileTypesHelper.IsSupportedEBookFileExtension(file.FileType))
            {
                pageName = nameof(EBookViewerPage);
            }
            else if (SupportedFileTypesHelper.IsSupportedMovieFileExtension(file.FileType))
            {
                pageName = nameof(MovieViewerPage);
            }


            if (!string.IsNullOrEmpty(pageName))
            {
                if (isListupPage || !_viewerSettings.IsViewerOpenWithSecondaryWindow)
                {
                    var parameters = new NavigationParameters();
                    parameters.Add(PageNavigationConstants.GeneralPathKey, entry.Path);
                    await _messenger.NavigateAsync(pageName, parameters);
                }
                else
                {
                    await _secondaryWindowService.OpenViewerAsync(
                        new Core.Models.ImageViewer.ImageSource.StorageItemImageSource(storageItem),
                        false);
                }
                return;
            }
        }


        using (await _suggestUpdateLock.LockAsync(default))
        {
            _onceSkipSuggestUpdate = false;
        }
    }


    [RelayCommand]
    async Task SearchQuerySubmitAsync(object parameter)
    {
        if (parameter is string q)
        {
            if (string.IsNullOrWhiteSpace(q)) { return; }

            using (await _suggestUpdateLock.LockAsync(default))
            {
                _onceSkipSuggestUpdate = true;
                _cts?.Cancel();
                _cts = null;
            }

            // 検索ページを開く
            await _messenger.NavigateAsync(nameof(Views.SearchResultPage), isForgetNavigation: true, ("q", q));
            using (await _suggestUpdateLock.LockAsync(default))
            {
                _onceSkipSuggestUpdate = false;
            }
        }
        else if (parameter is IStorageItem entry)
        {
            await SuggestChosenAsync(entry);
        }
    }

    #endregion
}


public class AutoSuggestBoxGroupBase : ObservableObject
{
    public string? Label { get; set; }
    public ObservableCollection<IStorageItem> Items { get; } = new ObservableCollection<IStorageItem>();        
}


public class MenuSeparatorViewModel
{

}

public class MenuItemViewModel
{
    public string? Title { get; set; }
    public string? PageType { get; set; }
    public INavigationParameters? Parameters { get; set; }
    public string? AccessKey { get; set; }
    public VirtualKey KeyboardAceseralator { get; set; }
}

public class MenuItemInvokeActionViewModel
{
    public string? Title { get; set; }
    public string? Tooltip { get; set; }
    public Action? Invoked { get; set; }
    public object? Icon { get; set; }
    public string? AccessKey { get; set; }
    public VirtualKey KeyboardAceseralator { get; set; }
}

public class MenuSubItemViewModel : MenuItemViewModel
{
    private readonly ApplicationSettings _applicationSettings;
    private bool _isExpanded;

    public MenuSubItemViewModel(ApplicationSettings applicationSettings)
    {
        _applicationSettings = applicationSettings;
        _isExpanded = applicationSettings.IsPinnedSearchesExpanded;
    }

    public ObservableCollection<object> Items { get; } = new();
    public object? Icon { get; set; }
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) { return; }
            _isExpanded = value;
            _applicationSettings.IsPinnedSearchesExpanded = value;
        }
    }
}
