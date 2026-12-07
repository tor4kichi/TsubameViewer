using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.WinUI;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using TsubameViewer.Core;
using TsubameViewer.Core.Models.Albam;
using TsubameViewer.Core.Models.FolderItemListing;
using TsubameViewer.Core.Models.ImageViewer;
using TsubameViewer.Core.Models.ImageViewer.ImageSource;
using TsubameViewer.Core.Models.Maintenance;
using TsubameViewer.Core.Models.SourceFolders;
using Windows.Storage;
using Microsoft.UI.Xaml.Media.Imaging;
using StorageItemTypes = TsubameViewer.Core.Models.StorageItemTypes;

#nullable enable
namespace TsubameViewer.ViewModels;

public sealed partial class RegisteredFolderViewModel : ObservableObject, IStorageItemViewModel, IStorageItemResolver
{
    readonly SourceStorageItemsRepository _sourceStorageItemsRepository;
    readonly ThumbnailImageManager _thumbnailImageService;
    readonly IMessenger _messenger;
    readonly AlbamRepository _albamRepository;
    readonly SourceStorageItemsRepository.TokenToPathEntry _entry;
    readonly AsyncLock _thumbnailLoadLock = new();
    readonly AsyncLock _storageItemLoadLock = new();
    CancellationTokenSource? _thumbnailCts;
    IImageSource? _item;
    LoadingStatus _status;

    [ObservableProperty]
    string _name;

    [ObservableProperty]
    BitmapImage? _image;

    [ObservableProperty]
    float? _imageAspectRatioWH;

    [ObservableProperty]
    bool _isFavorite;

    [ObservableProperty]
    bool _isSelected;

    [ObservableProperty]
    double _readParcentage;

    public RegisteredFolderViewModel(
        SourceStorageItemsRepository.TokenToPathEntry entry,
        IMessenger messenger,
        SourceStorageItemsRepository sourceStorageItemsRepository,
        ThumbnailImageManager thumbnailImageService,
        AlbamRepository albamRepository,
        IStorageItem? storageItem = null)
    {
        _entry = entry;
        _messenger = messenger;
        _sourceStorageItemsRepository = sourceStorageItemsRepository;
        _thumbnailImageService = thumbnailImageService;
        _albamRepository = albamRepository;

        Path = entry.Path;
        _name = storageItem?.Name ?? System.IO.Path.GetFileName(entry.Path);
        DateCreated = storageItem?.DateCreated ?? DateTimeOffset.MinValue;
        Type = StorageItemTypes.Folder;
        _isFavorite = _albamRepository.IsExistAlbamItem(Path);
        ImageAspectRatioWH = thumbnailImageService.GetCachedThumbnailSize(Path)?.RatioWH;
        if (storageItem is not null)
        {
            _item = new StorageItemImageSource(storageItem);
        }
    }

    public IImageSource Item => _item ?? throw new InvalidOperationException("The registered folder has not been resolved.");
    public string Path { get; }
    public DateTimeOffset DateCreated { get; private set; }
    public StorageItemTypes Type { get; }
    public SelectionContext? Selection => null;
    public string? Duration => null;
    public bool IsSourceStorageItem => _sourceStorageItemsRepository.IsSourceStorageItem(Path);
    public bool IsRequestImageLoading => _status == LoadingStatus.NowLoading;
    public bool IsInitialized => _status is LoadingStatus.Loaded or LoadingStatus.LoadFailed;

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

    public async ValueTask InitializeAsync(CancellationToken ct)
    {
        if (_status is LoadingStatus.Loaded or LoadingStatus.LoadFailed or LoadingStatus.NowLoading)
        {
            return;
        }

        _thumbnailCts?.Cancel();
        _thumbnailCts?.Dispose();
        _thumbnailCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var thumbnailCts = _thumbnailCts;
        ct = thumbnailCts.Token;
        Status = LoadingStatus.NowLoading;

        try
        {
            using (await _thumbnailLoadLock.LockAsync(ct))
            using (var thumbnailStream = await _thumbnailImageService.GetCachedFolderThumbnailImageStreamAsync(Path, ct))
            {
                ct.ThrowIfCancellationRequested();
                if (thumbnailStream is { Length: > 0 })
                {
                    thumbnailStream.Seek(0, SeekOrigin.Begin);
                    using var randomAccessStream = thumbnailStream.AsRandomAccessStream();
                    var image = new BitmapImage() { AutoPlay = false };
                    await image.SetSourceAsync(randomAccessStream).AsTask(ct);
                    ct.ThrowIfCancellationRequested();
                    Image = image;
                }

                if (Image is null)
                {
                    if (!await EnsureStorageItemAsync(ct))
                    {
                        Status = LoadingStatus.LoadFailed;
                        return;
                    }

                    using var generatedThumbnail = await _thumbnailImageService.EnsureGetImageStreamAsync(
                        Item,
                        imageQuality: 0.5f,
                        ct: ct);
                    ct.ThrowIfCancellationRequested();
                    if (generatedThumbnail is { Size: > 0 })
                    {
                        generatedThumbnail.Seek(0);
                        var image = new BitmapImage() { AutoPlay = false };
                        await image.SetSourceAsync(generatedThumbnail).AsTask(ct);
                        ct.ThrowIfCancellationRequested();
                        Image = image;
                    }
                }

                ImageAspectRatioWH ??= _thumbnailImageService.GetCachedThumbnailSize(Path)?.RatioWH;
                Status = Image is null ? LoadingStatus.LoadFailed : LoadingStatus.Loaded;
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_thumbnailCts, thumbnailCts))
            {
                Status = LoadingStatus.PendingLoad;
            }
        }
        catch (Exception ex)
        {
            Status = LoadingStatus.LoadFailed;
            Debug.WriteLine($"Could not load the cached thumbnail for {Path}: {ex}");
        }
    }

    public async ValueTask<bool> EnsureStorageItemAsync(CancellationToken ct)
    {
        if (_item is not null)
        {
            return true;
        }

        using (await _storageItemLoadLock.LockAsync(ct))
        {
            if (_item is not null)
            {
                return true;
            }

            var storageItem = await _sourceStorageItemsRepository.GetSourceStorageItemAsync(_entry, ct);
            ct.ThrowIfCancellationRequested();
            if (storageItem is not StorageFolder folder)
            {
                _messenger.Send(new StorageItemNotFoundMessage(Path));
                return false;
            }

            _item = new StorageItemImageSource(folder);
            Name = folder.Name;
            DateCreated = folder.DateCreated;
            OnPropertyChanged(nameof(DateCreated));
            return true;
        }
    }

    public ValueTask EnsureImageSizeRatioAsync(CancellationToken ct)
    {
        ImageAspectRatioWH ??= _thumbnailImageService.GetCachedThumbnailSize(Path)?.RatioWH;
        return new ValueTask();
    }

    public void RestoreThumbnailLoadingTask(CancellationToken ct)
    {
        IsFavorite = _albamRepository.IsExistAlbamItem(Path);
        if (_status is not LoadingStatus.Loaded and not LoadingStatus.LoadFailed)
        {
            InitializeAsync(ct).FireAndForgetSafe();
        }
    }

    public void StopImageLoading()
    {
        _thumbnailCts?.Cancel();
        _thumbnailCts?.Dispose();
        _thumbnailCts = null;
        Status = LoadingStatus.None;
        Image = null;
    }

    public void ThumbnailChanged()
    {
        Status = LoadingStatus.None;
        Image = null;
        InitializeAsync(default).FireAndForgetSafe();
    }

    public void UpdateLastReadPosition()
    {
    }
}
