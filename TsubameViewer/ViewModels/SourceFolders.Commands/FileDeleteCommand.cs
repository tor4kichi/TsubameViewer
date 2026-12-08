using CommunityToolkit.Mvvm.Messaging;
using I18NPortable;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TsubameViewer.Contracts.Notification;
using TsubameViewer.Contracts.Services;
using TsubameViewer.Core.Models;
using TsubameViewer.Core.Models.Albam;
using TsubameViewer.Core.Models.ImageViewer;
using TsubameViewer.Core.Models.ImageViewer.ImageSource;
using TsubameViewer.Core.Models.Maintenance;
using TsubameViewer.Core.Models.SourceFolders;
using TsubameViewer.Helpers;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
#nullable enable
namespace TsubameViewer.ViewModels.SourceFolders.Commands;

public sealed class FileDeleteCommand : ImageSourceCommandBase
{
    readonly IMessenger _messenger;
    readonly IFileControlDialogService _fileControlDialogService;
    readonly StorageWriteAccessHelper _writeAccessHelper;

    public FileDeleteCommand(
        IMessenger messenger,
        IFileControlDialogService fileControlDialogService,
        StorageWriteAccessHelper writeAccessHelper
        )
    {
        _messenger = messenger;
        _fileControlDialogService = fileControlDialogService;
        _writeAccessHelper = writeAccessHelper;
    }

    protected override bool CanExecute(IImageSource imageSource)
    {
        var type = SupportedFileTypesHelper.StorageItemToStorageItemTypes(imageSource);
        return type is Core.Models.StorageItemTypes.Archive
            or Core.Models.StorageItemTypes.Folder
            or Core.Models.StorageItemTypes.EBook
            or Core.Models.StorageItemTypes.Movie
            or Core.Models.StorageItemTypes.Image;
    }

    protected override async void Execute(IImageSource imageSource)
    {
        if (imageSource.StorageItem is IStorageItem item)
        {
            var shiftPressing = Window.Current.CoreWindow.GetKeyState(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)
                || Window.Current.CoreWindow.GetKeyState(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            var (isDelete, isDeletePermanent) = await _fileControlDialogService.ConfirmFileDeletionAsync(item, shiftPressing);
            if (isDelete)
            {
                try
                {
                    if (!await DeleteItemAsync(item, isDeletePermanent)) { return; }
                    _messenger.Send(new StorageItemNotFoundMessage(item.Path));
                    _messenger.Send(new StroageItemAccessRemovedMessage(item.Path));                    
                }
                catch (FileNotFoundException)
                {
                    
                }
                catch (Exception)
                {
                    if (item is StorageFile)
                    {
                        _messenger.SendShowTextNotificationMessage("FileDeleteFailed".Translate(item.Name));
                    }
                    else if (item is StorageFolder)
                    {
                        _messenger.SendShowTextNotificationMessage("FolderDeleteFailed".Translate(item.Name));
                    }
                }
            }
        }
        else if (imageSource is AlbamItemImageSource albamItem)
        {
            
        }
    }

    protected override async void Execute(IEnumerable<IImageSource> imageSources)
    {
        if (imageSources.Any(x => x.StorageItem != null))
        {
            var fixedImages = imageSources.ToArray();
            var item = imageSources.First(x => x.StorageItem != null).StorageItem;
            var shiftPressing = Window.Current.CoreWindow.GetKeyState(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)
                || Window.Current.CoreWindow.GetKeyState(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            var (isDelete, isDeletePermanent) = await _fileControlDialogService.ConfirmFileDeletionAsync(item, shiftPressing);
            if (isDelete)
            {
                try
                {
                    foreach (var deleted in fixedImages)
                    {
                        if (deleted.StorageItem is not IStorageItem storageItem) { continue; }
                        if (!await DeleteItemAsync(storageItem, isDeletePermanent)) { return; }
                        _messenger.Send(new StorageItemNotFoundMessage(deleted.Path));
                        _messenger.Send(new StroageItemAccessRemovedMessage(deleted.Path));
                    }
                }
                catch (FileNotFoundException)
                {

                }
                catch (Exception)
                {
                    if (item is StorageFile)
                    {
                        _messenger.SendShowTextNotificationMessage("FileDeleteFailed".Translate(item.Name));
                    }
                    else if (item is StorageFolder)
                    {
                        _messenger.SendShowTextNotificationMessage("FolderDeleteFailed".Translate(item.Name));
                    }
                }
            }
        }
    }

    private Task<bool> DeleteItemAsync(IStorageItem item, bool isDeletePermanent)
    {
        var option = isDeletePermanent ? StorageDeleteOption.PermanentDelete : StorageDeleteOption.Default;
        var containingFolderPath = Path.GetDirectoryName(item.Path) ?? item.Path;
        return _writeAccessHelper.RunWithAccessRetryAsync(
            new[] { containingFolderPath },
            () => item.DeleteAsync(option).AsTask(),
            async grants =>
            {
                var writableItem = await grants.GetItemAsync(item.Path);
                await writableItem.DeleteAsync(option).AsTask();
            });
    }
}
