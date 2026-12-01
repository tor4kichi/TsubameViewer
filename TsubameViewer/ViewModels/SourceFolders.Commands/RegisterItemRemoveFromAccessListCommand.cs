using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using I18NPortable;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TsubameViewer.Contracts.Services;
using TsubameViewer.Core.Models.SourceFolders;
using TsubameViewer.ViewModels.PageNavigation;
#nullable enable
namespace TsubameViewer.ViewModels.SourceFolders.Commands;

internal class RegisterItemRemoveFromAccessListCommand : IRelayCommand<IStorageItemViewModel>
{
    readonly SourceStorageItemsRepository _sourceStorageItemsRepository;
    readonly IMessageDialogService _messageDialogService;
    public SourceStorageItemsRepository.TokenListType PreferredListType { get; set; } = SourceStorageItemsRepository.TokenListType.FutureAccessList;

    public RegisterItemRemoveFromAccessListCommand(
        SourceStorageItemsRepository sourceStorageItemsRepository,
        IMessageDialogService messageDialogService)
    {
        _sourceStorageItemsRepository = sourceStorageItemsRepository;
        _messageDialogService = messageDialogService;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(IStorageItemViewModel? parameter)
    {
        return parameter?.IsSourceStorageItem ?? false;
    }

    public bool CanExecute(object parameter)
    {
        return CanExecute(parameter as IStorageItemViewModel);
    }

    public async void Execute(IStorageItemViewModel? parameter)
    {
        if (parameter == null) { return; }
        if (!parameter.IsSourceStorageItem) { return; }
        var messenger = Ioc.Default.GetRequiredService<IMessenger>();
        var (token, item) = await _sourceStorageItemsRepository.GetSourceStorageItem(parameter.Path, PreferredListType);
        if (token == null && PreferredListType == SourceStorageItemsRepository.TokenListType.FutureAccessList)
        {
            (token, item) = await _sourceStorageItemsRepository.GetSourceStorageItem(parameter.Path, SourceStorageItemsRepository.TokenListType.MostRecentlyUsedList);
        }
        if (token == null || item == null) { return; }
        if (token.TokenListType == SourceStorageItemsRepository.TokenListType.FutureAccessList)
        {
            if (!await _messageDialogService.ShowMessageDialogAsync(
                "ConfirmRemoveSourceFolderFromAppDescription".Translate(),
                "Delete".Translate(),
                "Cancel".Translate(),
                false,
                "ConfirmRemoveSourceFolderFromAppWithFolderName".Translate(parameter.Name)
                ))
            {
                return;
            }
        }

        if (item.Path is { } path)
        {
            var deleteResult = await messenger.WorkWithBusyWallAsync(
                async (ct) => await messenger.Send(new SourceStorageItemIgnoringRequestMessage(path, token.Token)), CancellationToken.None);
        }

        messenger.Send(new RemoveSourceStorageItemFromAppMessage(parameter));
    }

    public void Execute(object parameter)
    {
        Execute(parameter as IStorageItemViewModel);
    }

    public void NotifyCanExecuteChanged()
    {
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
