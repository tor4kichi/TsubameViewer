using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using LiteDB;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpCompress.Archives;
using TsubameViewer.Core.Models;
using TsubameViewer.Core.Models.FolderItemListing;
using TsubameViewer.Core.Models.ImageViewer;
using TsubameViewer.Core.Models.ImageViewer.ImageSource;
using static TsubameViewer.Core.Models.ImageViewer.ArchiveFileInnerStructureCache;

namespace TsubameViewer.Core.Test
{
    [TestClass]
    public class ArchiveDirectoryNavigationTest
    {
        [TestMethod]
        public void DirectoryEntriesAndImplicitDirectoriesFormOneHierarchy()
        {
            var structure = new ArchiveFileInnerSturcture
            {
                Items = new[] { "cover.jpg", "book/chapter/page.jpg" },
                FileIndexies = new[] { 0, 1 },
                FileIndexiesSortWithDateTime = new[] { 0, 1 },
                FolderPathSeparator = '/',
                DirectoryEntryIndex = new Dictionary<string, int>(),
                FilesByFolder = new Dictionary<string, int[]>
                {
                    [""] = new[] { 0 },
                    ["book/"] = Array.Empty<int>(),
                    ["book"] = Array.Empty<int>(),
                    ["book/chapter/"] = Array.Empty<int>(),
                    ["book/chapter"] = new[] { 1 },
                },
            };
            var collection = new ArchiveImageCollection(null, null, structure, null);
            var root = collection.RootDirectoryToken;
            var book = collection.GetSubDirectories(root).Single();
            var chapter = collection.GetSubDirectories(book).Single();

            Assert.AreEqual("", root.Key);
            Assert.AreEqual("book", book.Key);
            Assert.AreEqual("book/chapter", chapter.Key);
            Assert.AreSame(root, book.ParentToken);
            Assert.AreSame(book, chapter.ParentToken);
            Assert.AreSame(chapter, collection.GetDirectoryTokenFromPath("book\\chapter\\"));
            Assert.AreEqual(1, root.FileIndexes.Length);
            Assert.AreEqual(1, chapter.FileIndexes.Length);
            Assert.AreEqual(0, chapter.Children.Count);
        }

        [TestMethod]
        public void SettingsParentFollowsArchiveHierarchy()
        {
            Assert.AreEqual(@"C:\library\book.zip?p=book/chapter", DisplaySettingsByPathRepository.GetParentPath(@"C:\library\book.zip?p=book/chapter/pages"));
            Assert.AreEqual(@"C:\library\book.zip?p=book", DisplaySettingsByPathRepository.GetParentPath(@"C:\library\book.zip?p=book/chapter"));
            Assert.AreEqual(@"C:\library\book.zip", DisplaySettingsByPathRepository.GetParentPath(@"C:\library\book.zip?p=book"));
            Assert.AreEqual(@"C:\library", DisplaySettingsByPathRepository.GetParentPath(@"C:\library\book.zip"));
        }

        [TestMethod]
        public void SingleLeafContainingAllFilesIsSelectedRegardlessOfNamesOrDepth()
        {
            var collection = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = Array.Empty<int>(),
                ["unrelated-name/"] = Array.Empty<int>(),
                ["unrelated-name/chapter"] = Array.Empty<int>(),
                ["unrelated-name/chapter/pages/"] = new[] { 0 },
                ["unrelated-name/chapter/pages"] = new[] { 1 },
            });
            Assert.AreSame(collection.GetDirectoryTokenFromPath("unrelated-name/chapter/pages"),
                collection.GetSingleLeafDirectoryContainingAllFiles());
            var context = new ArchiveImageCollectionContext(collection, collection.RootDirectoryToken, skipSingleLeafDirectory: true);
            Assert.IsFalse(context.IsExistFolderOrArchiveFileAsync(default).Result);
            Assert.IsTrue(context.IsExistImageFileAsync(default).Result);

