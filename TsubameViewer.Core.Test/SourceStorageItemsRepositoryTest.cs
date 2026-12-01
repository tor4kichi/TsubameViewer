using CommunityToolkit.Mvvm.Messaging;
using LiteDB;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TsubameViewer.Core.Models.SourceFolders;
using Windows.Storage;
using Windows.Storage.AccessCache;

namespace TsubameViewer.Core.Test
{
    [TestClass]
    public class SourceStorageItemsRepositoryTest
    {
        private static readonly SourceStorageItemsRepository Repository =
            new SourceStorageItemsRepository(new WeakReferenceMessenger(), new LiteDatabase(new MemoryStream()));

        [TestMethod]
        public async Task TemporaryItemsPreserveEntryOrderWhenLoadedConcurrently()
        {
            var list = StorageApplicationPermissions.MostRecentlyUsedList;
            if (list.Entries.Count + 10 > list.MaximumItemsAllowed)
            {
                Assert.Inconclusive("The test needs space in the recent-items list without evicting existing entries.");
            }
            var folder = await ApplicationData.Current.TemporaryFolder.CreateFolderAsync(
                Guid.NewGuid().ToString(), CreationCollisionOption.FailIfExists);
            var tokens = new List<string>();
            try
            {
                for (var i = 0; i < 10; i++)
                {
                    var file = await folder.CreateFileAsync($"{i}.txt");
                    tokens.Add(list.Add(file, i.ToString()));
                }

                var expected = list.Entries.Where(entry => tokens.Contains(entry.Token))
                    .Select(entry => (entry.Token, entry.Metadata)).ToArray();
                var actual = new List<(string Token, string Metadata)>();
                await foreach (var item in Repository.GetTemporaryItems(maxConcurrency: 4))
                {
                    if (tokens.Contains(item.token))
                    {
                        actual.Add((item.token, item.metadata));
                    }
                }

                CollectionAssert.AreEqual(expected, actual.ToArray());
                Assert.AreEqual(tokens.Count, actual.Count);
            }
            finally
            {
                foreach (var token in tokens)
                {
                    if (list.ContainsItem(token)) { list.Remove(token); }
                }
                await folder.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
        }

        [TestMethod]
        public async Task TemporaryItemsHonorCancellation()
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            await Assert.ThrowsExceptionAsync<OperationCanceledException>(async () =>
            {
                await foreach (var item in Repository.GetTemporaryItems(cancellation.Token, maxConcurrency: 4)) { }
            });
        }
    }
}