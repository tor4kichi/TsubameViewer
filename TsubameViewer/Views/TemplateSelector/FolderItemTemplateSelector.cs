using System;
using System.Collections.Generic;
using System.Text;
using TsubameViewer.Core.Models;
using TsubameViewer.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

#nullable enable
namespace TsubameViewer.Views.TemplateSelector;

public sealed class FolderItemTemplateSelector : DataTemplateSelector
{
    public Microsoft.UI.Xaml.DataTemplate? LazyFolderOrArchiveFile { get; set; }
    public Microsoft.UI.Xaml.DataTemplate? AddNewFolder { get; set; }
    public Microsoft.UI.Xaml.DataTemplate? Folder { get; set; }
    public Microsoft.UI.Xaml.DataTemplate? Image { get; set; }
    public Microsoft.UI.Xaml.DataTemplate? Archive { get; set; }
    public Microsoft.UI.Xaml.DataTemplate? ArchiveFolder { get; set; }
    public Microsoft.UI.Xaml.DataTemplate? Albam { get; set; }
    public Microsoft.UI.Xaml.DataTemplate? AlbamImage { get; set; }
    public Microsoft.UI.Xaml.DataTemplate? EBook { get; set; }
    public Microsoft.UI.Xaml.DataTemplate? Movie { get; set; }

    protected override Microsoft.UI.Xaml.DataTemplate? SelectTemplateCore(object item)
    {
        return SelectTemplateCore(item, null!);
    }
    protected override Microsoft.UI.Xaml.DataTemplate? SelectTemplateCore(object item, DependencyObject container)
    {        
        if (item is LazyFolderOrArchiveFileViewModel)
        {
            return LazyFolderOrArchiveFile;
        }
        else if (item is IStorageItemViewModel itemVM)
        {
            return itemVM.Type switch
            {
                StorageItemTypes.Image => Image,
                StorageItemTypes.Folder => Folder,
                StorageItemTypes.Archive => Archive,
                StorageItemTypes.ArchiveFolder => ArchiveFolder,
                StorageItemTypes.Albam => Albam,
                StorageItemTypes.AlbamImage => AlbamImage,
                StorageItemTypes.EBook => EBook,
                StorageItemTypes.AddFolder => AddNewFolder,
                StorageItemTypes.AddAlbam => AddNewFolder,
                StorageItemTypes.Movie => Movie,
                _ => Image,
            };
        }
        
        return base.SelectTemplateCore(item, container);
    }
}
