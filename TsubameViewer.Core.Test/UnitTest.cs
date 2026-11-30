
using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TsubameViewer.Core.Models.EBook;
using TsubameViewer.Core.Models.SourceFolders;
using LiteDB;
using System.IO;
using System.Linq;

namespace TsubameViewer.Core.Test
{
    [TestClass]
    public class UnitTest1
    {
        [TestMethod]
        public void TestMethod1()
        {
        }

        [TestMethod]
        public void EBookPreviewExtractsTextWithoutWhitespace()
        {
            var html = "<html xmlns='http://www.w3.org/1999/xhtml'><head><title>Title</title></head><body><p> First <b>line</b> &amp; text<br/>Second</p><p>Third</p></body></html>";
            Assert.AreEqual("Firstline&textSecondThird", EBookTextPreview.GetText(html, 100));
            Assert.AreEqual("Firstline&", EBookTextPreview.GetText(html, 10));
        }

        [TestMethod]
        public void EBookPreviewSkipsImagesAndNonBodyText()
        {
            var html = "<html><head><title>Title</title></head><body><style>body { color: red; }</style><svg><title>Image</title></svg><img alt='Cover' src='cover.jpg'/></body></html>";
            Assert.AreEqual(string.Empty, EBookTextPreview.GetText(html, 30));
        }

        [TestMethod]
        public void EBookPreviewSkipsEmptyBlocksAndRubyAnnotations()
        {
            var html = "<html><body><p><img src='cover.jpg'/></p><p><ruby>漢字<rp>(</rp><rt>かんじ</rt><rp>)</rp></ruby>です</p><p>Next</p></body></html>";
            Assert.AreEqual("漢字ですNext", EBookTextPreview.GetText(html, 30));
        }

        [TestMethod]
        public void SearchConditionsAreReusedAndPinsPersist()
        {
            using (var db = new LiteDatabase(new MemoryStream()))
            {
                var repo = new SearchResultsRepository(db);
                var search = repo.GetOrCreate("book", SearchScopeKind.SelectedFolders, new[] { @"C:\Books", @"D:\Books" });
                var same = repo.GetOrCreate("book", SearchScopeKind.SelectedFolders, new[] { @"d:\books", @"c:\books", @"C:\Books" });
                Assert.AreEqual(search.Id, same.Id);
                repo.SetPinned(search.Id, true);
                var reopened = new SearchResultsRepository(db);
                Assert.AreEqual(search.Id, reopened.GetPinned().Single().Id);
                repo.SetPinned(search.Id, false);
                Assert.AreEqual(0, reopened.GetPinned().Count);
            }
        }

        [TestMethod]
        public void SearchCacheReplacesOnlyTheCompletedRoot()
        {
            using (var db = new LiteDatabase(new MemoryStream()))
            {
                var repo = new SearchResultsRepository(db);
                var search = repo.GetOrCreate("book", SearchScopeKind.AllRegisteredFolders, new string[0]);
                repo.SetPinned(search.Id, true);
                repo.ReplaceRootResults(search.Id, @"C:\Books", new[] { new CachedSearchResult { Path = @"C:\Books\old.zip" } });
                repo.ReplaceRootResults(search.Id, @"D:\Books", new[] { new CachedSearchResult { Path = @"D:\Books\other.zip" } });
                repo.ReplaceRootResults(search.Id, @"c:\books", new[] { new CachedSearchResult { Path = @"C:\Books\new.zip" } });
                var paths = repo.GetResults(search.Id).Select(x => x.Path).ToArray();
                CollectionAssert.AreEquivalent(new[] { @"C:\Books\new.zip", @"D:\Books\other.zip" }, paths);
                repo.ReplaceRootResults(search.Id, @"C:\Books", new CachedSearchResult[0]);
                Assert.AreEqual(@"D:\Books\other.zip", repo.GetResults(search.Id).Single().Path);
            }
        }

        [TestMethod]
        public void SearchResultsAreCachedOnlyWhilePinned()
        {
            using (var db = new LiteDatabase(new MemoryStream()))
            {
                var repo = new SearchResultsRepository(db);
                var search = repo.GetOrCreate("book", SearchScopeKind.AllRegisteredFolders, new string[0]);
                var results = new[] { new CachedSearchResult { Path = @"C:\Books\a.zip" } };

                repo.ReplaceRootResults(search.Id, @"C:\Books", results);
                Assert.AreEqual(0, db.GetCollection<CachedSearchResult>().Count());
                Assert.AreEqual(0, repo.GetResults(search.Id).Count);

                repo.SetPinned(search.Id, true);
                repo.ReplaceRootResults(search.Id, @"C:\Books", results);
                Assert.AreEqual(1, new SearchResultsRepository(db).GetResults(search.Id).Count);

                repo.SetPinned(search.Id, false);
                Assert.AreEqual(0, db.GetCollection<CachedSearchResult>().Count());
                repo.ReplaceRootResults(search.Id, @"C:\Books", results);
                repo.SetPinned(search.Id, true);
                Assert.AreEqual(0, repo.GetResults(search.Id).Count);
            }
        }

