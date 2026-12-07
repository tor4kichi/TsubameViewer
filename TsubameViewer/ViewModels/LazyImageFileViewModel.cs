using CommunityToolkit.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TsubameViewer.Core.Models;
using TsubameViewer.Core.Models.Albam;
using TsubameViewer.Core.Models.FolderItemListing;
using TsubameViewer.Core.Models.ImageViewer;
using TsubameViewer.Core.Models.ImageViewer.ImageSource;
using TsubameViewer.Core.Models.SourceFolders;
using TsubameViewer.ViewModels.SourceFolders;
using TsubameViewer.Views.Converters;
using TsubameViewer.Views.Helpers;
using Windows.Storage;
using Microsoft.UI.Xaml.Media.Imaging;
using StorageItemTypes = TsubameViewer.Core.Models.StorageItemTypes;
#nullable enable
namespace TsubameViewer.ViewModels;


public sealed partial class LazyImageFileViewModel : ObservableObject, IStorageItemViewModel
{
    readonly IImageCollectionContext _imageCollectionContext;
    public int Index { get; }
    readonly FileSortType _fileSortType;
    readonly IMessenger _messenger;
    readonly SourceStorageItemsRepository _sourceStorageItemsRepository;
    readonly LocalBookmarkRepository _bookmarkManager;
    readonly ThumbnailImageManager _thumbnailImageService;
    readonly AlbamRepository _albamRepository;
    public SelectionContext? Selection { get; }

    [ObservableProperty]
    IImageSource? _item;

    [ObservableProperty]
    string? _name;

    [ObservableProperty]
    string? _path;

    [ObservableProperty]
    DateTimeOffset _dateCreated;

    [ObservableProperty]
    private float? _imageAspectRatioWH;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isFavorite;

    public StorageItemTypes Type => StorageItemTypes.Image;

    [ObservableProperty]
    private double _readParcentage;

    [ObservableProperty]
    string? _duration;

    public bool IsSourceStorageItem => Path != null && (_sourceStorageItemsRepository?.IsSourceStorageItem(Path) ?? false);

    [ObservableProperty]
    BitmapImage? _image;

    public LazyImageFileViewModel(
        IImageCollectionContext imageCollectionContext,
        int itemIndex,
        FileSortType fileSortType,
        IMessenger messenger,
        SourceStorageItemsRepository sourceStorageItemsRepository,
        LocalBookmarkRepository bookmarkManager,
        ThumbnailImageManager thumbnailImageService,
        AlbamRepository albamRepository,
        SelectionContext? selectionContext = null
        )
    {
        _sourceStorageItemsRepository = sourceStorageItemsRepository;
        _bookmarkManager = bookmarkManager;
        _thumbnailImageService = thumbnailImageService;
        _albamRepository = albamRepository;
        Selection = selectionContext;
        _imageCollectionContext = imageCollectionContext;
        Index = itemIndex;
        _fileSortType = fileSortType;
        _messenger = messenger;
        ImageAspectRatioWH = 0.5f;
    }

