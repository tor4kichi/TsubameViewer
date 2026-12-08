using LiteDB;
using CommunityToolkit.Diagnostics;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.Search;
using ZLinq;
using R3;

#nullable enable
namespace TsubameViewer.Core.Models.SourceFolders;

// StorageApplicationPermissionsについて
// https://docs.microsoft.com/ja-jp/windows/uwp/files/how-to-track-recently-used-files-and-folders#use-a-token-to-retrieve-an-item-from-the-mru
//
// MostRecentlyUsedList と FutureAccessList のアイテムに対するtokenとパスの組に対する検索が出来るようにした    

public sealed class SourceStorageItemsRepository
{
    internal async Task RefreshTokenToPathDbAsync()
    {
        var existingOrders = _tokenToPathRepository.ReadAllItems()
            .ToDictionary(x => (x.TokenListType, x.Token), x => x.Order);
        _tokenToPathRepository.Clear();

        foreach (var entry in StorageApplicationPermissions.FutureAccessList.Entries)
        {
            try
            {
                var item = await StorageApplicationPermissions.FutureAccessList.GetItemAsync(entry.Token, AccessCacheOptions.FastLocationsOnly);
                var existingOrder = existingOrders.TryGetValue((TokenListType.FutureAccessList, entry.Token), out var order)
                    ? order
                    : (int?)null;
                _tokenToPathRepository.Add(TokenListType.FutureAccessList, entry.Token, item.Path, existingOrder);
            }
            catch
            {

            }
        }

        foreach (var entry in StorageApplicationPermissions.MostRecentlyUsedList.Entries)
        {
            try
            {
                var item = await StorageApplicationPermissions.MostRecentlyUsedList.GetItemAsync(entry.Token, AccessCacheOptions.FastLocationsOnly);
                var existingOrder = existingOrders.TryGetValue((TokenListType.MostRecentlyUsedList, entry.Token), out var order)
                    ? order
                    : (int?)null;
                _tokenToPathRepository.Add(TokenListType.MostRecentlyUsedList, entry.Token, item.Path, existingOrder);
            }
            catch
            {

            }
        }
    }

    public sealed record SourceStorageItemAddedMessageData(string Token, IStorageItem StorageItem, string? Metadata, TokenListType ListType);

    public sealed class SourceStorageItemAddedMessage : ValueChangedMessage<SourceStorageItemAddedMessageData>
    {
        public SourceStorageItemAddedMessage(SourceStorageItemAddedMessageData value) : base(value)
        {
        }
    }

    public sealed record SourceStorageItemRemovedMessageData(string Token, string Path, TokenListType ListType);

    public sealed class SourceStorageItemRemovedMessage : ValueChangedMessage<SourceStorageItemRemovedMessageData>
    {
        public SourceStorageItemRemovedMessage(SourceStorageItemRemovedMessageData value) : base(value)
        {
        }
    }

    public sealed record SourceStorageItemMovedOrRenameMessageData(string Token, string OldPath, string NewPath)
    {
        public bool IsRename => Path.GetDirectoryName(OldPath) == Path.GetDirectoryName(NewPath);
    }

    public sealed class SourceStorageItemMovedOrRenameMessage : ValueChangedMessage<SourceStorageItemMovedOrRenameMessageData>
    {
        public SourceStorageItemMovedOrRenameMessage(SourceStorageItemMovedOrRenameMessageData value) : base(value)
        {
        }
    }

    public sealed class TokenToPathEntry
    {
        [BsonId]
        public string Token { get; set; } = "";

        public string Path { get; set; } = "";

        public TokenListType TokenListType { get; set; }

        public int Order { get; set; } = 0;
    }

    public enum TokenListType
    {
        MostRecentlyUsedList,
        FutureAccessList
    }

    private sealed class TokenToPathRepository : Infrastructure.LiteDBServiceBase<TokenToPathEntry>
    {
        public TokenToPathRepository(LiteDB.ILiteDatabase liteDatabase) : base(liteDatabase)
        {
            _collection.EnsureIndex(x => x.Path);
            _collection.EnsureIndex(x => x.TokenListType);
        }