            var unflattened = new ArchiveImageCollectionContext(collection, collection.RootDirectoryToken);
            Assert.IsTrue(unflattened.IsExistFolderOrArchiveFileAsync(default).Result);
            Assert.IsFalse(unflattened.IsExistImageFileAsync(default).Result);
        }

        [TestMethod]
        public void SingleLeafWithFilesOutsideItIsNotSelected()
        {
            var withRootFile = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = new[] { 0 },
                ["book"] = Array.Empty<int>(),
                ["book/chapter"] = new[] { 1 },
            });
            Assert.IsNull(withRootFile.GetSingleLeafDirectoryContainingAllFiles());

            var withIntermediateFile = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = Array.Empty<int>(),
                ["book"] = new[] { 0 },
                ["book/chapter"] = new[] { 1 },
            });
            Assert.IsNull(withIntermediateFile.GetSingleLeafDirectoryContainingAllFiles());
        }

        [TestMethod]
        public void MultipleLeavesOrNoLeafFilesAreNotSelected()
        {
            var multipleLeaves = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = Array.Empty<int>(),
                ["book"] = new[] { 1 },
                ["empty"] = Array.Empty<int>(),
            });
            Assert.IsNull(multipleLeaves.GetSingleLeafDirectoryContainingAllFiles());
            var context = new ArchiveImageCollectionContext(multipleLeaves, multipleLeaves.RootDirectoryToken, skipSingleLeafDirectory: true);
            Assert.IsTrue(context.IsExistFolderOrArchiveFileAsync(default).Result);
            Assert.IsFalse(context.IsExistImageFileAsync(default).Result);

            var emptyLeaf = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = Array.Empty<int>(),
                ["book"] = Array.Empty<int>(),
            });
            Assert.IsNull(emptyLeaf.GetSingleLeafDirectoryContainingAllFiles());

            var noDirectory = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = new[] { 1 },
            });
            Assert.IsNull(noDirectory.GetSingleLeafDirectoryContainingAllFiles());
        }

        [TestMethod]
        public void FolderListingSkipsEmptySingleChildAncestors()
        {
            var collection = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = Array.Empty<int>(),
                ["wrapper/"] = Array.Empty<int>(),
                ["wrapper/inner"] = Array.Empty<int>(),
                ["wrapper/inner/chapter1"] = new[] { 0 },
                ["wrapper/inner/chapter2"] = new[] { 1 },
            });
            var listingRoot = collection.GetFolderListingRoot();
            Assert.AreSame(collection.GetDirectoryTokenFromPath("wrapper/inner"), listingRoot);
            CollectionAssert.AreEquivalent(new[] { "wrapper/inner/chapter1", "wrapper/inner/chapter2" },
                collection.GetSubDirectories(listingRoot).Select(token => token.Key).ToArray());

            var context = new ArchiveImageCollectionContext(collection, collection.RootDirectoryToken, skipSingleLeafDirectory: true);
            Assert.IsTrue(context.IsExistFolderOrArchiveFileAsync(default).Result);
            Assert.IsFalse(context.IsExistImageFileAsync(default).Result);
        }

        [TestMethod]
        public void FolderListingPreservesDirectoriesWithFilesOrMultipleRootChildren()
        {
            var withRootFile = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = new[] { 0 },
                ["wrapper"] = Array.Empty<int>(),
                ["wrapper/chapter"] = new[] { 1 },
            });
            Assert.AreSame(withRootFile.RootDirectoryToken, withRootFile.GetFolderListingRoot());

            var withWrapperFile = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = Array.Empty<int>(),
                ["wrapper/"] = new[] { 0 },
                ["wrapper/chapter"] = new[] { 1 },
            });
            Assert.AreSame(withWrapperFile.RootDirectoryToken, withWrapperFile.GetFolderListingRoot());

            var withMultipleRootChildren = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = Array.Empty<int>(),
                ["wrapper"] = Array.Empty<int>(),
                ["wrapper/chapter"] = new[] { 1 },
                ["other"] = Array.Empty<int>(),
            });
            Assert.AreSame(withMultipleRootChildren.RootDirectoryToken, withMultipleRootChildren.GetFolderListingRoot());
        }

        [TestMethod]
        public void FolderListingStopsBeforeAChildContainingFiles()
        {
            var collection = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = Array.Empty<int>(),
                ["wrapper"] = Array.Empty<int>(),
                ["wrapper/inner"] = new[] { 0 },
                ["wrapper/inner/chapter"] = new[] { 1 },
            });
            var listingRoot = collection.GetFolderListingRoot();
            Assert.AreSame(collection.GetDirectoryTokenFromPath("wrapper"), listingRoot);
            Assert.AreSame(collection.GetDirectoryTokenFromPath("wrapper/inner"), collection.GetSubDirectories(listingRoot).Single());
        }

        [TestMethod]
        public void OpenDirectorySkipsSingleChildChainsFromAnyDirectory()
        {
            var collection = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = Array.Empty<int>(),
                ["other"] = new[] { 0 },
                ["book"] = Array.Empty<int>(),
                ["book/wrapper"] = Array.Empty<int>(),
                ["book/wrapper/pages"] = new[] { 1 },
            });
            var book = collection.GetDirectoryTokenFromPath("book");
            var pages = collection.GetDirectoryTokenFromPath("book/wrapper/pages");

            Assert.AreSame(collection.RootDirectoryToken, collection.GetOpenDirectory(collection.RootDirectoryToken));
            Assert.AreSame(pages, collection.GetOpenDirectory(book));
            Assert.AreSame(pages, collection.GetOpenDirectory(pages));
            Assert.AreEqual("book/wrapper/pages/", collection.GetDirectoryPageKey(pages));
            Assert.AreEqual(string.Empty, collection.GetDirectoryPageKey(collection.RootDirectoryToken));
        }

        [TestMethod]
        public void OpenDirectoryStopsAtFilesOrBranchesAndHandlesEmptyLeaf()
        {
            var collection = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = Array.Empty<int>(),
                ["wrapper"] = Array.Empty<int>(),
                ["wrapper/with-file"] = new[] { 0 },
                ["wrapper/with-file/child"] = new[] { 1 },
            });
            var withFile = collection.GetDirectoryTokenFromPath("wrapper/with-file");
            Assert.AreSame(withFile, collection.GetOpenDirectory(collection.RootDirectoryToken));
            Assert.AreSame(withFile, collection.GetOpenDirectory(withFile));

            var branches = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = Array.Empty<int>(),
                ["wrapper"] = Array.Empty<int>(),
                ["wrapper/first"] = new[] { 0 },
                ["wrapper/second"] = new[] { 1 },
            });
            Assert.AreSame(branches.GetDirectoryTokenFromPath("wrapper"), branches.GetOpenDirectory(branches.RootDirectoryToken));

            var empty = CreateCollection(new Dictionary<string, int[]>
            {
                [""] = Array.Empty<int>(),
                ["empty"] = Array.Empty<int>(),
            });
            var emptyLeaf = empty.GetOpenDirectory(empty.RootDirectoryToken);
            Assert.AreSame(empty.GetDirectoryTokenFromPath("empty"), emptyLeaf);
            Assert.IsFalse(empty.IsExistImageFromDirectory(emptyLeaf));
        }

        [TestMethod]
        public void RealArchiveBuildsCanonicalFoldersAndOpensUppercaseImageLeaf()
        {
            using var stream = CreateZip("book/", "book/chapter/", "book/chapter/PAGE.JPG");
            using var archive = SharpCompress.Archives.Zip.ZipArchive.OpenArchive(stream);
            using var db = new LiteDatabase(new MemoryStream());
            var cache = new ArchiveFileInnerStructureCache(db);
            var structure = cache.GetOrCreateStructure("book.zip", 10, archive, default);
            var collection = new ArchiveImageCollection(null, archive, structure, null);
            var leaf = collection.GetOpenDirectory(collection.RootDirectoryToken);

            CollectionAssert.AreEquivalent(new[] { "", "book", "book/chapter" }, structure.FilesByFolder.Keys.ToArray());
            CollectionAssert.AreEquivalent(new[] { "book", "book/chapter" }, structure.DirectoryEntryIndex.Keys.ToArray());
            Assert.IsTrue(structure.DirectoryEntryIndex.Values.All(index => archive.Entries.ElementAt(index).IsDirectory));
            Assert.AreEqual("book/chapter", leaf.Key);
            Assert.IsFalse(leaf.IsRoot);
            Assert.IsTrue(collection.IsExistImageFromDirectory(leaf));
            Assert.AreSame(leaf, collection.GetSingleLeafDirectoryContainingAllFiles());
        }

        [TestMethod]
        public void ExplicitDirectoriesAreNotCountedAsFilesEvenWhenCached()
        {
            using var stream = CreateZip("book/", "book/chapter/", "book/chapter/page.jpg", "book/chapter/empty/");
            using var archive = SharpCompress.Archives.Zip.ZipArchive.OpenArchive(stream);
            using var db = new LiteDatabase(new MemoryStream());
            var cache = new ArchiveFileInnerStructureCache(db);
            var structure = cache.AddOrUpdateStructure("directories.zip", 10, archive, default);
            var entries = archive.Entries.ToArray();

            Assert.AreEqual(0, structure.FilesByFolder[""].Length);
            Assert.AreEqual(0, structure.FilesByFolder["book"].Length);
            Assert.AreEqual(0, structure.FilesByFolder["book/chapter/empty"].Length);
            Assert.AreEqual("book/chapter/page.jpg", entries[structure.FilesByFolder["book/chapter"].Single()].Key);
            Assert.IsTrue(structure.FilesByFolder.Values.SelectMany(indices => indices).All(index => !entries[index].IsDirectory));

            structure.StructureVersion = 1;
            structure.FilesByFolder["book"] = new[] { structure.DirectoryEntryIndex["book/chapter"] };
            db.GetCollection<ArchiveFileInnerSturcture>().Upsert(structure);

            var rebuilt = cache.GetOrCreateStructure("directories.zip", 10, archive, default);
            Assert.AreEqual(0, rebuilt.FilesByFolder["book"].Length);
            Assert.IsTrue(rebuilt.FilesByFolder.Values.SelectMany(indices => indices).All(index => !entries[index].IsDirectory));
            var collection = new ArchiveImageCollection(null, archive, rebuilt, null);
            Assert.AreSame(collection.GetDirectoryTokenFromPath("book/chapter"), collection.GetOpenDirectory(collection.RootDirectoryToken));
        }

        [TestMethod]
        public void DirectoryPathsMisreportedAsFilesDoNotBlockSkipping()
        {
            using var stream = CreateZip("book/", "book/chapter/", "book/chapter/page.jpg");
            using var archive = SharpCompress.Archives.Zip.ZipArchive.OpenArchive(stream);
            using var db = new LiteDatabase(new MemoryStream());
            var proxy = DispatchProxy.Create<IArchive, MisreportedDirectoryArchive>();
            ((MisreportedDirectoryArchive)proxy).Source = archive;
            var structure = new ArchiveFileInnerStructureCache(db).AddOrUpdateStructure("misreported.zip", 10, proxy, default);
            var collection = new ArchiveImageCollection(null, proxy, structure, null);

            Assert.AreEqual(0, structure.FilesByFolder[""].Length);
            Assert.AreEqual(0, structure.FilesByFolder["book"].Length);
            Assert.AreEqual(1, structure.FilesByFolder["book/chapter"].Length);
            Assert.AreEqual(1, structure.FileIndexies.Length);
            Assert.AreEqual(0, structure.DirectoryEntryIndex.Count);
            Assert.AreSame(collection.GetDirectoryTokenFromPath("book/chapter"), collection.GetOpenDirectory(collection.RootDirectoryToken));
        }

        public class MisreportedDirectoryArchive : DispatchProxy
        {
            public IArchive Source { get; set; }

            protected override object Invoke(MethodInfo method, object[] args)
            {
                if (method.Name == "get_Entries")
                {
                    return Source.Entries.Select(entry =>
                    {
                        var proxy = DispatchProxy.Create<IArchiveEntry, MisreportedDirectoryEntry>();
                        ((MisreportedDirectoryEntry)proxy).Source = entry;
                        return proxy;
                    }).ToArray();
                }

                return method.Invoke(Source, args);
            }
        }

        public class MisreportedDirectoryEntry : DispatchProxy
        {
            public IArchiveEntry Source { get; set; }

            protected override object Invoke(MethodInfo method, object[] args)
            {
                return method.Name == "get_IsDirectory" ? false : method.Invoke(Source, args);
            }
        }

        [TestMethod]
        public void RealArchiveNormalizesMixedSeparatorsAndKeepsImplicitDirectories()
        {
            using var stream = CreateZip("book/", "book\\chapter\\PAGE.JPG", "book/chapter/other.PNG");
            using var archive = SharpCompress.Archives.Zip.ZipArchive.OpenArchive(stream);
            using var db = new LiteDatabase(new MemoryStream());
            var structure = new ArchiveFileInnerStructureCache(db).GetOrCreateStructure("mixed.zip", 10, archive, default);
            var collection = new ArchiveImageCollection(null, archive, structure, null);
            var leaf = collection.GetOpenDirectory(collection.RootDirectoryToken);

            CollectionAssert.AreEquivalent(new[] { "", "book", "book/chapter" }, structure.FilesByFolder.Keys.ToArray());
            CollectionAssert.AreEquivalent(new[] { "book" }, structure.DirectoryEntryIndex.Keys.ToArray());
            Assert.AreEqual("book/chapter", leaf.Key);
            Assert.AreEqual(2, leaf.FileIndexes.Length);
            Assert.AreSame(collection.GetDirectoryTokenFromPath("book"), leaf.ParentToken);
            Assert.AreEqual(0, collection.GetIndexFromKeyAsync("book/chapter/", FileSortType.TitleAscending, default).Result);
        }

        [TestMethod]
        public void OldArchiveCacheIsRebuiltEvenWhenSizeIsUnchanged()
        {
            using var stream = CreateZip("wrapper/chapter/PAGE.JPG");
            using var archive = SharpCompress.Archives.Zip.ZipArchive.OpenArchive(stream);
            using var db = new LiteDatabase(new MemoryStream());
            var cache = new ArchiveFileInnerStructureCache(db);
            var original = cache.GetOrCreateStructure("old.zip", 10, archive, default);
            original.StructureVersion = 0;
            original.FilesByFolder = new Dictionary<string, int[]> { ["wrapper/chapter"] = new[] { 0 } };
            db.GetCollection<ArchiveFileInnerSturcture>().Upsert(original);

            var rebuilt = cache.GetOrCreateStructure("old.zip", 10, archive, default);
            var collection = new ArchiveImageCollection(null, archive, rebuilt, null);
            var leaf = collection.GetOpenDirectory(collection.RootDirectoryToken);
            Assert.AreNotEqual(0, rebuilt.StructureVersion);
            CollectionAssert.AreEquivalent(new[] { "", "wrapper", "wrapper/chapter" }, rebuilt.FilesByFolder.Keys.ToArray());
            Assert.AreEqual("wrapper/chapter", leaf.Key);
            Assert.IsFalse(leaf.IsRoot);
            Assert.IsTrue(collection.IsExistImageFromDirectory(leaf));
        }

        [TestMethod]
        public void RealArchiveSkipsNonImagesOutsideLeafAndHandlesEmptyArchives()
        {
            using var stream = CreateZip("readme.txt", "wrapper/note.txt", "wrapper/page.JPG", "wrapper/page2.PnG");
            using var archive = SharpCompress.Archives.Zip.ZipArchive.OpenArchive(stream);
            using var db = new LiteDatabase(new MemoryStream());
            var cache = new ArchiveFileInnerStructureCache(db);
            var structure = cache.GetOrCreateStructure("files.zip", 10, archive, default);
            Assert.AreEqual(0, structure.FilesByFolder[""].Length);
            CollectionAssert.AreEquivalent(new[] { "wrapper/page.JPG", "wrapper/page2.PnG" },
                structure.FilesByFolder["wrapper"].Select(index => structure.Items[index]).ToArray());
            Assert.AreEqual(4, structure.FileIndexies.Length);
            Assert.AreEqual(4, structure.FileIndexiesSortWithDateTime.Length);

            structure.StructureVersion = 2;
            structure.FilesByFolder[""] = new[] { Array.IndexOf(structure.Items, "readme.txt") };
            db.GetCollection<ArchiveFileInnerSturcture>().Upsert(structure);
            structure = cache.GetOrCreateStructure("files.zip", 10, archive, default);
            Assert.AreEqual(0, structure.FilesByFolder[""].Length);

            var collection = new ArchiveImageCollection(null, archive, structure, null);
            var leaf = collection.GetDirectoryTokenFromPath("wrapper");
            Assert.AreSame(leaf, collection.GetOpenDirectory(collection.RootDirectoryToken));
            Assert.AreSame(leaf, collection.GetSingleLeafDirectoryContainingAllFiles());

            using var withCoverStream = CreateZip("cover.JPG", "wrapper/page.jpg");
            using var withCoverArchive = SharpCompress.Archives.Zip.ZipArchive.OpenArchive(withCoverStream);
            var withCover = cache.GetOrCreateStructure("cover.zip", 10, withCoverArchive, default);
            var withCoverCollection = new ArchiveImageCollection(null, withCoverArchive, withCover, null);
            Assert.AreSame(withCoverCollection.RootDirectoryToken, withCoverCollection.GetOpenDirectory(withCoverCollection.RootDirectoryToken));
            Assert.IsNull(withCoverCollection.GetSingleLeafDirectoryContainingAllFiles());

            using var noImagesStream = CreateZip("readme.txt", "wrapper/note.txt");
            using var noImagesArchive = SharpCompress.Archives.Zip.ZipArchive.OpenArchive(noImagesStream);
            var noImages = cache.GetOrCreateStructure("notes.zip", 10, noImagesArchive, default);
            var noImagesCollection = new ArchiveImageCollection(null, noImagesArchive, noImages, null);
            Assert.IsTrue(noImages.FilesByFolder.Values.All(indices => indices.Length == 0));
            Assert.AreEqual(2, noImages.FileIndexies.Length);
            Assert.IsNull(noImagesCollection.GetSingleLeafDirectoryContainingAllFiles());

            using var emptyStream = CreateZip();
            using var emptyArchive = SharpCompress.Archives.Zip.ZipArchive.OpenArchive(emptyStream);
            var empty = new ArchiveFileInnerStructureCache(db).GetOrCreateStructure("empty.zip", 0, emptyArchive, default);
            CollectionAssert.AreEquivalent(new[] { "" }, empty.FilesByFolder.Keys.ToArray());
            Assert.AreEqual(0, empty.FileIndexies.Length);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.ThrowsException<OperationCanceledException>(() =>
                new ArchiveFileInnerStructureCache(db).AddOrUpdateStructure("cancelled.zip", 0, emptyArchive, cancellation.Token));
        }

        [TestMethod]
        public void SupportedFileNamesAreCaseInsensitive()
        {
            Assert.IsTrue(SupportedFileTypesHelper.IsSupportedImageFileExtension("book/page.JpG"));
            Assert.IsTrue(SupportedFileTypesHelper.IsSupportedArchiveFileExtension("book.CbZ"));
            Assert.IsTrue(SupportedFileTypesHelper.IsSupportedEBookFileExtension("book.EpUb"));
            Assert.IsTrue(SupportedFileTypesHelper.IsSupportedMovieFileExtension("movie.Mp4"));
            Assert.IsFalse(SupportedFileTypesHelper.IsSupportedImageFileExtension("book/page.jpg.txt"));
        }

        private static MemoryStream CreateZip(params string[] names)
        {
            var stream = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var name in names)
                {
                    zip.CreateEntry(name);
                }
            }
            stream.Position = 0;
            return stream;
        }

        [TestMethod]
        public void RarThumbnailSearchPrefersCoverWithinEntryLimit()
        {
            var entries = new[] { "folder/", "page.jpg", "readme.txt", "cover.png" };
            Assert.AreEqual("cover.png", ThumbnailImageManager.FindRarThumbnailEntry(entries, x => x, 4, default));
            Assert.AreEqual("page.jpg", ThumbnailImageManager.FindRarThumbnailEntry(entries, x => x, 3, default));
            Assert.IsNull(ThumbnailImageManager.FindRarThumbnailEntry(entries, x => x, 1, default));
            Assert.IsNull(ThumbnailImageManager.FindRarThumbnailEntry(Array.Empty<string>(), x => x, 100, default));
        }

        [TestMethod]
        public void RarThumbnailSearchDoesNotEnumerateBeyondLimitOrCover()
        {
            var examined = 0;
            IEnumerable<string> Entries()
            {
                foreach (var entry in new[] { "readme.txt", "page.jpg", "cover.jpg", "later.jpg" })
                {
                    examined++;
                    yield return entry;
                }
            }

            Assert.AreEqual("page.jpg", ThumbnailImageManager.FindRarThumbnailEntry(Entries(), x => x, 2, default));
            Assert.AreEqual(2, examined);
            examined = 0;
            Assert.AreEqual("cover.jpg", ThumbnailImageManager.FindRarThumbnailEntry(Entries(), x => x, 4, default));
            Assert.AreEqual(3, examined);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            examined = 0;
            Assert.ThrowsException<OperationCanceledException>(() => ThumbnailImageManager.FindRarThumbnailEntry(Entries(), x => x, 2, cancellation.Token));
            Assert.AreEqual(0, examined);
        }

        private static ArchiveImageCollection CreateCollection(Dictionary<string, int[]> filesByFolder)
        {
            var structure = new ArchiveFileInnerSturcture
            {
                Items = new[] { "book/cover.jpg", "book/page.jpg" },
                FileIndexies = filesByFolder.Values.SelectMany(x => x).Distinct().ToArray(),
                FileIndexiesSortWithDateTime = filesByFolder.Values.SelectMany(x => x).Distinct().ToArray(),
                FolderPathSeparator = '/',
                DirectoryEntryIndex = new Dictionary<string, int>(),
                FilesByFolder = filesByFolder,
            };
            return new ArchiveImageCollection(null, null, structure, null);
        }
    }
}
