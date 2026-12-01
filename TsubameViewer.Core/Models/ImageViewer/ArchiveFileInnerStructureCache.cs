using LiteDB;
using SharpCompress.Archives;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using TsubameViewer.Core.Infrastructure;
using Windows.Storage;

namespace TsubameViewer.Core.Models.ImageViewer;

public sealed class ArchiveFileInnerStructureCache
{
    private const int CurrentStructureVersion = 3;

    public sealed class ArchiveFileInnerSturcture
    {
        [BsonId]
        public string Path { get; set; }

        public int StructureVersion { get; set; }

        public string[] Items { get; set; }

        /// <summary>
        /// ファイルのインデックス。</br>
        /// </summary>
        public int[] FileIndexies { get; set; }

        //public int[] FolderIndexies { get; set; }
        public int[] FileIndexiesSortWithDateTime { get; set; }

        public string RootDirectoryPath { get; set; }

        // 空のフォルダもキーとして保持し、値には画像のインデックスのみを格納する。
        public Dictionary<string, int[]> FilesByFolder { get; set; }
        public Dictionary<string, int> DirectoryEntryIndex { get; set; }
        
        public char FolderPathSeparator { get; set; }


        public string ReplaceSeparateCharIfAltPathSeparateChar(string path)
        {
            if (FolderPathSeparator == System.IO.Path.AltDirectorySeparatorChar)
            {
                return path.Replace(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            }
            else
            {
                return path;
            }
        }
    }

    public sealed record ArchiveFileInnerSturctureItem(string Key, bool IsDirectory);

    private sealed class ArchiveFileInnerStructureCacheRepository : LiteDBServiceBase<ArchiveFileInnerSturcture>
    {
        public ArchiveFileInnerStructureCacheRepository(ILiteDatabase liteDatabase) : base(liteDatabase)
        {
            
        }

        public ArchiveFileInnerSturcture FindById(string path)
        {
            return _collection.FindById(path);
        }

        public int DeleteUnderPath(string path)
        {
            return _collection.DeleteMany(x => x.Path.StartsWith(path, StringComparison.Ordinal));
        }

        public void PathChanged(string oldPath, string newPath)
        {
            var entry = _collection.FindOne(x => x.Path.Equals(oldPath, StringComparison.Ordinal));
            if (entry == null) { return; }
            _collection.Delete(entry.Path);
            Debug.WriteLine($"ArchiveFileInnerSturcture Path changing: {entry.Path}");
            entry.Path = newPath;
            _collection.Upsert(entry);
            Debug.WriteLine($"ArchiveFileInnerSturcture Path changed: {entry.Path}");
        }

    }

    sealed class ArchiveFileLastSizeCache
    {
        [BsonId]
        public string Path { get; set; }

        public ulong Size { get; set; }
    }


    private sealed class ArchiveFileLastSizeCacheRepository : LiteDBServiceBase<ArchiveFileLastSizeCache>
    {
        public ArchiveFileLastSizeCacheRepository(ILiteDatabase liteDatabase) : base(liteDatabase)
        {
            
        }

        public ulong? FindById(string path)
        {
            return _collection.FindById(path)?.Size;
        }

        public int DeleteUnderPath(string path)
        {
            return _collection.DeleteMany(x => x.Path.StartsWith(path, StringComparison.Ordinal));
        }

        public void PathChanged(string oldPath, string newPath)
        {
            var entry = _collection.FindOne(x => x.Path.Equals(oldPath, StringComparison.Ordinal));
            if (entry == null) { return; }
            _collection.Delete(entry.Path);
            Debug.WriteLine($"ArchiveFileLastSizeCache Path changing: {entry.Path}");
            entry.Path = newPath;
            _collection.Upsert(entry);
            Debug.WriteLine($"ArchiveFileLastSizeCache Path changed: {entry.Path}");
        }
    }

    private readonly ArchiveFileInnerStructureCacheRepository _archiveFileInnerStructureCacheRepository;
    private readonly ArchiveFileLastSizeCacheRepository _archiveFileLastSizeCacheRepository;

    public ArchiveFileInnerStructureCache(ILiteDatabase liteDatabase)
    {
        _archiveFileInnerStructureCacheRepository = new ArchiveFileInnerStructureCacheRepository(liteDatabase);
        _archiveFileLastSizeCacheRepository = new ArchiveFileLastSizeCacheRepository(liteDatabase);
    }

