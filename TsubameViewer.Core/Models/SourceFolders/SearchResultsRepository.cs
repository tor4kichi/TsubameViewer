using CommunityToolkit.Mvvm.Messaging.Messages;
using LiteDB;
using System;
using System.Collections.Generic;
using System.Linq;

#nullable enable
namespace TsubameViewer.Core.Models.SourceFolders;

public enum SearchScopeKind
{
    AllRegisteredFolders,
    SelectedFolders,
    CurrentFolder,
}

public enum SearchSortOrder
{
    None,
    TitleAscending,
    TitleDescending,
    CreatedAscending,
    CreatedDescending,
    ModifiedAscending,
    ModifiedDescending,
}

public static class SearchSortComparer
{
    public static int CompareTitles(string name, string path, string otherName, string otherPath, bool descending)
    {
        if (descending)
        {
            (name, otherName) = (otherName, name);
            (path, otherPath) = (otherPath, path);
        }
        var comparison = StringComparer.CurrentCultureIgnoreCase.Compare(name, otherName);
        if (comparison == 0)
        {
            comparison = StringComparer.OrdinalIgnoreCase.Compare(path, otherPath);
        }
        return comparison;
    }

    public static int Compare(SearchSortOrder order,
        string name, string path, DateTimeOffset created, DateTimeOffset? modified,
        string otherName, string otherPath, DateTimeOffset otherCreated, DateTimeOffset? otherModified)
    {
        if (order is SearchSortOrder.CreatedAscending or SearchSortOrder.CreatedDescending)
        {
            int dateComparison = order == SearchSortOrder.CreatedAscending
                ? created.CompareTo(otherCreated) : otherCreated.CompareTo(created);
            if (dateComparison != 0)
            {
                return dateComparison;
            }
        }
        else if (order is SearchSortOrder.ModifiedAscending or SearchSortOrder.ModifiedDescending)
        {
            if (modified.HasValue != otherModified.HasValue)
            {
                return modified.HasValue ? -1 : 1;
            }
            if (modified.HasValue && otherModified.HasValue)
            {
                int dateComparison = order == SearchSortOrder.ModifiedAscending
                    ? modified.Value.CompareTo(otherModified.Value) : otherModified.Value.CompareTo(modified.Value);
                if (dateComparison != 0)
                {
                    return dateComparison;
                }
            }
        }
        return CompareTitles(name, path, otherName, otherPath, order == SearchSortOrder.TitleDescending);
    }
}

public sealed class SavedSearch
{
    [BsonId]
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Query { get; set; } = "";
    public SearchScopeKind Scope { get; set; }
    public List<string> Paths { get; set; } = new();
    public bool IsPinned { get; set; }
    public SearchSortOrder SortOrder { get; set; }
    public DateTime LastUsedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class CachedSearchResult
{
    [BsonId]
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string SearchId { get; set; } = "";
    public string RootPath { get; set; } = "";
    public string Path { get; set; } = "";
    public bool IsFolder { get; set; }
    public DateTimeOffset DateCreated { get; set; }
    public DateTimeOffset? DateModified { get; set; }
}

public sealed class SearchPinsChangedMessage : ValueChangedMessage<string>
{
    public SearchPinsChangedMessage(string searchId) : base(searchId) { }
}

public sealed class SearchResultsRepository
{
    private readonly ILiteDatabase _database;
    private readonly ILiteCollection<SavedSearch> _searches;
    private readonly ILiteCollection<CachedSearchResult> _results;
    private readonly object _gate = new();

    public SearchResultsRepository(ILiteDatabase database)
    {
        _database = database;
        _searches = database.GetCollection<SavedSearch>();
        _results = database.GetCollection<CachedSearchResult>();
        _results.EnsureIndex(x => x.SearchId);
        var pinnedIds = new HashSet<string>(_searches.FindAll().Where(x => x.IsPinned).Select(x => x.Id));
        foreach (var searchId in _results.FindAll().Select(x => x.SearchId).Distinct().Where(x => !pinnedIds.Contains(x)).ToArray())
        {
            _results.DeleteMany(x => x.SearchId == searchId);
        }
    }

