using CommunityToolkit.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.WinUI;
using CommunityToolkit.WinUI.Animations;
using I18NPortable;
using Microsoft.Toolkit.Uwp;
using R3;
using R3.Extensions;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Xml.Linq;
using TsubameViewer.Contracts.Notification;
using TsubameViewer.Core;
using TsubameViewer.Core.Helpers;
using TsubameViewer.Core.Models;
using TsubameViewer.Core.Models.Albam;
using TsubameViewer.Core.Models.FolderItemListing;
using TsubameViewer.Core.Models.ImageViewer.ImageSource;
using TsubameViewer.Core.Models.Navigation;
using TsubameViewer.Helpers;
using TsubameViewer.Services;
using TsubameViewer.Services.Navigation;
using TsubameViewer.ViewModels;
using TsubameViewer.ViewModels.Albam.Commands;
using TsubameViewer.ViewModels.PageNavigation;
using TsubameViewer.ViewModels.SourceFolders.Commands;
using TsubameViewer.Views.Converters;
using TsubameViewer.Views.Helpers;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using ZLinq;
using static CommunityToolkit.WinUI.Animations.Expressions.ExpressionValues;

#nullable enable
namespace TsubameViewer.Views;

[ObservableObject]
public sealed partial class FolderListupPage : Page, ITitlebarContentAware
{
    public DataTemplate? GetContent()
    {
        return TitlebarContent;
    }

    public R3.Observable<string> ObserveTitleChanged()
    {
        return _vm.ObservePropertyChanged(x => x.DisplayCurrentPath)
            .Select(x => UriHelper.ToHumanReadable(x));
    }

    public FolderListupPage()
    {
        this.InitializeComponent();

        DataContext = _vm = Ioc.Default.GetRequiredService<FolderListupPageViewModel>();
        _messenger = Ioc.Default.GetRequiredService<IMessenger>();
        _focusHelper = Ioc.Default.GetRequiredService<FocusHelper>();
    }

    void FolderListupPage_Loaded(object sender, RoutedEventArgs e)
    {
        ContentViewTypeSelector.SelectedIndex = 0;

        _messenger.Unregister<RequestConnectedAnimationMessage>(this);
        _messenger.Unregister<LatestContentViewUpdateMessage>(this);
        _messenger.Unregister<ThumbnailImageUpdateRequestMessage>(this);
        _messenger.Unregister<PreNavigationNotifyMessage>(this);
        _messenger.Unregister<NavigationCompletedMessage>(this);

        _messenger.Register<RequestConnectedAnimationMessage>(this, (r, m) =>
        {
            var itemVM = _vm.FolderItems.FirstOrDefault(x => x.Path?.Equals(m.TargetItemPath, StringComparison.Ordinal) ?? false);
            if (itemVM != null)
            {
                var image = FoldersAdaptiveGridView.ContainerFromItem(itemVM);
                m.Reply(Task.FromResult<UIElement?>(image as UIElement));
            }
            else
            {
                m.Reply(Task.FromResult<UIElement?>(null));
            }
        });

        _messenger.Register<LatestContentViewUpdateMessage>(this, (r, m) => 
        {
            var itemVM = _vm.FolderItems.FirstOrDefault(x => x.Path?.Equals(m.Value, StringComparison.Ordinal) ?? false);
            itemVM?.UpdateLastReadPosition();
        });

        _messenger.Register(this, (MessageHandler<object, ThumbnailImageUpdateRequestMessage>)((r, m) => 
        {
            using var pooled = _realizedItems.AsValueEnumerable().ToArrayPool();
            foreach (var (elem, itemVM) in pooled.Span)
            {
                itemVM.RestoreThumbnailLoadingTask((CancellationToken)this._navigationCt);
            }
        }));

        _messenger.Register<PreNavigationNotifyMessage>(this, (r, m) => 
        {            
            // 順序大事
            var manualCts = _manualCts;
            _manualCts = null;
            if (manualCts != null)
            {
                manualCts.Cancel();
                manualCts.Dispose();
            }
        });

        _messenger.Register(this, (MessageHandler<object, NavigationCompletedMessage>)((r, m) =>
        {
            if (m.Value.SourcePageType == typeof(EmptyPage))
            {
                _manualCts = CancellationTokenSource.CreateLinkedTokenSource(this.GetCancellationTokenOnNavigatingFrom());
                _navigationCt = _manualCts.Token;

                var ct = this._navigationCt;
                _realizedItems.ToObservable()
                    .ForEachAsync(async (x) =>
                    {
                        var (elem, itemVM) = x;
                        itemVM.RestoreThumbnailLoadingTask((CancellationToken)ct);
                        if (elem.FindDescendant<Image>() is { } imageControl)
                        {
                            await _fadeInAnim.StartAsync(imageControl, (CancellationToken)ct);
                        }
                    }, (CancellationToken)ct).FireAndForgetSafe();                
            }
        }));
    }    
    private void ClearRealizedItems()
    {
        try
        {
            // ToArray() してから列挙して安全に操作
            foreach (var kv in _realizedItems.ToArray())
            {
                try
                {
                    var itemVM = kv.Value;
                    // サムネイルや読み込みを停止
                    itemVM.StopImageLoading();
                }
                catch { /* ログがあれば記録 */ }
            }
        }
        finally
        {
            _realizedItems.Clear();
        }
    }

