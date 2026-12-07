using CommunityToolkit.Diagnostics;
using FFmpegInteropX;
using LiteDB;
using Microsoft.Graphics.Canvas;
using R3;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Archives.Tar;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Reflection.Metadata;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TsubameViewer.Core.Contracts.Maintenance;
using TsubameViewer.Core.Contracts.Models;
using TsubameViewer.Core.Helpers;
using TsubameViewer.Core.Infrastructure;
using TsubameViewer.Core.Models.Albam;
using TsubameViewer.Core.Models.ImageViewer;
using TsubameViewer.Core.Models.ImageViewer.ImageSource;
using TsubameViewer.Core.Models.SourceFolders;
using VersOne.Epub;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Search;
using Windows.Storage.Streams;
using Windows.System;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;


#nullable enable
namespace TsubameViewer.Core.Models.FolderItemListing;


public struct ThumbnailSize
{
    public uint Width { get; set; }
    public uint Height { get; set; }
    public float RatioWH { get; set; }
}

// Note: LiteDatabaseとTask.Runの組み合わせが初回起動時に書き込みlockでtimeoutする問題あり

public sealed class ThumbnailImageManager 
    : ISecondaryTileThumbnailImageService
    , IThumbnailImageMaintenanceService
{
    private readonly Func<LiteDatabase> _temporaryDbOpener;
    private ILiteDatabase _temporaryDb;
    private ILiteCollection<ThumbnailItemIdEntry> _thumbnailIdDb;
    private ILiteStorage<string> _thumbnailDb;
    private ILiteCollection<ThumbnailGenerationIssueEntry> _thumnailGenerationIssueCollection;
    private ILiteCollection<ThumbnilFolderEntry> _folderCollection;
    private ThumbnailImageInfoRepository _thumbnailImageInfoRepository;

    public void ReOpenInsideDb()
    {        
        _temporaryDb.Dispose();        
        _temporaryDb = _temporaryDbOpener();
        _thumbnailIdDb = _temporaryDb.GetCollection<ThumbnailItemIdEntry>();
        _thumbnailDb = _temporaryDb.FileStorage;        
        _thumbnailImageInfoRepository = new ThumbnailImageInfoRepository(_temporaryDb);
        _thumnailGenerationIssueCollection = _temporaryDb.GetCollection<ThumbnailGenerationIssueEntry>();        
    }

    private readonly FolderListingSettings _folderListingSettings;
    private readonly SourceStorageItemsRepository _sourceStorageItemsRepository;
    private readonly static AsyncLock _fileReadWriteLock = new(Math.Max(1, Environment.ProcessorCount));

    private string GetArchiveEntryPath(StorageFile file, IArchiveEntry entry)
    {
        return Path.Combine(file.Path, entry?.Key ?? "_");
    }

    private string ToId(string path)
    {
        return $"$/{path}".Replace('\\', '/');
    }

    private string ToId(IStorageItem storageItem)
    {
        return storageItem switch
        {
            StorageFile file => ToId(file),
            StorageFolder folder => ToId(folder),
            _ => throw new NotSupportedException(),
        };
    }

    private string ToId(StorageFile file)
    {
        return ToId(file.Path);
    }


    private string ToId(StorageFolder folder)
    {
        return ToFolderId(folder.Path);
    }

    private string ToFolderId(string folderPath)
    {
        return ToId(Path.Combine(folderPath, "_"));
    }



    // Note: LiteDBはDeleteしたEntryのIDを削除対象としてマークして、後でまとめて削除するような動作になっている
    //       そのため上書きした画像データのIDが後で消えないようにIDがユニークになるようにしている

    Random _thumbnailIdPostfixRandom = new Random();
    private string CreateThumbnailInsideId(string itemId)
    {
        var itemIdWithRndPostfix = itemId + _thumbnailIdPostfixRandom.Next().ToString();
        _thumbnailIdDb.Upsert(new ThumbnailItemIdEntry() { Id = itemId, InsideId = itemIdWithRndPostfix });
        return itemIdWithRndPostfix;
    }

    private bool TryGetThumbnailInsideId(string itemId, out string outInsideId)
    {
        if (_thumbnailIdDb.FindById(itemId) is not null and var idEntry)
        {
            outInsideId = idEntry.InsideId;
            return true;
        }
        else
        {
            outInsideId = string.Empty;
            return false;
        }
    }

    public long ComputeUsingSize()
    {
        return _thumbnailDb.FindAll().Sum(x => x.Length);
    }

    private void EncodingForFolderOrArchiveFileThumbnailBitmap(BitmapDecoder decoder, BitmapEncoder encoder)
    {
        if (decoder.PixelHeight > decoder.PixelWidth)
        {
            // 縦横比を維持したまま 高さ = LargeFileThumbnailImageHeight になるようにスケーリング
            var ratio = _folderListingSettings.FolderItemThumbnailImageSize.Width / decoder.PixelWidth;
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Floor(decoder.PixelHeight * ratio * _folderListingSettings.FolderItemThumbnailQuality);
            encoder.BitmapTransform.ScaledWidth = (uint)(_folderListingSettings.FolderItemThumbnailImageSize.Width * _folderListingSettings.FolderItemThumbnailQuality);            
        }
        else
        {
        var ratio = _folderListingSettings.FolderItemThumbnailImageSize.Height / decoder.PixelHeight;
        encoder.BitmapTransform.ScaledWidth = (uint)Math.Floor(decoder.PixelWidth * ratio * _folderListingSettings.FolderItemThumbnailQuality);
        encoder.BitmapTransform.ScaledHeight = (uint)(_folderListingSettings.FolderItemThumbnailImageSize.Height * _folderListingSettings.FolderItemThumbnailQuality);
        }
        //encoder.BitmapTransform.Bounds = new BitmapBounds() { X = 0, Y = 0, Height = encoder.BitmapTransform.ScaledHeight, Width = encoder.BitmapTransform.ScaledWidth };
        encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
    }

    private void EncodingForImageFileThumbnailBitmap(BitmapDecoder decoder, BitmapEncoder encoder)
    {
        // 縦横比を維持したまま 高さ = LargeFileThumbnailImageHeight になるようにスケーリング
        var ratio = (double)_folderListingSettings.FolderItemThumbnailImageSize.Height / decoder.PixelHeight;
        encoder.BitmapTransform.ScaledWidth = (uint)Math.Floor(decoder.PixelWidth * ratio * _folderListingSettings.FolderItemThumbnailQuality);
        encoder.BitmapTransform.ScaledHeight = (uint)(_folderListingSettings.FolderItemThumbnailImageSize.Height * _folderListingSettings.FolderItemThumbnailQuality);
        encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
    }

    private SizeF CulcThumbnailSize(int width, int height)
    {
        if (width > height)
        {
        var ratio = (double)_folderListingSettings.FolderItemThumbnailImageSize.Height / height;
        return new(MathF.Floor(width * (float)ratio * _folderListingSettings.FolderItemThumbnailQuality), (float)_folderListingSettings.FolderItemThumbnailImageSize.Height * _folderListingSettings.FolderItemThumbnailQuality);
    }
        else
        {
            var ratio = (double)_folderListingSettings.FolderItemThumbnailImageSize.Width / width;
            return new((float)(_folderListingSettings.FolderItemThumbnailImageSize.Width * _folderListingSettings.FolderItemThumbnailQuality),
                (float)(ratio * height * _folderListingSettings.FolderItemThumbnailQuality));
        }
    }

    class ThumbnailItemIdEntry
    {
        [BsonId]
        public string Id { get; set; } = "";

        public string InsideId { get; set; } = "";
    }

    class ThumbnilFolderEntry
    {
        [BsonId]
        public long PathHash { get; set; } = 0;

        public string CoverImageName { get; set; }
    }

    

    public ThumbnailImageManager(
        ILiteDatabase localDb,
        Func<LiteDatabase> temporaryDbOpener,
        FolderListingSettings folderListingSettings,
        SourceStorageItemsRepository sourceStorageItemsRepository
        )
    {
        _temporaryDbOpener = temporaryDbOpener;
        _temporaryDb = temporaryDbOpener();        
        _thumbnailIdDb = _temporaryDb.GetCollection<ThumbnailItemIdEntry>();
        _thumbnailDb = _temporaryDb.FileStorage;        
        _thumbnailImageInfoRepository = new ThumbnailImageInfoRepository(_temporaryDb);        
        _thumnailGenerationIssueCollection = _temporaryDb.GetCollection<ThumbnailGenerationIssueEntry>();
        _folderCollection = localDb.GetCollection<ThumbnilFolderEntry>();
        _folderListingSettings = folderListingSettings;
        _sourceStorageItemsRepository = sourceStorageItemsRepository;
        _canvasDevice = new CanvasDevice();        
    }

    private readonly CanvasDevice _canvasDevice;

    private void UploadWithRetry(string itemId, string filename, Stream stream)
    {        
        if (TryGetThumbnailInsideId(itemId, out var insideId))
        {
            _thumbnailDb.Delete(insideId);
            _thumbnailIdDb.Delete(itemId);
        }


        stream.Seek(0, SeekOrigin.Begin);
        _thumbnailDb.Upload(CreateThumbnailInsideId(itemId), filename, stream);
        stream.Seek(0, SeekOrigin.Begin);
    }

    ThumbnailImageInfo SetThumbnailSize_Internal(string itemId, uint width, uint height)
    {
        var info = new ThumbnailImageInfo()
        {
            Path = itemId,
            PathHash = unchecked((long)HashHelper.CalculateFNV1a64(itemId)),
            ImageWidth = width,
            ImageHeight = height,
            RatioWH = (float)width / height
        };

        Observable.YieldFrame().Subscribe(_ =>
        {
            try
            {
                _thumbnailImageInfoRepository.UpdateItem(info);
            }
            catch (LiteDB.LiteException liteEx)
            {
                ReOpenInsideDb();
                _thumbnailImageInfoRepository.UpdateItem(info);
            }
        });
        //Debug.WriteLine($"{Path.GetFileName(itemId)}: thumb size: w= {width} h= {height}");
        return info;
    }

    #region ImageSource Base
    
    private string GetId(IImageSource imageSource)
    {
        return imageSource.StorageItem is StorageFolder folder ? ToId(folder) : ToId(imageSource.Path);
    }

    static AsyncLock _renderLock = new AsyncLock(2);
    public async ValueTask<IRandomAccessStream?> EnsureGetImageStreamAsync(IImageSource imageSource, Stream? outputStream = null, float imageQuality = 1f, CancellationToken ct = default)
    {
        try
        {
            if (imageSource.Path.EndsWith(SupportedFileTypesHelper.GifFileType, StringComparison.OrdinalIgnoreCase))
            {
                return await imageSource.GetImageRandomAccessStreamAsync(ct);
            }
        }
        catch { }

        try
        {
            if (await GetCachedImageStreamAsync(imageSource, outputStream, ct) is { } cachedImage) { return cachedImage; }
        }
        catch { }

        try
        {
            if (imageSource.StorageItem is StorageFolder folder
                && await GetFolderCoverFileAsync(folder, ct) is { } coverImageFile)
            {
                return await EnsureGetImageStreamAsync(new StorageItemImageSource(coverImageFile), outputStream, imageQuality, ct);
            }
        }
        catch { }

        if (_folderListingSettings.ThumbnailImageCacheMode is ThumbnailImageCacheMode.OnlyGenerateCacheIfFsThumbnailImageAsIcon
            or ThumbnailImageCacheMode.NeverGenerateCache)
        {
            try
            {
                if (await GetImageStreamFromFileSystemAsync(imageSource, true, ct) is { } fsImageStream)
                {
                    return fsImageStream;
                }
            }
            catch { }
        }

        // ロックしないと画像アーカイブの多重読み込みでメモリ使用量が5GBをゆうに越える
        try
        {
            using (await _renderLock.LockAsync(ct))
            {
                var stream = await Task.Run(async () => await GetImageStreamAsync(imageSource, outputStream, imageQuality, ct), ct);
                if (stream != null && stream.Length != 0
                    && _folderListingSettings.ThumbnailImageCacheMode is not ThumbnailImageCacheMode.NeverGenerateCache)
                {
                    UploadWithRetry(GetId(imageSource), imageSource.Name, stream);
                }
                return stream?.AsRandomAccessStream();
            }
        }
        catch { }

        return null;
        
    }


    public async ValueTask<IRandomAccessStream?> GetCachedImageStreamAsync(IImageSource imageSource, Stream? outputStream = null, CancellationToken ct = default)
    {
        if (imageSource == null) { return null; }        
        var itemId = GetId(imageSource);
        if (await GetThumbnailFromIdAsync(itemId, ct) is not null and var cachedImageStream)
        {
            if (outputStream != null)
            {
                cachedImageStream.CopyTo(outputStream);
                outputStream.Seek(0, SeekOrigin.Begin);
                cachedImageStream.Dispose();
                return outputStream.AsRandomAccessStream();
            }
            else
            {
                return cachedImageStream.AsRandomAccessStream();
            }
        }

        return null;
    }

    async ValueTask<IRandomAccessStream?> GetImageStreamFromFileSystemAsync(IImageSource imageSource, bool skipIfIcon = true, CancellationToken ct = default)
    {
        StorageFile? targetFile = null;
        if (imageSource.StorageItem is StorageFile file
            && (file.IsSupportedImageFile() || file.IsSupportedMovieFile()))
        {
            targetFile = file;            
        }
        else if (imageSource.StorageItem is StorageFolder folder)
        {
            long folderPathHash = unchecked((long)HashHelper.CalculateFNV1a64(folder.Path));            
            if (_folderCollection.FindById(folderPathHash) is { } entry
                && !string.IsNullOrEmpty(entry.CoverImageName))
            {
                try
                {
                    targetFile = await folder.GetFileAsync(entry.CoverImageName).AsTask(ct);
                }
                catch (FileNotFoundException) { }
            }

            if (targetFile == null)
            {
                targetFile = await GetCoverThumbnailImageAsync(folder, ct);
                if (targetFile != null)
                {
                    entry = new ThumbnilFolderEntry
                    {
                        PathHash = folderPathHash,
                        CoverImageName = targetFile.Name
                    };
                    _folderCollection.Upsert(entry);
                }
            }
        }
        

        if (targetFile != null)
        {
            var image = await targetFile.GetThumbnailAsync(ThumbnailMode.SingleItem).AsTask(ct);
            if (skipIfIcon && image.Type == ThumbnailType.Icon)
            {
                image.Dispose();
                return null;
            }
            else
            {
                var itemId = ToId(targetFile);
                SetThumbnailSize_Internal(itemId, image.OriginalWidth, image.OriginalHeight);
                return image;
            }
        }
        else { return null; }
    }    

    async ValueTask<StorageFile?> GetFolderCoverFileAsync(StorageFolder folder, CancellationToken ct)
    {
        StorageFile? targetFile = null;
        long folderPathHash = unchecked((long)HashHelper.CalculateFNV1a64(folder.Path));
        if (_folderCollection.FindById(folderPathHash) is { } entry
            && !string.IsNullOrEmpty(entry.CoverImageName))
        {
            try
            {
                targetFile = await folder.GetFileAsync(entry.CoverImageName);
            }
            catch (FileNotFoundException) { }
        }

        if (targetFile == null)
        {
            targetFile = await GetCoverThumbnailImageAsync(folder, ct);
            if (targetFile != null)
            {
                entry = new ThumbnilFolderEntry
                {
                    PathHash = folderPathHash,
                    CoverImageName = targetFile.Name
                };
                _folderCollection.Upsert(entry);
            }
        }

        return targetFile;
    }

    // Note: Task.Run(async () => await SomeValueTaskMethod()) の形になるとリリースビルドでクラッシュする
    public async ValueTask<Stream?> GetImageStreamAsync(IImageSource imageSource, Stream? outputStream = null, float imageQuality = 1f, CancellationToken ct = default)
    {
        if (imageSource == null) { return null; }

        var itemId = GetId(imageSource);        
        try
        {
            if (imageSource.StorageItem is StorageFolder folder)
            {
                var targetFile = await GetFolderCoverFileAsync(folder, ct);
                outputStream ??= new MemoryStream();                
                if (targetFile != null
                    && await GenerateThumbnailImageToStreamAsync(targetFile, outputStream, imageQuality, EncodingForFolderOrArchiveFileThumbnailBitmap, ct))
                {
                    return outputStream;
                }
            }   
            else if (imageSource is StorageItemImageSource && imageSource.StorageItem is StorageFile file
                && (file.IsSupportedMangaFile() || file.IsSupportedEBookFile() || file.IsSupportedMovieFile()))
            {
                outputStream ??= new MemoryStream();
                if (await GenerateThumbnailImageToStreamAsync(file, outputStream, imageQuality, EncodingForFolderOrArchiveFileThumbnailBitmap, ct))
                {
                    return outputStream;
                }
            }
            else if (imageSource is AlbamItemImageSource albamItemImageSource)
            {
                return await GetImageStreamAsync(albamItemImageSource.InnerImageSource, outputStream, imageQuality, ct);
            }
            else if (imageSource is AlbamImageSource albamImageSource)
            {
                var sampleImageSource = await albamImageSource.GetSampleImageSourceAsync(ct);
                if (sampleImageSource == null) { return null; }
                return await GetImageStreamAsync(sampleImageSource, outputStream, imageQuality, ct);
            }
            else
            {
                outputStream ??= new MemoryStream();
                var stream = outputStream;
                if (await imageSource.TryGetSizedImageStreamAsync(200, stream, ct) is { } size)
                {
                    // サムネイルサイズ情報を記録                                
                    SetThumbnailSize_Internal(itemId, (uint)size.Width, (uint)size.Height);
                    return outputStream;
                }
                else
                {
                    await TranscodeThumbnailImageToStreamAsync(
                        imageSource.Path, 
                        async () => await imageSource.GetImageStreamAsync(ct),
                        outputStream,
                        imageQuality,
                        EncodingForFolderOrArchiveFileThumbnailBitmap, 
                        ct);
                    return outputStream;
                }
            }

            outputStream?.Dispose();
            return null;
        }
        catch
        {
            outputStream?.Dispose();
            throw;
        }        
    }

    public async Task ResetFolderThumbnailImageAsync(IImageSource folderImageSource, CancellationToken ct = default)
    {
        if (folderImageSource.StorageItem is StorageFolder folder)
        {
            long folderPathHash = unchecked((long)HashHelper.CalculateFNV1a64(folder.Path));
            var entry = _folderCollection.FindById(folderPathHash);
            if (entry != null) 
            {
                entry.CoverImageName = "";
                _folderCollection.Update(entry);
            }
            _thumbnailImageInfoRepository.DeleteItem(folder.Path);
            var id = ToId(folder);
            if (TryGetThumbnailInsideId(id, out var insideId) is false) { return; }
            using (await _fileReadWriteLock.LockAsync(CancellationToken.None))
                if (_thumbnailDb.Exists(insideId))
                {
                    _thumbnailDb.Delete(insideId);
                }
        }
        else if (folderImageSource.StorageItem is StorageFile file)
        {
            _thumbnailImageInfoRepository.DeleteItem(file.Path);
            var id = ToId(file);
            if (TryGetThumbnailInsideId(id, out var insideId) is false) { return; }
            using (await _fileReadWriteLock.LockAsync(CancellationToken.None))
                if (_thumbnailDb.Exists(insideId))
                {
                    _thumbnailDb.Delete(insideId);
                }
        }
    }

    public const string DefaultCoverImageFileName = "cover.jpg";

    public async Task OverwriteParentFolderThumbnailImageAsync(IImageSource childImageSource, Stream? imageStream, StorageFolder? parentFolder, float imageQuality = 1f,  CancellationToken ct = default)
    {
        if (childImageSource is StorageItemImageSource folderItem)
        {
            if (parentFolder == null)
            {
                var folderStorageItem = await _sourceStorageItemsRepository.TryGetStorageItemFromPath(Path.GetDirectoryName(folderItem.Path));
                if (folderStorageItem is not StorageFolder folder) { throw new InvalidOperationException(); }
                parentFolder = folder;
            }

            imageStream ??= await Task.Run(async () => await GetImageStreamAsync(childImageSource, null, imageQuality, ct), ct);
            if (imageStream == null) { throw new InvalidOperationException(); }
            imageStream.Seek(0, SeekOrigin.Begin);
            var coverFile = await parentFolder.CreateFileAsync("cover.jpg", CreationCollisionOption.ReplaceExisting);
            using (imageStream)
            using (var fs = await coverFile.OpenStreamForWriteAsync())
            {
                imageStream.CopyTo(fs);
            }
            
            _folderCollection.Upsert(new ThumbnilFolderEntry
            {
                PathHash = unchecked((long)HashHelper.CalculateFNV1a64(parentFolder.Path)),
                CoverImageName = coverFile.Name,
            });

            _thumbnailImageInfoRepository.DeleteItem(parentFolder.Path);
            var id = ToId(parentFolder);
            if (TryGetThumbnailInsideId(id, out var insideId) is false) { return; }
            using (await _fileReadWriteLock.LockAsync(CancellationToken.None))
                if (_thumbnailDb.Exists(insideId))
                {
                    _thumbnailDb.Delete(insideId);
                }
        }
    }

    public async ValueTask<ThumbnailSize> GetEnsureThumbnailSizeAsync(IImageSource imageSource, CancellationToken ct)
    {
        if (GetCachedThumbnailSize(imageSource) is { } sizeIfCached)
        {
            return sizeIfCached;
        }

        if (imageSource.PreCulcuratedSize is { } size)
        {
            return SetThumbnailSize(imageSource, (uint)size.Width, (uint)size.Height);
        }

        using (var imageStream = await Task.Run(async () => await imageSource.GetImageStreamAsync(ct), ct))
        {
            var imageInfo = SKBitmap.DecodeBounds(imageStream);
            if (imageInfo != SKImageInfo.Empty)
            {
                return SetThumbnailSize(imageSource, (uint)imageInfo.Width, (uint)imageInfo.Height);
            }
        }
        using (var imageStream = await Task.Run(async () => await imageSource.GetImageStreamAsync(ct), ct))
        {
            var decoder = await BitmapDecoder.CreateAsync(imageStream.AsRandomAccessStream()).AsTask(ct).ConfigureAwait(false);
            return SetThumbnailSize(imageSource, (uint)decoder.PixelWidth, (uint)decoder.PixelHeight);
        }        
    }


    public ThumbnailSize? GetCachedThumbnailSize(IImageSource imageSource)
    {
        return _thumbnailImageInfoRepository.TryGetSize(ToId(imageSource.Path));        
    }
    public ThumbnailSize? GetCachedThumbnailSize(string path)
    {
        return _thumbnailImageInfoRepository.TryGetSize(ToId(path));
    }


    public ThumbnailSize SetThumbnailSize(IImageSource imageSource, uint pixelWidth, uint pixelHeight)
    {
        var replacedId = ToId(imageSource.Path);
        var item = SetThumbnailSize_Internal(replacedId, pixelWidth, pixelHeight);
        return new ThumbnailSize()
        {
            Height = item.ImageHeight,
            Width = item.ImageWidth,
            RatioWH = item.RatioWH,
        };
    }

    public ThumbnailSize SetThumbnailSize(string path, uint pixelWidth, uint pixelHeight)
    {
        var replacedId = ToId(path);
        var item = SetThumbnailSize_Internal(replacedId, pixelWidth, pixelHeight);
        return new ThumbnailSize()
        {
            Height = item.ImageHeight,
            Width = item.ImageWidth,
            RatioWH = item.RatioWH,
        };
    }

    private static readonly AsyncLock _imageSizeLock = new AsyncLock(4);

    internal static async Task<(uint Width, uint Height)> ReadImageSizeAsync(StorageFile file, CancellationToken ct)
    {
        using var releaser = await _imageSizeLock.LockAsync(ct);
        (uint Width, uint Height)? size = null;
        try
        {
            size = await Task.Run<(uint Width, uint Height)?>(() =>
            {
                using var handle = file.CreateSafeFileHandle(FileAccess.Read);
                using var stream = new FileStream(handle, FileAccess.Read);
                using var codec = SKCodec.Create(stream);
                if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0) { return null; }
                var info = codec.Info;
                return codec.EncodedOrigin switch
                {
                    SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom
                        => ((uint)info.Height, (uint)info.Width),
                    _ => ((uint)info.Width, (uint)info.Height),
                };
            }, ct);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is COMException || ex is NotSupportedException
            || ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is BadImageFormatException || ex is TypeInitializationException)
        {
            Debug.WriteLine($"SkiaSharp could not read image size for {file.Path}: {ex}");
        }

        ct.ThrowIfCancellationRequested();
        if (size.HasValue)
        {
            return size.Value;
        }

        var properties = await file.Properties.GetImagePropertiesAsync().AsTask(ct);
        ct.ThrowIfCancellationRequested();
        return (properties.Width, properties.Height);
    }

    public async ValueTask<ThumbnailSize?> PrepareThumbnailSizeAsync(StorageFile file, CancellationToken ct)
    {
        var size = await ReadImageSizeAsync(file, ct);
        ct.ThrowIfCancellationRequested();
        return SetThumbnailSize(file.Path, size.Width, size.Height);
    }

    #endregion

    public async Task DeleteAllThumbnailsAsync()
    {
        _thumbnailImageInfoRepository.DeleteAll();

        using (await _fileReadWriteLock.LockAsync(CancellationToken.None))
        {
            foreach (var name in _temporaryDb.GetCollectionNames().ToList())
            {
                _temporaryDb.DropCollection(name);
            }
        }
    }

    public async Task DeleteThumbnailFromPathAsync(string path)
    {
        _thumbnailImageInfoRepository.DeleteItem(path);
        var id = ToId(path);
        if (TryGetThumbnailInsideId(id, out var insideId) is false) { return; }
        using (await _fileReadWriteLock.LockAsync(CancellationToken.None))
            if (_thumbnailDb.Exists(insideId))
            {
                _thumbnailDb.Delete(insideId);
            }
    }

    public async Task DeleteAllThumbnailUnderPathAsync(string path)
    {
        var id = ToId(path);
        _thumbnailImageInfoRepository.DeleteAllUnderPath(id);
        using (await _fileReadWriteLock.LockAsync(CancellationToken.None))
        {
            foreach (var item in _thumbnailDb.Find(x => x.Id.StartsWith(id, StringComparison.Ordinal)).ToArray())
            {                
                _thumbnailDb.Delete(item.Id);
            }
        }
    }


    public async Task FolderChangedAsync(string oldPath, string newPath)
    {
        using (await _fileReadWriteLock.LockAsync(CancellationToken.None))
        {
            var oldPathId = ToId(oldPath);
            if (TryGetThumbnailInsideId(oldPathId, out var insideId) is false) { return; }
            foreach (var oldPathItem in _thumbnailDb.Find(x => x.Id.Equals(insideId, StringComparison.Ordinal)).ToArray())
            {
                using (var memoryStream = new MemoryStream())
                {
                    oldPathItem.CopyTo(memoryStream);
                    _thumbnailDb.Delete(oldPathItem.Id);

                    var newPathId = oldPathItem.Id.Replace(oldPath, newPath);
                    UploadWithRetry(newPathId, oldPathItem.Filename, memoryStream);
                }
            }
        }
    }


    private ValueTask<Stream> GetThumbnailFromIdAsync(string itemId, CancellationToken ct)
    {
        if (TryGetThumbnailInsideId(itemId, out var insideId)
            && _thumbnailDb.Exists(insideId)
            )
        {
            return new (_thumbnailDb.OpenRead(insideId));
        }
        else
        {
            return new ValueTask<Stream>();
        }
    }

    public async ValueTask<Stream> GetFolderThumbnailImageFileAsync(StorageFolder folder, float imageQuality, CancellationToken ct)
    {
        var itemId = ToId(folder);
        if (await GetThumbnailFromIdAsync(itemId, ct) is not null and var cachedFile)
        {
            if (cachedFile is not null && cachedFile.Length > 0)
            {
                return cachedFile;
            }
        }

#if WINDOWS_UWP || WINDOWS_APP_SDK

        var file = await GetCoverThumbnailImageAsync(folder, ct);
        if (file == null) { return Stream.Null; }
        return await GenerateThumbnailImageAsync(file, itemId, imageQuality, EncodingForFolderOrArchiveFileThumbnailBitmap, ct);
#else
        return null;
#endif
    }

    // Note: OrderByDateでは列挙できないフォルダがあるためOrderByNameを指定する
    // https://learn.microsoft.com/ja-jp/uwp/api/windows.storage.search.commonfilequery?view=winrt-28000
    readonly static QueryOptions _coverFileQueryOptions = new QueryOptions(CommonFileQuery.OrderByName, SupportedFileTypesHelper.SupportedImageFileExtensions)
    {
        FolderDepth = FolderDepth.Deep,
        ApplicationSearchFilter = "System.FileName:*cover*"
    };

    readonly static QueryOptions _allSupportedFileQueryOptions = new QueryOptions(CommonFileQuery.OrderByName, SupportedFileTypesHelper.GetAllSupportedFileExtensions()) { FolderDepth = FolderDepth.Deep };

    private async Task<StorageFile?> GetCoverThumbnailImageAsync(StorageFolder folder, CancellationToken ct)
    {
        StorageFile? file = null;
        // タイトルに "cover" を含む画像を優先してサムネイルとして採用する
        var coverFileQuery = folder.CreateFileQueryWithOptions(_coverFileQueryOptions);
        if (await coverFileQuery.GetItemCountAsync().AsTask(ct) >= 1)
        {
            var files = await coverFileQuery.GetFilesAsync(0, 1).AsTask(ct);
            file = files[0];
            Debug.WriteLine(file.Name);
        }

        if (file == null)
        {
            var query = folder.CreateFileQueryWithOptions(_allSupportedFileQueryOptions);
            var files = await query.GetFilesAsync(0, 1).AsTask(ct);
            file = files.ElementAtOrDefault(0);
        }
        return file;
    }

    public async Task<Stream> GetThumbnailImageFromPathAsync(string path, CancellationToken ct)
    {
        var itemId = ToId(path);
        if (await GetThumbnailFromIdAsync(itemId, ct) is not null and var cachedFile)
        {
            return cachedFile;
        }
        else
        {
            return Stream.Null;
        }
    }

    public async ValueTask<Stream?> GetCachedFolderThumbnailImageStreamAsync(string folderPath, CancellationToken ct)
    {
        var itemId = ToFolderId(folderPath);
        var cachedStream = await GetThumbnailFromIdAsync(itemId, ct);
        if (cachedStream is { Length: > 0 })
        {
            return cachedStream;
        }

        cachedStream?.Dispose();
        return null;
    }

    public async Task<Stream?> GetFileThumbnailImageStreamAsync(StorageFile file, float imageQuality, CancellationToken ct)
    {
        var outputStream = new MemoryStream();
        try
        {
            if (SupportedFileTypesHelper.IsSupportedArchiveFileExtension(file.FileType))
            {
                return await GenerateThumbnailImageToStreamAsync(file, outputStream, imageQuality, EncodingForFolderOrArchiveFileThumbnailBitmap, ct) ? outputStream : null;
            }
            else
            {
                return await GenerateThumbnailImageToStreamAsync(file, outputStream, imageQuality, EncodingForImageFileThumbnailBitmap, ct) ? outputStream : null;
            }
        }
        catch
        {
            outputStream.Dispose();
            throw;
        }
    }

    private async ValueTask<Stream> GenerateThumbnailImageAsync(StorageFile file, string itemId, float imageQuality, Action<BitmapDecoder, BitmapEncoder> setupEncoder, CancellationToken ct)
    {
        bool result = false;
        var memoryStream = new MemoryStream();        
        try
        {            
            result = await GenerateThumbnailImageToStreamAsync(file, memoryStream, imageQuality, setupEncoder, ct);

            if (result is false) { return Stream.Null; }

            memoryStream.Seek(0, SeekOrigin.Begin);

            UploadWithRetry(itemId, file.Name, memoryStream);

            memoryStream.Seek(0, SeekOrigin.Begin);
            return memoryStream;
        }
        catch
        {
            memoryStream.Dispose();
            throw;
        }
    }

    private async ValueTask<bool> GenerateThumbnailImageToStreamAsync(StorageFile file, Stream outputStream, float imageQuality, Action<BitmapDecoder, BitmapEncoder> setupEncoder, CancellationToken ct)
    {
        return await (file.FileType.ToLowerInvariant() switch
        {
            SupportedFileTypesHelper.ZipFileType => ZipFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.RarFileType => RarFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.PdfFileType => PdfFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.CbzFileType => ZipFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.CbrFileType => RarFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.SevenZipFileType => SevenZipFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.Cb7FileType => SevenZipFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.TarFileType => TarFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.JpgFileType => ImageFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.JpegFileType => ImageFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.JfifFileType => ImageFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.PngFileType => ImageFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.BmpFileType => ImageFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.GifFileType => ImageFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.TifFileType => ImageFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.TiffFileType => ImageFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.SvgFileType => ImageFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.WebpFileType => ImageFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.AvifFileType => ImageFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.JpegXRFileType => ImageFileThumbnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.EPubFileType => EPubFileThubnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.Movie_Mp4FileType=> FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.Movie_WebMFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.Movie_HevcFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.Movie_MkvFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.Movie_M4vFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.Movie_MovFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.Movie_TsFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.Movie_MTsFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.Movie_M2TsFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.Movie_AviFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.Movie_WmvFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            SupportedFileTypesHelper.Movie_FlvFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct),
            _ => throw new NotSupportedException(file.FileType)
        });
    }

    // see@ https://docs.microsoft.com/ja-jp/windows/win32/wic/jpeg-xr-codec        
    static readonly BitmapPropertySet _jpegPropertySet = new BitmapPropertySet()
    {
        { "ImageQuality", new BitmapTypedValue(0.5d, Windows.Foundation.PropertyType.Single) },
    };

    private async ValueTask TranscodeThumbnailImageToStreamAsync(string path, Func<ValueTask<Stream>> streamOpener, Stream outputStream, float imageQuality, Action<BitmapDecoder, BitmapEncoder> setupEncoder, CancellationToken ct)
    {
        try
        {
            if (path.EndsWith(".gif"))
            {
                using (var inputStream = await streamOpener())
                {
                    inputStream.CopyTo(outputStream);
                    inputStream.Seek(0, SeekOrigin.Begin);
                    var imageInfo = SKBitmap.DecodeBounds(inputStream);
                    if (imageInfo != SKImageInfo.Empty)
                    {
                        SetThumbnailSize(path, imageInfo);
                    }
                }
            }
            else
            {
                using (var inputStream = await streamOpener())
                {
                    if (_folderListingSettings.ThumbnailDecodeType == ThumbnailDecodeMethod.Skia)
                    {
                        if (inputStream.CanSeek)
                        {
                            await TranscodeSkiaAsync(path, inputStream, BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream, setupEncoder, ct);
                        }
                        else
                        {
                            inputStream.CopyTo(outputStream);
                            outputStream.Seek(0, SeekOrigin.Begin);
                            await TranscodeSkiaAsync(path, outputStream, BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream, setupEncoder, ct);
                        }
                    }
                    else if (_folderListingSettings.ThumbnailDecodeType == ThumbnailDecodeMethod.WindowsImageCodec)
                    {
                        if (inputStream.CanSeek)
                        {
                            await TranscodeWindowsImageCodecAsync(path, inputStream.AsRandomAccessStream(), BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream.AsRandomAccessStream(), setupEncoder, ct);
                        }
                        else
                        {
                            inputStream.CopyTo(outputStream);
                            outputStream.Seek(0, SeekOrigin.Begin);
                            await TranscodeWindowsImageCodecAsync(path, outputStream.AsRandomAccessStream(), BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream.AsRandomAccessStream(), setupEncoder, ct);
                        }
                    }
                    else if (_folderListingSettings.ThumbnailDecodeType == ThumbnailDecodeMethod.Win2D)
                    {
                        if (inputStream.CanSeek)
                        {
                            await TranscodeWithWin2DAsync(path, inputStream.AsRandomAccessStream(), BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream, setupEncoder, ct);
                        }
                        else
                        {
                            inputStream.CopyTo(outputStream);
                            outputStream.Seek(0, SeekOrigin.Begin);
                            await TranscodeWithWin2DAsync(path, outputStream.AsRandomAccessStream(), BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream, setupEncoder, ct);
                        }
                    }
                }
            }
        }
        catch (NotSupportedImageFormatException)
        {
            if (_folderListingSettings.ThumbnailDecodeType != ThumbnailDecodeMethod.Skia)
            {
                using (var inputStream = await streamOpener())
                {
                    outputStream.Seek(0, SeekOrigin.Begin);
                    inputStream.CopyTo(outputStream);
                    outputStream.Seek(0, SeekOrigin.Begin);
                    await TranscodeSkiaAsync(path, outputStream, BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream, setupEncoder, ct);
                }
            }
            else
            {
                using (var inputStream = await streamOpener())
                {
                    outputStream.Seek(0, SeekOrigin.Begin);
                    inputStream.CopyTo(outputStream);
                    outputStream.Seek(0, SeekOrigin.Begin);
                    await TranscodeWindowsImageCodecAsync(path, outputStream.AsRandomAccessStream(), BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream.AsRandomAccessStream(), setupEncoder, ct);
                }
            }
        }
        catch (NotSupportedException) // Seek不可な場合
        {
            using (var inputStream = await streamOpener())
            {                
                await RandomAccessStream.CopyAsync(inputStream.AsInputStream(), outputStream.AsOutputStream()).AsTask(ct);
                if (_folderListingSettings.ThumbnailDecodeType == ThumbnailDecodeMethod.Skia)
                {
                    await TranscodeSkiaAsync(path, outputStream, BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream, setupEncoder, ct);
                }
                else if (_folderListingSettings.ThumbnailDecodeType == ThumbnailDecodeMethod.WindowsImageCodec)
                {
                    await TranscodeWindowsImageCodecAsync(path, outputStream.AsRandomAccessStream(), BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream.AsRandomAccessStream(), setupEncoder, ct);
                }
                else if (_folderListingSettings.ThumbnailDecodeType == ThumbnailDecodeMethod.Win2D)
                {
                    await TranscodeWithWin2DAsync(path, outputStream.AsRandomAccessStream(), BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream, setupEncoder, ct);
                }
            }
        }
    }

    private async ValueTask TranscodeThumbnailImageToStreamAsync(string path, Stream stream, Stream outputStream, float imageQuality, Action<BitmapDecoder, BitmapEncoder> setupEncoder, CancellationToken ct)
    {
        try
        {
            if (path.EndsWith(".gif"))
            {
                stream.CopyTo(outputStream);
                stream.Seek(0, SeekOrigin.Begin);
                var imageInfo = SKBitmap.DecodeBounds(stream);
                if (imageInfo != SKImageInfo.Empty)
                {
                    SetThumbnailSize(path, imageInfo);
                }
            }
            else
            {                
                if (_folderListingSettings.ThumbnailDecodeType == ThumbnailDecodeMethod.Skia)
                {
                    if (stream.CanSeek)
                    {
                        await TranscodeSkiaAsync(path, stream, BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream, setupEncoder, ct);
                    }
                    else
                    {
                        stream.CopyTo(outputStream);
                        outputStream.Seek(0, SeekOrigin.Begin);
                        await TranscodeSkiaAsync(path, outputStream, BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream, setupEncoder, ct);
                    }
                }                
                else if (_folderListingSettings.ThumbnailDecodeType == ThumbnailDecodeMethod.WindowsImageCodec)
                {
                    if (stream.CanSeek)
                    {
                        await TranscodeWindowsImageCodecAsync(path, stream.AsRandomAccessStream(), BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream.AsRandomAccessStream(), setupEncoder, ct);
                    }
                    else
                    {
                        stream.CopyTo(outputStream);
                        outputStream.Seek(0, SeekOrigin.Begin);
                        await TranscodeWindowsImageCodecAsync(path, outputStream.AsRandomAccessStream(), BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream.AsRandomAccessStream(), setupEncoder, ct);
                    }
                }
                else if (_folderListingSettings.ThumbnailDecodeType == ThumbnailDecodeMethod.Win2D)
                {
                    if (stream.CanSeek)
                    {
                        await TranscodeWithWin2DAsync(path, stream.AsRandomAccessStream(), BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream, setupEncoder, ct);
                    }
                    else
                    {
                        stream.CopyTo(outputStream);
                        outputStream.Seek(0, SeekOrigin.Begin);
                        await TranscodeWithWin2DAsync(path, outputStream.AsRandomAccessStream(), BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream, setupEncoder, ct);
                    }
                }
            }
        }
        catch (NotSupportedImageFormatException)
        {
            stream.Seek(0, SeekOrigin.Begin);
            if (_folderListingSettings.ThumbnailDecodeType != ThumbnailDecodeMethod.Skia)
            {
                stream.CopyTo(outputStream);
                outputStream.Seek(0, SeekOrigin.Begin);
                await TranscodeSkiaAsync(path, outputStream, BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream, setupEncoder, ct);
            }
            else
            {
                stream.CopyTo(outputStream);
                outputStream.Seek(0, SeekOrigin.Begin);
                await TranscodeWindowsImageCodecAsync(path, outputStream.AsRandomAccessStream(), BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream.AsRandomAccessStream(), setupEncoder, ct);
            }
        }
        catch (NotSupportedException) // Seek不可な場合
        {
            stream.Seek(0, SeekOrigin.Begin);
            await RandomAccessStream.CopyAsync(stream.AsInputStream(), outputStream.AsOutputStream());
            outputStream.Seek(0, SeekOrigin.Begin);
            if (_folderListingSettings.ThumbnailDecodeType == ThumbnailDecodeMethod.Skia)
            {
                await TranscodeSkiaAsync(path, outputStream, BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream, setupEncoder, ct);
            }
            else if (_folderListingSettings.ThumbnailDecodeType == ThumbnailDecodeMethod.WindowsImageCodec)
            {
                await TranscodeWindowsImageCodecAsync(path, outputStream.AsRandomAccessStream(), BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream.AsRandomAccessStream(), setupEncoder, ct);
            }
            else if (_folderListingSettings.ThumbnailDecodeType == ThumbnailDecodeMethod.Win2D)
            {
                await TranscodeWithWin2DAsync(path, outputStream.AsRandomAccessStream(), BitmapEncoder.JpegEncoderId, imageQuality, _jpegPropertySet, outputStream, setupEncoder, ct);
            }
        }
    }

    async ValueTask TranscodeSkiaAsync(string path, Stream stream, Guid encoderId, float imageQuality, BitmapPropertySet propertySet, Stream outputStream, Action<BitmapDecoder, BitmapEncoder> setupEncoder, CancellationToken ct)
    {
        //using var skiaStream = new SKManagedStream(stream);            
        using var bitmap = SKBitmap.Decode(new SKManagedStream(stream, false));

        if (bitmap == null)
            throw new NotSupportedImageFormatException(Path.GetExtension(path));

        // サムネイルサイズ計算
        var scaledSize = CulcThumbnailSize(bitmap.Width, bitmap.Height);

        // SkiaSharpでリサイズ
        using var resizedBitmap = bitmap.Resize(new SKImageInfo((int)scaledSize.Width, (int)scaledSize.Height), SKFilterQuality.High);

        if (resizedBitmap == null)
            throw new Exception("SkiaSharp resize failed.");

        // サムネイルサイズ情報を記録
        var replacedId = ToId(path);
        SetThumbnailSize_Internal(replacedId, (uint)resizedBitmap.Width, (uint)resizedBitmap.Height);        
        Debug.WriteLine($"thumb out <{path}> size: w= {scaledSize.Width} h= {scaledSize.Height}");

        // SKBitmap → SKImage → SKData (エンコード)
        using var image = SKImage.FromBitmap(resizedBitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, (int)(imageQuality * 100));
        
        // SKData → outputStream
        outputStream.SetLength(0);
        data.SaveTo(outputStream);
        //await outputStream.FlushAsync(ct);
        outputStream.Seek(0, SeekOrigin.Begin);
    }


    async Task TranscodeWindowsImageCodecAsync(string path, IRandomAccessStream stream, Guid encoderId, float imageQuality, BitmapPropertySet propertySet, IRandomAccessStream outputStream, Action<BitmapDecoder, BitmapEncoder> setupEncoder, CancellationToken ct)
    {
        // implement ref@ https://gist.github.com/alexsorokoletov/71431e403c0fa55f1b4c942845a3c850            

        try
        {
            var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
            // サムネイルサイズ情報を記録                
            var replacedId = ToId(path);
            SetThumbnailSize_Internal(replacedId, decoder.PixelWidth, decoder.PixelHeight);
            var pixelData = await decoder.GetPixelDataAsync().AsTask(ct).ConfigureAwait(false);
            var detachedPixelData = pixelData.DetachPixelData();
            pixelData = null;
            outputStream.Size = 0;
            propertySet["ImageQuality"] = new BitmapTypedValue(imageQuality, PropertyType.Single);
            var encoder = await BitmapEncoder.CreateAsync(encoderId, outputStream, propertySet).AsTask().ConfigureAwait(false);
            setupEncoder(decoder, encoder);
            encoder.SetPixelData(decoder.BitmapPixelFormat, decoder.BitmapAlphaMode, decoder.OrientedPixelWidth, decoder.OrientedPixelHeight, decoder.DpiX, decoder.DpiY, detachedPixelData);
            await encoder.FlushAsync().AsTask(ct).ConfigureAwait(false);
            await outputStream.FlushAsync().AsTask(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex.HResult == -1072868846)
        {
            throw new NotSupportedImageFormatException(Path.GetExtension(path));
        }
        catch (COMException)
        {
            throw new NotSupportedImageFormatException(Path.GetExtension(path));
        }        
    }

    async Task TranscodeWithWin2DAsync(string path, IRandomAccessStream stream, Guid encoderId, float imageQuality, BitmapPropertySet propertySet, Stream outputStream, Action<BitmapDecoder, BitmapEncoder> setupEncoder, CancellationToken ct)
    {
        try
        {
            using var bitmap = await CanvasBitmap.LoadAsync(_canvasDevice, stream).AsTask(ct);
            var scaledSize = CulcThumbnailSize((int)bitmap.Size.Width, (int)bitmap.Size.Height);
            using var canvas = new CanvasRenderTarget(bitmap, (float)scaledSize.Width, (float)scaledSize.Height);
            using (var ds = canvas.CreateDrawingSession())
            {
                float ratio = scaledSize.Width > scaledSize.Height
                    ? scaledSize.Width / (float)bitmap.Size.Width
                    : scaledSize.Height / (float)bitmap.Size.Height;
                ds.Transform = Matrix3x2.CreateScale(ratio);
                ds.Blend = CanvasBlend.Copy;
                ds.Antialiasing = CanvasAntialiasing.Aliased;
                ds.DrawImage(bitmap, 0, 0, new Rect(new Windows.Foundation.Point(), bitmap.Size), 1, CanvasImageInterpolation.HighQualityCubic);
            }

            // サムネイルサイズ情報を記録                
            var replacedId = ToId(path);
            SetThumbnailSize_Internal(replacedId, (uint)scaledSize.Width, (uint)scaledSize.Height);
            outputStream.SetLength(0);
            await canvas.SaveAsync(outputStream.AsRandomAccessStream(), CanvasBitmapFileFormat.Jpeg, imageQuality).AsTask(ct);
            outputStream.Seek(0, SeekOrigin.Begin);
        }
        catch (Exception ex) when (ex.HResult == -1072868846)
        {
            throw new NotSupportedImageFormatException(Path.GetExtension(path));
        }
    }


    private async ValueTask<bool> ImageFileThumbnailImageWriteToStreamAsync(StorageFile file, Stream outputStream, float imageQuality, CancellationToken ct)
    {
        await TranscodeThumbnailImageToStreamAsync(file.Path, () => new (new FileStream(file.CreateSafeFileHandle(FileAccess.Read), FileAccess.Read)), outputStream, imageQuality, EncodingForImageFileThumbnailBitmap, ct);
        return true;
    }


    static readonly Regex _coverFileNameRegex = new Regex("cover", RegexOptions.IgnoreCase);
    private async ValueTask<bool> ZipFileThumbnailImageWriteToStreamAsync(StorageFile file, Stream outputStream, float imageQuality, CancellationToken ct)
    {
        using (var fileHandle = file.CreateSafeFileHandle(FileAccess.Read))
        using (var fileStream = new FileStream(fileHandle, FileAccess.Read))
        using (var zipArchive = new ZipArchive(fileStream))
        {
            ct.ThrowIfCancellationRequested();

            if ((zipArchive.Entries.FirstOrDefault(x => _coverFileNameRegex.IsMatch(x.Name) && SupportedFileTypesHelper.IsSupportedImageFileExtension(x.Name))
                ?? zipArchive.Entries.FirstOrDefault(x => SupportedFileTypesHelper.IsSupportedImageFileExtension(x.Name))) is { } entry)
            {
                await TranscodeThumbnailImageToStreamAsync(file.Path, () => new(entry.Open()), outputStream, imageQuality, EncodingForFolderOrArchiveFileThumbnailBitmap, ct);
                return true;
            }
            else { return false; }
        }
    }

    private async ValueTask<bool> RarFileThumbnailImageWriteToStreamAsync(StorageFile file, Stream outputStream, float imageQuality, CancellationToken ct)
    {
        using (var fileHandle = file.CreateSafeFileHandle(FileAccess.Read))
        using (var fileStream = new FileStream(fileHandle, FileAccess.Read))
        using (var rarArchive = RarArchive.OpenArchive(fileStream))
        {
            if (FindRarThumbnailEntry(rarArchive.Entries, x => x.Key, _folderListingSettings.RarThumbnailSearchLimit, ct) is RarArchiveEntry entry)
            {
                await TranscodeThumbnailImageToStreamAsync(file.Path, () => new(entry.OpenEntryStream()), outputStream, imageQuality, EncodingForFolderOrArchiveFileThumbnailBitmap, ct);
                return true;
            }
            else { return false; }
        }
    }

    internal static T? FindRarThumbnailEntry<T>(IEnumerable<T> entries, Func<T, string> getKey, int limit, CancellationToken ct) where T : class
    {
        T? firstImage = null;
        ct.ThrowIfCancellationRequested();
        using var enumerator = entries.GetEnumerator();
        for (var i = 0; i < limit; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (!enumerator.MoveNext()) { break; }
            var entry = enumerator.Current;
            var key = getKey(entry);
            if (SupportedFileTypesHelper.IsSupportedImageFileExtension(key))
            {
                if (_coverFileNameRegex.IsMatch(key)) { return entry; }
                firstImage ??= entry;
            }
        }
        return firstImage;
    }

    private async ValueTask<bool> SevenZipFileThumbnailImageWriteToStreamAsync(StorageFile file, Stream outputStream, float imageQuality, CancellationToken ct)
    {
        using (var fileHandle = file.CreateSafeFileHandle(FileAccess.Read))
        using (var fileStream = new FileStream(fileHandle, FileAccess.Read))
        using (var archive = SevenZipArchive.OpenArchive(fileStream))
        {
            if ((archive.Entries.FirstOrDefault(x => _coverFileNameRegex.IsMatch(x.Key) && SupportedFileTypesHelper.IsSupportedImageFileExtension(x.Key))
                ?? archive.Entries.FirstOrDefault(x => SupportedFileTypesHelper.IsSupportedImageFileExtension(x.Key))) is SevenZipArchiveEntry entry)
            {
                await TranscodeThumbnailImageToStreamAsync(file.Path, () => new(entry.OpenEntryStream()), outputStream, imageQuality, EncodingForFolderOrArchiveFileThumbnailBitmap, ct);
                return true;
            }
            else { return false; }
        }
    }

    private async ValueTask<bool> TarFileThumbnailImageWriteToStreamAsync(StorageFile file, Stream outputStream, float imageQuality, CancellationToken ct)
    {
        using (var fileHandle = file.CreateSafeFileHandle(FileAccess.Read))
        using (var fileStream = new FileStream(fileHandle, FileAccess.Read))
        using (var archive = TarArchive.OpenArchive(fileStream))
        {
            if ((archive.Entries.FirstOrDefault(x => _coverFileNameRegex.IsMatch(x.Key) && SupportedFileTypesHelper.IsSupportedImageFileExtension(x.Key))
                ?? archive.Entries.FirstOrDefault(x => SupportedFileTypesHelper.IsSupportedImageFileExtension(x.Key))) is TarArchiveEntry entry)
            {
                await TranscodeThumbnailImageToStreamAsync(file.Path, () => new(entry.OpenEntryStream()), outputStream, imageQuality, EncodingForFolderOrArchiveFileThumbnailBitmap, ct);
                return true;
            }
            else { return false; }
        }
    }

    private async ValueTask<bool> PdfFileThumbnailImageWriteToStreamAsync(StorageFile file, Stream outputStream, float imageQuality, CancellationToken ct)
    {
        using var pdfStream = await file.OpenStreamForReadAsync();
        using var image = PDFtoImage.Conversion.ToImage(pdfStream, options: new PDFtoImage.RenderOptions()
        {
            Dpi = 96,
            Width = (int)_folderListingSettings.FolderItemThumbnailImageSize.Width,
            WithAspectRatio = true,
        });

        var replacedId = ToId(file.Path);
        SetThumbnailSize_Internal(replacedId, (uint)image.Width, (uint)image.Height);
        image.Encode(outputStream, SKEncodedImageFormat.Png, 100);
        return true;
    }

    private async ValueTask<bool> EPubFileThubnailImageWriteToStreamAsync(StorageFile file, Stream outputStream, float imageQuality, CancellationToken ct)
    {
        using var fileHandle = file.CreateSafeFileHandle(FileAccess.Read);
        using var fileStream = new FileStream(fileHandle, FileAccess.Read);
        var epubBook = await EpubReader.OpenBookAsync(fileStream);
        
        if (await epubBook.ReadCoverAsync() is not null and var coverBytes)
        {
            await TranscodeThumbnailImageToStreamAsync(file.Path, () => new(new MemoryStream(coverBytes)), outputStream, imageQuality, EncodingForFolderOrArchiveFileThumbnailBitmap, ct);
            return true;
        }
        else if (epubBook.Content.Images.Local.Any())
        {
            var firstImage = epubBook.Content.Images.Local.First();
            var bytes = await firstImage.ReadContentAsync();
            await TranscodeThumbnailImageToStreamAsync(file.Path, () => new(new MemoryStream(bytes)), outputStream, imageQuality, EncodingForFolderOrArchiveFileThumbnailBitmap, ct);
            return true;
        }
        else
        {
            return false;
        }
    }
    
    private async ValueTask<bool> Fallback_MediaCompositionMovieFileThubnailImageWriteToStreamAsync(StorageFile file, Stream outputStream, float imageQuality, CancellationToken ct)
    {
        uint requestedSize = 200; // 要求するピクセルサイズ（長辺）
        var clip = await MediaClip.CreateFromFileAsync(file);
        var mc = new MediaComposition();
        mc.Clips.Add(clip);

        await TranscodeThumbnailImageToStreamAsync(file.Path, async () =>
        {
            return (await mc.GetThumbnailAsync(TimeSpan.FromSeconds(3), (int)requestedSize, 0, VideoFramePrecision.NearestKeyFrame)).AsStreamForRead();
        }, outputStream, imageQuality, EncodingForFolderOrArchiveFileThumbnailBitmap, ct);
        return true;
    }
    private async ValueTask<bool> FFMpeg_MovieFileThubnailImageWriteToStreamAsync(StorageFile file, Stream outputStream, float imageQuality, CancellationToken ct)
    {
        // 1. サムネイルの取得設定
        // ThumbnailMode.Videos を指定することで、動画に最適なサムネイルを取得します
        uint requestedSize = 200; // 要求するピクセルサイズ（長辺）

        //if (GetThumbnailGenerationStatus(fg.CurrentVideoStream.CodecName) == ThumbnailGenerationStatus.Failed)
        //{
        //    using var thumb = await file.GetScaledImageAsThumbnailAsync(ThumbnailMode.VideosView);
        //    await RandomAccessStream.CopyAsync(thumb, outputStream.AsOutputStream());
        //    return true;
        //}
        //else
        {
            using CancellationTokenSource cts = new CancellationTokenSource(3000);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, ct);
            var linkedCt = linkedCts.Token;
            try
            {
                using var fileStream = await file.OpenReadAsync().AsTask(ct).ConfigureAwait(false);
                using var fg = await FrameGrabber.CreateFromStreamAsync(fileStream).AsTask(ct).ConfigureAwait(false);                
                var video = fg.CurrentVideoStream;
                if (video.DisplayAspectRatio > 1)
                {
                    fg.DecodePixelHeight = (int)(requestedSize * _folderListingSettings.FolderItemThumbnailQuality);
                    fg.DecodePixelWidth = (int)(requestedSize * video.DisplayAspectRatio * _folderListingSettings.FolderItemThumbnailQuality);
                }
                else
                {
                    fg.DecodePixelHeight = (int)(requestedSize * (1 / video.DisplayAspectRatio) * _folderListingSettings.FolderItemThumbnailQuality);
                    fg.DecodePixelWidth = (int)(requestedSize * _folderListingSettings.FolderItemThumbnailQuality);
                }
                using var frame = await fg.ExtractVideoFrameAsync(TimeSpan.FromSeconds(10)).AsTask(linkedCt).ConfigureAwait(false);
                if (frame.Timestamp > fg.Duration)
                {
                    throw new InvalidOperationException();
                }
                await frame.EncodeAsJpegAsync(outputStream.AsRandomAccessStream()).AsTask(linkedCt).ConfigureAwait(false);
            }
            catch
            {
                await Fallback_MediaCompositionMovieFileThubnailImageWriteToStreamAsync(file, outputStream, imageQuality, ct);
            }

            return true;
        }
    }



    #region Thumbnail Size

    public ThumbnailSize? GetThumbnailOriginalSize(IStorageItem file)
    {
        return _thumbnailImageInfoRepository.TryGetSize(ToId(file.Path));
    }

    public ThumbnailSize? GetThumbnailOriginalSize(string path)
    {
        return _thumbnailImageInfoRepository.TryGetSize(ToId(path));
    }

    public ThumbnailSize? GetThumbnailOriginalSize(StorageFile file, IArchiveEntry archiveEntry)
    {
        return _thumbnailImageInfoRepository.TryGetSize(ToId(GetArchiveEntryPath(file, archiveEntry)));
    }


    public ThumbnailSize SetThumbnailSize(string path, BitmapImage image)
    {
        var replacedId = ToId(path);
        var item = SetThumbnailSize_Internal(replacedId, (uint)image.PixelWidth, (uint)image.PixelHeight);
        return new ThumbnailSize()
        {
            Height = item.ImageHeight,
            Width = item.ImageWidth,
            RatioWH = item.RatioWH,
        };
    }

    private ThumbnailSize SetThumbnailSize(string path, SKImageInfo imageInfo)
    {
        var replacedId = ToId(path);
        var item = SetThumbnailSize_Internal(replacedId, (uint)imageInfo.Width, (uint)imageInfo.Height);
        return new ThumbnailSize()
        {
            Height = item.ImageHeight,
            Width = item.ImageWidth,
            RatioWH = item.RatioWH,
        };
    }


    public class ThumbnailImageInfo
    {
        [BsonId]
        public long PathHash { get; set; } = 0;

        [BsonField]
        public string Path { get; set; } = "";

        [BsonField]
        public uint ImageWidth { get; set; }

        [BsonField]
        public uint ImageHeight { get; set; }

        [BsonField]
        public float RatioWH { get; set; }
    }

    private class ThumbnailImageInfoRepository : LiteDBServiceBase<ThumbnailImageInfo>
    {
        public ThumbnailImageInfoRepository(ILiteDatabase liteDatabase) : base(liteDatabase)
        {
            _collection.EnsureIndex(x => x.Path);
            if (_collection.EnsureIndex(x => x.PathHash))
            {
                foreach (var item in _collection.Query().ForUpdate().ToEnumerable())
                {
                    item.PathHash = unchecked((long)HashHelper.CalculateFNV1a64(item.Path));
                    _collection.Update(item);
                }
            }
        }


        public ThumbnailSize? TryGetSize(string path)
        {
            try
            {
                long hash = unchecked((long)HashHelper.CalculateFNV1a64(path));
                var thumbInfo = _collection.FindById(hash);
                //Debug.WriteLine(path);
                if (thumbInfo is not null)
                {
                    if (thumbInfo.RatioWH == 0)
                    {
                        thumbInfo.RatioWH = thumbInfo.ImageWidth / (float)thumbInfo.ImageHeight;
                        _collection.Update(thumbInfo);
                    }

                    return new ThumbnailSize()
                    {
                        Width = thumbInfo.ImageWidth,
                        Height = thumbInfo.ImageHeight,
                        RatioWH = thumbInfo.RatioWH,
                    };
                }
                else
                {
                    return default;
                }
            }
            catch (LiteDB.LiteException liteEx)
            {
                return default; 
            }
        }

        public ThumbnailSize GetSize(string path)
        {
            return TryGetSize(path) ?? throw new InvalidOperationException();
        }


        public int DeleteAll()
        {
            return _collection.DeleteAll();
        }

        public int DeleteAllUnderPath(string path)
        {
            return _collection.DeleteMany(x => path.StartsWith(x.Path, StringComparison.Ordinal));
        }
    }


    #endregion



    public class ThumbnailGenerationIssueEntry
    {
        [BsonId]
        public string CodecName { get; set; }

        public ThumbnailGenerationStatus Status { get; set; } = ThumbnailGenerationStatus.NotChecked;
    }

    public enum ThumbnailGenerationStatus
    {
        NotChecked,
        ProgressChecking,
        Checked_FFmpeg,
        Checked_MediaComposition,
        Failed,
    }

    public ThumbnailGenerationIssueEntry GetEnsureThumbnailGenerationIssueEntry(string codecName)
    {
        Guard.IsNotNullOrWhiteSpace(codecName);
        var entry = _thumnailGenerationIssueCollection.FindById(codecName);
        if (entry == null)
        {
            entry = new ThumbnailGenerationIssueEntry() { CodecName = codecName };
        }
        return entry;
    }

    public ThumbnailGenerationStatus GetThumbnailGenerationStatus(string codecName)
    {
        var entry = _thumnailGenerationIssueCollection.FindById(codecName);
        return entry?.Status ?? ThumbnailGenerationStatus.NotChecked;
    }

    public void SetThumbnailGenerationProgress(string codecName)
    {
        var entry = GetEnsureThumbnailGenerationIssueEntry(codecName);
        entry.Status = ThumbnailGenerationStatus.ProgressChecking;
        _thumnailGenerationIssueCollection.Upsert(entry);
    }

    public void SetThumbnailGenerationCheckedFFmpeg(string codecName)
    {
        var entry = GetEnsureThumbnailGenerationIssueEntry(codecName);
        entry.Status = ThumbnailGenerationStatus.Checked_FFmpeg;
        _thumnailGenerationIssueCollection.Upsert(entry);
    }

    public void SetThumbnailGenerationCheckedMediaComposition(string codecName)
    {
        var entry = GetEnsureThumbnailGenerationIssueEntry(codecName);
        entry.Status = ThumbnailGenerationStatus.Checked_MediaComposition;
        _thumnailGenerationIssueCollection.Upsert(entry);
    }


    public ThumbnailGenerationStatus GetThumbanilGenerationStatusIfProgressAsFailed(string codecName, out bool nowFailed)
    {
        var entry = GetEnsureThumbnailGenerationIssueEntry(codecName);
        nowFailed = false;
        if (entry == null) 
        {
            return ThumbnailGenerationStatus.NotChecked; 
        }
        if (entry.Status == ThumbnailGenerationStatus.ProgressChecking)
        {
            nowFailed = true;
            entry.Status = ThumbnailGenerationStatus.Failed;
            _thumnailGenerationIssueCollection.Upsert(entry);
        }
        return entry.Status;
    }

    public void ThumbnailGenerationFailed(string codecName)
    {
        var entry = GetEnsureThumbnailGenerationIssueEntry(codecName);
        entry.Status= ThumbnailGenerationStatus.Failed;
        _thumnailGenerationIssueCollection.Upsert(entry);
    }

    public void ClearThumbnailGenerationIssue(string codecName)
    {
        _thumnailGenerationIssueCollection.Delete(codecName);
    }


    #region Secondary Tile

    public const string SecondaryTileThumbnailSaveFolderName = "SecondaryTile";
    static StorageFolder? _secondaryTileThumbnailFolder;
    public static async ValueTask<StorageFolder> GetSecondaryTileThumbnailFolderAsync()
    {
        return _secondaryTileThumbnailFolder ??= await ApplicationData.Current.LocalFolder.CreateFolderAsync(SecondaryTileThumbnailSaveFolderName, CreationCollisionOption.OpenIfExists);
    }


    public async Task SecondaryThumbnailDeleteNotExist(IEnumerable<string> tileIdList)
    {
        await Task.Run(async () =>
        {
            var thumbnailFolder = await GetSecondaryTileThumbnailFolderAsync();
            var existTileIdHashSet = tileIdList.ToHashSet();

            var folders = await thumbnailFolder.GetFoldersAsync();
            var deletedTileFolders = folders.Where(x => existTileIdHashSet.Contains(x.Name) is false);
            foreach (var folder in deletedTileFolders)
            {
                await folder.DeleteAsync(StorageDeleteOption.PermanentDelete);
                Debug.WriteLine("delete secondary tile thumbnail: " + folder.Name);
            }
        });
    }

    public Task<GenerateSecondaryTileThumbnailResult?> GenerateSecondaryThumbnailImageAsync(IStorageItem storageItem, string tileId, CancellationToken ct)
    {
        if (storageItem is StorageFolder folder)
        {
            return GenerateSecondaryThumbnailImageAsync(folder, tileId, ct);
        }
        else if (storageItem is StorageFile file)
        {
            return GenerateSecondaryThumbnailImageAsync(file, tileId, ct);
        }
        else
        {
            throw new NotSupportedException();
        }
    }

    public async Task<GenerateSecondaryTileThumbnailResult?> GenerateSecondaryThumbnailImageAsync(StorageFolder folder, string tileId, CancellationToken ct)
    {
#if WINDOWS_UWP || WINDOWS_APP_SDK
        var query = folder.CreateFileQueryWithOptions(new QueryOptions(CommonFileQuery.OrderByName, SupportedFileTypesHelper.GetAllSupportedFileExtensions()) { FolderDepth = FolderDepth.Deep });
        var count = await query.GetItemCountAsync().AsTask(ct);

        if (count == 0) { return null; }

        var files = await query.GetFilesAsync(0, 1).AsTask(ct);
        return await GenerateSecondaryThumbnailImageAsync(files[0], tileId, ct);
#endif
    }

    private async Task<GenerateSecondaryTileThumbnailResult?> GenerateSecondaryThumbnailImageAsync(StorageFile file, string tileId, float imageQuality, CancellationToken ct)
    {
        var thumbnailFolder = await GetSecondaryTileThumbnailFolderAsync();
        var itemFolder = await thumbnailFolder.CreateFolderAsync(tileId, CreationCollisionOption.ReplaceExisting);
        var wideThumbFile = await itemFolder.CreateFileAsync("thumb310x150.png", CreationCollisionOption.ReplaceExisting);
        var square310ThumbFile = await itemFolder.CreateFileAsync("thumb310x310.png", CreationCollisionOption.ReplaceExisting);
        var square150ThumbFile = await itemFolder.CreateFileAsync("thumb150x150.png", CreationCollisionOption.ReplaceExisting);


        try
        {
            using var stream = new MemoryStream();
            var result = await (file.FileType.ToLowerInvariant() switch
            {
                SupportedFileTypesHelper.ZipFileType => ZipFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.RarFileType => RarFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.PdfFileType => PdfFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.JpgFileType => ImageFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.JpegFileType => ImageFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.JfifFileType => ImageFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.PngFileType => ImageFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.BmpFileType => ImageFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.GifFileType => ImageFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.TifFileType => ImageFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.TiffFileType => ImageFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.SvgFileType => ImageFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.WebpFileType => ImageFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.AvifFileType => ImageFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.JpegXRFileType => ImageFileThumbnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.EPubFileType => EPubFileThubnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.Movie_Mp4FileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.Movie_WebMFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.Movie_HevcFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.Movie_MkvFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.Movie_M4vFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.Movie_MovFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.Movie_TsFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.Movie_MTsFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.Movie_M2TsFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.Movie_AviFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.Movie_WmvFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                SupportedFileTypesHelper.Movie_FlvFileType => FFMpeg_MovieFileThubnailImageWriteToStreamAsync(file, stream, imageQuality, ct),
                _ => throw new NotSupportedException(file.FileType)
            });

            if (!result) { return null; }
            using (stream)
            {
                (StorageFile file, int width, int height)[] items = new[]
                {
                    (wideThumbFile, 310, 150),
                    (square310ThumbFile, 310, 310),
                    (square150ThumbFile, 150, 150),
                };

                var decoder = await BitmapDecoder.CreateAsync(stream.AsRandomAccessStream());
                using (var memStream = new MemoryStream().AsRandomAccessStream())
                {
                    foreach (var item in items)
                    {
                        memStream.Seek(0);
                        var encoder = await BitmapEncoder.CreateForTranscodingAsync(memStream, decoder);
                        encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
                        if (decoder.PixelWidth < decoder.PixelHeight)
                        {
                            // 幅に合わせて高さをスケールさせる
                            // 縦長の場合に使用
                            var ratio = (float)item.width / decoder.PixelWidth;
                            encoder.BitmapTransform.ScaledWidth = (uint)item.width;
                            encoder.BitmapTransform.ScaledHeight = (uint)(decoder.PixelHeight * ratio);
                            // 一部で失敗するケースがあったのでコメントアウト
                            //encoder.BitmapTransform.Bounds = new BitmapBounds() { X = 0, Y = 0, Width = (uint)item.width, Height = (uint)item.height };
                        }
                        else
                        {
                            // 高さに合わせて幅をスケールさせる
                            // 横長の場合に使用
                            var ratio = (float)item.height / decoder.PixelHeight;
                            encoder.BitmapTransform.ScaledWidth = (uint)(decoder.PixelWidth * ratio);
                            encoder.BitmapTransform.ScaledHeight = (uint)item.height;
                            // 一部で失敗するケースがあったのでコメントアウト
                            //encoder.BitmapTransform.Bounds = new BitmapBounds() { X = 0, Y = 0, Width = (uint)item.width, Height = (uint)item.height };
                        }
                        await encoder.FlushAsync();
                        memStream.Seek(0);
                        using (var fileStream = await item.file.OpenAsync(FileAccessMode.ReadWrite))
                        {
                            await RandomAccessStream.CopyAsync(memStream, fileStream);
                        }
                    }
                }

                return new GenerateSecondaryTileThumbnailResult(wideThumbFile, square310ThumbFile, square150ThumbFile);
            }
        }
        catch
        {
            await itemFolder.DeleteAsync(StorageDeleteOption.PermanentDelete);
            throw;
        }
    }

    #endregion
}
