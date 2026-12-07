using I18NPortable;
using CommunityToolkit.Mvvm.Messaging;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using TsubameViewer.Core.Models.SourceFolders;
using TsubameViewer.Core.Models.Navigation;
using TsubameViewer.Services.Navigation;
using TsubameViewer;
using TsubameViewer.ViewModels.PageNavigation;
using TsubameViewer.Views;
#nullable enable
namespace TsubameViewer.ViewModels.SourceFolders.Commands;

public sealed class SourceChoiceCommand : CommandBase
{
    readonly IMessenger _messenger;
    readonly SourceStorageItemsRepository _SourceStorageItemsRepository;

    public SourceChoiceCommand(
        IMessenger messenger,
        SourceStorageItemsRepository sourceStorageItemsRepository
        )
    {
        _messenger = messenger;
        _SourceStorageItemsRepository = sourceStorageItemsRepository;
    }

    public bool OpenAfterChoice { get; set; } = false;

    public override bool CanExecute(object parameter)
    {
        return true;
    }

    public override void Execute(object parameter)
    {
        ExecuteAsync().FireAndForgetSafe(nameof(SourceChoiceCommand));
    }

    async Task ExecuteAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.ViewMode = Windows.Storage.Pickers.PickerViewMode.List;
        picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads;
        picker.CommitButtonText = "SelectSourceFolder".Translate(); 
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.GetActiveWindowHandle());
        var seletedFolder = await picker.PickSingleFolderAsync();

        if (seletedFolder == null) { return; }

        var token = await _SourceStorageItemsRepository.AddItemPersistantAsync(seletedFolder, SourceOriginConstants.ChoiceDialog);

        if (OpenAfterChoice && token != null)
        {
            await _messenger.NavigateAsync(nameof(FolderListupPage), new NavigationParameters((PageNavigationConstants.GeneralPathKey, seletedFolder.Path)));
        }
    }
}