    public SavedSearch GetOrCreate(string query, SearchScopeKind scope, IEnumerable<string> paths)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new ArgumentException("A search query is required.", nameof(query));
        }
        var normalizedPaths = paths.Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        if (scope != SearchScopeKind.AllRegisteredFolders && normalizedPaths.Count == 0)
        {
            throw new ArgumentException("At least one folder is required.", nameof(paths));
        }
        lock (_gate)
        {
            var search = _searches.FindAll().FirstOrDefault(x => x.Query == query && x.Scope == scope
                && x.Paths.SequenceEqual(normalizedPaths, StringComparer.OrdinalIgnoreCase));
            if (search == null)
            {
                search = new SavedSearch { Query = query, Scope = scope, Paths = normalizedPaths };
            }
            search.LastUsedUtc = DateTime.UtcNow;
            _searches.Upsert(search);
            foreach (var old in _searches.FindAll().Where(x => !x.IsPinned && x.Id != search.Id)
                .OrderByDescending(x => x.LastUsedUtc).Skip(49).ToArray())
            {
                _results.DeleteMany(x => x.SearchId == old.Id);
                _searches.Delete(old.Id);
            }
            return search;
        }
    }

    public SavedSearch? Get(string id)
    {
        lock (_gate) { return _searches.FindById(id); }
    }

    public List<SavedSearch> GetPinned()
    {
        lock (_gate) { return _searches.FindAll().Where(x => x.IsPinned).OrderBy(x => x.Query).ToList(); }
    }

    public void SetPinned(string id, bool isPinned, SearchSortOrder? sortOrder = null)
    {
        lock (_gate)
        {
            var search = _searches.FindById(id) ?? throw new InvalidOperationException("Search not found.");
            if (!_database.BeginTrans())
            {
                throw new InvalidOperationException("Could not begin search pin transaction.");
            }
            try
            {
                search.IsPinned = isPinned;
                if (isPinned && sortOrder.HasValue)
                {
                    search.SortOrder = sortOrder.Value;
                }
                _searches.Update(search);
                if (!isPinned)
                {
                    _results.DeleteMany(x => x.SearchId == id);
                }
                _database.Commit();
            }
            catch
            {
                _database.Rollback();
                throw;
            }
        }
    }

    public void SetSortOrder(string id, SearchSortOrder sortOrder)
    {
        lock (_gate)
        {
            var search = _searches.FindById(id) ?? throw new InvalidOperationException("Search not found.");
            search.SortOrder = sortOrder;
            _searches.Update(search);
        }
    }

    public void UpdateModifiedDate(string searchId, string path, DateTimeOffset dateModified)
    {
        lock (_gate)
        {
            foreach (var entry in _results.Find(x => x.SearchId == searchId)
                .Where(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                entry.DateModified = dateModified;
                _results.Update(entry);
            }
        }
    }

    public List<CachedSearchResult> GetResults(string searchId)
    {
        lock (_gate)
        {
            return _searches.FindById(searchId)?.IsPinned == true
                ? _results.Find(x => x.SearchId == searchId).ToList()
                : new List<CachedSearchResult>();
        }
    }

    public void ReplaceRootResults(string searchId, string rootPath, IEnumerable<CachedSearchResult> results)
    {
        lock (_gate)
        {
            var search = _searches.FindById(searchId) ?? throw new InvalidOperationException("Search not found.");
            if (!search.IsPinned)
            {
                return;
            }
            var entries = results.GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToArray();
            if (!_database.BeginTrans())
            {
                throw new InvalidOperationException("Could not begin search cache transaction.");
            }
            try
            {
                foreach (var old in _results.Find(x => x.SearchId == searchId)
                    .Where(x => string.Equals(x.RootPath, rootPath, StringComparison.OrdinalIgnoreCase)).ToArray())
                {
                    _results.Delete(old.Id);
                }
                foreach (var entry in entries)
                {
                    entry.Id = Guid.NewGuid().ToString();
                    entry.SearchId = searchId;
                    entry.RootPath = rootPath;
                }
                _results.InsertBulk(entries);
                _database.Commit();
            }
            catch
            {
                _database.Rollback();
                throw;
            }
        }
    }
}
