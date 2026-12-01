using LiteDB;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TsubameViewer.Core.Models.FolderItemListing;
using TsubameViewer.Core.Models.ImageViewer;
using TsubameViewer.Helpers;
using Windows.Storage;

namespace TsubameViewer.Core.Test
{
    [TestClass]
    public class FolderStructureCacheContextTest
    {
        [TestMethod]
        public async Task NotImagesEnumerateMultiplePagesAndRemoveStaleItemsAndCache()
        {
            var folder = await ApplicationData.Current.TemporaryFolder.CreateFolderAsync(Guid.NewGuid().ToString());
            try
            {
                for (int i = 0; i < 205; i++) { await folder.CreateFileAsync($"{i:D3}.zip"); }
                var child = await folder.CreateFolderAsync("child");
                var childFile = await child.CreateFileAsync("nested.jpg");
                using var db = new LiteDatabase(new MemoryStream());
                var repo = new FolderStructureFilesRepository(db);
                repo.AddOrUpdateItem(childFile);
                using var context = new FolderStructureCacheContext(folder, repo);
                var items = new RangeObservableCollection<string>();

                await context.HandleDiffNotImages(items, FileSortType.None, entry => entry.Name, name => name, CancellationToken.None);
                Assert.AreEqual(206, items.Count);
                Assert.AreEqual(206, context.GetCachedNotImagesCount());
                Assert.AreEqual(206, items.Distinct().Count());

                await (await folder.GetFileAsync("000.zip")).DeleteAsync();
                await child.DeleteAsync(StorageDeleteOption.PermanentDelete);
                await folder.CreateFileAsync("new.zip");
                await context.HandleDiffNotImages(items, FileSortType.None, entry => entry.Name, name => name, CancellationToken.None);

                Assert.AreEqual(205, items.Count);
                Assert.AreEqual(205, context.GetCachedNotImagesCount());
                Assert.IsFalse(items.Contains("000.zip"));
                Assert.IsFalse(items.Contains("child"));
                Assert.IsTrue(items.Contains("new.zip"));
                Assert.AreEqual(205, context.GetCacheNotImages().Count());
                Assert.AreEqual(0, repo.GetFolderImagesCount(child.Path));

                await context.HandleDiffNotImages(items, FileSortType.None, entry => entry.Name, name => name, CancellationToken.None);
                Assert.AreEqual(205, items.Count);
                Assert.AreEqual(205, context.GetCachedNotImagesCount());
            }
            finally
            {
                await folder.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
        }

        [TestMethod]
        public async Task InterruptedInitialLoadCanReconcileCachedAndDisplayedImages()
        {
            var folder = await ApplicationData.Current.TemporaryFolder.CreateFolderAsync(Guid.NewGuid().ToString());
            try
            {
                await folder.CreateFileAsync("a.jpg");
                await folder.CreateFileAsync("b.jpg");
                using var db = new LiteDatabase(new MemoryStream());
                var repo = new FolderStructureFilesRepository(db);
                using var context = new FolderStructureCacheContext(folder, repo);
                var items = new RangeObservableCollection<string>();
                var query = folder.CreateFileQueryWithOptions(FolderImageCollectionContext.CreateDefaultImageFileSearchQueryOptions(FileSortType.None));

                await Assert.ThrowsExceptionAsync<InvalidOperationException>(async () =>
                    await context.HandleDiffAsync(items, entry => throw new InvalidOperationException(), name => name,
                        query.ToAsyncEnumerable(), true, null, CancellationToken.None));

                await context.HandleDiffAsync(items, entry => entry.Name, name => name,
                    query.ToAsyncEnumerable(), true, null, CancellationToken.None);
                CollectionAssert.AreEquivalent(new[] { "a.jpg", "b.jpg" }, items.ToArray());
                Assert.AreEqual(2, context.GetCachedImagesCount());

                await (await folder.GetFileAsync("a.jpg")).DeleteAsync();
                await folder.CreateFileAsync("c.jpg");
                await context.HandleDiffAsync(items, entry => entry.Name, name => name,
                    query.ToAsyncEnumerable(), true, null, CancellationToken.None);
                CollectionAssert.AreEquivalent(new[] { "b.jpg", "c.jpg" }, items.ToArray());
                CollectionAssert.AreEquivalent(new[] { "b.jpg", "c.jpg" }, context.GetCacheImages().Select(entry => entry.Name).ToArray());
                Assert.AreEqual(2, context.GetCachedImagesCount());

                await (await folder.GetFileAsync("b.jpg")).RenameAsync("B.jpg");
                await context.HandleDiffAsync(items, entry => entry.Name, name => name,
                    query.ToAsyncEnumerable(), true, null, CancellationToken.None);
                CollectionAssert.AreEquivalent(new[] { "B.jpg", "c.jpg" }, items.ToArray());
                CollectionAssert.AreEquivalent(new[] { "B.jpg", "c.jpg" }, context.GetCacheImages().Select(entry => entry.Name).ToArray());
            }
            finally
            {
                await folder.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
        }

        [TestMethod]
        public async Task CancelledInitialLoadCanBeRetried()
        {
            var folder = await ApplicationData.Current.TemporaryFolder.CreateFolderAsync(Guid.NewGuid().ToString());
            try
            {
                await folder.CreateFileAsync("a.zip");
                await folder.CreateFileAsync("b.zip");
                using var db = new LiteDatabase(new MemoryStream());
                var repo = new FolderStructureFilesRepository(db);
                using var context = new FolderStructureCacheContext(folder, repo);
                using var cancellation = new CancellationTokenSource();
                var items = new RangeObservableCollection<string>();

                await Assert.ThrowsExceptionAsync<OperationCanceledException>(async () =>
                    await context.HandleDiffNotImages(items, FileSortType.None, entry =>
                    {
                        cancellation.Cancel();
                        return entry.Name;
                    }, name => name, cancellation.Token));

                await context.HandleDiffNotImages(items, FileSortType.None, entry => entry.Name, name => name, CancellationToken.None);
                CollectionAssert.AreEquivalent(new[] { "a.zip", "b.zip" }, items.ToArray());
                Assert.AreEqual(2, context.GetCachedNotImagesCount());
            }
            finally
            {
                await folder.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
        }
    }
}