    public bool IsRequestImageLoading => Status == LoadingStatus.NowLoading;
    LoadingStatus _status = LoadingStatus.None;
    public LoadingStatus Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(IsInitialized));
                OnPropertyChanged(nameof(IsRequestImageLoading));
            }
        }
    }


    public ValueTask PrepareImageSizeAsync(CancellationToken ct)
    {
        return new ValueTask();
        //if (Item == null) { return; }

        //if (ImageAspectRatioWH == null)
        //{
        //    var size = await _thumbnailImageService.GetEnsureThumbnailSizeAsync(Item, ct);
        //    ImageAspectRatioWH = size.RatioWH;
        //}
    }

    async ValueTask EnsureStorageItemAsync(CancellationToken ct)
    {
        try
        {
            if (Item == null)
            {
                var item = await _imageCollectionContext.GetImageFileAtAsync(Index, _fileSortType, ct);
                ct.ThrowIfCancellationRequested();
                Item = item;
                Name = Item.Name;
                Path = Item.Path;
                DateCreated = Item.DateCreated;
                UpdateLastReadPosition();
                IsFavorite = _albamRepository.IsExistAlbamItem(Item.Path);
            }
        }
        catch (DirectoryNotFoundException)
        {
            Status = LoadingStatus.LoadFailed;
            _messenger.Send(new StorageItemNotFoundMessage(Path ?? ""));
        }
        catch (FileNotFoundException)
        {
            Status = LoadingStatus.LoadFailed;
            _messenger.Send(new StorageItemNotFoundMessage(Path ?? ""));
        }
    }

    readonly static Core.AsyncLock _asyncLock = new(Math.Max(1, Environment.ProcessorCount));
    readonly static Core.AsyncLock _imageLoadingLock = new(1);
    
    CancellationTokenSource? _manualCts;

    public bool IsInitialized => _status == LoadingStatus.Loaded;
    public async ValueTask InitializeAsync(CancellationToken ct)
    {
        _manualCts?.Cancel();
        _manualCts?.Dispose();
        _manualCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var manualCts = _manualCts;
        ct = manualCts.Token;

        // ItemsRepeaterの読み込み順序が対応するためキャンセルが必要
        // ItemsRepeaterは表示しない先の方まで一度サイズを確認するために読み込みを掛けようとする
        var lastStatus = _status;
        if (lastStatus is not LoadingStatus.None and not LoadingStatus.PendingLoad and not LoadingStatus.NowLoading) { return; }

        try
        {
            if (IsInitialized) { return; }
            if (_disposed) { return; }
            _status = LoadingStatus.PendingLoad;
            await EnsureStorageItemAsync(ct);
            ct.ThrowIfCancellationRequested();
            Guard.IsNotNull(Item);

            _status = LoadingStatus.NowLoading;            
            using (await _asyncLock.LockAsync(ct))
            {
                if (IsInitialized) { return; }
                if (_disposed) { return; }
                if (_status is not LoadingStatus.NowLoading) { return; }
                if (Item == null) { return; }

                using (var stream = await _thumbnailImageService.EnsureGetImageStreamAsync(Item, imageQuality: 0.5f, ct: ct))
                {
                    ct.ThrowIfCancellationRequested();
                    if (stream is null || stream.Size == 0) { return; }
                    if (_status is not LoadingStatus.NowLoading) { return; }

                    ImageAspectRatioWH = (await _thumbnailImageService.GetEnsureThumbnailSizeAsync(Item, ct)).RatioWH;
                    ct.ThrowIfCancellationRequested();
                    stream.Seek(0);
                    using (await _imageLoadingLock.LockAsync(ct))
                    {
                        if (_status is not LoadingStatus.NowLoading) { return; }
                        var image = new BitmapImage() { AutoPlay = false };
                        await image.SetSourceAsync(stream).AsTask(ct);
                        ct.ThrowIfCancellationRequested();
                        Image = image;
                    }
                }

                Status = LoadingStatus.Loaded;
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_manualCts, manualCts))
            {
                Status = LoadingStatus.PendingLoad;
            }
        }
        catch (NotSupportedImageFormatException ex)
        {
            // 0xC00D5212
            // "コンテンツをエンコードまたはデコードするための適切な変換が見つかりませんでした。"
            Status = LoadingStatus.LoadFailed;
            _messenger.Send<RequireInstallImageCodecExtensionMessage>(new(ex.FileType));
        }
        catch (NotSupportedException)
        {
            Status = LoadingStatus.LoadFailed;
        }       
    }

    public void StopImageLoading()
    {
        _manualCts?.Cancel();
        _manualCts?.Dispose();
        _manualCts = null;
        Status = LoadingStatus.None;
        Image = null;
        Item = null;
    }

    public void UpdateLastReadPosition()
    {
        //var parcentage = _bookmarkManager.GetBookmarkLastReadPositionInNormalized(Path);
        //ReadParcentage = parcentage >= 0.90f ? 1.0 : parcentage;
    }

    public void RestoreThumbnailLoadingTask(CancellationToken ct)
    {
        IsFavorite = _albamRepository.IsExistAlbamItem(Path);

        if (Status is not LoadingStatus.LoadFailed and not LoadingStatus.Loaded)
        {
            Status = LoadingStatus.PendingLoad;
            InitializeAsync(ct).FireAndForgetSafe();
        }
    }

    public void ThumbnailChanged()
    {
        Status = LoadingStatus.None;
        Image = null;
    }

    public void Dispose()
    {
        if (_disposed) { return; }

        _disposed = true;
        (Item as IDisposable)?.Dispose();
    }

    public async ValueTask EnsureImageSizeRatioAsync(CancellationToken ct)
    {
        await EnsureStorageItemAsync(ct);
        Guard.IsNotNull(Item);
        ImageAspectRatioWH ??= _thumbnailImageService.GetCachedThumbnailSize(Item)?.RatioWH;
    }
    bool _disposed;
}



