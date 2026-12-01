using CommunityToolkit.Mvvm.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TsubameViewer.Core.Models.Navigation;
using Windows.Storage;
using Windows.Storage.Streams;

namespace TsubameViewer.Core.Models.ImageViewer.ImageSource;

public sealed class PdfPageImageSource : IImageSource
{
    private readonly ImageViewerSettings _imageViewerSettings;

    public PdfPageImageSource(
        int pageIndex,
        SizeF size,
        StorageFile storageItem, 
        ImageViewerSettings imageViewerSettings
        )
    {
        Name = (pageIndex + 1).ToString();
        DateCreated = storageItem.DateCreated.DateTime;
        PageIndex = pageIndex;
        Size = size;
        StorageItem = storageItem;
        _imageViewerSettings = imageViewerSettings;        

        Path = PageNavigationConstants.MakeStorageItemIdWithPage(storageItem.Path, (pageIndex + 1).ToString());
    }

    public string Name { get; }

    public string Path { get; }
    public DateTime DateCreated { get; }
    public int PageIndex { get; }
    public SizeF Size { get; }
    public StorageFile StorageItem { get; }

    public SizeF? PreCulcuratedSize => Size;

    IStorageItem IImageSource.StorageItem => StorageItem;

    public async ValueTask<SizeF?> TryGetSizedImageStreamAsync(int requestedSize, Stream imageStream, CancellationToken ct = default)
    {
        using (var pdfStream = await StorageItem.OpenStreamForReadAsync())
        {
            // Note: Jpegだとリリースビルド時のタブレット端末でクラッシュする
            PDFtoImage.Conversion.SaveWebp(imageStream, pdfStream, page: PageIndex, 
                options: new PDFtoImage.RenderOptions(Dpi: 96, Height: requestedSize, WithAspectRatio: true));

            ct.ThrowIfCancellationRequested();

            await imageStream.FlushAsync();
            imageStream.Seek(0, SeekOrigin.Begin);

            var ratio = requestedSize / Size.Width;

            ct.ThrowIfCancellationRequested();
            return new SizeF(requestedSize, Size.Height * ratio);
        }
    }

    public async ValueTask<Stream> GetImageStreamAsync(CancellationToken ct)
    {
        var memoryStream = new MemoryStream();
        await Task.Run(async () => 
        {
            using (var pdfStream = await StorageItem.OpenStreamForReadAsync())
            {
                // Note: Jpegだとリリースビルド時のタブレット端末でクラッシュする
                PDFtoImage.Conversion.SaveWebp(memoryStream, pdfStream, page: PageIndex);
            }
        }, ct);
        memoryStream.Seek(0, SeekOrigin.Begin);
        return memoryStream;
    }

    public async ValueTask<IRandomAccessStream> GetImageRandomAccessStreamAsync(CancellationToken ct)
    {
        var memoryStream = new InMemoryRandomAccessStream();
        await Task.Run(async () =>
        {
            using (var pdfStream = await StorageItem.OpenStreamForReadAsync())
            {
                // Note: Jpegだとリリースビルド時のタブレット端末でクラッシュする
                PDFtoImage.Conversion.SaveWebp(memoryStream.AsStreamForWrite(), pdfStream, page: PageIndex);
            }
        }, ct);
        memoryStream.Seek(0);
        return memoryStream;
    }

    public bool Equals(IImageSource other)
    {
        if (other == null) { return false; }
        if (other is PdfPageImageSource image)
        {
            return this.PageIndex == image.PageIndex;
        }
        else
        {
            return this.Path.Equals(other.Path, StringComparison.Ordinal);
        }
    }

    public override string ToString()
    {
        return Path;
    }
}

public sealed class PdfBookmarkImageSource : IImageSource
{
    private readonly PdfPageImageSource _page;

    public PdfBookmarkImageSource(string name, PdfPageImageSource page)
    {
        Name = name;
        _page = page;
    }

    public string Name { get; }
    public int PageIndex => _page.PageIndex;
    public IStorageItem StorageItem => _page.StorageItem;
    public string Path => _page.Path;
    public DateTime DateCreated => _page.DateCreated;
    public SizeF? PreCulcuratedSize => _page.PreCulcuratedSize;
    public ValueTask<SizeF?> TryGetSizedImageStreamAsync(int requestedSize, Stream imageStream, CancellationToken ct = default)
        => _page.TryGetSizedImageStreamAsync(requestedSize, imageStream, ct);
    public ValueTask<Stream> GetImageStreamAsync(CancellationToken ct = default) => _page.GetImageStreamAsync(ct);
    public ValueTask<IRandomAccessStream> GetImageRandomAccessStreamAsync(CancellationToken ct) => _page.GetImageRandomAccessStreamAsync(ct);
    public bool Equals(IImageSource other) => other is PdfBookmarkImageSource bookmark && Name == bookmark.Name && Path == bookmark.Path;
}
