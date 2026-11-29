using LiteDB;
using CommunityToolkit.Mvvm.Messaging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace TsubameViewer.Core.Models.SourceFolders;

public class IgnoreStorageItemEntry
{
    [BsonId]
    public string Path { get; set; }
    public string Token { get; set; }
}

public class IgnoreStorageItemRepository : Infrastructure.LiteDBServiceBase<IgnoreStorageItemEntry>
{
    public IgnoreStorageItemRepository(ILiteDatabase liteDatabase) : base(liteDatabase)
    {
        _collection.EnsureIndex(x => x.Path);
    }

    public bool IsIgnoredPath(string path)
    {
        return _collection.Exists(x => path.StartsWith(x.Path, StringComparison.Ordinal));
    }

    public bool IsIgnoredPathExact(string path)
    {
        return _collection.Exists(x => path.Equals(x.Path, StringComparison.Ordinal));
    }

    public bool TryPeek(out IgnoreStorageItemEntry outEntry)
    {
        if (_collection.Count() == 0)
        {
            outEntry = null;
            return false;
        }
        else
        {
            try
            {
                outEntry = _collection.Find(x => true).First();
            }
            catch 
            {
                _collection.DeleteAll();
                throw;
            }

            return true;
        }
    }        

    public bool Any()
    {
        return _collection.Count() != 0;
    }

    public void Delete(IgnoreStorageItemEntry entry)
    {
        _collection.Delete(entry.Path);
    }
}




