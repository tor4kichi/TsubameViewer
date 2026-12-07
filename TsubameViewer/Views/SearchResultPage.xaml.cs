using CommunityToolkit.Diagnostics;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.WinUI;
using I18NPortable;
using R3;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using TsubameViewer.Contracts.Notification;
using TsubameViewer.Core;
using TsubameViewer.Core.Models.ImageViewer.ImageSource;
using TsubameViewer.Core.Models.Navigation;
using TsubameViewer.Core.Models.SourceFolders;
using TsubameViewer.Services.Navigation;
using TsubameViewer.ViewModels;
using TsubameViewer.ViewModels.PageNavigation;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;

#nullable enable
namespace TsubameViewer.Views;

public sealed partial class SearchResultPage : Page, ITitlebarContentAware
{
    public DataTemplate GetContent()
    {
        return TitlebarContent;
    }

    public R3.Observable<string> ObserveTitleChanged()
    {        
        return _vm.ObservePropertyChanged(x => x.SearchText).Select(x => "SearchResultWith".Translate(x));
    }

    readonly SearchResultPageViewModel _vm;
    readonly IMessenger _messenger;

    public SearchResultPage()
    {
        this.InitializeComponent();

        this.FoldersAdaptiveGridView.ContainerContentChanging += FoldersAdaptiveGridView_ContainerContentChanging1;

        DataContext = _vm = Ioc.Default.GetRequiredService<SearchResultPageViewModel>();
        _messenger = Ioc.Default.GetRequiredService<IMessenger>();
    }

    readonly AsyncLock _imageGenerationLock = new AsyncLock(2);
    async void FoldersAdaptiveGridView_ContainerContentChanging1(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is not IStorageItemViewModel itemVM) { return; }
        if (_navigationCt.IsCancellationRequested) { return; }