        public void Add(TokenListType tokenListType, string token, string path, int? existingOrder = null)
        {
            // 古いトークンは捨てるように
            _collection.DeleteMany(x => x.Path == path && x.TokenListType == tokenListType);

            var order = existingOrder ?? _collection.Find(x => x.TokenListType == tokenListType)
                .Select(x => x.Order)
                .DefaultIfEmpty(-1)
                .Max() + 1;
            _collection.Upsert(new TokenToPathEntry() 
            {
                TokenListType = tokenListType,
                Path = path,
                Token = token,
                Order = order,
            });
        }

        public void UpdateOrderFromPath(IEnumerable<string> sortedPaths, TokenListType tokenListType)
        {
            foreach (var (i, path) in sortedPaths.AsValueEnumerable().Index())
            {
                if (string.IsNullOrEmpty(path)) { return; }
                var entry = _collection.FindOne(x => x.Path.Equals(path, StringComparison.Ordinal) && x.TokenListType == tokenListType);
                if (entry is null)
                {
                    throw new InvalidOperationException($"No {tokenListType} storage item is registered for '{path}'.");
                }
                entry.Order = i;
                _collection.Update(entry);
            }
        }

        internal TokenToPathEntry GetPathFromToken(string token)
        {
            return _collection.FindOne(x => x.Token.Equals(token, StringComparison.Ordinal));
        }

        internal TokenToPathEntry GetTokenFromPathExact(string exactPath)
        {
            return _collection.Find(x => x.Path.Equals(exactPath, StringComparison.Ordinal)).FirstOrDefault();
        }

        internal TokenToPathEntry? GetTokenFromPathExact(string exactPath, TokenListType listType)
        {
            return _collection.Find(x => x.Path.Equals(exactPath, StringComparison.Ordinal) && x.TokenListType == listType).FirstOrDefault();
        }

        internal TokenToPathEntry GetTokenFromPath(string path)
        {
            return _collection.Find(x => x.Path.Equals(path, StringComparison.Ordinal)).FirstOrDefault()
                ?? _collection.Find(x => path.StartsWith(x.Path)).OrderByDescending(x => x.Path.Length).FirstOrDefault();
        }

        internal IEnumerable<TokenToPathEntry> GetAllTokenFromPath(string path)
        {
            return _collection.Find(x => path.StartsWith(x.Path, StringComparison.Ordinal))
                .OrderByDescending(x => x.TokenListType == TokenListType.FutureAccessList)
                .ThenByDescending(x => x.Path.Length);
        }

        internal TokenToPathEntry? FindTokenToPathFromRoot(string path)
        {
            TokenToPathEntry? token = null;
            while (Path.GetDirectoryName(path) is not null and var dir && string.IsNullOrEmpty(dir))
            {
                token = _collection.Find(x =>dir.Equals(x.Path, StringComparison.Ordinal)).FirstOrDefault();
                if (token is not null)
                {
                    break;
                }
            }

            return token;
        }

        internal IEnumerable<TokenToPathEntry> FindTokenToPathAll(string path)
        {
            return _collection.Find(x => path.StartsWith(x.Path, StringComparison.Ordinal));
        }

        public bool IsExistPath(string path)
        {
            return _collection.Exists(x => x.Path.Equals(path, StringComparison.Ordinal));
        }

        public bool IsAvairableAccessPath(string path)
        {
            return _collection.Exists(x => path.StartsWith(x.Path, StringComparison.Ordinal));
        }

        internal void Clear()
        {
            _collection.DeleteAll();
        }
    }

    private readonly TokenToPathRepository _tokenToPathRepository;
    private readonly IgnoreStorageItemRepository _ignoreStorageItemRepository;
    private readonly IMessenger _messenger;

    public SourceStorageItemsRepository(
        IMessenger messenger,
        LiteDB.ILiteDatabase liteDatabase
        )
    {
        _tokenToPathRepository = new TokenToPathRepository(liteDatabase);
        _ignoreStorageItemRepository = new IgnoreStorageItemRepository(liteDatabase);

        StorageApplicationPermissions.MostRecentlyUsedList.ItemRemoved += MostRecentlyUsedList_ItemRemoved;
        _messenger = messenger;
    }