    void FolderListupPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _messenger.Unregister<RequestConnectedAnimationMessage>(this);
        _messenger.Unregister<LatestContentViewUpdateMessage>(this);
        _messenger.Unregister<ThumbnailImageUpdateRequestMessage>(this);
        _messenger.Unregister<PreNavigationNotifyMessage>(this);
        _messenger.Unregister<NavigationCompletedMessage>(this);        
    }

    void ContentViewTypeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selector = (Selector)sender;
        if (selector.IsLoaded && selector.SelectedIndex == 1 && _vm?.CurrentFolderItem != null)
        {
            _messenger.Send(new NavigationRequestMessage(nameof(ImageListupPage), PageTransitionHelper.CreatePageParameter(_vm?.CurrentFolderItem.Item)) { TransitionInfo = new SuppressNavigationTransitionInfo() });
            _vm?.SetDefaultListupMode();
        }
    }

    readonly FolderListupPageViewModel _vm;
    readonly IMessenger _messenger;
    readonly FocusHelper _focusHelper;

    CancellationTokenSource? _manualCts;
    CancellationToken _navigationCt;

    readonly AnimationBuilder _fadeInAnim = AnimationBuilder.Create()
        .Opacity(1, duration: TimeSpan.FromMilliseconds(125));
    readonly AnimationBuilder _fadeOutAnim = AnimationBuilder.Create()
        .Opacity(0, duration: TimeSpan.FromMilliseconds(1));

    // 2並列あればキャッシュ読み込みにも生成時にも十分なスピード
    readonly Dictionary<UIElement, IStorageItemViewModel> _realizedItems = [];
    async void FoldersAdaptiveGridView_ContainerContentChanging1(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        //d(args).FireAndForgetSafe("FoldersAdaptiveGridView_ContainerContentChanging1");
        //async Task d(ContainerContentChangingEventArgs args)
        try
        {
            var ct = _navigationCt;
            var imageControl = args.ItemContainer.FindDescendant<Image>();
            if (args.InRecycleQueue)
            {
                if (_realizedItems.Remove(args.ItemContainer, out var realizedItem))
                {
                    realizedItem.StopImageLoading();
                    if (imageControl != null)
                    {
                        _fadeOutAnim.Start(imageControl, ct);
                    }
                }
                return;
            }

            if (args.Item is not IStorageItemViewModel itemVM) { return; }
            if (imageControl != null && imageControl.Source != null)
            {
                _fadeOutAnim.Start(imageControl, ct);
            }

            if (_realizedItems.TryGetValue(args.ItemContainer, out var previousItem) && !ReferenceEquals(previousItem, itemVM))
            {
                previousItem.StopImageLoading();
            }
            _realizedItems[args.ItemContainer] = itemVM;

            await itemVM.InitializeAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (!_realizedItems.TryGetValue(args.ItemContainer, out var currentItem) || !ReferenceEquals(currentItem, itemVM)) { return; }
            if (imageControl != null)
            {
                _fadeInAnim.Start(imageControl, ct);
            }
            // Note: x:Bindの変更適用とToolTipService.SetToolTipが同時に実行されると正常に表示されない
            if (itemVM.Item != null)
            {
                var imageHeight = _vm.FolderItemDisplayWithLandscape ? 140 : 244;
                var imageWidth = _vm.FolderItemDisplayWithLandscape ? 200 : 140;

                if (ToolTipService.GetToolTip(args.ItemContainer) is { } tooltip
                    && tooltip is ToolTip tt
                    && tt.Content is TextBlock tb)
                {
                    tb.Text = itemVM.Name;
                    tt.PlacementRect = new Windows.Foundation.Rect(0, 0, imageWidth, imageHeight);
                }
                else
                {
                    var bottomContainer = args.ItemContainer.FindDescendant("BottomContainer")
                        ?? args.ItemContainer.FindDescendant<TextBlock>();
                    ToolTipService.SetToolTip(args.ItemContainer,
                        new ToolTip()
                        {
                            Content = new TextBlock()
                            {
                                Text = itemVM.Name,
                                TextWrapping = TextWrapping.Wrap
                            },
                            PlacementTarget = bottomContainer,
                            PlacementRect = new Windows.Foundation.Rect(0, 0, imageWidth, imageHeight),
                            Placement = PlacementMode.Bottom,
                        });
                }
            }
            else
            {
                if (ToolTipService.GetToolTip(args.ItemContainer) is { } tooltip
                    && tooltip is ToolTip tt
                    && tt.Content is TextBlock tb)
                {
                    tb.Text = "";
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        if (_vm.DisplayCurrentPath is { } path) 
        {
            try
            {
                if (e.NavigationMode is NavigationMode.New or NavigationMode.Forward or NavigationMode.Back)
                {
                    var sv = FoldersAdaptiveGridView.FindFirstChild<ScrollViewer>();
                    var ratio = sv.VerticalOffset / sv.ScrollableHeight;
                    if (!double.IsNaN(ratio) && !double.IsInfinity(ratio))
                    {
                        _pathToLastScrollPosition[HashHelper.CalculateFNV1a64(path)] = ratio;
                        Debug.WriteLine($"_pathToLastScrollPosition[{path}] = {ratio:%}");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex.ToString());
            }
        }

        Debug.WriteLine($"Folder RealizedItems: {_realizedItems.Count}");

        foreach (var item in _realizedItems.Values.ToArray())
        {
            item.StopImageLoading();
        }

        base.OnNavigatingFrom(e);
    }


    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _manualCts?.Cancel();
        _manualCts?.Dispose();
        _manualCts = CancellationTokenSource.CreateLinkedTokenSource(this.GetCancellationTokenOnNavigatingFrom());
        var ct = _navigationCt = _manualCts.Token;
        
        try
        {
            if (e.Parameter is INavigationParameters parameters
                && parameters.TryGetValue(PageNavigationConstants.GeneralPathKey, out var query)
                && query is string dirtyPath
                && Uri.UnescapeDataString(dirtyPath) is { } path
                && path == _vm.DisplayCurrentPath)
            {
                _realizedItems.ToObservable()
                    .ForEachAsync(async (x) =>
                    {
                        var (elem, itemVM) = x;
                        itemVM.RestoreThumbnailLoadingTask(ct);
                        if (elem.FindDescendant<Image>() is { } imageControl)
                        {
                            await _fadeInAnim.StartAsync(imageControl, ct);
                        }
                    }, ct).FireAndForgetSafe();
            }
            else
            {
                foreach (var item in _realizedItems)
                {
                    item.Value.StopImageLoading();
                }
                _realizedItems.Clear();
            }
        }
        catch (OperationCanceledException) { }
        d(e, ct).FireAndForgetSafe();
        async Task d(NavigationEventArgs e, CancellationToken ct)
        {
            base.OnNavigatedTo(e);
            
            DisposableBuilder db = new();
            HandleCreateFolderDialogTextChanging(ref db);            
            db.Build().RegisterTo(ct);

            if (e.NavigationMode is NavigationMode.New or NavigationMode.Back or NavigationMode.Forward)
            {
                await _vm.ObservePropertyChanged(x => x.NowProcessing)
                    .Where(x => x)
                    .Take(1)
                    .WaitAsync(ct);

                await _vm.ObservePropertyChanged(x => x.NowProcessing)
                    .Where(x => !x)
                    .Take(1)
                    .WaitAsync(ct);

                await _vm.ObservePropertyChanged(x => x.DisplayCurrentPath)
                    .Where(x => x != null)
                    .Take(1)
                    .WaitAsync(ct);

                var (listView, items) = (FoldersAdaptiveGridView, _vm.FolderItems);

                await Task.Delay(5);
                await FoldersAdaptiveGridView.WaitFillingValue(x => x.IsLoaded, ct);
                var sv = FoldersAdaptiveGridView.FindDescendantOrSelf<ScrollViewer>()!;
                if (e.NavigationMode is NavigationMode.Back or NavigationMode.Forward)
                {
                    if (_pathToLastScrollPosition.TryGetValue(HashHelper.CalculateFNV1a64(_vm.DisplayCurrentPath!), out double ratio))
                    {
                        await sv.WaitFillingValue(x => x.ExtentHeight > 0 && x.ViewportHeight > 0, ct);
                        bool result = sv.ChangeView(null, ratio * sv.ScrollableHeight, null, true);
                        Debug.WriteLine($"Restore ScrollPosition: {ratio * 100:F0}% {_vm.DisplayCurrentPath}");
                    }
                    else if (_vm.GetLastIntractIndexAndItem() is { } indexAndLastItem)
                    {
                        int index = indexAndLastItem.Index;
                        await listView.WaitFillingValue(x => x.ContainerFromIndex(index) != null, ct);
                        var offset = sv.ScrollableHeight * (index / (float)_vm.FileItemsView.Count);
                        sv.ChangeView(null, offset, null, true);
                    }
                    else
                    {
                        sv.ChangeView(null, 0, null, true);
                    }
                }
                else
                {
                    sv.ChangeView(null, 0, null, true);
                }

                if (e.NavigationMode is NavigationMode.Back
                    && _vm.GetLastIntractIndexAndItem() is { } lastItem)
                {
                    int index = lastItem.Index;
                    if (listView.ContainerFromIndex(index) is Control itemContainer)
                    {                       
                        itemContainer.Focus(FocusState.Keyboard);                        
                    }
                }

            }
            else 
            {
                await FoldersAdaptiveGridView.WaitFillingValue(x => x.IsLoaded, ct);
                var sv = FoldersAdaptiveGridView.FindDescendantOrSelf<ScrollViewer>()!;
                bool result = sv.ChangeView(null, 0, null, true);
            }

            //var (index, itemVM) = _vm.GetLastIntractIndexAndItem();
            //if (e.NavigationMode == NavigationMode.Back
            //    && itemVM != null
            //    && FoldersAdaptiveGridView.ContainerFromIndex(index) is FrameworkElement itemContainer)
            //{
            //    if (itemContainer.FindDescendant<Image>() is { } image
            //        && EnsureGetBitmapImage(image) is { } targetBitmap)
            //    {
            //        itemVM.RestoreThumbnailLoadingTask(targetBitmap, _linkedCt);
            //    }
            //}
        }
    }

    // 前回スクロール位置への復帰に対応する
    // valueはスクロール位置のスクロール可能範囲に対する割合で示される 0.0 ~ 1.0 の範囲の値
    readonly static Dictionary<ulong, double> _pathToLastScrollPosition = new();

    public void DeselectItem()
    {
        FoldersAdaptiveGridView.DeselectAll();
    }

    public async Task BringIntoViewLastIntractItem(CancellationToken ct)
    {
        var lastIntaractItem = _vm.GetLastIntractItem();
        if (lastIntaractItem == null)
        {
            return;
        }

        DependencyObject item;
        item = FoldersAdaptiveGridView.ContainerFromItem(lastIntaractItem);

        if (item is Control control
            && _vm.DisplayCurrentPath != null)
        {
            var sv = FoldersAdaptiveGridView.FindFirstChild<ScrollViewer>();
            if (_pathToLastScrollPosition.TryGetValue(HashHelper.CalculateFNV1a64(_vm.DisplayCurrentPath), out double ratio) && double.IsNaN(ratio) is false)
            {
                sv.ChangeView(null, sv.ScrollableHeight * ratio, null, true);
            }

            await Task.Delay(50, ct);
            control.Focus(FocusState.Keyboard);
        }

        FoldersAdaptiveGridView.ScrollIntoView(lastIntaractItem, ScrollIntoViewAlignment.Leading);

        await FoldersAdaptiveGridView.WaitFillingValue(x => x.ContainerFromItem(lastIntaractItem) != null, ct);
    }

    #region Selection

    void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FoldersAdaptiveGridView.SelectionMode == ListViewSelectionMode.None)
        {                
            return;
        }

        if (e.AddedItems?.Any() ?? false)
        {
            foreach (var itemVM in e.AddedItems.Cast<IStorageItemViewModel>())
            {
                _vm.Selection.SelectedItems.Add(itemVM);
            }
            // こうしないとFavoriteToggleCommandのCanExecuteが実行されない
            _vm.Selection.ForceNotifySelectedItems();
        }
        
        if (e.RemovedItems?.Any() ?? false)
        {                
            var prevCount = FoldersAdaptiveGridView.SelectedItems.Count;
            foreach (var itemVM in e.RemovedItems.Cast<IStorageItemViewModel>())
            {
                _vm.Selection.SelectedItems.Remove(itemVM);
            }

            // こうしないとFavoriteToggleCommandのCanExecuteが実行されない
            _vm.Selection.ForceNotifySelectedItems();
        }
    }


    [RelayCommand]
    void SelectionChange(object item)
    {
        if (item is IStorageItemViewModel itemVM)
        {
            if (_vm.Selection.IsSelectionModeEnabled is false)
            {
                _vm.Selection.StartSelection();
            }

            if (FoldersAdaptiveGridView.SelectedItems.Any(x => x == itemVM))
            {
                FoldersAdaptiveGridView.SelectedItems.Remove(itemVM);
            }
            else
            {
                FoldersAdaptiveGridView.SelectedItems.Add(itemVM);
            }
        }
    }
        
    private void FoldersAdaptiveGridView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        e.Data.Properties.Add("MyCustomDroppedItems", e.Items.ToList());
    }

    async Task InitializeMoveToFolders(CancellationToken ct)
    {
        if (_vm.CurrentFolderItem == null) { return; }
        if (Folders != null && Folders.Any()) { return; }

        Folders = [];
        //ToggleDisplaySiblingFoldersButton.IsEnabled = false;
        if (_vm.CurrentFolderItem?.Item.StorageItem is StorageFolder parentFolder)
        {
            var folderQuery = parentFolder.CreateFolderQuery();
            Folders.Add(parentFolder);
            Folders.Add(null!);
            await foreach (var folder in folderQuery.ToAsyncEnumerable().WithCancellation(ct))
            {
                ct.ThrowIfCancellationRequested();
                if (!FolderSelectionSplitView.IsPaneOpen)
                {
                    await Task.Delay(250, ct);
                }
                Folders.Add(folder);

                if (Folders.Count >= 1)
                {
                    //ToggleDisplaySiblingFoldersButton.IsEnabled = true;
                }
            }
        }
    }

    [ObservableProperty]
    ObservableCollection<StorageFolder>? _folders;

    internal static bool CanMoveItemsToFolder(StorageFolder targetFolder, IEnumerable<IStorageItemViewModel> items)
    {
        return items.All(item => item.Item.FlattenAlbamItemInnerImageSource() is not IArchiveEntryImageSource
            && (item.Item.StorageItem is not StorageFolder sourceFolder
                || MoveFolderToOhterFolderHelper.CanMove(sourceFolder, targetFolder)));
    }

    bool CanMoveToFolderSelectedItems(StorageFolder? folder)
    {
        return folder != null;
    }

    [RelayCommand(CanExecute = nameof(CanMoveToFolderSelectedItems))]    
    async Task MoveToFolderSelectedItemsAsync(StorageFolder? hostFolder)
    {
        if (hostFolder == null) { return; }

        using var pooledItems = _vm.Selection.SelectedItems.AsValueEnumerable().ToArrayPool();
        var items = pooledItems.ArraySegment;
        if (items.Count == 0 || !CanMoveItemsToFolder(hostFolder, items)) { return; }

        if (!await MoveItemsToAsync(hostFolder, items.Select(x => x.Item.StorageItem), default)) { return; }
        _messenger.SendShowTextNotificationMessage(items.Count == 1
            ? "MoveToFolder_Completed_Single".Translate((items[0]).Name, hostFolder.Name)
            : "MoveToFolder_Completed_Multi".Translate(items.Count, hostFolder.Name));

        foreach (var item in items.Cast<IStorageItemViewModel>())
        {
            _messenger.Send(new StorageItemNotFoundMessage(item.Path));
        }

        _vm.Selection.SelectedItems.Clear();
    }

    [RelayCommand]
    void ToggleSiblingFolderPaneDisplay()
    {
        FolderSelectionSplitView.IsPaneOpen = !FolderSelectionSplitView.IsPaneOpen;
        InitializeMoveToFolders(_navigationCt).FireAndForgetSafe();
    }

    private void FoldersAdaptiveGridView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {

    }


    private void ListView_DragEnter(object sender, DragEventArgs e)
    {
        var hostUI = (FrameworkElement)sender;
        if (e.DataView.Properties.TryGetValue("MyCustomDroppedItems", out object itemsRaw) is false) { return; }
        var items = (itemsRaw as List<object>);
        if (items is null or { Count: 0 }) { return; }
        var deferral = R3.Disposable.Create(e.GetDeferral(), deferral => deferral.Complete());
        AsyncTaskErrorHandler.Handle((this, hostUI, e, deferral, items), static async (s) =>
        {
            var (_this, hostUI, e, deferral, items) = s;
            using (deferral)
            {
                foreach (var item in items)
                {
                    if (item is not IStorageItemViewModel)
                    {
                        System.Diagnostics.Debug.WriteLine($"処理できないドラッグされたアイテム: {item?.GetType().Name}");
                        return;
                    }
                }

                if (hostUI.DataContext is StorageFolder folderItem)
                {
                    if (!CanMoveItemsToFolder(folderItem, items.Cast<IStorageItemViewModel>()))
                    {
                        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
                        return;
                    }

                    e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                    e.DragUIOverride.Caption = "MoveToFolder_WithFolderName".Translate(folderItem.Name);
                }
            }
        });
    }

    private void ListView_Drop(object sender, DragEventArgs e)
    {
        var hostUI = (FrameworkElement)sender;
        if (e.DataView.Properties.TryGetValue("MyCustomDroppedItems", out object itemsRaw) is false) { return; }
        var items = (itemsRaw as List<object>).ToList();
        AsyncTaskErrorHandler.Handle((this, hostUI, e, items), static async (s) =>
        {
            var (_this, hostUI, e, items) = s;
            if (items is null or { Count: 0 }) { return; }

            if (hostUI.DataContext is StorageFolder hostFolder)
            {
                var sourceItems = items.Cast<IStorageItemViewModel>().ToList();
                if (!CanMoveItemsToFolder(hostFolder, sourceItems)) { return; }

                var messenger = Ioc.Default.GetRequiredService<IMessenger>();
                messenger.SendShowTextNotificationMessage("MoveToFolder_Started_WithFolderName".Translate());
                var storageItems = sourceItems.Select(x => x.Item.StorageItem).ToList();
                if (!await _this.MoveItemsToAsync(hostFolder, storageItems, default)) { return; }
                messenger.SendShowTextNotificationMessage(items.Count == 1
                    ? "MoveToFolder_Completed_Single".Translate(((IStorageItemViewModel)items[0]).Name, hostFolder.Name)
                    : "MoveToFolder_Completed_Multi".Translate(items.Count, hostFolder.Name));

                foreach (var item in items.Cast<IStorageItemViewModel>())
                {
                    messenger.Send(new StorageItemNotFoundMessage(item.Path));
                }
            }

        });
    }


    private async Task<bool> MoveItemsToAsync(Windows.Storage.StorageFolder targetFolder, IEnumerable<Windows.Storage.IStorageItem> items, CancellationToken ct)
    {
        var writeAccessHelper = Ioc.Default.GetRequiredService<StorageWriteAccessHelper>();
        foreach (var item in items)
        {
            Debug.WriteLine($"Move to {targetFolder.Path}: {item.Name}");
            if (!await writeAccessHelper.MoveItemAsync(
                item,
                targetFolder,
                Windows.Storage.CreationCollisionOption.OpenIfExists,
                Windows.Storage.NameCollisionOption.FailIfExists,
                ct)) { return false; }
        }

        return true;
    }

    #endregion



    [RelayCommand]
    void OpenItem(IStorageItemViewModel itemVM)
    {
        if (_vm.Selection.IsSelectionModeEnabled is false
            && ((uint)Window.Current.CoreWindow.GetKeyState(Windows.System.VirtualKey.Control) & 0x01) != 0)
        {
            _vm.Selection.StartSelection();
            return;
        }

        if (FoldersAdaptiveGridView.SelectionMode != ListViewSelectionMode.None)
        {
            return;
        }

        (_vm.OpenFolderItemCommand as ICommand).Execute(itemVM);
    }

    bool _isMiddleButtonPressed;
    private void FoldersAdaptiveGridView_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var fe = (FrameworkElement)sender;
        _isMiddleButtonPressed = e.GetCurrentPoint(null).Properties.IsMiddleButtonPressed;
    }

    private void FoldersAdaptiveGridView_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var fe = (FrameworkElement)sender;
        if (_isMiddleButtonPressed
            && e.OriginalSource is FrameworkElement itemFe
            && itemFe.DataContext is IStorageItemViewModel itemVM)
        {
            _vm.FavoriteToggleCommand.Execute(itemVM);
        }

        _isMiddleButtonPressed = false;
    }


    #region Create Folder

    [RelayCommand]
    async Task CreateFolder()
    {
        var folder = (StorageFolder)_vm.CurrentFolderItem!.Item.StorageItem;
        CreateFolderDialogTextBox.Text = "";
        CreateFolderDialog.IsPrimaryButtonEnabled = false;
        bool isExitWithEnterKey = false;
        async void CreateFolderDialogTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.OriginalKey == VirtualKey.Enter)
            {
                AsyncTaskErrorHandler.Handle(async () =>
                {
                    var name = CreateFolderDialogTextBox.Text;
                    var isExistFolder = false;
                    try
                    {
                        isExistFolder = await folder.GetFolderAsync(name) != null;
                    }
                    catch (FileNotFoundException)
                    {
                        isExistFolder = false;
                    }


                    if (!isExistFolder)
                    {
                        isExitWithEnterKey = true;
                        CreateFolderDialog.Hide();
                    }
                });
            }
        }

        try
        {
            CreateFolderDialogTextBox.KeyDown += CreateFolderDialogTextBox_KeyDown;
            while (true)
            {
                if (await CreateFolderDialog.ShowAsync() != ContentDialogResult.Primary
                    && !isExitWithEnterKey) { return; }

                isExitWithEnterKey = false;
                var name = CreateFolderDialogTextBox.Text;
                var isExistFolder = false;
                try
                {
                    isExistFolder = await folder.GetFolderAsync(name) != null;
                }
                catch (FileNotFoundException)
                {
                    isExistFolder = false;
                }

                CreateFolder_ExistFolderNameTextBlock.Visibility = isExistFolder.TrueToVisible();
                if (isExistFolder) { continue; }

                try
                {
                    StorageFolder? newFolder = null;
                    var writeAccessHelper = Ioc.Default.GetRequiredService<StorageWriteAccessHelper>();
                    var isCreated = await writeAccessHelper.RunWithAccessRetryAsync(
                        new[] { folder.Path },
                        async () => newFolder = await folder.CreateFolderAsync(name, CreationCollisionOption.FailIfExists),
                        async grants =>
                        {
                            var writableFolder = await grants.GetFolderAsync(folder.Path);
                            newFolder = await writableFolder.CreateFolderAsync(name, CreationCollisionOption.FailIfExists);
                        });
                    if (!isCreated) { return; }
                    if (newFolder == null) { throw new InvalidOperationException("The folder was not created."); }
                    var itemVM = _vm.ToStorageItemVM(newFolder);
                    _vm.FileItemsView.Insert(0, itemVM);
                    return;
                }
                catch (FileNotFoundException) { }
            }
        }
        finally
        {
            CreateFolderDialogTextBox.KeyDown -= CreateFolderDialogTextBox_KeyDown;
        }
        
    }

    void HandleCreateFolderDialogTextChanging(ref DisposableBuilder db)
    {
        CreateFolderDialogTextBox.ObserveTextChanged()
            .Debounce(TimeSpan.FromSeconds(0.1))
            .SubscribeAwait(this, async (e, s, ct) => 
            {
                var name = s.CreateFolderDialogTextBox.Text;
                if (string.IsNullOrWhiteSpace(name)) 
                {
                    s.CreateFolderDialog.IsPrimaryButtonEnabled = false;
                    return; 
                }
                s.CreateFolderDialog.IsPrimaryButtonEnabled = true;
                var folder = (StorageFolder)s._vm.CurrentFolderItem!.Item.StorageItem;
                bool isExistFolder;
                try
                {
                    isExistFolder = await folder.GetFolderAsync(name) != null;
                }
                catch (FileNotFoundException)
                {
                    isExistFolder = false;
                }

                s.CreateFolderDialog.IsPrimaryButtonEnabled = !isExistFolder;
                CreateFolder_ExistFolderNameTextBlock.Visibility = isExistFolder.TrueToVisible();
            })
            .AddTo(ref db);

        CreateFolderDialog.IsPrimaryButtonEnabled = false;
    }

    #endregion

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

            _isItemsForceInfoLoaded = false;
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
    bool _isItemsForceInfoLoaded;
    void AutoSuggestBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        _messenger.Send(new InPageSearchRequestMessage(sender.Text));
        if (!sender.Items.Any())
        {
            sender.ItemsSource = new object[1] { new { Name = (_vm.SearchFolderPath is null ? "Search_FromAll" : "Search_CurrentFolder").Translate() } };
        }
        sender.IsSuggestionListOpen = !string.IsNullOrWhiteSpace(sender.Text);

        if (_isItemsForceInfoLoaded is false)
        {
            Debug.WriteLine("強制読み込み EnsureStorageItemAsync");
            _isItemsForceInfoLoaded = true;
            foreach (var itemVM in _vm.FolderItems)
            {
                (itemVM as LazyFolderOrArchiveFileViewModel)?.EnsureStorageItemAsync(_navigationCt).FireAndForgetSafe();
            }
        }
    }

    async void AutoSuggestBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(sender.Text))
        {
            return;
        }
        if (_vm.SearchFolderPath is string path)
        {
            await _messenger.NavigateAsync(nameof(SearchResultPage), isForgetNavigation: true, ("q", sender.Text), ("folder", path));
        }
        else
        {
            _searchContext?.SearchQuerySubmitCommand.Execute(sender.Text);
        }
    }

    void AutoSuggestBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _messenger.Send(new InPageSearchRequestMessage(sender.Text));
        _messenger.Send(new SearchQuerySubmitedRequestMessage(sender.Text));
    }


    #endregion

    private void ChildImageFolderOpenModeButton_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0) { return; }
        _vm.SelectedChildImagesFolderOpenMode = (DefaultFolderOrArchiveOpenMode)e.AddedItems[0];
    }

    private void ChildFolderSettingsFlyout_Opened(object sender, object e)
    {
        
    }


    #region ShortcutKeys



    [RelayCommand]
    void SetScrollPositionWithPercent(double posWithPercent)
    {
        var sv = FoldersAdaptiveGridView.FindDescendant<ScrollViewer>();
        if (sv == null) { return; }
        sv.ChangeView(null, sv.ScrollableHeight * posWithPercent, null, true);        
    }

    #endregion

}