        [TestMethod]
        public void OldUnpinnedAndOrphanedSearchResultsAreRemoved()
        {
            using (var db = new LiteDatabase(new MemoryStream()))
            {
                var repo = new SearchResultsRepository(db);
                var pinned = repo.GetOrCreate("pinned", SearchScopeKind.AllRegisteredFolders, new string[0]);
                var unpinned = repo.GetOrCreate("unpinned", SearchScopeKind.AllRegisteredFolders, new string[0]);
                repo.SetPinned(pinned.Id, true);
                var results = db.GetCollection<CachedSearchResult>();
                results.Insert(new CachedSearchResult { SearchId = pinned.Id, Path = @"C:\Books\pinned.zip" });
                results.Insert(new CachedSearchResult { SearchId = unpinned.Id, Path = @"C:\Books\unpinned.zip" });
                results.Insert(new CachedSearchResult { SearchId = "missing", Path = @"C:\Books\orphan.zip" });

                Assert.AreEqual(0, repo.GetResults(unpinned.Id).Count);
                var reopened = new SearchResultsRepository(db);
                Assert.AreEqual(1, results.Count());
                Assert.AreEqual(@"C:\Books\pinned.zip", reopened.GetResults(pinned.Id).Single().Path);
                Assert.AreEqual(0, reopened.GetResults(unpinned.Id).Count);
            }
        }

        [TestMethod]
        public void PinnedSearchSortAndModifiedDatePersist()
        {
            using (var db = new LiteDatabase(new MemoryStream()))
            {
                var repo = new SearchResultsRepository(db);
                var first = repo.GetOrCreate("book", SearchScopeKind.AllRegisteredFolders, new string[0]);
                var second = repo.GetOrCreate("video", SearchScopeKind.AllRegisteredFolders, new string[0]);
                repo.SetPinned(first.Id, true, SearchSortOrder.CreatedAscending);
                repo.SetPinned(second.Id, true, SearchSortOrder.TitleDescending);
                repo.SetSortOrder(first.Id, SearchSortOrder.ModifiedDescending);
                var date = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);
                repo.ReplaceRootResults(first.Id, @"C:\Books", new[] { new CachedSearchResult { Path = @"C:\Books\a.zip" } });
                repo.ReplaceRootResults(first.Id, @"C:\Books\nested", new[] { new CachedSearchResult { Path = @"C:\Books\a.zip" } });
                repo.UpdateModifiedDate(first.Id, @"c:\books\A.zip", date);

                var reopened = new SearchResultsRepository(db);
                Assert.AreEqual(SearchSortOrder.ModifiedDescending, reopened.Get(first.Id).SortOrder);
                Assert.AreEqual(SearchSortOrder.TitleDescending, reopened.Get(second.Id).SortOrder);
                Assert.IsTrue(reopened.GetResults(first.Id).All(x => x.DateModified == date));
            }
        }

        [TestMethod]
        public void SearchSortUsesRequestedDatesAndPlacesUnknownModifiedDatesLast()
        {
            var old = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var recent = old.AddDays(1);
            foreach (var order in new[] { SearchSortOrder.CreatedAscending, SearchSortOrder.ModifiedAscending })
            {
                Assert.IsTrue(SearchSortComparer.Compare(order, "z", "z", old, old, "a", "a", recent, recent) < 0);
            }
            foreach (var order in new[] { SearchSortOrder.CreatedDescending, SearchSortOrder.ModifiedDescending })
            {
                Assert.IsTrue(SearchSortComparer.Compare(order, "z", "z", old, old, "a", "a", recent, recent) > 0);
            }
            foreach (var order in new[] { SearchSortOrder.ModifiedAscending, SearchSortOrder.ModifiedDescending })
            {
                Assert.IsTrue(SearchSortComparer.Compare(order, "a", "a", old, null, "z", "z", old, recent) > 0);
            }
            Assert.IsTrue(SearchSortComparer.Compare(SearchSortOrder.TitleDescending, "a", "a", old, null, "z", "z", old, null) > 0);
        }
    }
}
