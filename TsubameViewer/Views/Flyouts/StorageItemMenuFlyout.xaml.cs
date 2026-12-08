using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using I18NPortable;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using TsubameViewer.Contracts.Notification;
using TsubameViewer.Core.Contracts.Services;
using TsubameViewer.Core.Models;
using TsubameViewer.Core.Models.Albam;
using TsubameViewer.Core.Models.FolderItemListing;
using TsubameViewer.Core.Models.ImageViewer.ImageSource;
using TsubameViewer.Core.Models.SourceFolders;
using TsubameViewer.Helpers;
using TsubameViewer.ViewModels;
using TsubameViewer.ViewModels.Albam.Commands;
using TsubameViewer.ViewModels.PageNavigation.Commands;
using TsubameViewer.ViewModels.SourceFolders.Commands;
using TsubameViewer.Views.Helpers;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using ZLinq;

#nullable enable
namespace TsubameViewer.Views.Flyouts;

public sealed partial class StorageItemMenuFlyout : MenuFlyout
{
    public bool IsRootPage { get; set; } = false;
    public bool IsAccessHistory { get; set; } = false;
    bool _isInitialized;

    public StorageItemMenuFlyout()
    {
        InitializeComponent();
        Opening += StorageItemMenuFlyout_Opening;
    }

    void StorageItemMenuFlyout_Opening(object sender, object e)
    {
        if (_isInitialized) { return; }

        OpenListupItem.Command = Ioc.Default.GetService<OpenSecondaryListupCommand>();
        OpenViewerItem.Command = Ioc.Default.GetService<OpenImageViewerCommand>();
        OpenViewerItemWithSecondaryWindow.Command = Ioc.Default.GetService<OpenViewerWithSecondaryWindowCommand>();
        SetThumbnailImageMenuItem.Command = Ioc.Default.GetService<ChangeStorageItemThumbnailImageCommand>();
        ResetThumbnailImageMenuItem.Command = Ioc.Default.GetService<ResetThumbnailImageCommand>();
        RemoveFromAccessListMenuItem.Command = Ioc.Default.GetService<RegisterItemRemoveFromAccessListCommand>();
        SelectedItems_AddFavariteImageMenuItem.Command = Ioc.Default.GetService<FavoriteToggleCommand>();
        SaveImageMenuItem.Command = Ioc.Default.GetService<SaveImageCommand>();
        SaveArchiveDirectoryMenuItem.Command = Ioc.Default.GetService<SaveArchiveDirectoryToArchiveCommand>();
        StorageItemDeleteMenuItem.Command = Ioc.Default.GetService<FileDeleteCommand>();
        AddSecondaryTile.Command = Ioc.Default.GetService<SecondaryTileAddCommand>();
        RemoveSecondaryTile.Command = Ioc.Default.GetService<SecondaryTileRemoveCommand>();
        OpenWithExplorerItem.Command = Ioc.Default.GetService<OpenWithExplorerCommand>();
        SelectedItems_OpenWithExplorerItem.Command = OpenWithExplorerItem.Command;
        OpenWithExternalAppMenuItem.Command = Ioc.Default.GetService<OpenWithExternalApplicationCommand>();
        ToggleReadingFinishedStateItem.Command = ToggleReadingFinishedStateCommand;
        ToggleFavoriteMenuItem.Command = Ioc.Default.GetRequiredService<FavoriteToggleCommand>(); 

        _isInitialized = true;
    }

    readonly Lazy<ISecondaryTileManager> _secondaryTileManager = new(() => Ioc.Default.GetRequiredService<ISecondaryTileManager>());
    readonly Lazy<FavoriteAlbam> _favoriteAlbam = new(() => Ioc.Default.GetRequiredService<FavoriteAlbam>());
    readonly Lazy<LocalBookmarkRepository> _bookmarkRepository = new(() => Ioc.Default.GetRequiredService<LocalBookmarkRepository>());
    bool _isAddingFolderToAppMenu;