public sealed partial class LazyCacheImageFileViewModel : ObservableObject, IStorageItemViewModel
{
    readonly FolderImageCollectionContext _imageCollectionContext;
    readonly FileSortType _fileSortType;
    readonly FolderStructureFileEntry _cacheEntry;
    readonly IMessenger _messenger;
    readonly SourceStorageItemsRepository _sourceStorageItemsRepository;
    readonly LocalBookmarkRepository _bookmarkManager;
    readonly ThumbnailImageManager _thumbnailImageService;
    readonly AlbamRepository _albamRepository;
    public SelectionContext? Selection { get; }

    [ObservableProperty]
    IImageSource? _item;

    [ObservableProperty]
    string? _name;

    [ObservableProperty]
    string? _path;

    [ObservableProperty]
    DateTimeOffset _dateCreated;

    [ObservableProperty]
    private float? _imageAspectRatioWH;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isFavorite;

    public StorageItemTypes Type => StorageItemTypes.Image;

    [ObservableProperty]
    private double _readParcentage;

    public bool IsSourceStorageItem => Path != null && (_sourceStorageItemsRepository?.IsSourceStorageItem(Path) ?? false);

    [ObservableProperty]
    string? _duration;

    public LazyCacheImageFileViewModel(
        FolderImageCollectionContext imageCollectionContext,
        FileSortType fileSortType,
        FolderStructureFileEntry cacheEntry,
        IMessenger messenger,
        SourceStorageItemsRepository sourceStorageItemsRepository,
        LocalBookmarkRepository bookmarkManager,
        ThumbnailImageManager thumbnailImageService,
        AlbamRepository albamRepository,
        SelectionContext? selectionContext = null
        )
    {
        _sourceStorageItemsRepository = sourceStorageItemsRepository;
        _bookmarkManager = bookmarkManager;
        _thumbnailImageService = thumbnailImageService;
        _albamRepository = albamRepository;
        Selection = selectionContext;
        _imageCollectionContext = imageCollectionContext;
        _fileSortType = fileSortType;
        _cacheEntry = cacheEntry;
        _messenger = messenger;

        _name = _cacheEntry.Name;
        _path = _cacheEntry.Path;
        _dateCreated = _cacheEntry.DateCreated;        

        // Note: ItemVM生成とコレクションへの詰め込み処理がボトルネックになってる
        // 表示対象のみ必要な情報を引き出すようにして応答性を改善したい
        //_isFavorite = _albamRepository.IsExistAlbamItem(_item.Path);
        //_imageAspectRatioWH = _thumbnailImageService.GetCachedThumbnailSize(_item.Path)?.RatioWH;
    }