        if (!args.InRecycleQueue)
        {
            ToolTipService.SetToolTip(args.ItemContainer, new ToolTip() { Content = new TextBlock() { Text = itemVM.Name, TextWrapping = TextWrapping.Wrap } });
            using (await _imageGenerationLock.LockAsync(_navigationCt))
            {
                await itemVM.InitializeAsync(_navigationCt);
            }
        }
        else
        {
            itemVM.StopImageLoading();
        }
    }

    CancellationToken _navigationCt;
    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _navigationCt = this.GetCancellationTokenOnNavigatingFrom();

        _messenger.Register<RequestConnectedAnimationMessage>(this, (r, m) =>
        {
            var itemVM = _vm.SearchResultItems
                .SelectMany(x => x.Items)
                .FirstOrDefault(x => x.Path.Equals(m.TargetItemPath, StringComparison.Ordinal));
            var container = itemVM is null ? null : FoldersAdaptiveGridView.ContainerFromItem(itemVM);
            m.Reply(Task.FromResult<UIElement?>(container as UIElement));
        });

        _messenger.Register<LatestContentViewUpdateMessage>(this, (r, m) =>
        {
            var itemVM = _vm.SearchResultItems.SelectMany(x => x.Items).FirstOrDefault(x => x.Path.Equals(m.Value, StringComparison.Ordinal));
            itemVM?.UpdateLastReadPosition();
        });
        base.OnNavigatedTo(e);
    }

    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        _messenger.Unregister<RequestConnectedAnimationMessage>(this);
        _messenger.Unregister<LatestContentViewUpdateMessage>(this);
        base.OnNavigatingFrom(e);
    }

    async void FoldersAdaptiveGridView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not IStorageItemViewModel item)
        {
            return;
        }
        try
        {
            if (item is CachedSearchItemViewModel cached)
            {
                await cached.EnsureStorageItemAsync(_navigationCt);
            }
            if (_vm.OpenFolderItemCommand.CanExecute(item))
            {
                _vm.OpenFolderItemCommand.Execute(item);
            }
        }
        catch (OperationCanceledException) when (_navigationCt.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            _messenger.Send(new StorageItemNotFoundMessage(item.Path));
        }
    }

    void PinSearch_Click(object sender, RoutedEventArgs e) => _vm.TogglePin();

    void RefreshSearch_Click(object sender, RoutedEventArgs e) => _vm.RefreshSearch();

    void SortTitleAscending_Click(object sender, RoutedEventArgs e) => _vm.SetSortOrder(SearchSortOrder.TitleAscending);

    void SortTitleDescending_Click(object sender, RoutedEventArgs e) => _vm.SetSortOrder(SearchSortOrder.TitleDescending);

    void SortCreatedAscending_Click(object sender, RoutedEventArgs e) => _vm.SetSortOrder(SearchSortOrder.CreatedAscending);

    void SortCreatedDescending_Click(object sender, RoutedEventArgs e) => _vm.SetSortOrder(SearchSortOrder.CreatedDescending);

    async void OpenResultFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string path })
        {
            var parameters = new NavigationParameters((PageNavigationConstants.GeneralPathKey, Uri.EscapeDataString(path)));
            var result = await _messenger.NavigateAsync(nameof(FolderListupPage), parameters);
            if (!result.IsSuccess)
            {
                _messenger.SendShowTextNotificationMessage("Search_OpenFolderFailed".Translate(path));
            }
        }
    }

    async void SearchScope_Click(object sender, RoutedEventArgs e)
    {
        var current = _vm.CurrentSearch;
        if (current is null)
        {
            return;
        }
        var panel = new StackPanel { Spacing = 8 };
        var all = new RadioButton { Content = "Search_AllRegistered".Translate(), GroupName = "SearchScope", IsChecked = current.Scope == SearchScopeKind.AllRegisteredFolders };
        var selected = new RadioButton { Content = "Search_SelectedFolders".Translate(), GroupName = "SearchScope", IsChecked = current.Scope == SearchScopeKind.SelectedFolders };
        panel.Children.Add(all);
        panel.Children.Add(selected);
        RadioButton? currentFolder = null;
        if (current.Scope == SearchScopeKind.CurrentFolder)
        {
            currentFolder = new RadioButton { Content = "Search_CurrentFolder".Translate() + ": " + current.Paths[0], GroupName = "SearchScope", IsChecked = true };
            panel.Children.Add(currentFolder);
        }
        var checks = new List<CheckBox>();
        foreach (var path in _vm.RegisteredFolders)
        {
            var check = new CheckBox { Content = path, IsChecked = current.Scope == SearchScopeKind.SelectedFolders && current.Paths.Contains(path, StringComparer.OrdinalIgnoreCase) };
            check.Checked += (_, __) => selected.IsChecked = true;
            checks.Add(check);
            panel.Children.Add(check);
        }
        var error = new TextBlock { Text = "Search_SelectAtLeastOne".Translate(), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(error);
        var dialog = new ContentDialog
        {
            Title = "Search_ChooseScope".Translate(),
            Content = new ScrollViewer { Content = panel, MaxHeight = 400 },
            PrimaryButtonText = "Search_ApplyScope".Translate(),
            CloseButtonText = "Search_Cancel".Translate(),
            XamlRoot = XamlRoot,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (selected.IsChecked == true && !checks.Any(x => x.IsChecked == true))
            {
                error.Visibility = Visibility.Visible;
                args.Cancel = true;
            }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }
        if (all.IsChecked == true)
        {
            _vm.StartSearch(_vm.FilterText, SearchScopeKind.AllRegisteredFolders, Array.Empty<string>());
        }
        else if (currentFolder?.IsChecked == true)
        {
            _vm.StartSearch(_vm.FilterText, SearchScopeKind.CurrentFolder, current.Paths);
        }
        else
        {
            _vm.StartSearch(_vm.FilterText, SearchScopeKind.SelectedFolders, checks.Where(x => x.IsChecked == true).Select(x => (string)x.Content));
        }
    }


    #region Search Box

    InPageSearchContext? _searchContext;
    void PrimaryWindowCoreLayout_Loaded(object sender, RoutedEventArgs e)
    {
        if (((AutoSuggestBox)sender).FindDescendant<TextBox>() is { } textBox)
        {
            textBox.TextCompositionStarted += TextBox_TextCompositionStarted;
            textBox.TextCompositionEnded += TextBox_TextCompositionEnded;
            textBox.TextChanged += TextBox_TextChanged;
            _searchContext = Ioc.Default.GetService<InPageSearchContext>();
        }
    }


    void AutoSuggestBox_Unloaded(object sender, RoutedEventArgs e)
    {
        if (((AutoSuggestBox)sender).FindDescendant<TextBox>() is { } textBox)
        {
            textBox.TextCompositionStarted -= TextBox_TextCompositionStarted;
            textBox.TextCompositionEnded -= TextBox_TextCompositionEnded;
            textBox.TextChanged -= TextBox_TextChanged;
            _searchContext?.Dispose();
            _searchContext = null;
        }
    }



    bool _isInputIncomplete;

    void TextBox_TextCompositionStarted(TextBox sender, TextCompositionStartedEventArgs args)
    {
        _isInputIncomplete = true;
    }

    void TextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInputIncomplete == false)
        {
            var textBox = (TextBox)sender;
            //(DataContext as AppShellViewModel).UpdateAutoSuggestCommand.Execute(textBox.Text);
        }
    }

    void TextBox_TextCompositionEnded(TextBox sender, TextCompositionEndedEventArgs args)
    {
        _isInputIncomplete = false;
        var textBox = (TextBox)sender;
        //(DataContext as AppShellViewModel).UpdateAutoSuggestCommand.Execute(textBox.Text);
    }



    void AutoSuggestBox_AccessKeyInvoked(UIElement sender, AccessKeyInvokedEventArgs args)
    {
        (sender as Control)!.Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    void KeyboardAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        (args.Element as Control)!.Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    void AutoSuggestBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        //_messenger.Send(new InPageSearchRequestMessage(sender.Text));
        //if (!sender.Items.Any())
        //{
        //    sender.ItemsSource = new object[1] { new { Name = "Search_FromAll".Translate() } };
        //}
        //sender.IsSuggestionListOpen = !string.IsNullOrWhiteSpace(sender.Text);
    }

    void AutoSuggestBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        //_searchContext.SearchQuerySubmitCommand.Execute(sender.Text);
    }

    void AutoSuggestBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (_vm.CurrentSearch is { } search)
        {
            _vm.StartSearch(sender.Text, search.Scope, search.Paths);
        }
    }


    #endregion
}
