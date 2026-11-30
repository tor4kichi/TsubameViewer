using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using I18NPortable;
using R3;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using TsubameViewer.Contracts.Notification;
using TsubameViewer.Core.Contracts.Services;
using TsubameViewer.Core.Models;
using TsubameViewer.Core.Models.Albam;
using TsubameViewer.Core.Models.FolderItemListing;
using TsubameViewer.Core.Models.ImageViewer;
using TsubameViewer.Core.Models.ImageViewer.ImageSource;
using TsubameViewer.Core.Models.SourceFolders;
using TsubameViewer.Services.Navigation;
using TsubameViewer.ViewModels;
using TsubameViewer.ViewModels.PageNavigation;
using TsubameViewer.ViewModels.PageNavigation.Commands;
using TsubameViewer.Views;
using Windows.Storage;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Navigation;
using Windows.UI.Xaml.Media.Imaging;
using StorageItemTypes = TsubameViewer.Core.Models.StorageItemTypes;
#nullable enable
namespace TsubameViewer.ViewModels;

public sealed partial class SearchResultPageViewModel 
    : NavigationAwareViewModelBase
    , IRecipient<SearchQuerySubmitedRequestMessage>
{

    public void Receive(SearchQuerySubmitedRequestMessage message)
    {
        //_filterText = message.Value;
        //OnPropertyChanged(nameof(FilterText));
    }

    public Visibility NotEmptyToVisible(string s)
    {
        return string.IsNullOrWhiteSpace(s) ? Visibility.Collapsed : Visibility.Visible;
    }

    [ObservableProperty]
    string _filterText = "";

    readonly IMessenger _messenger;
    readonly SourceStorageItemsRepository _sourceStorageItemsRepository;
    readonly LocalBookmarkRepository _bookmarkManager;
    readonly AlbamRepository _albamRepository;
    readonly ThumbnailImageManager _thumbnailManager;
    readonly SearchResultsRepository _searchResultsRepository;
    CancellationTokenSource? _searchCts;
    SavedSearch? _currentSearch;
    int _searchVersion;
    SearchSortOrder _sortOrder;
    readonly Dictionary<string, DateTimeOffset> _createdDates = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, DateTimeOffset> _modifiedDates = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _metadataRequested = new(StringComparer.OrdinalIgnoreCase);
    static readonly SemaphoreSlim _metadataConcurrency = new(2, 2);
    bool _metadataFailureNotified;

    public SavedSearch? CurrentSearch => _currentSearch;
    public IEnumerable<string> RegisteredFolders => _sourceStorageItemsRepository.GetParsistantItemsFromCache().OrderBy(x => x.Order).Select(x => x.Path);

    [ObservableProperty]
    string _scopeDescription = "";

    [ObservableProperty]
    string _pinLabel = "";

    [ObservableProperty]
    string _sortLabel = "Sort_Unselected".Translate();

    public ObservableCollection<ItemsGroupedByFolderViewModel> SearchResultItems { get; } = [];

    [ObservableProperty]
    string? _searchText;

    [ObservableProperty]
    int _hitCount = 0;

    public OpenFolderItemCommand OpenFolderItemCommand { get; }

    public SearchResultPageViewModel(
        IMessenger messenger,
        SourceStorageItemsRepository sourceStorageItemsRepository,
        SearchResultsRepository searchResultsRepository,
        FolderListingSettings folderListingSettings,
        LocalBookmarkRepository bookmarkManager,
        AlbamRepository albamRepository,
        ThumbnailImageManager thumbnailManager,
        OpenFolderItemCommand openFolderItemCommand
        )
    {
        _messenger = messenger;
        _sourceStorageItemsRepository = sourceStorageItemsRepository;
        _searchResultsRepository = searchResultsRepository;
        _bookmarkManager = bookmarkManager;
        _albamRepository = albamRepository;
        _thumbnailManager = thumbnailManager;
        OpenFolderItemCommand = openFolderItemCommand;
    }


    CancellationToken _navigationCt;

    public override async Task OnNavigatedToAsync(INavigationParameters parameters, CancellationToken ct)
    {
        _navigationCt = ct;
        var mode = parameters.GetNavigationMode();
        if (mode == NavigationMode.Refresh)
        {
            if (_currentSearch is not null)
            {
                StartSearch(_currentSearch);
            }
            _messenger.Register<SearchQuerySubmitedRequestMessage>(this);
            await base.OnNavigatedToAsync(parameters, ct);
            return;
        }

        SavedSearch search;
        if (parameters.TryGetValue("searchId", out string searchId))
        {
            search = _searchResultsRepository.Get(searchId) ?? throw new InvalidOperationException("Pinned search not found.");
        }
        else if (parameters.TryGetValue("q", out string q))
        {
            var hasFolder = parameters.TryGetValue("folder", out string folder);
            search = _searchResultsRepository.GetOrCreate(q, hasFolder ? SearchScopeKind.CurrentFolder : SearchScopeKind.AllRegisteredFolders,
                hasFolder ? new[] { folder } : Array.Empty<string>());
        }
        else
        {
            throw new InvalidOperationException("Search query not supplied.");
        }

        StartSearch(search);

        _messenger.Register<SearchQuerySubmitedRequestMessage>(this);

        await base.OnNavigatedToAsync(parameters, ct);
    }


    public void StartSearch(string query, SearchScopeKind scope, IEnumerable<string> paths)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return;
        }
        StartSearch(_searchResultsRepository.GetOrCreate(query.Trim(), scope, paths));
    }

    void StartSearch(SavedSearch search)
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = CancellationTokenSource.CreateLinkedTokenSource(_navigationCt);
        var version = ++_searchVersion;
        _currentSearch = search;
        _createdDates.Clear();
        _modifiedDates.Clear();
        _metadataRequested.Clear();
        _metadataFailureNotified = false;
        if (search.IsPinned)
        {
            SetSortState(search.SortOrder);
        }
        FilterText = SearchText = search.Query;
        ScopeDescription = search.Scope == SearchScopeKind.AllRegisteredFolders
            ? "Search_AllRegistered".Translate() : string.Join(", ", search.Paths);
        PinLabel = (search.IsPinned ? "Search_Unpin" : "Search_Pin").Translate();
        ProcessSearchQueryAsync(search, version, _searchCts.Token).FireAndForgetSafe();
    }

    public void TogglePin()
    {
        if (_currentSearch is null)
        {
            return;
        }
        var isPinned = !_currentSearch.IsPinned;
        _searchResultsRepository.SetPinned(_currentSearch.Id, isPinned, _sortOrder);
        _currentSearch.IsPinned = isPinned;
        if (isPinned)
        {
            _currentSearch.SortOrder = _sortOrder;
        }
        PinLabel = (_currentSearch.IsPinned ? "Search_Unpin" : "Search_Pin").Translate();
        _messenger.Send(new SearchPinsChangedMessage(_currentSearch.Id));
        if (isPinned)
        {
            StartSearch(_currentSearch);
        }
    }

    public void RefreshSearch()
    {
        if (_currentSearch is not null)
        {
            StartSearch(_currentSearch);
        }
    }

    void RequestModifiedDate(IStorageItemViewModel item)
    {
        if (_currentSearch is null || _searchCts is null || !_metadataRequested.Add(item.Path))
        {
            return;
        }
        LoadModifiedDateAsync(item, _currentSearch.Id, _searchVersion, _searchCts.Token).FireAndForgetSafe();
    }

    async Task LoadModifiedDateAsync(IStorageItemViewModel item, string searchId, int version, CancellationToken ct)
    {
        try
        {
            await _metadataConcurrency.WaitAsync(ct);
            DateTimeOffset modified;
            try
            {
                var storageItem = item.Item?.StorageItem ?? await _sourceStorageItemsRepository.ResolveSearchItemAsync(item.Path, ct);
                modified = (await storageItem.GetBasicPropertiesAsync().AsTask(ct)).DateModified;
            }
            finally
            {
                _metadataConcurrency.Release();
            }
            ct.ThrowIfCancellationRequested();
            if (version != _searchVersion)
            {
                return;
            }
            _modifiedDates[item.Path] = modified;
            _searchResultsRepository.UpdateModifiedDate(searchId, item.Path, modified);
            if (IsModifiedSort)
            {
                var parent = Path.GetDirectoryName(item.Path) ?? item.Path;
                var group = SearchResultItems.FirstOrDefault(x => string.Equals(x.FolderPath, parent, StringComparison.OrdinalIgnoreCase));
                var current = group?.Items.FirstOrDefault(x => string.Equals(x.Path, item.Path, StringComparison.OrdinalIgnoreCase));
                if (group is not null && current is not null)
                {
                    RepositionItem(group.Items, current);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            if (version == _searchVersion && !ct.IsCancellationRequested && !_metadataFailureNotified)
            {
                _metadataFailureNotified = true;
                _messenger.SendShowTextNotificationMessage("Search_ModifiedDateFailed".Translate(item.Path));
            }
        }
    }

    void RepositionItem(ObservableCollection<IStorageItemViewModel> collection, IStorageItemViewModel item)
    {
        int oldIndex = collection.IndexOf(item);
        int newIndex = 0;
        foreach (var other in collection)
        {
            if (!ReferenceEquals(other, item) && CompareItems(other, item) <= 0)
            {
                newIndex++;
            }
        }
        if (oldIndex >= 0 && oldIndex != newIndex)
        {
            collection.Move(oldIndex, newIndex);
        }
    }

    public void SetSortOrder(SearchSortOrder order)
    {
        if (order == SearchSortOrder.None || !Enum.IsDefined(typeof(SearchSortOrder), order))
        {
            throw new ArgumentOutOfRangeException(nameof(order));
        }
        if (_currentSearch?.IsPinned == true)
        {
            _searchResultsRepository.SetSortOrder(_currentSearch.Id, order);
            _currentSearch.SortOrder = order;
        }
        SetSortState(order);
        SortCollection(SearchResultItems, CompareGroups);
        foreach (var group in SearchResultItems)
        {
            SortCollection(group.Items, CompareItems);
            if (IsModifiedSort)
            {
                foreach (var item in group.Items.ToArray())
                {
                    RequestModifiedDate(item);
                }
            }
        }
    }

    bool IsModifiedSort => _sortOrder is SearchSortOrder.ModifiedAscending or SearchSortOrder.ModifiedDescending;

    void SetSortState(SearchSortOrder order)
    {
        _sortOrder = order;
        SortLabel = order switch
        {
            SearchSortOrder.TitleAscending => "FileSortType.TitleAscending".Translate(),
            SearchSortOrder.TitleDescending => "FileSortType.TitleDecending".Translate(),
            SearchSortOrder.CreatedAscending => "Search_CreatedAscending".Translate(),
            SearchSortOrder.CreatedDescending => "Search_CreatedDescending".Translate(),
            SearchSortOrder.ModifiedAscending => "Search_ModifiedAscending".Translate(),
            SearchSortOrder.ModifiedDescending => "Search_ModifiedDescending".Translate(),
            _ => "Sort_Unselected".Translate(),
        };
    }

    int CompareGroups(ItemsGroupedByFolderViewModel left, ItemsGroupedByFolderViewModel right)
    {
        return SearchSortComparer.CompareTitles(left.Name, left.FolderPath, right.Name, right.FolderPath,
            _sortOrder == SearchSortOrder.TitleDescending);
    }

    int CompareItems(IStorageItemViewModel left, IStorageItemViewModel right)
    {
        var leftCreated = _createdDates.TryGetValue(left.Path, out var createdLeft) ? createdLeft : left.DateCreated;
        var rightCreated = _createdDates.TryGetValue(right.Path, out var createdRight) ? createdRight : right.DateCreated;
        DateTimeOffset? leftModified = _modifiedDates.TryGetValue(left.Path, out var modifiedLeft) ? modifiedLeft : null;
        DateTimeOffset? rightModified = _modifiedDates.TryGetValue(right.Path, out var modifiedRight) ? modifiedRight : null;
        return SearchSortComparer.Compare(_sortOrder, left.Name, left.Path, leftCreated, leftModified,
            right.Name, right.Path, rightCreated, rightModified);
    }

    void InsertSorted<T>(ObservableCollection<T> collection, T item, Comparison<T> comparison)
    {
        if (_sortOrder == SearchSortOrder.None)
        {
            collection.Add(item);
            return;
        }
        int low = 0;
        int high = collection.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (comparison(collection[middle], item) <= 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        collection.Insert(low, item);
    }

    static void SortCollection<T>(ObservableCollection<T> collection, Comparison<T> comparison)
    {
        var sorted = collection.ToList();
        sorted.Sort(comparison);
        for (int index = 0; index < sorted.Count; index++)
        {
            int currentIndex = collection.IndexOf(sorted[index]);
            if (currentIndex != index)
            {
                collection.Move(currentIndex, index);
            }
        }
    }

    async Task ProcessSearchQueryAsync(SavedSearch search, int version, CancellationToken ct)
    {
        var groups = new Dictionary<string, ItemsGroupedByFolderViewModel>(StringComparer.OrdinalIgnoreCase);
        var items = new Dictionary<string, IStorageItemViewModel>(StringComparer.OrdinalIgnoreCase);
        var membership = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        SearchResultItems.Clear();
        HitCount = 0;

        void AddItem(string root, IStorageItemViewModel item)
        {
            if (!membership.TryGetValue(item.Path, out var itemRoots))
            {
                itemRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                membership.Add(item.Path, itemRoots);
            }
            itemRoots.Add(root);
            if (items.TryGetValue(item.Path, out var existing))
            {
                if (existing is CachedSearchItemViewModel && item is not CachedSearchItemViewModel)
                {
                    var existingGroup = groups[Path.GetDirectoryName(item.Path) ?? item.Path];
                    var index = existingGroup.Items.IndexOf(existing);
                    existing.StopImageLoading();
                    existingGroup.Items[index] = item;
                    items[item.Path] = item;
                    if (_sortOrder != SearchSortOrder.None)
                    {
                        RepositionItem(existingGroup.Items, item);
                    }
                }
                return;
            }
            var dirPath = Path.GetDirectoryName(item.Path) ?? item.Path;
            if (!groups.TryGetValue(dirPath, out var group))
            {
                group = new ItemsGroupedByFolderViewModel(dirPath);
                groups.Add(dirPath, group);
                InsertSorted(SearchResultItems, group, CompareGroups);
            }
            items.Add(item.Path, item);
            InsertSorted(group.Items, item, CompareItems);
            if (IsModifiedSort)
            {
                RequestModifiedDate(item);
            }
            HitCount = items.Count;
        }

        void AddStorageItem(string root, IStorageItem entry)
        {
            _createdDates[entry.Path] = entry.DateCreated;
            if (items.TryGetValue(entry.Path, out var existing) && existing is not CachedSearchItemViewModel)
            {
                AddItem(root, existing);
                if (_sortOrder is SearchSortOrder.CreatedAscending or SearchSortOrder.CreatedDescending)
                {
                    var parent = Path.GetDirectoryName(entry.Path) ?? entry.Path;
                    RepositionItem(groups[parent].Items, existing);
                }
            }
            else
            {
                AddItem(root, ConvertStorageItemViewModel(entry));
            }
        }

        try
        {
            var registeredFolders = RegisteredFolders.ToArray();
            var roots = (search.Scope == SearchScopeKind.AllRegisteredFolders ? registeredFolders : search.Paths.ToArray())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var rootSet = new HashSet<string>(roots, StringComparer.OrdinalIgnoreCase);
            var registeredSet = new HashSet<string>(registeredFolders, StringComparer.OrdinalIgnoreCase);
            foreach (var cached in _searchResultsRepository.GetResults(search.Id).Where(x => rootSet.Contains(x.RootPath)))
            {
                _createdDates[cached.Path] = cached.DateCreated;
                if (cached.DateModified is { } modified)
                {
                    _modifiedDates[cached.Path] = modified;
                }
                AddItem(cached.RootPath, new CachedSearchItemViewModel(cached, _sourceStorageItemsRepository, ConvertStorageItemViewModel, _messenger));
            }

            var failures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var notifiedFailures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var tasks = roots.Select(async root =>
            {
                var progress = new Progress<IStorageItem>(entry =>
                {
                    if (version != _searchVersion || ct.IsCancellationRequested)
                    {
                        return;
                    }
                    try { AddStorageItem(root, entry); }
                    catch (Exception ex)
                    {
                        Debug.WriteLine(ex);
                        failures.Add(root);
                        if (notifiedFailures.Add(root))
                        {
                            _messenger.SendShowTextNotificationMessage("Search_PartialFailure".Translate(root));
                        }
                    }
                });
                try
                {
                    if (search.Scope == SearchScopeKind.SelectedFolders && !registeredSet.Contains(root))
                    {
                        throw new DirectoryNotFoundException(root);
                    }
                    return (Root: root, Items: await _sourceStorageItemsRepository.SearchFolderAsync(root, search.Query, ct, progress), Error: (Exception?)null);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { return (Root: root, Items: (List<IStorageItem>?)null, Error: (Exception?)ex); }
            }).ToList();
            while (tasks.Count > 0)
            {
                var finished = await Task.WhenAny(tasks);
                tasks.Remove(finished);
                var result = await finished;
                ct.ThrowIfCancellationRequested();
                if (version != _searchVersion)
                {
                    return;
                }
                if (result.Error is not null)
                {
                    Debug.WriteLine(result.Error);
                    failures.Add(result.Root);
                    continue;
                }

                var found = result.Items!;
                var foundPaths = new HashSet<string>(found.Select(x => x.Path), StringComparer.OrdinalIgnoreCase);
                _searchResultsRepository.ReplaceRootResults(search.Id, result.Root, found.Select(x => new CachedSearchResult
                {
                    Path = x.Path, IsFolder = x is StorageFolder, DateCreated = x.DateCreated,
                    DateModified = _modifiedDates.TryGetValue(x.Path, out var modified) ? modified : null,
                }));
                foreach (var path in membership.Keys.ToArray())
                {
                    var itemRoots = membership[path];
                    if (itemRoots.Contains(result.Root) && !foundPaths.Contains(path))
                    {
                        itemRoots.Remove(result.Root);
                    }
                    if (itemRoots.Count != 0)
                    {
                        continue;
                    }
                    var old = items[path];
                    var parent = Path.GetDirectoryName(path) ?? path;
                    var group = groups[parent];
                    group.Items.Remove(old);
                    if (group.Items.Count == 0) { groups.Remove(parent); SearchResultItems.Remove(group); }
                    membership.Remove(path);
                    items.Remove(path);
                }
                foreach (var entry in found)
                {
                    AddStorageItem(result.Root, entry);
                }
                HitCount = items.Count;
            }
            var unreportedFailures = failures.Except(notifiedFailures, StringComparer.OrdinalIgnoreCase).ToArray();
            if (unreportedFailures.Length > 0)
            {
                notifiedFailures.UnionWith(unreportedFailures);
                _messenger.SendShowTextNotificationMessage("Search_PartialFailure".Translate(string.Join(", ", unreportedFailures)));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            if (version == _searchVersion)
            {
                _searchCts?.Cancel();
                _messenger.SendShowTextNotificationMessage("Search_Error".Translate(ex.Message));
            }
        }
    }

    private StorageItemViewModel ConvertStorageItemViewModel(IStorageItem storageItem)
    {
        var storageItemImageSource = new StorageItemImageSource(storageItem);
        return new StorageItemViewModel(storageItemImageSource, _messenger, _sourceStorageItemsRepository, _bookmarkManager, _thumbnailManager, _albamRepository);
    }

    public override void OnNavigatedFrom(INavigationParameters parameters)
    {
        _searchCts?.Cancel();
        _searchVersion++;
        _messenger.Unregister<SearchQuerySubmitedRequestMessage>(this);

        base.OnNavigatedFrom(parameters);
    }
}

public class ItemsGroupedByFolderViewModel
{
    public ItemsGroupedByFolderViewModel(string directoryPath)
    {
        FolderPath = directoryPath;
        DirectoryPath = new Uri(directoryPath);
        Name = Uri.UnescapeDataString(DirectoryPath.Segments[DirectoryPath.Segments.Length - 1]);
    }

    public Uri DirectoryPath { get; }
    public string FolderPath { get; }
    public string Name { get; }
    public ObservableCollection<IStorageItemViewModel> Items { get; } = [];
}

public sealed class CachedSearchItemViewModel : ObservableObject, IStorageItemViewModel
{
    readonly SourceStorageItemsRepository _repository;
    readonly Func<IStorageItem, StorageItemViewModel> _factory;
    readonly IMessenger _messenger;
    readonly SemaphoreSlim _loadLock = new(1, 1);
    StorageItemViewModel? _actual;

    public CachedSearchItemViewModel(CachedSearchResult entry, SourceStorageItemsRepository repository,
        Func<IStorageItem, StorageItemViewModel> factory, IMessenger messenger)
    {
        _repository = repository;
        _factory = factory;
        _messenger = messenger;
        Path = entry.Path;
        Name = System.IO.Path.GetFileName(entry.Path.TrimEnd('\\'));
        DateCreated = entry.DateCreated;
        Type = entry.IsFolder ? StorageItemTypes.Folder : SupportedFileTypesHelper.FileExtensionToStorageItemType(System.IO.Path.GetExtension(entry.Path));
    }

    public string Name { get; }
    public string Path { get; }
    public DateTimeOffset DateCreated { get; }
    public StorageItemTypes Type { get; }
    public IImageSource Item => _actual?.Item!;
    public SelectionContext? Selection => null;
    public bool IsSourceStorageItem => _repository.IsSourceStorageItem(Path);
    public bool IsInitialized => _actual?.IsInitialized ?? false;
    public bool IsRequestImageLoading => _actual?.IsRequestImageLoading ?? false;
    public string? Duration => _actual?.Duration;
    public BitmapImage? Image
    {
        get => _actual?.Image;
        set
        {
            if (_actual is not null)
            {
                _actual.Image = value;
            }
        }
    }
    public float? ImageAspectRatioWH
    {
        get => _actual?.ImageAspectRatioWH;
        set
        {
            if (_actual is not null)
            {
                _actual.ImageAspectRatioWH = value;
            }
        }
    }
    public bool IsFavorite
    {
        get => _actual?.IsFavorite ?? false;
        set
        {
            if (_actual is not null)
            {
                _actual.IsFavorite = value;
            }
        }
    }
    public bool IsSelected
    {
        get => _actual?.IsSelected ?? false;
        set
        {
            if (_actual is not null)
            {
                _actual.IsSelected = value;
            }
        }
    }
    public double ReadParcentage
    {
        get => _actual?.ReadParcentage ?? 0;
        set
        {
            if (_actual is not null)
            {
                _actual.ReadParcentage = value;
            }
        }
    }

    public async Task EnsureStorageItemAsync(CancellationToken ct)
    {
        await _loadLock.WaitAsync(ct);
        try
        {
            if (_actual is not null)
            {
                return;
            }
            var item = await _repository.ResolveSearchItemAsync(Path, ct);
            ct.ThrowIfCancellationRequested();
            _actual = _factory(item);
            _actual.PropertyChanged += (_, e) => OnPropertyChanged(e.PropertyName);
            OnPropertyChanged(string.Empty);
        }
        finally { _loadLock.Release(); }
    }

    public async ValueTask InitializeAsync(CancellationToken ct)
    {
        try
        {
            await EnsureStorageItemAsync(ct);
            await _actual!.InitializeAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            _messenger.Send(new StorageItemNotFoundMessage(Path));
        }
    }

    public async ValueTask EnsureImageSizeRatioAsync(CancellationToken ct)
    {
        await EnsureStorageItemAsync(ct);
        await _actual!.EnsureImageSizeRatioAsync(ct);
    }
    public void RestoreThumbnailLoadingTask(CancellationToken ct) => _actual?.RestoreThumbnailLoadingTask(ct);
    public void StopImageLoading() => _actual?.StopImageLoading();
    public void ThumbnailChanged() => _actual?.ThumbnailChanged();
    public void UpdateLastReadPosition() => _actual?.UpdateLastReadPosition();
}