    public ArchiveFileInnerSturcture AddOrUpdateStructure(string path, ulong fileSize, IArchive archive, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        List<string> items = new List<string>();
        List<(IArchiveEntry Entry, int Index)> fileIndexies = new();
        Dictionary<string, int> directoryEntryIndex = new(StringComparer.Ordinal);
        Dictionary<string, List<int>> filesByFolder = new(StringComparer.Ordinal) { [string.Empty] = new() };
        char? folderPathSeparator = null;
        foreach (var (entry, index) in archive.Entries.Select((x, i) => (x, i)))
        {
            ct.ThrowIfCancellationRequested();
            items.Add(entry.Key);
            if (folderPathSeparator == null)
            {
                foreach (var c in entry.Key)
                {
                    if (c == '/' || c == '\\')
                    {
                        folderPathSeparator = c;
                        break;
                    }
                }
            }

            var isDirectory = entry.IsDirectory || entry.Key.EndsWith("/", StringComparison.Ordinal) || entry.Key.EndsWith("\\", StringComparison.Ordinal);
            var normalizedKey = entry.Key.Replace('\\', '/').TrimEnd('/');
            var lastSeparator = normalizedKey.LastIndexOf('/');
            var directoryName = isDirectory
                ? normalizedKey
                : lastSeparator < 0 ? string.Empty : normalizedKey.Substring(0, lastSeparator);

            for (var directory = directoryName; directory.Length > 0;)
            {
                if (!filesByFolder.ContainsKey(directory))
                {
                    filesByFolder.Add(directory, new List<int>());
                }

                var separator = directory.LastIndexOf('/');
                directory = separator < 0 ? string.Empty : directory.Substring(0, separator);
            }

            if (isDirectory)
            {
                if (entry.IsDirectory && directoryName.Length > 0)
                {
                    directoryEntryIndex.TryAdd(directoryName, index);
                }
            }
            else
            {
                // Note: 将来の拡張子対応の変更に備えてキャッシュデータ上では絞り込みを行わない。
                fileIndexies.Add((entry, index));
                if (SupportedFileTypesHelper.IsSupportedImageFileExtension(entry.Key))
                {
                    filesByFolder[directoryName].Add(index);
                }
            }
        }

        var fileIndexiesSortWithDateTime = fileIndexies
            .Select((x, i) => (Entry: x.Entry, Index: x.Index, DateTime: x.Entry.ArchivedTime ?? x.Entry.CreatedTime ?? x.Entry.LastModifiedTime ?? DateTime.MinValue))
            .OrderBy(x => x.DateTime)
            .Select(x => x.Index)
            .ToArray();

        folderPathSeparator ??= Path.DirectorySeparatorChar;

        var cacheEntry = new ArchiveFileInnerSturcture()
        {
            Path = path,
            StructureVersion = CurrentStructureVersion,
            Items = items.ToArray(),
            FileIndexies = fileIndexies.Select(x => x.Index).ToArray(),
            DirectoryEntryIndex = directoryEntryIndex.ToDictionary(x => x.Key.Replace('/', folderPathSeparator.Value), x => x.Value, StringComparer.Ordinal),
            FileIndexiesSortWithDateTime = fileIndexiesSortWithDateTime,
            FilesByFolder = filesByFolder.ToDictionary(x => x.Key.Replace('/', folderPathSeparator.Value), x => x.Value.ToArray(), StringComparer.Ordinal),
            FolderPathSeparator = folderPathSeparator.Value,
            RootDirectoryPath = string.Empty,
        };

        Debug.WriteLine(cacheEntry.RootDirectoryPath);

        ct.ThrowIfCancellationRequested();
        _archiveFileLastSizeCacheRepository.UpdateItem(new ArchiveFileLastSizeCache() { Path = path, Size = fileSize });
        _archiveFileInnerStructureCacheRepository.UpdateItem(cacheEntry);

        Debug.WriteLine($"create Archive file folder structure. {path}");

        return cacheEntry;
    }

    public bool IsArchiveCachedAndSameSize(string path, ulong fileSize)
    {
        if (_archiveFileLastSizeCacheRepository.FindById(path) is not null and ulong cachedSize)
        {
            return fileSize == cachedSize;
        }
        else
        {
            return false;
        }
    }

    public ArchiveFileInnerSturcture GetOrCreateStructure(string path, ulong fileSize, IArchive archive, CancellationToken ct)
    {
        if (IsArchiveCachedAndSameSize(path, fileSize))
        {
            var cacheEntry = _archiveFileInnerStructureCacheRepository.FindById(path);
            if (cacheEntry is not null && cacheEntry.StructureVersion == CurrentStructureVersion)
            {
                Debug.WriteLine($"get Archive file folder structure from cache. {path}");
                return cacheEntry;
            }
        }

        return AddOrUpdateStructure(path, fileSize, archive, ct);
    }

    public void Delete(string path)
    {
        _archiveFileInnerStructureCacheRepository.DeleteItem(path);
        _archiveFileLastSizeCacheRepository.DeleteItem(path);
    }

    public int DeleteUnderPath(string path)
    {
        var count1 = _archiveFileInnerStructureCacheRepository.DeleteUnderPath(path);
        var count2 = _archiveFileLastSizeCacheRepository.DeleteUnderPath(path);

        return count1;
    }

    public void PathChanged(string oldPath, string newPath)
    {
        _archiveFileInnerStructureCacheRepository.PathChanged(oldPath, newPath);
        _archiveFileLastSizeCacheRepository.PathChanged(oldPath, newPath);
    }
}
