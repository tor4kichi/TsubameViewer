using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkiaSharp;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TsubameViewer.Core.Models.FolderItemListing;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace TsubameViewer.Core.Test
{
    [TestClass]
    public class ThumbnailImageSizeTest
    {
        [TestMethod]
        public async Task PngUsesSkiaAndMatchesWindowsDimensions()
        {
            var file = await CreateImageAsync(".png", BitmapEncoder.PngEncoderId);
            try
            {
                using (var handle = file.CreateSafeFileHandle(FileAccess.Read))
                using (var stream = new FileStream(handle, FileAccess.Read))
                {
                    var bounds = SKBitmap.DecodeBounds(stream);
                    Assert.AreEqual(2, bounds.Width);
                    Assert.AreEqual(3, bounds.Height);
                }

                var size = await ThumbnailImageManager.ReadImageSizeAsync(file, CancellationToken.None);
                var properties = await file.Properties.GetImagePropertiesAsync();
                Assert.AreEqual(properties.Width, size.Width);
                Assert.AreEqual(properties.Height, size.Height);
                Assert.AreEqual(2u, size.Width);
                Assert.AreEqual(3u, size.Height);
            }
            finally { await file.DeleteAsync(StorageDeleteOption.PermanentDelete); }
        }

        [TestMethod]
        public async Task UnsupportedSkiaFormatFallsBackToWindowsProperties()
        {
            var file = await CreateImageAsync(".tif", BitmapEncoder.TiffEncoderId);
            try
            {
                using (var handle = file.CreateSafeFileHandle(FileAccess.Read))
                using (var stream = new FileStream(handle, FileAccess.Read))
                {
                    Assert.AreEqual(SKImageInfo.Empty, SKBitmap.DecodeBounds(stream));
                }

                var size = await ThumbnailImageManager.ReadImageSizeAsync(file, CancellationToken.None);
                Assert.AreEqual(2u, size.Width);
                Assert.AreEqual(3u, size.Height);
            }
            finally { await file.DeleteAsync(StorageDeleteOption.PermanentDelete); }
        }

        [TestMethod]
        public async Task ExifRotationMatchesWindowsDimensions()
        {
            var file = await CreateImageAsync(".jpg", BitmapEncoder.JpegEncoderId);
            try
            {
                var jpeg = File.ReadAllBytes(file.Path);
                byte[] exif =
                {
                    0xff, 0xe1, 0, 34, 0x45, 0x78, 0x69, 0x66, 0, 0,
                    0x49, 0x49, 42, 0, 8, 0, 0, 0, 1, 0,
                    0x12, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0,
                };
                using (var handle = file.CreateSafeFileHandle(FileAccess.Write))
                using (var stream = new FileStream(handle, FileAccess.Write))
                {
                    stream.Write(jpeg, 0, 2);
                    stream.Write(exif, 0, exif.Length);
                    stream.Write(jpeg, 2, jpeg.Length - 2);
                    stream.SetLength(jpeg.Length + exif.Length);
                }

                var size = await ThumbnailImageManager.ReadImageSizeAsync(file, CancellationToken.None);
                var properties = await file.Properties.GetImagePropertiesAsync();
                Assert.AreEqual(properties.Width, size.Width);
                Assert.AreEqual(properties.Height, size.Height);
                Assert.AreEqual(3u, size.Width);
                Assert.AreEqual(2u, size.Height);
            }
            finally { await file.DeleteAsync(StorageDeleteOption.PermanentDelete); }
        }

        [TestMethod]
        public async Task ImageSizeReadHonorsCancellation()
        {
            var file = await CreateImageAsync(".png", BitmapEncoder.PngEncoderId);
            try
            {
                using var cancellation = new CancellationTokenSource();
                cancellation.Cancel();
                try
                {
                    await ThumbnailImageManager.ReadImageSizeAsync(file, cancellation.Token);
                    Assert.Fail("Expected cancellation.");
                }
                catch (OperationCanceledException) { }
            }
            finally { await file.DeleteAsync(StorageDeleteOption.PermanentDelete); }
        }

        private static async Task<StorageFile> CreateImageAsync(string extension, Guid encoderId)
        {
            var file = await ApplicationData.Current.TemporaryFolder.CreateFileAsync(Guid.NewGuid() + extension);
            using (var stream = await file.OpenAsync(FileAccessMode.ReadWrite))
            {
                var encoder = await BitmapEncoder.CreateAsync(encoderId, stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, 2, 3, 96, 96, new byte[2 * 3 * 4]);
                await encoder.FlushAsync();
            }
            return file;
        }
    }
}