    static bool IsFolderRegistered(SourceStorageItemsRepository repository, string path)
    {
        return repository.GetParsistantItemsFromCache()
            .Any(entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase));
    }

    async void FolderAndArchiveMenuFlyout_Opened(object sender, object e)
    {
        long time = TimeProvider.System.GetTimestamp();

        var flyout = (FlyoutBase)sender;
        IStorageItemViewModel? itemVM = flyout.Target.DataContext as IStorageItemViewModel;
        if (itemVM == null && flyout.Target is Control content)
        {
            itemVM = (content as ContentControl)?.Content as IStorageItemViewModel;
        }

        if (itemVM == null)
        {
            flyout.Hide();
            return;
        }

        if (itemVM is IStorageItemResolver itemResolver
            && !await itemResolver.EnsureStorageItemAsync(default))
        {
            flyout.Hide();
            return;
        }

        var sourceStorageItemsRepository = Ioc.Default.GetRequiredService<SourceStorageItemsRepository>();
        AddFolderToAppMenuItem.CommandParameter = itemVM;
        AddFolderToAppMenuItem.IsEnabled = !_isAddingFolderToAppMenu;
        AddFolderToAppMenuItem.Visibility = (IsAccessHistory
            && itemVM.Item is StorageItemImageSource { StorageItem: StorageFolder }
            && !IsFolderRegistered(sourceStorageItemsRepository, itemVM.Path)).TrueToVisible();

        if (itemVM.Selection is not null and var selection && selection.IsSelectionModeEnabled && selection.SelectedItems.Count >= 2)
        {
            SelectItemsSubItem.Visibility = Visibility.Visible;
            SelectedItems_AddFavariteImageMenuItem.CommandParameter = selection.SelectedItems;
            SelectedItems_AddFavariteImageMenuItem.Text = selection.SelectedItems.All(x => _favoriteAlbam.Value.IsFavorite(x.Path))
                ? "Favorite_RemoveItem".Translate()
                : "Favorite_AddItem".Translate();

            SelectedItems_OpenWithExplorerItem.CommandParameter = selection.SelectedItems;
        }
        else
        {
            SelectItemsSubItem.Visibility = Visibility.Collapsed;
        }

        if (itemVM.Item is StorageItemImageSource or ArchiveEntryImageSource or PdfPageImageSource)
        {
            OpenListupItem.CommandParameter = itemVM;
            OpenListupItem.Visibility = (itemVM.Type is Core.Models.StorageItemTypes.Archive or Core.Models.StorageItemTypes.Folder or Core.Models.StorageItemTypes.EBook).TrueToVisible();
            OpenViewerItem.CommandParameter = itemVM;
            OpenViewerItem.Visibility = (itemVM.Type is Core.Models.StorageItemTypes.Archive or Core.Models.StorageItemTypes.Folder or Core.Models.StorageItemTypes.EBook).TrueToVisible();
            OpenViewerItemWithSecondaryWindow.CommandParameter = itemVM;
            OpenViewerItemWithSecondaryWindow.Visibility = (itemVM.Type is Core.Models.StorageItemTypes.Image or Core.Models.StorageItemTypes.Folder or Core.Models.StorageItemTypes.Archive or Core.Models.StorageItemTypes.EBook or Core.Models.StorageItemTypes.Movie).TrueToVisible();
            SetThumbnailImageMenuItem.CommandParameter = itemVM;
            SetThumbnailImageMenuItem.Visibility = (IsRootPage is false && itemVM.Type is Core.Models.StorageItemTypes.Image or Core.Models.StorageItemTypes.Folder or Core.Models.StorageItemTypes.Archive or Core.Models.StorageItemTypes.EBook or Core.Models.StorageItemTypes.Movie).TrueToVisible();

            ResetThumbnailImageMenuItem.CommandParameter = itemVM;
            ResetThumbnailImageMenuItem.Visibility = (itemVM.Type is Core.Models.StorageItemTypes.Folder or Core.Models.StorageItemTypes.Archive or Core.Models.StorageItemTypes.EBook or Core.Models.StorageItemTypes.Movie).TrueToVisible();

            SaveImageMenuItem.CommandParameter = itemVM;
            SaveImageMenuItem.Visibility = (!IsRootPage && (itemVM.Type is Core.Models.StorageItemTypes.Image or Core.Models.StorageItemTypes.AlbamImage)).TrueToVisible();

            SaveArchiveDirectoryMenuItem.CommandParameter = itemVM;
            SaveArchiveDirectoryMenuItem.Visibility = (!IsRootPage && (itemVM.Type is Core.Models.StorageItemTypes.ArchiveFolder)).TrueToVisible();

            RemoveFromAccessListMenuItem.CommandParameter = itemVM;
            RemoveFromAccessListMenuItem.Visibility = IsRootPage.TrueToVisible();

            if (itemVM.Path is not null)
            {
                bool isExistTile = _secondaryTileManager.Value.ExistTile(itemVM.Path);
                AddSecondaryTile.CommandParameter = itemVM;
                AddSecondaryTile.Visibility = isExistTile.FalseToVisible();

                RemoveSecondaryTile.CommandParameter = itemVM;
                RemoveSecondaryTile.Visibility = isExistTile.TrueToVisible();
            }
            else
            {
                AddSecondaryTile.Visibility = Visibility.Collapsed;
                RemoveSecondaryTile.Visibility = Visibility.Collapsed;
            }

            StorageItemDeleteMenuItem.CommandParameter = itemVM;
            StorageItemDeleteMenuItem.Visibility = (IsRootPage is false && itemVM.Item is StorageItemImageSource).TrueToVisible();

            OpenWithExplorerItem.CommandParameter = itemVM;                
            OpenWithExplorerItem.Visibility = (itemVM.Item is StorageItemImageSource).TrueToVisible();

            OpenWithExternalAppMenuItem.CommandParameter = itemVM;                
            OpenWithExternalAppMenuItem.Visibility = (itemVM.Item is StorageItemImageSource item && item.StorageItem is StorageFile).TrueToVisible();
        }
        else if (itemVM.Item is ArchiveDirectoryImageSource)
        {
            OpenListupItem.CommandParameter = itemVM;
            OpenListupItem.Visibility = Visibility.Visible;
            OpenViewerItem.CommandParameter = itemVM;
            OpenViewerItem.Visibility = Visibility.Visible;
            OpenViewerItemWithSecondaryWindow.CommandParameter = itemVM;
            OpenViewerItemWithSecondaryWindow.Visibility = Visibility.Visible;

            SetThumbnailImageMenuItem.CommandParameter = null;
            SetThumbnailImageMenuItem.Visibility = Visibility.Collapsed;
            ResetThumbnailImageMenuItem.CommandParameter = null;
            ResetThumbnailImageMenuItem.Visibility = Visibility.Collapsed;

            SaveImageMenuItem.CommandParameter = null;
            SaveImageMenuItem.Visibility = Visibility.Collapsed;

            SaveArchiveDirectoryMenuItem.CommandParameter = itemVM;
            SaveArchiveDirectoryMenuItem.Visibility = (!IsRootPage && (itemVM.Type is Core.Models.StorageItemTypes.ArchiveFolder)).TrueToVisible();

            AddSecondaryTile.Visibility = Visibility.Collapsed;
            RemoveSecondaryTile.Visibility = Visibility.Collapsed;

            StorageItemDeleteMenuItem.Visibility = Visibility.Collapsed;

            OpenWithExplorerItem.CommandParameter = itemVM;
            OpenWithExplorerItem.Visibility = Visibility.Collapsed;

            OpenWithExternalAppMenuItem.CommandParameter = itemVM;
            OpenWithExternalAppMenuItem.Visibility = Visibility.Collapsed;

            SendOtherFolderMenuItem.Visibility = Visibility.Collapsed;
        }
        else if (itemVM.Item is AlbamImageSource albamImageSource)
        {
            bool isFavAlbamItem = albamImageSource.AlbamId == FavoriteAlbam.FavoriteAlbamId;

            OpenListupItem.CommandParameter = itemVM;
            OpenListupItem.Visibility = Visibility.Visible;
            OpenViewerItem.CommandParameter = itemVM;
            OpenViewerItem.Visibility = Visibility.Visible;
            OpenViewerItemWithSecondaryWindow.CommandParameter = itemVM;
            OpenViewerItemWithSecondaryWindow.Visibility = Visibility.Visible;

            SetThumbnailImageMenuItem.CommandParameter = null;
            SetThumbnailImageMenuItem.Visibility = Visibility.Collapsed;
            ResetThumbnailImageMenuItem.CommandParameter = null;
            ResetThumbnailImageMenuItem.Visibility = Visibility.Collapsed;

            SaveImageMenuItem.CommandParameter = itemVM;
            SaveImageMenuItem.Visibility = Visibility.Visible;

            SaveArchiveDirectoryMenuItem.CommandParameter = null;
            SaveArchiveDirectoryMenuItem.Visibility = Visibility.Collapsed;

            RemoveFromAccessListMenuItem.Visibility = Visibility.Collapsed;

            AddSecondaryTile.Visibility = Visibility.Collapsed;
            RemoveSecondaryTile.Visibility = Visibility.Collapsed;

            StorageItemDeleteMenuItem.Visibility = Visibility.Collapsed;

            OpenWithExplorerItem.CommandParameter = itemVM;
            OpenWithExplorerItem.Visibility = Visibility.Collapsed;

            OpenWithExternalAppMenuItem.CommandParameter = itemVM;
            OpenWithExternalAppMenuItem.Visibility = Visibility.Collapsed;
        }
        else if (itemVM.Item is AlbamItemImageSource albamItem)
        {
            bool isFavAlbamItem = albamItem.AlbamId == FavoriteAlbam.FavoriteAlbamId;

            AlbamItemType itemType = albamItem.GetAlbamItemType();
            var type = SupportedFileTypesHelper.StorageItemToStorageItemTypes(albamItem);
            OpenListupItem.CommandParameter = itemVM;
            OpenListupItem.Visibility = (type is Core.Models.StorageItemTypes.Archive or Core.Models.StorageItemTypes.ArchiveFolder or Core.Models.StorageItemTypes.Folder).TrueToVisible();
            OpenViewerItem.CommandParameter = itemVM;
            OpenViewerItem.Visibility = (type is Core.Models.StorageItemTypes.Archive or Core.Models.StorageItemTypes.ArchiveFolder or Core.Models.StorageItemTypes.Folder).TrueToVisible();
            OpenViewerItemWithSecondaryWindow.CommandParameter = itemVM;
            OpenViewerItemWithSecondaryWindow.Visibility = (type is Core.Models.StorageItemTypes.Archive or Core.Models.StorageItemTypes.ArchiveFolder or Core.Models.StorageItemTypes.Folder).TrueToVisible(); ;

            SetThumbnailImageMenuItem.Visibility = Visibility.Collapsed;
            ResetThumbnailImageMenuItem.Visibility = Visibility.Collapsed;
            RemoveFromAccessListMenuItem.Visibility = Visibility.Collapsed;

            SaveImageMenuItem.CommandParameter = itemVM;
            SaveImageMenuItem.Visibility = Visibility.Collapsed;

            SaveArchiveDirectoryMenuItem.CommandParameter = null;
            SaveArchiveDirectoryMenuItem.Visibility = Visibility.Collapsed;

            AddSecondaryTile.Visibility = Visibility.Collapsed;
            RemoveSecondaryTile.Visibility = Visibility.Collapsed;

            StorageItemDeleteMenuItem.CommandParameter = itemVM;
            StorageItemDeleteMenuItem.Visibility = (type is Core.Models.StorageItemTypes.Folder 
                or Core.Models.StorageItemTypes.Archive 
                or Core.Models.StorageItemTypes.EBook 
                or Core.Models.StorageItemTypes.Movie 
                or Core.Models.StorageItemTypes.Image)
                .TrueToVisible();

            OpenWithExplorerItem.CommandParameter = itemVM;
            OpenWithExplorerItem.Visibility = Visibility.Visible;

            OpenWithExternalAppMenuItem.CommandParameter = itemVM;
            OpenWithExternalAppMenuItem.Visibility = Visibility.Visible;
        }
        else
        {
            this.Hide();
            return;
        }

        FileControlMenuSeparator.Visibility =
            (StorageItemDeleteMenuItem.Visibility == Visibility.Visible                
            )
            .TrueToVisible()
            ;

        var isFav = _favoriteAlbam.Value.IsFavorite(itemVM.Path);
        ToggleFavoriteMenuItem.Text = isFav
            ? "Favorite_RemoveItem".Translate()
            : "Favorite_AddItem".Translate();
        ToggleFavoriteMenuItem.IsChecked = isFav;
        ToggleFavoriteMenuItem.CommandParameter = itemVM;

        //FolderAndArchiveMenuSeparator1.Visibility = (
        //    AddSecondaryTile.Visibility == Visibility.Visible
        //    || RemoveSecondaryTile.Visibility == Visibility.Visible
        //    ).TrueToVisible();

        FolderAndArchiveMenuSeparator2.Visibility = (
            OpenWithExplorerItem.Visibility == Visibility.Visible
            || OpenWithExternalAppMenuItem.Visibility == Visibility.Visible
            ).TrueToVisible();

        if (IsRootPage is true)
        {
            SetThumbnailImageMenuItem.Visibility = Visibility.Collapsed;            
        }

        RemoveFromAccessListMenuItem.Visibility = IsRootPage.TrueToVisible();
        ((RegisterItemRemoveFromAccessListCommand)RemoveFromAccessListMenuItem.Command).PreferredListType = IsAccessHistory
            ? SourceStorageItemsRepository.TokenListType.MostRecentlyUsedList
            : SourceStorageItemsRepository.TokenListType.FutureAccessList;
        RemoveFromAccessListMenuItem.CommandParameter = itemVM;


        if (IsRootPage)
        {
            SendOtherFolderMenuItem.Visibility = Visibility.Collapsed;
        }
        else
        {
            SendOtherFolderMenuItem.Visibility = 
                (itemVM.Type is not Core.Models.StorageItemTypes.ArchiveFolder
                && itemVM.Item is not AlbamImageSource).TrueToVisible();
            if (SendOtherFolderMenuItem.Visibility == Visibility.Visible)
            {
                var messenger = Ioc.Default.GetRequiredService<IMessenger>();
                var sourceFolderRegistrationRepository = Ioc.Default.GetRequiredService<SourceStorageItemsRepository>();
                var writeAccessHelper = Ioc.Default.GetRequiredService<StorageWriteAccessHelper>();
                SendOtherFolderMenuItem.Items.Clear();
                var parentFolderPath = Path.GetDirectoryName(itemVM.Path);
                foreach (SourceStorageItemsRepository.TokenToPathEntry item in sourceFolderRegistrationRepository.GetParsistantItemsFromCache().AsValueEnumerable().OrderBy(x => x.Order))
                {
                    var menuItem = new MenuFlyoutItem()
                    {
                        Text = Path.GetFileName(item.Path),
                        Command = new SendToOtherFolderCommand(item, sourceFolderRegistrationRepository, messenger, writeAccessHelper),
                        CommandParameter = itemVM,
                        IsEnabled = !parentFolderPath.Equals(item.Path, System.StringComparison.Ordinal),
                    };
                    SendOtherFolderMenuItem.Items.Add(menuItem);
                }
            }
        }

        if (itemVM.Type is Core.Models.StorageItemTypes.Archive or Core.Models.StorageItemTypes.EBook or Core.Models.StorageItemTypes.Movie)
        {
            var facade = _bookmarkRepository.Value.GetBookmarkFacade(itemVM.Path);
            ToggleReadingFinishedStateItem.CommandParameter = itemVM;
            ToggleReadingFinishedStateItem.Text = facade.IsFinishedReading
                ? "ReadingState_ToggleToUnfinished".Translate()
                : "ReadingState_ToggleToFinished".Translate();
            ToggleReadingFinishedStateItem.Visibility = Visibility.Visible;
        }
        else
        {
            ToggleReadingFinishedStateItem.Visibility = Visibility.Collapsed;
        }
        

        Debug.WriteLine($"StorateItemMenuFlyout.Opened: {TimeProvider.System.GetElapsedTime(time)}");
    }

    void AddFolderToAppMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (_isAddingFolderToAppMenu) { return; }
        if (AddFolderToAppMenuItem.CommandParameter is not IStorageItemViewModel itemVM
            || itemVM.Item is not StorageItemImageSource { StorageItem: StorageFolder folder })
        {
            throw new InvalidOperationException("The selected access history item is not a folder.");
        }

        AsyncTaskErrorHandler.Handle((this, folder), static async state =>
        {
            var (flyout, folder) = state;
            flyout._isAddingFolderToAppMenu = true;
            try
            {
                var repository = Ioc.Default.GetRequiredService<SourceStorageItemsRepository>();
                if (!IsFolderRegistered(repository, folder.Path))
                {
                    await repository.AddItemPersistantAsync(folder, SourceOriginConstants.AccessHistory);
                }

                Ioc.Default.GetRequiredService<IMessenger>()
                    .SendShowTextNotificationMessage("FolderAddedToAppMenu".Translate(folder.Name));
            }
            finally
            {
                flyout._isAddingFolderToAppMenu = false;
            }
        });
    }


    [RelayCommand]
    void ToggleReadingFinishedState(IStorageItemViewModel? itemVM)
    {
        if (itemVM == null) { return; }

        var facade = _bookmarkRepository.Value.GetBookmarkFacade(itemVM.Path);
        facade.IsFinishedReading = !facade.IsFinishedReading;
        itemVM.UpdateLastReadPosition();
        Ioc.Default.GetRequiredService<IMessenger>().SendShowTextNotificationMessage(facade.IsFinishedReading
            ? "ReadingState_SetToFinished".Translate()
            : "ReadingState_SetToUnfinished".Translate());
    }
}