    private void MostRecentlyUsedList_ItemRemoved(StorageItemMostRecentlyUsedList sender, ItemRemovedEventArgs args)
    {
        Debug.WriteLine($"システムにより最近使ったファイルからアイテムが削除されました: token {args.RemovedEntry.Token}");
        var token = _tokenToPathRepository.FindById(args.RemovedEntry.Token);
        _tokenToPathRepository.DeleteItem(args.RemovedEntry.Token);
        try
        {
            if (token is not null)
            {
                Debug.WriteLine($"システムにより最近使ったファイルからアイテムが削除されました: path {token.Path}");
                _messenger.Send(new SourceStorageItemRemovedMessage(new(token.Token, token.Path, token.TokenListType)));
            }
        }
        catch { }
    }


    public bool IsSourceStorageItem(string path)
    {
        if (string.IsNullOrEmpty(path)) { return false; }

        return _tokenToPathRepository.IsExistPath(path);
    }

    public async Task<(TokenToPathEntry Entry, IStorageItem? Item)> GetSourceStorageItem(string path)
    {
        var token = _tokenToPathRepository.GetTokenFromPathExact(path);
        return (token, await GetItemAsync(token.Token));
    }

    public async Task<(TokenToPathEntry? Entry, IStorageItem? Item)> GetSourceStorageItem(string path, TokenListType listType)
    {
        var entry = _tokenToPathRepository.GetTokenFromPathExact(path, listType);
        return (entry, entry is null ? null : await GetItemAsync(entry.Token));
    }

    public async Task<(TokenToPathEntry? Entry, IStorageItem? Item)> GetSourceStorageItemByToken(string token)
    {
        var entry = _tokenToPathRepository.GetPathFromToken(token);
        return (entry, entry is null ? null : await GetItemAsync(entry.Token));
    }

