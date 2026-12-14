using CommunityToolkit.Diagnostics;
using I18NPortable;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TsubameViewer.Contracts.Services;
using TsubameViewer.Core.Models.SourceFolders;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Search;
using static TsubameViewer.Core.Models.SourceFolders.SourceStorageItemsRepository;

namespace TsubameViewer.Helpers;

internal static class MoveFolderToOhterFolderHelper
{
    private const uint BatchSize = 1000;

    public static bool CanMove(StorageFolder sourceFolder, StorageFolder destFolder)
    {
        Guard.IsNotNull(sourceFolder);
        Guard.IsNotNull(destFolder);

        var sourcePath = Path.GetFullPath(sourceFolder.Path);
        var destPath = Path.GetFullPath(destFolder.Path);
        var targetPath = Path.GetFullPath(Path.Combine(destPath, sourceFolder.Name));

        // 移動先自体、または移動先に作る同名フォルダーが移動元と同じなら、自己移動になる。
        return !string.Equals(sourcePath, destPath, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(sourcePath, targetPath, StringComparison.OrdinalIgnoreCase)
            && !IsDescendantPath(sourcePath, destPath);
    }

    public static Task MoveAsync(
        this StorageFolder sourceFolder,
        StorageFolder destFolder,
        CreationCollisionOption repDirOpt,
        NameCollisionOption repFilesOpt)
    {
        return MoveAsync(sourceFolder, destFolder, repDirOpt, repFilesOpt, CancellationToken.None);
    }

    public static async Task MoveAsync(
        this StorageFolder sourceFolder,
        StorageFolder destFolder,
        CreationCollisionOption repDirOpt,
        NameCollisionOption repFilesOpt,
        CancellationToken cancellationToken)
    {
        Guard.IsNotNull(sourceFolder);
        Guard.IsNotNull(destFolder);

        cancellationToken.ThrowIfCancellationRequested();
        if (!CanMove(sourceFolder, destFolder))
        {
            return;
        }

        var movedFolder = await destFolder
            .CreateFolderAsync(sourceFolder.Name, repDirOpt)
            .AsTask(cancellationToken);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Note: 各アイテムの移動でソース一覧が縮むため startIndex は 0 でよい。BatchSize で分割して移動する。
            var folders = await sourceFolder
                .GetFoldersAsync(CommonFolderQuery.DefaultQuery, 0, BatchSize)
                .AsTask(cancellationToken);

            if (folders.Count == 0)
            {
                break;
            }

            foreach (var folder in folders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await MoveAsync(folder, movedFolder, repDirOpt, repFilesOpt, cancellationToken);
            }

            if (folders.Count < BatchSize)
            {
                break;
            }
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var files = await sourceFolder
                .GetFilesAsync(CommonFileQuery.DefaultQuery, 0, BatchSize)
                .AsTask(cancellationToken);

            if (files.Count == 0)
            {
                break;
            }

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await file
                    .MoveAsync(movedFolder, file.Name, repFilesOpt)
                    .AsTask(cancellationToken);
            }

            if (files.Count < BatchSize)
            {
                break;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if ((await sourceFolder.GetItemsAsync(0, 1).AsTask(cancellationToken)).Count != 0)
        {
            throw new IOException($"The source folder '{sourceFolder.Path}' still contains items after the move.");
        }

        await sourceFolder
            .DeleteAsync(StorageDeleteOption.PermanentDelete)
            .AsTask(cancellationToken);
    }

    private static bool IsDescendantPath(string sourcePath, string destPath)
    {
        if (!destPath.StartsWith(sourcePath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return destPath.Length == sourcePath.Length
            || destPath[sourcePath.Length] is '\\' or '/';
    }
}

#nullable enable annotations
public sealed class StorageWriteAccessHelper
{
    private readonly SourceStorageItemsRepository _sourceStorageItemsRepository;
    private readonly IMessageDialogService _dialogService;
    private readonly ConcurrentDictionary<string, StorageFolder> _grantedFolders = new(StringComparer.OrdinalIgnoreCase);

    public StorageWriteAccessHelper(
        SourceStorageItemsRepository sourceStorageItemsRepository,
        IMessageDialogService dialogService)
    {
        _sourceStorageItemsRepository = sourceStorageItemsRepository;
        _dialogService = dialogService;
    }

    public async Task<bool> RunWithAccessRetryAsync(
        IEnumerable<string> affectedFolderPaths,
        Func<Task> operation,
        Func<StorageWriteAccessGrantSet, Task> retryWithGrantedAccess)
    {
        try
        {
            await operation();
            return true;
        }
        catch (Exception exception) when (IsWriteAccessDenied(exception))
        {
            var grants = await RequestWriteAccessAsync(affectedFolderPaths);
            if (grants == null) { return false; }

            try
            {
                await retryWithGrantedAccess(grants);
                return true;
            }
            catch (Exception retryException) when (IsWriteAccessDenied(retryException))
            {
                await _dialogService.ShowMessageDialogAsync(
                    "StorageWriteAccessRetryFailedMessage".Translate(),
                    "Close".Translate(),
                    "Cancel".Translate(),
                    title: "StorageWriteAccessTitle".Translate());
                return false;
            }
        }
    }

    public async Task<StorageWriteAccessGrantSet?> RequestWriteAccessAsync(IEnumerable<string> affectedFolderPaths)
    {
        var registrations = _sourceStorageItemsRepository.GetParsistantItemsFromCache().ToArray();
        var requestedRoots = new Dictionary<string, (string Path, TokenToPathEntry? Registration)>(StringComparer.OrdinalIgnoreCase);
        foreach (var affectedFolderPath in affectedFolderPaths.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            var registration = registrations
                .Where(entry => IsPathWithin(affectedFolderPath, entry.Path))
                .OrderByDescending(entry => entry.Path.Length)
                .FirstOrDefault();
            var rootPath = registration?.Path ?? affectedFolderPath;
            requestedRoots.TryAdd(rootPath, (rootPath, registration));
        }

        var grants = new StorageWriteAccessGrantSet();
        foreach (var (rootPath, registration) in requestedRoots.Values)
        {
            if (_grantedFolders.TryGetValue(rootPath, out var previouslyGrantedFolder)
                && string.Equals(previouslyGrantedFolder.Path, rootPath, StringComparison.OrdinalIgnoreCase))
            {
                grants.Add(rootPath, previouslyGrantedFolder);
                continue;
            }
            _grantedFolders.TryRemove(rootPath, out _);

            if (!await _dialogService.ShowMessageDialogAsync(
                (registration != null
                    ? "StorageWriteAccessReadOnlyMessage"
                    : "StorageWriteAccessNotGrantedMessage").Translate(),
                "StorageWriteAccessSelectFolder".Translate(),
                "Cancel".Translate(),
                isDefaultAsCancel: true,
                title: "StorageWriteAccessTitle".Translate()))
            {
                return null;
            }

            var picker = new FolderPicker
            {
                ViewMode = PickerViewMode.List,
                SuggestedStartLocation = PickerLocationId.Downloads,
                CommitButtonText = "StorageWriteAccessSelectFolder".Translate(),
            };
            picker.FileTypeFilter.Add("*");
            var selectedFolder = await picker.PickSingleFolderAsync();
            if (selectedFolder == null) { return null; }

            if (!string.Equals(selectedFolder.Path, rootPath, StringComparison.OrdinalIgnoreCase))
            {
                await _dialogService.ShowMessageDialogAsync(
                    "StorageWriteAccessFolderMismatch".Translate(),
                    "Close".Translate(),
                    "Cancel".Translate(),
                    title: "StorageWriteAccessTitle".Translate());
                return null;
            }

            if (registration != null
                && !await _sourceStorageItemsRepository.ReplacePersistantItemAsync(selectedFolder))
            {
                throw new InvalidOperationException($"No persistent folder registration was found for '{rootPath}'.");
            }

            _grantedFolders[rootPath] = selectedFolder;
            grants.Add(rootPath, selectedFolder);
        }

        return grants;
    }

    public Task<bool> MoveItemAsync(
        IStorageItem sourceItem,
        StorageFolder destinationFolder,
        CreationCollisionOption folderCollisionOption,
        NameCollisionOption fileCollisionOption,
        CancellationToken cancellationToken = default)
    {
        var sourceParentPath = Path.GetDirectoryName(sourceItem.Path) ?? sourceItem.Path;
        return RunWithAccessRetryAsync(
            new[] { sourceParentPath, destinationFolder.Path },
            () => MoveItemCoreAsync(sourceItem, destinationFolder, folderCollisionOption, fileCollisionOption, cancellationToken),
            async grants =>
            {
                var writableSource = await grants.GetItemAsync(sourceItem.Path);
                var writableDestination = await grants.GetFolderAsync(destinationFolder.Path);
                await MoveItemCoreAsync(writableSource, writableDestination, folderCollisionOption, fileCollisionOption, cancellationToken);
            });
    }

    public Task<bool> CopyItemAsync(
        IStorageItem sourceItem,
        StorageFolder destinationFolder,
        CancellationToken cancellationToken = default)
    {
        if (sourceItem is StorageFolder sourceFolder
            && !MoveFolderToOhterFolderHelper.CanMove(sourceFolder, destinationFolder))
        {
            throw new InvalidOperationException("A folder cannot be copied into itself or one of its descendants.");
        }

        var sourceParentPath = Path.GetDirectoryName(sourceItem.Path) ?? sourceItem.Path;
        return RunWithAccessRetryAsync(
            new[] { sourceParentPath, destinationFolder.Path },
            () => CopyItemCoreAsync(sourceItem, destinationFolder, cancellationToken),
            async grants =>
            {
                var writableSource = await grants.GetItemAsync(sourceItem.Path);
                var writableDestination = await grants.GetFolderAsync(destinationFolder.Path);
                await CopyItemCoreAsync(writableSource, writableDestination, cancellationToken);
            });
    }

    private static Task MoveItemCoreAsync(
        IStorageItem sourceItem,
        StorageFolder destinationFolder,
        CreationCollisionOption folderCollisionOption,
        NameCollisionOption fileCollisionOption,
        CancellationToken cancellationToken)
    {
        if (sourceItem is StorageFile file)
        {
            return file.MoveAsync(destinationFolder, file.Name, fileCollisionOption).AsTask(cancellationToken);
        }

        if (sourceItem is StorageFolder folder)
        {
            return MoveFolderToOhterFolderHelper.MoveAsync(
                folder,
                destinationFolder,
                folderCollisionOption,
                fileCollisionOption,
                cancellationToken);
        }

        throw new NotSupportedException($"Moving this storage item type is not supported: {sourceItem.GetType().FullName}");
    }

    private static async Task CopyItemCoreAsync(
        IStorageItem sourceItem,
        StorageFolder destinationFolder,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (sourceItem is StorageFile file)
        {
            await file.CopyAsync(destinationFolder, file.Name, NameCollisionOption.FailIfExists).AsTask(cancellationToken);
            return;
        }

        if (sourceItem is StorageFolder sourceFolder)
        {
            var destinationSubfolder = await destinationFolder.CreateFolderAsync(
                sourceFolder.Name,
                CreationCollisionOption.FailIfExists).AsTask(cancellationToken);
            var folders = await sourceFolder.GetFoldersAsync().AsTask(cancellationToken);
            foreach (var childFolder in folders)
            {
                await CopyItemCoreAsync(childFolder, destinationSubfolder, cancellationToken);
            }

            var files = await sourceFolder.GetFilesAsync().AsTask(cancellationToken);
            foreach (var childFile in files)
            {
                await CopyItemCoreAsync(childFile, destinationSubfolder, cancellationToken);
            }

            return;
        }

        throw new NotSupportedException($"Copying this storage item type is not supported: {sourceItem.GetType().FullName}");
    }

    public static bool IsWriteAccessDenied(Exception exception)
    {
        return exception is UnauthorizedAccessException
            || exception.HResult == unchecked((int)0x80070005)
            || exception.HResult == unchecked((int)0x80070013)
            || exception.HResult == -2147018887;
    }

    public static bool IsPathWithin(string path, string folderPath)
    {
        var normalizedFolderPath = folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(path, folderPath, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(normalizedFolderPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class StorageWriteAccessGrantSet
{
    private readonly List<(string Path, StorageFolder Folder)> _grants = new();

    internal void Add(string path, StorageFolder folder)
    {
        _grants.Add((path, folder));
    }

    public async Task<StorageFolder> GetFolderAsync(string path)
    {
        return await GetItemAsync(path) as StorageFolder
            ?? throw new InvalidOperationException($"The folder could not be resolved from the granted access: {path}");
    }

    public async Task<IStorageItem> GetItemAsync(string path)
    {
        var grant = _grants
            .Where(item => StorageWriteAccessHelper.IsPathWithin(path, item.Path))
            .OrderByDescending(item => item.Path.Length)
            .FirstOrDefault();
        if (grant.Folder == null)
        {
            throw new InvalidOperationException($"No writable access was granted for '{path}'.");
        }

        var relativePath = path.Substring(grant.Path.Length);
        return await TsubameViewer.Core.FolderHelper.GetFolderItemFromPath(grant.Folder, relativePath)
            ?? throw new FileNotFoundException($"The item could not be found after updating access: {path}");
    }
}