    LoadingStatus _status = LoadingStatus.None;
    public LoadingStatus Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(IsInitialized));
                OnPropertyChanged(nameof(IsRequestImageLoading));
            }
        }
    }

    [ObservableProperty]
    BitmapImage? _image;

    public bool IsInitialized => _status == LoadingStatus.Loaded;
    public bool IsRequestImageLoading => Status == LoadingStatus.NowLoading;

    readonly static Core.AsyncLock _asyncLock = new(Math.Max(1, Environment.ProcessorCount));
    readonly static Core.AsyncLock _imageLoadingLock = new(4);

    CancellationTokenSource? _manualCts;

    public async ValueTask InitializeAsync(CancellationToken ct)
    {        
        _manualCts?.Cancel();
        _manualCts?.Dispose();
        _manualCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var manualCts = _manualCts;
        ct = manualCts.Token;

        // ItemsRepeaterの読み込み順序が対応するためキャンセルが必要
        // ItemsRepeaterは表示しない先の方まで一度サイズを確認するために読み込みを掛けようとする
        var lastStatus = _status;
        if (lastStatus is not LoadingStatus.None and not LoadingStatus.PendingLoad and not LoadingStatus.NowLoading) { return; }

        try
        {
            if (IsInitialized) { return; }
            if (_disposed) { return; }
            _status = LoadingStatus.PendingLoad;
            await EnsureStorageItemAsync(ct);
            ct.ThrowIfCancellationRequested();
            Guard.IsNotNull(Item);
            _status = LoadingStatus.NowLoading;
            
            using (await _asyncLock.LockAsync(ct))
            {
                if (IsInitialized) { return; }
                if (_disposed) { return; }
                if (_status is not LoadingStatus.NowLoading) { return; }
                if (Item == null) { return; }

                using (var stream = await _thumbnailImageService.EnsureGetImageStreamAsync(Item, null, imageQuality: 0.5f, ct: ct))
                {
                    ct.ThrowIfCancellationRequested();
                    if (stream is null || stream.Size == 0) { return; }
                    if (_status is not LoadingStatus.NowLoading) { return; }

                    stream.Seek(0);

                    ImageAspectRatioWH ??= (await _thumbnailImageService.GetEnsureThumbnailSizeAsync(Item, ct)).RatioWH;
                    ct.ThrowIfCancellationRequested();
                    var image = new BitmapImage() { AutoPlay = false };
                    using (await _imageLoadingLock.LockAsync(ct))
                    {
                        if (_status is not LoadingStatus.NowLoading) { return; }
                        await image.SetSourceAsync(stream).AsTask(ct);
                        ct.ThrowIfCancellationRequested();
                        Image = image;
                    }
                }

                Status = LoadingStatus.Loaded;
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_manualCts, manualCts))
            {
                Status = LoadingStatus.PendingLoad;
                Image = null;
            }
        }
        catch (NotSupportedImageFormatException ex)
        {
            // 0xC00D5212
            // "コンテンツをエンコードまたはデコードするための適切な変換が見つかりませんでした。"
            Status = LoadingStatus.LoadFailed;
            _messenger.Send<RequireInstallImageCodecExtensionMessage>(new(ex.FileType));
        }
        catch (NotSupportedException)
        {
            Status = LoadingStatus.LoadFailed;
        }        
        catch { } // LiteDBの書き込みエラーへの対処
    }

    public void StopImageLoading()
    {
        _manualCts?.Cancel();
        _manualCts?.Dispose();
        _manualCts = null;
        Status = LoadingStatus.None;
        Item = null;
        Image = null;
    }

    async ValueTask EnsureStorageItemAsync(CancellationToken ct)
    {
        if (Item == null)
        {
            StorageFile file;
            try
            {
                file = await _imageCollectionContext.Folder.GetFileAsync(_cacheEntry.Name).AsTask(ct);
            }
            catch (DirectoryNotFoundException)
            {
                _messenger.Send(new StorageItemNotFoundMessage(Path ?? ""));
                throw;
            }
            catch (FileNotFoundException)
            {
                _messenger.Send(new StorageItemNotFoundMessage(Path ?? ""));
                throw;
            }
            ct.ThrowIfCancellationRequested();
            Item = new StorageItemImageSource(file);

            // コンストラクタで初期化済みの項目はOnPropertyChanged発火も回避したいので更新しない
            //Name = Item.Name;
            //Path = Item.Path;
            //DateCreated = Item.DateCreated;
            //Type = SupportedFileTypesHelper.StorageItemToStorageItemTypes(Item);
            //UpdateLastReadPosition();
            IsFavorite = _albamRepository.IsExistAlbamItem(Item.Path);
        }
    }


    public void UpdateLastReadPosition()
    {
        //var parcentage = _bookmarkManager.GetBookmarkLastReadPositionInNormalized(Path);
        //ReadParcentage = parcentage >= 0.90f ? 1.0 : parcentage;
    }

    public void RestoreThumbnailLoadingTask(CancellationToken ct)
    {
        IsFavorite = _albamRepository.IsExistAlbamItem(Path);

        if (Item == null || Image == null)
        {
            Status = LoadingStatus.PendingLoad;
            InitializeAsync(ct).FireAndForgetSafe();
        }
    }

    public void ThumbnailChanged()
    {
        Status = LoadingStatus.None;
    }

    public void Dispose()
    {
        if (_disposed) { return; }

        _disposed = true;
        (Item as IDisposable)?.Dispose();
    }

    public async ValueTask EnsureImageSizeRatioAsync(CancellationToken ct)
    {        
        if (ImageAspectRatioWH == null)
        {
            IsFavorite = _albamRepository.IsExistAlbamItem(_cacheEntry.Path);
            ImageAspectRatioWH = _thumbnailImageService.GetCachedThumbnailSize(_cacheEntry.Path)?.RatioWH;            
            if (ImageAspectRatioWH == null)
            {
                await EnsureStorageItemAsync(ct);
                ImageAspectRatioWH = (await _thumbnailImageService.GetEnsureThumbnailSizeAsync(Item!, ct)).RatioWH;
            }
        }
    }
    bool _disposed;
}