    public bool HasOtherAccessToPath(string path, string excludedToken)
    {
        return _tokenToPathRepository.GetAllTokenFromPath(path).Any(entry => entry.Token != excludedToken
            && (string.Equals(path, entry.Path, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(entry.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)));
    }

    public async Task<IStorageItem?> GetSourceStorageItemAsync(TokenToPathEntry entry)
    {
        return await GetItemAsync(entry.Token);
    }

    public async Task<IStorageItem?> GetSourceStorageItemAsync(TokenToPathEntry entry, CancellationToken ct)
    {
        return await GetItemAsync(entry.Token, ct);
    }

    public bool PathIsAccessAvailable(string path)
    {
        return _tokenToPathRepository.IsAvairableAccessPath(path);
    }

    public bool PathIsMostRecentlyAccessItem(string path)
    {
        return _tokenToPathRepository.GetTokenFromPathExact(path)?.TokenListType == TokenListType.MostRecentlyUsedList;
    }

    public void UpdateOrder(IEnumerable<string> sortedPaths, TokenListType tokenListType)
    {
        _tokenToPathRepository.UpdateOrderFromPath(sortedPaths, tokenListType);
    }
    /// <summary>
    /// 指定パスにアクセス可能な登録フォルダへのアクセス権をアプリが保有しているかを検査します。<br />
    /// FutureAccessList と MostRecentlyUsedList のどちらかでアクセス出来ればアクセス可能とします。
    /// </summary>
    /// <param name="path"></param>
    /// <exception cref="UnauthorizedAccessException"></exception>
    public void ThrowIfPathIsUnauthorizedAccess(string path)
    {
        if (PathIsAccessAvailable(path) is false) 
        {
            throw new UnauthorizedAccessException(path);
        }
    }

    public async IAsyncEnumerable<string> GetDescendantItemPathsAsync(string parentPath, bool withMostRecentlyUsed = false)
    {
        foreach (var entry in StorageApplicationPermissions.FutureAccessList.Entries)
        {
            var item = await StorageApplicationPermissions.FutureAccessList.GetItemAsync(entry.Token, AccessCacheOptions.FastLocationsOnly);
            if (parentPath != item.Path && item.Path.StartsWith(parentPath, StringComparison.Ordinal))
            {
                yield return item.Path;
            }
        }
        
        if (withMostRecentlyUsed)
        {
            foreach (var entry in StorageApplicationPermissions.MostRecentlyUsedList.Entries)
            {
                var item = await StorageApplicationPermissions.MostRecentlyUsedList.GetItemAsync(entry.Token, AccessCacheOptions.FastLocationsOnly);
                if (parentPath != item.Path && item.Path.StartsWith(parentPath, StringComparison.Ordinal))
                {
                    yield return item.Path;
                }
            }
        }
    }

    public async Task<string> AddFileTemporaryAsync(IStorageItem storageItem, string metadata)
    {
#if WINDOWS_UWP
        var list = StorageApplicationPermissions.MostRecentlyUsedList;
        string? token = null;

        try
        {
            foreach (var entry in list.Entries)
            {
                var item = await list.GetItemAsync(entry.Token, AccessCacheOptions.FastLocationsOnly);
                if (item.Path == storageItem.Path)
                {
                    token = entry.Token;
                    break;
                }
            }
        }
        catch { }

        token ??= Guid.NewGuid().ToString();

        if (metadata != null)
        {
            list.AddOrReplace(token, storageItem, metadata);
        }
        else
        {
            list.AddOrReplace(token, storageItem);
        }
#else
        throw new NotImplementedException();
#endif
        if (string.IsNullOrEmpty(storageItem.Path) is false)
        {
            _tokenToPathRepository.Add(TokenListType.MostRecentlyUsedList, token, storageItem.Path);
        }

        _messenger.Send(new SourceStorageItemAddedMessage(new (
            token,
            storageItem,
            metadata,
            TokenListType.MostRecentlyUsedList
        )));

        return token;
    }


    public async Task<string> AddItemPersistantAsync(IStorageItem storageItem, string metadata)
    {

#if WINDOWS_UWP
        string? token = null;

        foreach (var entry in StorageApplicationPermissions.FutureAccessList.Entries)
        {
            var item = await StorageApplicationPermissions.FutureAccessList.GetItemAsync(entry.Token, AccessCacheOptions.FastLocationsOnly);
            if (item.Path == storageItem.Path)
            {
                token = entry.Token;
                break;
            }
        }

        token ??= Guid.NewGuid().ToString();

        if (metadata != null)
        {
            StorageApplicationPermissions.FutureAccessList.AddOrReplace(token, storageItem, metadata);
        }
        else
        {
            StorageApplicationPermissions.FutureAccessList.AddOrReplace(token, storageItem);
        }
#else
        throw new NotImplementedException();
#endif
        _tokenToPathRepository.Add(TokenListType.FutureAccessList, token, storageItem.Path);

        _messenger.Send(new SourceStorageItemAddedMessage(new(
           token,
           storageItem,
           metadata,
           TokenListType.FutureAccessList
       )));

        return token;
    }

    public async Task<bool> ReplacePersistantItemAsync(IStorageItem storageItem)
    {
#if WINDOWS_UWP
        var list = StorageApplicationPermissions.FutureAccessList;
        foreach (var entry in list.Entries)
        {
            var item = await list.GetItemAsync(entry.Token, AccessCacheOptions.FastLocationsOnly);
            if (!string.Equals(item.Path, storageItem.Path, StringComparison.OrdinalIgnoreCase)) { continue; }

            list.AddOrReplace(entry.Token, storageItem, entry.Metadata);
            _messenger.Send(new SourceStorageItemAddedMessage(new(
                entry.Token,
                storageItem,
                entry.Metadata,
                TokenListType.FutureAccessList
            )));
            return true;
        }

        return false;
#else
        throw new NotImplementedException();
#endif
    }

    ConcurrentDictionary<string, IStorageItem> _cached = new ();
    
    private async Task<IStorageItem?> GetItemAsync(string token, CancellationToken ct = default)
    {
        // キャッシュするとフォルダ内アイテムの取得が致命的に遅くなるケースが見られた
        //if (_cached.TryGetValue(token, out var item)) { return item; }

        IStorageItem item = null;
        if (StorageApplicationPermissions.MostRecentlyUsedList.ContainsItem(token))
        {
            item = await StorageApplicationPermissions.MostRecentlyUsedList.GetItemAsync(token).AsTask(ct);
        }

        if (StorageApplicationPermissions.FutureAccessList.ContainsItem(token))
        {
            try
            {
                item = await StorageApplicationPermissions.FutureAccessList.GetFolderAsync(token).AsTask(ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch { }

            try
            {
                item ??= await StorageApplicationPermissions.FutureAccessList.GetFileAsync(token).AsTask(ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch { }
        }

        if (item is not null)
        {
            //_cached.TryAdd(token, item);
        }


        return item;
    }
    
    private async Task<TokenToPathEntry?> CheckAndGetTokenToPathAfterRefreshDb(string targetPath)
    {
        // 一旦全てのトークンとパスの組み合わせをバッファ
        var oldTokenToPathMap = _tokenToPathRepository.ReadAllItems().ToDictionary(x => x.Token, x => x.Path);

        // TokenToPathRepositoryを再構築する
        await RefreshTokenToPathDbAsync();

        // 改めてtargetPathと組になっているトークンを取り出す
        // ここで取れなかった場合や、意図しないフォルダが取れてしまった場合はユーザーにフォルダの再登録を要求する必要がある
        var token = _tokenToPathRepository.GetTokenFromPath(targetPath);
        if (token == null) { return null; }

        // トークンと一致するバッファした組におけるパスが旧パスである
        var oldPath = oldTokenToPathMap[token.Token];

        // トークンに対応するアイテムを取得する（targetPathとトークンが示すアイテムのPathが異なる可能性がある）
        var storageItem = await GetItemAsync(token.Token);

        if (storageItem == null) { return null; }

        // トークン、パス、旧パスを元にフォルダ変更イベントをトリガーする
        _messenger.Send(new SourceStorageItemMovedOrRenameMessage( new (token.Token, oldPath, storageItem.Path)));

        return token;
    }

    public async Task<IStorageItem?> TryGetStorageItemFromPath(string path)
    {            
        // .Where() は 例えば「_A_B」と「_A」というフォルダ名を分別するために必要
        var tokenEntries = _tokenToPathRepository.GetAllTokenFromPath(path).ToArray();

        // 登録アイテムがリネーム等されていた場合に内部DBを再構築する
        // 理想的には変更部分だけを差分更新するべき
        if (tokenEntries.Any() is false)
        {
            var token = await CheckAndGetTokenToPathAfterRefreshDb(path);
            if (token == null)
            {
                return null;
            }
            tokenEntries = new[] { token };
        }

        async Task<IStorageItem?> FindStorageItem(TokenToPathEntry tokenEntry)
        {
            try
            {
                var tokenStorageItem = await GetItemAsync(tokenEntry.Token);
                if (tokenStorageItem?.Path.Equals(path, StringComparison.Ordinal) ?? false)
                {
                    return tokenStorageItem;
                }
                else if (tokenStorageItem is StorageFolder folder)
                {
                    var subtractPath = path.Substring(tokenStorageItem.Path.Length);
                    return await FolderHelper.GetFolderItemFromPath(folder, subtractPath);
                }
                else
                {
                    if (tokenEntry.TokenListType == TokenListType.MostRecentlyUsedList)
                    {
                        _tokenToPathRepository.DeleteItem(tokenEntry.Token);
                    }
                }
            }
            catch (FileNotFoundException) { }

            return null;
        }

        foreach (var tokenEntry in tokenEntries)
        {
            if (await FindStorageItem(tokenEntry) is not null and IStorageItem result) { return result; }
        }

        return null;
    }

    public void RemoveFolder(string token)
    {
        var entry = _tokenToPathRepository.GetPathFromToken(token);
        RemoveFolder(entry);
    }
    public void RemoveFolder(TokenToPathEntry entry)
    {
        var token = entry.Token;
        bool isRemoved = false;
#if WINDOWS_UWP
        if (StorageApplicationPermissions.MostRecentlyUsedList.ContainsItem(token))
        {
            StorageApplicationPermissions.MostRecentlyUsedList.Remove(token);
            isRemoved = true;
        }
        else if (StorageApplicationPermissions.FutureAccessList.ContainsItem(token))
        {
            StorageApplicationPermissions.FutureAccessList.Remove(token);
            isRemoved = true;
        }
#else
        throw new NotImplementedException();
#endif
        if (isRemoved)
        {
            _tokenToPathRepository.DeleteItem(token);
            _messenger.Send(new SourceStorageItemRemovedMessage(new (token, entry.Path, entry.TokenListType)));
        }
    }

    public string? GetPathFromToken(string token)
    {
        return _tokenToPathRepository.FindById(token)?.Path;
    }

    public int GetOrderFromPath(string path, TokenListType tokenListType)
    {
        return _tokenToPathRepository.GetTokenFromPathExact(path, tokenListType)?.Order ?? -1;
    }

    public async Task<List<(IStorageItem item, string token, string metadata)>> GetParsistantItems(CancellationToken ct = default)
    {
#if WINDOWS_UWP
        var myItems = StorageApplicationPermissions.FutureAccessList.Entries;
        return await myItems.ToObservable()
            .SelectAwait(async (item, ct) =>
            {
                IStorageItem? storageItem = null;
                storageItem = await StorageApplicationPermissions.FutureAccessList.GetItemAsync(item.Token);
                return (storageItem, item.Token, item.Metadata);
            }, AwaitOperation.SequentialParallel)            
            .ToListAsync();
            
#else
        // TODO: GetSourceFolders() UWP以外での対応
        throw new NotImplementedException();
#endif
    }

    public async IAsyncEnumerable<(IStorageItem item, string token, string metadata)> GetTemporaryItems([EnumeratorCancellation] CancellationToken ct = default, int maxConcurrency = 1)
    {
#if WINDOWS_UWP
        if (maxConcurrency < 1) { throw new ArgumentOutOfRangeException(nameof(maxConcurrency)); }
        ct.ThrowIfCancellationRequested();
        var list = StorageApplicationPermissions.MostRecentlyUsedList;
        var entries = list.Entries.ToArray();

        async Task<IStorageItem?> GetItemOrRemoveMissingAsync(string token)
        {
            try
            {
                return await list.GetItemAsync(token).AsTask(ct);
            }
            catch (FileNotFoundException)
            {
                list.Remove(token);
                return null;
            }
        }

        for (var start = 0; start < entries.Length; start += maxConcurrency)
        {
            ct.ThrowIfCancellationRequested();
            var count = Math.Min(maxConcurrency, entries.Length - start);
            var tasks = new Task<IStorageItem?>[count];
            for (var i = 0; i < count; i++)
            {
                tasks[i] = GetItemOrRemoveMissingAsync(entries[start + i].Token);
            }

            var items = await Task.WhenAll(tasks);
            for (var i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (items[i] is { } storageItem)
                {
                    var entry = entries[start + i];
                    yield return (storageItem, entry.Token, entry.Metadata);
                }
            }
        }
#else
        // TODO: GetSourceFolders() UWP以外での対応
        throw new NotImplementedException();
#endif
    }


    public IEnumerable<TokenToPathEntry> GetParsistantItemsFromCache()
    {
        return _tokenToPathRepository.ReadAllItems()
            .Where(x => x.TokenListType == TokenListType.FutureAccessList);
    }

    private static readonly SemaphoreSlim SearchConcurrency = new(2, 2);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> SearchVolumes = new(StringComparer.OrdinalIgnoreCase);

    public async Task<IStorageItem> ResolveSearchItemAsync(string path, CancellationToken ct)
    {
        var entries = _tokenToPathRepository.ReadAllItems()
            .Where(x => string.Equals(path, x.Path, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(x.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Path.Length).ToArray();
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            IStorageItem root;
            try
            {
                root = entry.TokenListType == TokenListType.FutureAccessList
                    ? await StorageApplicationPermissions.FutureAccessList.GetItemAsync(entry.Token).AsTask(ct).ConfigureAwait(false)
                    : await StorageApplicationPermissions.MostRecentlyUsedList.GetItemAsync(entry.Token).AsTask(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
            {
                Debug.WriteLine(ex);
                continue;
            }
            if (string.Equals(root.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                return root;
            }
            if (root is StorageFolder folder && path.StartsWith(root.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            {
                var item = await FolderHelper.GetFolderItemFromPath(folder, path.Substring(root.Path.TrimEnd('\\').Length), ct).ConfigureAwait(false);
                if (item is not null)
                {
                    return item;
                }
            }
        }
        ct.ThrowIfCancellationRequested();
        throw new FileNotFoundException("Search item is unavailable or no longer accessible.", path);
    }

    public async Task<List<IStorageItem>> SearchFolderAsync(string path, string keyword, CancellationToken ct, IProgress<IStorageItem>? progress = null)
    {
        var volume = Path.GetPathRoot(path);
        var volumeLock = SearchVolumes.GetOrAdd(string.IsNullOrEmpty(volume) ? "<unknown>" : volume, _ => new SemaphoreSlim(1, 1));
        await volumeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await SearchConcurrency.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var item = await ResolveSearchItemAsync(path, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (item is not StorageFolder folder)
                {
                    throw new DirectoryNotFoundException(path);
                }

                var results = new List<IStorageItem>();
                if (folder.Name.Contains(keyword))
                {
                    results.Add(folder);
                    progress?.Report(folder);
                }
                var options = new QueryOptions(CommonFileQuery.DefaultQuery, SupportedFileTypesHelper.GetAllSupportedFileExtensions())
                {
                    ApplicationSearchFilter = $"System.FileName:\"*{keyword}*\"",
                    FolderDepth = FolderDepth.Deep,
                };
                await foreach (var result in folder.CreateItemQueryWithOptions(options).ToAsyncEnumerable(ct).WithCancellation(ct))
                {
                    results.Add(result);
                    progress?.Report(result);
                }
                return results;
            }
            finally
            {
                SearchConcurrency.Release();
            }
        }
        finally
        {
            volumeLock.Release();
        }
    }

    public async IAsyncEnumerable<IStorageItem> SearchAsync(string keyword, [EnumeratorCancellation] CancellationToken ct)
    {
        static IAsyncEnumerable<IStorageItem> SearchInFolder(StorageFolder folder, QueryOptions queryOptions, CancellationToken ct)
        {
            var query = folder.CreateItemQueryWithOptions(queryOptions);
            return query.ToAsyncEnumerable(ct);
        }

        QueryOptions queryOptions = new QueryOptions(CommonFileQuery.DefaultQuery, SupportedFileTypesHelper.GetAllSupportedFileExtensions()) 
        {
            ApplicationSearchFilter = $"System.FileName:\"*{keyword}*\"",
            FolderDepth = FolderDepth.Deep,
        };

        foreach (var entry in GetParsistantItemsFromCache().OrderBy(x => x.Order))
        {
            var item = await GetSourceStorageItemAsync(entry);
            ct.ThrowIfCancellationRequested();
            if (item?.Name.Contains(keyword) ?? false)
            {
                yield return item;
            }

            if (item is StorageFolder folder)
            {                    
                await foreach (var folderItem in SearchInFolder(folder, queryOptions, ct).WithCancellation(ct))
                {                    
                    yield return folderItem;
                }
            }
        }

        await foreach (var (item, token, metadata) in GetTemporaryItems(ct).WithCancellation(ct))
        {
            if (item.Name.Contains(keyword))
            {
                yield return item;
            }

            if (item is StorageFolder folder)
            {
                await foreach (var folderItem in SearchInFolder(folder, queryOptions, ct).WithCancellation(ct))
                {
                    yield return folderItem;
                }
            }
        }
    }

    
}
