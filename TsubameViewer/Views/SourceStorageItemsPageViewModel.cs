using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using CommunityToolkit.WinUI;
using I18NPortable;
using R3;
using Reactive.Bindings.R3;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using TsubameViewer.Core.Contracts.Services;
using TsubameViewer.Core.Models;
using TsubameViewer.Core.Models.Albam;
using TsubameViewer.Core.Models.FolderItemListing;
using TsubameViewer.Core.Models.ImageViewer;
using TsubameViewer.Core.Models.ImageViewer.ImageSource;
using TsubameViewer.Core.Models.Maintenance;
using TsubameViewer.Core.Models.Navigation;
using TsubameViewer.Core.Models.SourceFolders;
using TsubameViewer.Services.Navigation;
using TsubameViewer.ViewModels.Albam.Commands;
using TsubameViewer.ViewModels.PageNavigation;
using TsubameViewer.ViewModels.PageNavigation.Commands;
using TsubameViewer.ViewModels.SourceFolders.Commands;
using TsubameViewer.Views;
using Windows.Storage;
using Windows.System;
using Windows.UI.ViewManagement;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using static TsubameViewer.Core.Models.SourceFolders.SourceStorageItemsRepository;


#nullable enable
namespace TsubameViewer.ViewModels;

public static class ObservableCollectionExtensions
{
    public static void InsertSorted<T>(this IList<T> collection, T item, Comparison<T> comparison)
    {
        int index = 0;
        while (index < collection.Count && comparison(collection[index], item) is int c && c < 0)
        {
            if (c == 0) { return; }
            index++;
        }
        collection.Insert(index, item);
    }

    public static void InsertSortedDescending<T>(this IList<T> collection, T item, Comparison<T> comparison)
    {
        int index = 0;
        while (index < collection.Count && comparison(collection[index], item) is int c && c > 0)
        {
            if (c == 0) { return; }
            index++;
        }
        collection.Insert(index, item);
    }
}


public class GroupedStorageItemViewModel
{
    public GroupedStorageItemViewModel(string name, ObservableCollection<StorageItemViewModel> items)
    {
        Name = name;
        Items = items;
    }

    public string Name { get; }
    public ObservableCollection<StorageItemViewModel> Items { get; }
}

public sealed partial class SourceStorageItemsPageViewModel 
    : NavigationAwareViewModelBase
    , IRecipient<RemoveSourceStorageItemFromAppMessage>
    , IRecipient<ThumbnailImageUpdateRequestMessage>
{
    public void Receive(RemoveSourceStorageItemFromAppMessage message)
    {
        var itemVM = message.Value;
        var folder = Folders.Skip(1).FirstOrDefault(x => string.Equals(x.Path, itemVM.Path, StringComparison.Ordinal));
        if (folder is not null)
        {
            Folders.Remove(folder);
        }

        if (itemVM is StorageItemViewModel storageItemViewModel)
        {
            _tempItemsVersion++;
            TempItems.Remove(storageItemViewModel);
        }
    }

    public void Receive(ThumbnailImageUpdateRequestMessage message)
    {
        foreach (var item in Folders)
        {
            if (item.Path?.Equals(message.Value, StringComparison.Ordinal) ?? false)
            {
                item.ThumbnailChanged();
                break;
            }
        }
    }

    public ObservableCollection<IStorageItemViewModel> Folders { get; }
    public ObservableCollection<StorageItemViewModel> TempItems { get; }


    readonly LocalBookmarkRepository _bookmarkManager;
    readonly AlbamRepository _albamRepository;
    readonly ThumbnailImageManager _thumbnailManager;
    readonly IMessenger _messenger;
    readonly SourceStorageItemsRepository _sourceStorageItemsRepository;
    readonly DispatcherQueue _dispatcherQueue;
    readonly LastIntractItemRepository _folderLastIntractItemManager;
    private readonly SourceChoiceCommand _sourceChoiceCommand;
    private readonly AlbamCreateCommand _albamCreateCommand;
    private readonly FolderContainerTypeManager _folderContainerTypeManager;
    private readonly DisplaySettingsByPathRepository _displaySettingsByPathRepository;
    private readonly OpenFolderItemCommand _openFolderItemCommand;
    private readonly Core.AsyncLock _tempItemsLock = new();
    private int _tempItemsVersion;
    public ApplicationSettings ApplicationSettings { get; }
    [ObservableProperty]
    bool _foldersInitialized = false;

    public SourceStorageItemsPageViewModel(
        IMessenger messenger,
        FolderListingSettings folderListingSettings,
        LocalBookmarkRepository bookmarkManager,
        AlbamRepository albamRepository,
        ThumbnailImageManager thumbnailManager,
        SourceStorageItemsRepository sourceStorageItemsRepository,
        LastIntractItemRepository folderLastIntractItemManager,
        SourceChoiceCommand sourceChoiceCommand,
        AlbamCreateCommand albamCreateCommand,
        FolderContainerTypeManager folderContainerTypeManager,
        DisplaySettingsByPathRepository displaySettingsByPathRepository,
        ApplicationSettings applicationSettings,
        OpenFolderItemCommand openFolderItemCommand
        )
    {
        Folders = new ObservableCollection<IStorageItemViewModel>();
        TempItems = [];
        _sourceStorageItemsRepository = sourceStorageItemsRepository;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _folderLastIntractItemManager = folderLastIntractItemManager;        
        _sourceChoiceCommand = sourceChoiceCommand;
        _albamCreateCommand = albamCreateCommand;
        _folderContainerTypeManager = folderContainerTypeManager;
        _displaySettingsByPathRepository = displaySettingsByPathRepository;
        ApplicationSettings = applicationSettings;
        _openFolderItemCommand = openFolderItemCommand;
        _bookmarkManager = bookmarkManager;
        _albamRepository = albamRepository;
        _thumbnailManager = thumbnailManager;
        _messenger = messenger;

        _comparison = (x, y) =>
        {
            return _sourceStorageItemsRepository.GetOrderFromPath(x.Path, TokenListType.FutureAccessList)
                .CompareTo(_sourceStorageItemsRepository.GetOrderFromPath(y.Path, TokenListType.FutureAccessList));
        };

        _messenger.Register<RemoveSourceStorageItemFromAppMessage>(this);
        _messenger.Register<ThumbnailImageUpdateRequestMessage>(this);
        _messenger.Register<SourceStorageItemsRepository.SourceStorageItemAddedMessage>(this, (r, m) =>
        {
            var args = m.Value;
            var storageItemImageSource = new StorageItemImageSource(args.StorageItem);
            if (m.Value.ListType is SourceStorageItemsRepository.TokenListType.FutureAccessList)
            {
                if (!FoldersInitialized) { return; }
                var existing = Folders.Skip(1).FirstOrDefault(x => x.Path.Equals(args.StorageItem.Path, StringComparison.Ordinal));
                if (existing != null) { Folders.Remove(existing); }
                IStorageItemViewModel folderItem;
                if (args.StorageItem is StorageFolder)
                {
                    var entry = new SourceStorageItemsRepository.TokenToPathEntry
                    {
                        Token = args.Token,
                        Path = args.StorageItem.Path,
                        TokenListType = m.Value.ListType,
                        Order = _sourceStorageItemsRepository.GetOrderFromPath(args.StorageItem.Path, TokenListType.FutureAccessList),
                    };
                    folderItem = new RegisteredFolderViewModel(
                        entry,
                        _messenger,
                        _sourceStorageItemsRepository,
                        _thumbnailManager,
                        _albamRepository,
                        args.StorageItem);
                }
                else
                {
                    folderItem = new StorageItemViewModel(storageItemImageSource, _messenger, _sourceStorageItemsRepository, _bookmarkManager, _thumbnailManager, _albamRepository);
                }
                var index = 1;
                while (index < Folders.Count && _comparison(Folders[index], folderItem) < 0)
                {
                    index++;
                }
                Folders.Insert(index, folderItem);
            }
            else
            {
                _tempItemsVersion++;
                var existing = TempItems.FirstOrDefault(x => x.Path.Equals(args.StorageItem.Path, StringComparison.Ordinal));
                if (existing != null) { TempItems.Remove(existing); }
                TempItems.Insert(0, new StorageItemViewModel(storageItemImageSource, _messenger, _sourceStorageItemsRepository, _bookmarkManager, _thumbnailManager, _albamRepository));
            }
        });

        _messenger.Register<StroageItemAccessRemovedMessage>(this, (r, m) =>
        {
            if (!_dispatcherQueue.TryEnqueue(() => RemoveItem(m.Value)))
            {
                throw new InvalidOperationException("Could not update the folder lists after removing access.");
            }
        });

        _messenger.Register<SourceStorageItemsRepository.SourceStorageItemRemovedMessage>(this, (r, m) =>
        {
            if (!_dispatcherQueue.TryEnqueue(() => RemoveItem(m.Value.Path, m.Value.ListType)))
            {
                throw new InvalidOperationException("Could not update the folder lists after removing a folder.");
            }
        });
    }

    void RemoveItem(string path, TokenListType listType)
    {
        if (listType == TokenListType.FutureAccessList)
        {
            var item = Folders.Skip(1).FirstOrDefault(x => x.Path.Equals(path, StringComparison.Ordinal));
            if (item != null) { Folders.Remove(item); }
        }
        else
        {
            _tempItemsVersion++;
            var item = TempItems.FirstOrDefault(x => x.Path.Equals(path, StringComparison.Ordinal));
            if (item != null) { TempItems.Remove(item); }
        }
    }

    Comparison<IStorageItemViewModel> _comparison;
    public override void OnNavigatedFrom(INavigationParameters parameters)
    {
        //_messenger.Unregister<RemoveSourceStorageItemFromAppMessage>(this);
        //_messenger.Unregister<ThumbnailImageUpdateRequestMessage>(this);
        //_messenger.Unregister<SourceStorageItemsRepository.SourceStorageItemAddedMessage>(this);
        //_messenger.Unregister<AccessRemovedValueChangedMessage>(this);
        //_messenger.Unregister<SourceStorageItemIgnoringRequestMessage>(this);
        //_messenger.Unregister<SourceStorageItemsRepository.SourceStorageItemRemovedMessage>(this);
        foreach (var itemVM in Folders)
        {
            itemVM.StopImageLoading();
        }

        if (parameters.TryGetValue(PageNavigationConstants.GeneralPathKey, out string q))
        {
            var (path, pageName) = PageNavigationConstants.ParseStorageItemId(Uri.UnescapeDataString(q));
            _folderLastIntractItemManager.SetLastIntractItemName(nameof(SourceStorageItemsPageViewModel), path);
        }

        base.OnNavigatedFrom(parameters);
    }

    public override async Task OnNavigatedToAsync(INavigationParameters parameters, CancellationToken ct)
    {
        var mode = parameters.GetNavigationMode();
        if (mode == NavigationMode.Refresh)
        {
            return;
        }

        if (!FoldersInitialized)
        {
            _foldersInitialized = true;
            Folders.Add(new StorageItemViewModel("AddNewFolder".Translate(), Core.Models.StorageItemTypes.AddFolder));            
            try
            {
                var items = _sourceStorageItemsRepository.GetParsistantItemsFromCache()
                    .OrderBy(x => x.Order)
                    .Select(entry => new RegisteredFolderViewModel(
                        entry,
                        _messenger,
                        _sourceStorageItemsRepository,
                        _thumbnailManager,
                        _albamRepository))
                    .Where(item => item.Type == Core.Models.StorageItemTypes.Folder)
                    .ToList();
                var existingPaths = new HashSet<string>(Folders.Skip(1).Select(folder => folder.Path), StringComparer.Ordinal);
                foreach (var item in items)
                {
                    if (existingPaths.Add(item.Path))
                    {
                        Folders.Add(item);
                    }
                }
            }
            catch (AggregateException ex)
            {
                Debug.WriteLine(ex.ToString());
            }

            OnPropertyChanged(nameof(FoldersInitialized));
        }
        else
        {
            var lastIntaractItemPath = _folderLastIntractItemManager.GetLastIntractItemName(nameof(SourceStorageItemsPageViewModel));
            foreach (var folderItem in Folders)
            {
                if (folderItem.Path == null) { continue; }

                folderItem.RestoreThumbnailLoadingTask(ct);
                folderItem.UpdateLastReadPosition();
                if (folderItem.Name.Equals(lastIntaractItemPath, StringComparison.Ordinal))
                {
                    folderItem.ThumbnailChanged();
                }
            }

            ct.ThrowIfCancellationRequested();
        }

        // 並べ替えを保存する
        Folders.ToCollectionChanged()
            .Debounce(TimeSpan.FromMilliseconds(50))
            .Subscribe(Folders, (_, s) => 
            {
                _sourceStorageItemsRepository.UpdateOrder(s.Skip(1).Select(x => x.Path), TokenListType.FutureAccessList);
                Debug.WriteLine("Source Folders order saved!");
                _messenger.Send<SourceStorageItemReorderedMessage>();
            })
            .RegisterTo(ct);

        await base.OnNavigatedToAsync(parameters, ct);
    }

    public async void OpenTempItems()
    {
        await LoadingTempItemsAsync(default);
    }

    async Task LoadingTempItemsAsync(CancellationToken ct)
    {
        using var releaser = await _tempItemsLock.LockAsync(ct);
        try
        {
            //if (ApplicationSettings.IsDisplayMostRecentlyUsedList)
            {
                List<StorageItemViewModel> items;
                int version;
                do
                {
                    version = _tempItemsVersion;
                    items = await _sourceStorageItemsRepository.GetTemporaryItems(ct, maxConcurrency: 8)
                        .Select(x => new StorageItemViewModel(new StorageItemImageSource(x.item), _messenger, _sourceStorageItemsRepository, _bookmarkManager, _thumbnailManager, _albamRepository))
                        .ToListAsync(ct);
                }
                while (version != _tempItemsVersion);

                SortByStoredOrder(items);
                items.Reverse();
                TempItems.Clear();
                foreach (var item in items)
                {
                    TempItems.Add(item);
                }
            }
        }
        catch (AggregateException ex)
        {
            Debug.WriteLine(ex.ToString());
        }
    }

    void SortByStoredOrder<T>(List<T> items) where T : IStorageItemViewModel
    {
        var orders = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (!orders.ContainsKey(item.Path))
            {
                orders.Add(item.Path, _sourceStorageItemsRepository.GetOrderFromPath(item.Path, TokenListType.MostRecentlyUsedList));
            }
        }

        items.Sort((x, y) => orders[x.Path].CompareTo(orders[y.Path]));
    }

    void RemoveItem(string path)
    {
        _tempItemsVersion++;
        var existInFolders = Folders.Skip(1).FirstOrDefault(x => x.Path.Equals(path, StringComparison.Ordinal));
        if (existInFolders != null)
        {
            Folders.Remove(existInFolders);
        }

        var existInTempItems = TempItems.FirstOrDefault(x => x.Path.Equals(path, StringComparison.Ordinal));
        if (existInTempItems != null)
        {
            TempItems.Remove(existInTempItems);
        }
    }

    [RelayCommand]
    async Task OpenSourceAsync(object parameter)
    {
        if (parameter is IStorageItemViewModel itemVM)
        {
            if (itemVM.Type == Core.Models.StorageItemTypes.AddFolder)
            {
                ((ICommand)_sourceChoiceCommand).Execute(null);
                return;
            }
            else if (itemVM.Type == Core.Models.StorageItemTypes.AddAlbam)
            {
                ((ICommand)_albamCreateCommand).Execute(null);
                return;
            }

            if (itemVM is IStorageItemResolver itemResolver
                && !await itemResolver.EnsureStorageItemAsync(default))
            {
                return;
            }

            parameter = itemVM.Item;
        }

        if (parameter is IImageSource imageSource)
        {
            var parameters = PageTransitionHelper.CreatePageParameter(imageSource);
            if (imageSource.StorageItemToStorageItemTypesWithFlattenAlbamItem() == Core.Models.StorageItemTypes.Folder)
            {
                var result = await _messenger.NavigateAsync(nameof(FolderListupPage), parameters);
            }
            else if (_openFolderItemCommand.CanExecute(parameter))
            {
                _openFolderItemCommand.Execute(parameter);
            }
        }
    }
}

public sealed record SourceItemsGroup(string GroupId, ObservableCollection<StorageItemViewModel> Items);

public sealed class RemoveSourceStorageItemFromAppMessage : ValueChangedMessage<IStorageItemViewModel>
{
    public RemoveSourceStorageItemFromAppMessage(IStorageItemViewModel value) : base(value)
    {
    }
}

public sealed class SourceStorageItemReorderedMessage : ValueChangedMessage<int>
{
    public SourceStorageItemReorderedMessage() : base(0)
    {
    }
}