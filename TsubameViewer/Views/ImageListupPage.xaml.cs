using CommunityToolkit.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.WinUI;
using CommunityToolkit.WinUI.Animations;
using DryIoc;
using I18NPortable;
using Microsoft.UI.Xaml.Controls;
using R3;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using TsubameViewer.Contracts.Notification;
using TsubameViewer.Core;
using TsubameViewer.Core.Models.Albam;
using TsubameViewer.Core.Models.FolderItemListing;
using TsubameViewer.Core.Models.Maintenance;
using TsubameViewer.Core.Models.Navigation;
using TsubameViewer.Helpers;
using TsubameViewer.Services;
using TsubameViewer.Services.Navigation;
using TsubameViewer.ViewModels;
using TsubameViewer.ViewModels.Albam.Commands;
using TsubameViewer.ViewModels.PageNavigation;
using TsubameViewer.Views.Converters;
using TsubameViewer.Views.Helpers;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using ZLinq;

#nullable enable
namespace TsubameViewer.Views;

[ObservableObject]
public sealed partial class ImageListupPage : Page, ITitlebarContentAware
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

    readonly ImageListupPageViewModel _vm;
    readonly IMessenger _messenger;
    readonly FocusHelper _focusHelper;

    public ImageListupPage()
    {
        InitializeComponent();

        DataContext = _vm = Ioc.Default.GetRequiredService<ImageListupPageViewModel>();
        _messenger = Ioc.Default.GetRequiredService<IMessenger>();
        _focusHelper = Ioc.Default.GetRequiredService<FocusHelper>();
    }

    void FolderListupPage_Loaded(object sender, RoutedEventArgs e)
    {
        ContentViewTypeSelector.SelectedIndex = 1;

        _messenger.Unregister<RequestConnectedAnimationMessage>(this);
        _messenger.Unregister<PreNavigationNotifyMessage>(this);
        _messenger.Unregister<NavigationCompletedMessage>(this);

        _messenger.Register<RequestConnectedAnimationMessage>(this, (r, m) => 
        {            
            if (_realizedItems.FirstOrDefault(x => x.Value.Path?.Equals(m.TargetItemPath, StringComparison.Ordinal) ?? false) is { } itemVM
                && GetCurrentDisplayItemsRepeater() is { } itemsRepeater)
            {
                var index = _vm.FileItemsView.IndexOf(itemVM.Value);
                var image = index < 0 ? null : itemsRepeater.GetOrCreateElement(index);
                m.Reply(DispatcherQueue.GetForCurrentThread().EnqueueAsync(async () =>
                {
                    return (UIElement?)image;
                }));
            }
            else
            {
                m.Reply(Task.FromResult<UIElement?>(null));
            }
        });


        _messenger.Register<PreNavigationNotifyMessage>(this, (r, m) =>
        {
            var manualCts = _manualCts;
            _manualCts = null;
            manualCts?.Cancel();
            manualCts?.Dispose();
        });

        _messenger.Register<NavigationCompletedMessage>(this, (r, m) =>
        {
            if (m.Value.SourcePageType == typeof(EmptyPage))
            {
                _manualCts?.Cancel();
                _manualCts?.Dispose();
                _manualCts = CancellationTokenSource.CreateLinkedTokenSource(_thumbnailNavigationCt);
                _navigationCt = _manualCts.Token;
            }
        });

    }

    void FolderListupPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _messenger.Unregister<RequestConnectedAnimationMessage>(this);
        _messenger.Unregister<PreNavigationNotifyMessage>(this);
        _messenger.Unregister<NavigationCompletedMessage>(this);
    }

    CancellationTokenSource? _manualCts;
    CancellationToken _navigationCt;
    CancellationToken _thumbnailNavigationCt;



    void ContentViewTypeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selector = (Selector)sender;
        if (selector.IsLoaded && selector.SelectedIndex == 0 && _vm?.CurrentFolderItem != null)
        {
            _messenger.Send(new NavigationRequestMessage(nameof(FolderListupPage), PageTransitionHelper.CreatePageParameter(_vm?.CurrentFolderItem.Item)) { TransitionInfo = new SuppressNavigationTransitionInfo() });
            _vm.SetDefaultListupMode();
        }
    }



    #region 初期フォーカス設定

    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        _manualCts?.Cancel();
        _manualCts?.Dispose();
        _manualCts = null;

        _messenger.Unregister<StartMultiSelectionMessage>(this);

        ClearSelection();

        Debug.WriteLine($"Images RealizedItems: {_realizedItems.Count}");

        foreach (var element in _realizedItems.Keys.ToArray())
        {
            ReleaseRealizedElement(element);
        }

        base.OnNavigatingFrom(e);
    }


    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _manualCts?.Cancel();
        _manualCts?.Dispose();
        _thumbnailNavigationCt = this.GetCancellationTokenOnNavigatingFrom();
        _manualCts = CancellationTokenSource.CreateLinkedTokenSource(_thumbnailNavigationCt);
        var ct = _navigationCt = _manualCts.Token;

        d().FireAndForgetSafe("ImageListupPage.OnNavigatedTo");

        //if (e.Parameter is INavigationParameters parameters
        //    && parameters.TryGetValue(PageNavigationConstants.GeneralPathKey, out var query)
        //    && query is string dirtyPath
        //    && Uri.UnescapeDataString(dirtyPath) is { } path
        //    && path == _vm.DisplayCurrentPath)
        //{
        //    _realizedItems.ToObservable()
        //        .ForEachAsync(async (x) => 
        //        {
        //            var (elem, itemVM) = x;
        //            _ = itemVM.EnsureImageSizeRatioAsync(ct);
        //            itemVM.RestoreThumbnailLoadingTask(ct);
        //            if (elem.FindDescendant<Image>() is { } imageControl)
        //            {
        //                await _fadeInAnim.StartAsync(imageControl, _navigationCt);
        //            }
        //        }, ct).FireAndForgetSafe();
        //}
        //else
        //{
        //    using (_vm.FileItemsView.DeferRefresh())
        //    {
        //        _vm.ImageFileItems.Clear();
        //    }
        //    foreach (var item in _realizedItems)
        //    {
        //        item.Value.StopImageLoading();
        //    }
        //    _realizedItems.Clear();
        //}
        _messenger.Register<StartMultiSelectionMessage>(this, (r, m) =>
        {
            if (_vm.Selection.IsSelectionModeEnabled)
            {
                _vm.Selection.EndSelection();
            }
            else
            {
                _vm.Selection.StartSelection();                
            }

            _vm.FileDeleteCommand.NotifyCanExecuteChanged();
        });

        HandleCreateFolderDialogTextChanging(ct);
        
        async Task d()
        {
            Debug.WriteLine($"NowProcessing: {_vm.NowProcessing}");
            await _vm.ObservePropertyChanged(x => x.NowProcessing)
                .Where(x => x)
                .Take(1)
                .WaitAsync(ct);
            Debug.WriteLine($"NowProcessing: {_vm.NowProcessing}");
            await _vm.ObservePropertyChanged(x => x.NowProcessing)
                .Where(x => !x)
                .Take(1)
                .WaitAsync(ct);
            Debug.WriteLine($"NowProcessing: {_vm.NowProcessing}");

            try
            {
                // ここでawaitをつけるとUIの応答性が下がるので避けたい
                if (e.NavigationMode == NavigationMode.New)
                {
                    _ = ResetScrollPosition(ct);
                }
                else
                {                    
                    _ = BringIntoViewLastIntractItem(ct);
                }
            }
            catch (OperationCanceledException) { }

            InitializeMoveToFolders(ct).FireAndForgetSafe("InitializeMoveToFolders");            
        }
    }

    void SaveScrollStatus(UIElement target)
    {
        if (target is FrameworkElement fe
                    && fe.DataContext is IStorageItemViewModel itemVM)
        {
            _vm.SetLastIntractItem(itemVM);
        }
    }

    async Task<UIElement?> WaitTargetIndexItemLoadingAsync(int index, CancellationToken ct)
    {
        await this.WaitFillingValue(x => x.GetCurrentDisplayItemsRepeater() != null, ct);

        UIElement? lastIntractItem = null;
        var currentItemsRepeater = GetCurrentDisplayItemsRepeater();

        if (currentItemsRepeater == null) { return null; }

        foreach (int count in Enumerable.Range(0, 10))
        {
            lastIntractItem = currentItemsRepeater.TryGetElement(index);
            if (lastIntractItem is not null)
            {
                await Task.Delay(50, ct);

                break;
            }

            await Task.Delay(50, ct);
        }
        return lastIntractItem;
    }


    async ValueTask ResetScrollPosition(CancellationToken ct)
    {
        ItemsScrollViewer.ChangeView(null, 0.0, null, disableAnimation: true);
        if (_focusHelper.IsRequireSetFocus() && await WaitTargetIndexItemLoadingAsync(0, ct) is Control control)
        {
            control.Focus(FocusState.Keyboard);
        }
    }

    private ItemsRepeater? GetCurrentDisplayItemsRepeater()
    {
        return _vm.FileDisplayMode switch
        {
            FileDisplayMode.Small => FileItemsRepeater_Small,
            FileDisplayMode.Midium => FileItemsRepeater_Midium,
            FileDisplayMode.Large => FileItemsRepeater_Large,
            _ => FileItemsRepeater_Line,
        };
    }

    public async Task<UIElement?> BringIntoViewLastIntractItem(CancellationToken ct)
    {        
        await this.WaitFillingValue(x => x._vm != null && x._vm.NowProcessing is false, ct);

        if (_vm.DisplayCurrentPath == null)
        {
            return null;
        }

        if (_vm.GetLastIntractItem() is not null and var lastIntractItemVM)
        {
            var lastIntractItemIndex = _vm.FileItemsView.IndexOf(lastIntractItemVM);
            if (lastIntractItemIndex >= 0)
            {                                
                UIElement? lastIntractItem = await WaitTargetIndexItemLoadingAsync(lastIntractItemIndex, ct);
                if (lastIntractItem is Control control)
                {
                    if (lastIntractItem.ActualOffset.Y < ItemsScrollViewer.VerticalOffset
                        || ItemsScrollViewer.VerticalOffset + ItemsScrollViewer.ViewportHeight < lastIntractItem.ActualOffset.Y)
                    {
                        var targetOffset = lastIntractItem.ActualOffset.Y - (float)ItemsScrollViewer.ViewportHeight * 0.5f;
                        ItemsScrollViewer.ChangeView(null, targetOffset, null, disableAnimation: true);
                    }

                    if (_focusHelper.IsRequireSetFocus())
                    {
                        control.Focus(FocusState.Keyboard);
                    }
                }

                return lastIntractItem;
            }
        }

        return null;
    }

    #endregion

    public const string ItemsDisplayMode_Large = nameof(FileDisplayMode.Large);
    public const string ItemsDisplayMode_Midium = nameof(FileDisplayMode.Midium);
    public const string ItemsDisplayMode_Small = nameof(FileDisplayMode.Small);
    public const string ItemsDisplayMode_Line = nameof(FileDisplayMode.Line);

    string ToViewDisplayMode(FileDisplayMode mode)
    {
        return mode.ToString();
    }

    readonly Dictionary<UIElement, IStorageItemViewModel> _realizedItems = [];
    readonly Dictionary<UIElement, CancellationTokenSource> _realizedItemCts = [];
    readonly Dictionary<IStorageItemViewModel, ThumbnailLoadingState> _thumbnailLoads = [];
    readonly AsyncLock _imageGeneratingLock = new AsyncLock(Math.Max(1, Environment.ProcessorCount / 4));

    sealed class ThumbnailLoadingState(CancellationToken navigationCt)
    {
        public CancellationTokenSource Cancellation { get; } = CancellationTokenSource.CreateLinkedTokenSource(navigationCt);
        public bool IsComplete { get; set; }
        public int ElementCount { get; set; }
    }

    readonly AnimationBuilder _fadeInAnim = AnimationBuilder.Create()
        .Opacity(1, duration: TimeSpan.FromMilliseconds(125));
    readonly AnimationBuilder _fadeOutAnim = AnimationBuilder.Create()
        .Opacity(0, duration: TimeSpan.FromMilliseconds(1));

    void FileItemsRepeater_ElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        ReleaseRealizedElement(args.Element);
        if (args.Element is not FrameworkElement fe || fe.DataContext is not IStorageItemViewModel itemVM) { return; }

        _realizedItems[fe] = itemVM;
        if (fe.FindDescendant<Image>() is not { } image) { return; }

        var itemCts = CancellationTokenSource.CreateLinkedTokenSource(_thumbnailNavigationCt);
        _realizedItemCts[fe] = itemCts;
        var ct = itemCts.Token;
        _fadeOutAnim.Start(image, ct);
        fe.Height = sender == FileItemsRepeater_Small ? ListingImageConstants.SmallFileThumbnailImageHeight
            : sender == FileItemsRepeater_Midium ? ListingImageConstants.MidiumFileThumbnailImageHeight
            : ListingImageConstants.LargeFileThumbnailImageHeight;

        if (!_thumbnailLoads.TryGetValue(itemVM, out var state))
        {
            state = new ThumbnailLoadingState(_thumbnailNavigationCt);
            _thumbnailLoads.Add(itemVM, state);
            state.ElementCount = 1;
            LoadThumbnailAsync(itemVM, state).FireAndForgetSafe("ImageListupPage.LoadThumbnail");
        }
        else
        {
            state.ElementCount++;
            SetRealizedElementWidth(fe, itemVM);
            if (state.IsComplete)
            {
                _fadeInAnim.Start(image, ct);
            }
        }
    }

    async Task LoadThumbnailAsync(IStorageItemViewModel itemVM, ThumbnailLoadingState state)
    {
        var ct = state.Cancellation.Token;
        await itemVM.EnsureImageSizeRatioAsync(ct);
        ct.ThrowIfCancellationRequested();
        foreach (var (element, item) in _realizedItems.ToArray())
        {
            if (ReferenceEquals(item, itemVM) && element is FrameworkElement fe && _realizedItemCts.ContainsKey(element))
            {
                SetRealizedElementWidth(fe, itemVM);
            }
        }

        using (itemVM.ImageAspectRatioWH != null ? Disposable.Empty : await _imageGeneratingLock.LockAsync(ct))
        {
            await itemVM.InitializeAsync(ct);
        }
        ct.ThrowIfCancellationRequested();
        if (itemVM.Image == null)
        {
            Debug.WriteLine($"Thumbnail loading failed: {itemVM.Path}");
        }
        state.IsComplete = true;
        foreach (var (element, item) in _realizedItems.ToArray())
        {
            if (ReferenceEquals(item, itemVM)
                && _realizedItemCts.TryGetValue(element, out var itemCts)
                && element.FindDescendant<Image>() is { } image)
            {
                _fadeInAnim.Start(image, itemCts.Token);
            }
        }
    }

    static void SetRealizedElementWidth(FrameworkElement element, IStorageItemViewModel itemVM)
    {
        if (itemVM.ImageAspectRatioWH is float ratio)
        {
            element.Width = (int)(ratio * element.Height);
        }
    }

    void ReleaseRealizedElement(UIElement element)
    {
        if (_realizedItemCts.Remove(element, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }
        else
        {
            _realizedItems.Remove(element);
            return;
        }

        if (_realizedItems.Remove(element, out var itemVM) && _thumbnailLoads.TryGetValue(itemVM, out var state) && --state.ElementCount == 0)
        {
            _thumbnailLoads.Remove(itemVM);
            state.Cancellation.Cancel();
            state.Cancellation.Dispose();
            itemVM.StopImageLoading();
        }
    }

    void FileItemsRepeater_Large_ElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        ReleaseRealizedElement(args.Element);
    }


    private void ItemControl_Loading(FrameworkElement sender, object args)
    {
        var image = sender.FindDescendant<Image>();
        if (image == null) { return; }
        if (sender.DataContext is not IStorageItemViewModel itemVM) { return; }

        if (ToolTipService.GetToolTip(sender) is { } tooltip
                && tooltip is ToolTip tt
                && tt.Content is TextBlock tb)
        {
            tb.Text = itemVM.Name;
            tt.PlacementRect = new Windows.Foundation.Rect(0, 0, sender.Width, sender.Height - 16);            
            ToolTipService.SetPlacement(sender, PlacementMode.Bottom);
        }
        else
        {
            tt = new ToolTip()
            {
                Content = new TextBlock()
                {
                    Text = itemVM.Name,
                    TextWrapping = TextWrapping.Wrap
                },
                PlacementRect = new Windows.Foundation.Rect(0, 0, sender.Width, sender.Height - 16),
                Placement = PlacementMode.Bottom,
            };
            ToolTipService.SetToolTip(sender, tt);
            ToolTipService.SetPlacement(sender, PlacementMode.Bottom);
        }
    }

    bool _isMiddleButtonPressed;
    private void ImageListItem_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var fe = (FrameworkElement)sender;
        var ppp = e.GetCurrentPoint(null).Properties;
        //fe.CapturePointer(e.Pointer);
        _isMiddleButtonPressed = ppp.IsMiddleButtonPressed;
    }

    private void ImageListItem_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var fe = (FrameworkElement)sender;
        //fe.ReleasePointerCapture(e.Pointer);
    }

    private void MyButton_Tapped(object sender, TappedRoutedEventArgs e)
    {        
        var fe = (FrameworkElement)sender;
        if (fe.DataContext is not IStorageItemViewModel itemVM) { return; }
        if (_vm.Selection.IsSelectionModeEnabled
            || ((uint)Window.Current.CoreWindow.GetKeyState(Windows.System.VirtualKey.Control) & 0x01) != 0)
        {
            itemVM.IsSelected = !itemVM.IsSelected;
            ItemSelectedProcess(itemVM);
            e.Handled = true;
        }
        else if (_isMiddleButtonPressed)
        {
            _vm.FavoriteToggleCommand.Execute(itemVM);
            e.Handled = true;
        }
        else if (_vm.OpenImageViewerCommand is ICommand command
            && command.CanExecute(itemVM))
        {
            command.Execute(itemVM);
            e.Handled = true;

            if (fe.FindDescendantOrSelf<Image>() is { } image
                && image.Source != null)
            {
                SaveScrollStatus(fe);
                var anim = ConnectedAnimationService.GetForCurrentView()
                    .PrepareToAnimate(PageTransitionHelper.ImageJumpConnectedAnimationName, image);
                anim.Configuration = new BasicConnectedAnimationConfiguration();
            }
        }

        _isMiddleButtonPressed = false;
    }
    
    void Image_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        var item = (FrameworkElement)sender;
        var image = item.FindChild<Image>();
        if (image != null)
        {
            AnimationBuilder.Create()
                .Scale(new Vector2(1.020f, 1.020f), duration: TimeSpan.FromMilliseconds(1))
                .CenterPoint(new Vector2((float)image.ActualWidth * 0.5f, (float)image.ActualHeight * 0.5f), duration: TimeSpan.FromMilliseconds(1))
                .Start(image, _navigationCt);

            if (image.Source is BitmapImage bitmapImage
                && bitmapImage.IsAnimatedBitmap)
            {
                bitmapImage.Play();
            }
        }
    }


    void Image_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        var item = (FrameworkElement)sender;
        var image = item.FindChild<Image>();
        if (image == null) { return; }
        
        AnimationBuilder.Create()
            .Scale(new Vector2(1, 1), duration: TimeSpan.FromMilliseconds(1))
            .CenterPoint(new Vector2((float)image.ActualWidth * 0.5f, (float)image.ActualHeight * 0.5f), duration: TimeSpan.FromMilliseconds(1))
            .Start(image, _navigationCt);

        if (image.Source is BitmapImage bitmapImage
            && bitmapImage.IsAnimatedBitmap)
        {
            bitmapImage.Stop();
        }        
    }

    [RelayCommand]
    void PrepareConnectedAnimationWithTappedItem(TappedRoutedEventArgs item)
    {
        SaveScrollStatus((UIElement)item!.OriginalSource);

        var image = ((UIElement)item!.OriginalSource).FindDescendantOrSelf<Image>();
        if (image?.Source != null)
        {
            var anim = ConnectedAnimationService.GetForCurrentView()
                .PrepareToAnimate(PageTransitionHelper.ImageJumpConnectedAnimationName, image);
            anim.Configuration = new BasicConnectedAnimationConfiguration();
        }
    }

    [RelayCommand]
    void PrepareConnectedAnimationWithCurrentFocusElement(UIElement item)
    {
        if (item == null) { return; }

        SaveScrollStatus(item);

        var image = item.FindDescendantOrSelf<Windows.UI.Xaml.Controls.Image>();
        if (image?.Source != null)
        {
            var anim = ConnectedAnimationService.GetForCurrentView()
                .PrepareToAnimate(PageTransitionHelper.ImageJumpConnectedAnimationName, image);
            anim.Configuration = new BasicConnectedAnimationConfiguration();
        }
    }

    int _lastSelectedItemIndex = -1;
    
    void ImageListToggleSelectButton_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;

        if (sender is ToggleButton toggleButton)
        {
            ItemSelectedProcess((IStorageItemViewModel)toggleButton.DataContext);
        }
    }

    void ItemSelectedProcess(IStorageItemViewModel itemVM)
    {
        var prevSelectedItemIndex = _lastSelectedItemIndex;
        var lastSelectedItemsCount = _vm.Selection.SelectedItems.Count;
        //if (prevSelectedItemIndex >= 0 
        //    && Window.Current.CoreWindow.GetKeyState(Windows.System.VirtualKey.Shift) != CoreVirtualKeyStates.None
        //    )
        //{

        //}
        //else
        {
            if (itemVM.IsSelected)
            {
                _vm.Selection.SelectedItems.Add(itemVM);
            }
            else
            {
                _vm.Selection.SelectedItems.Remove(itemVM);
            }
            _vm.Selection.ForceNotifySelectedItems();

            _vm.FileDeleteCommand.NotifyCanExecuteChanged();
        }

        _lastSelectedItemIndex = _vm.FileItemsView.IndexOf(itemVM);
        if (lastSelectedItemsCount == 0 && _vm.Selection.SelectedItems.Count > 0)
        {
            StartSelection();
        }        
    }




    public void StartSelection()
    {
        _vm.Selection.StartSelection();
        _messenger.Send(new MenuDisplayMessage(Visibility.Collapsed));
        if (_messenger.IsRegistered<BackNavigationRequestingMessage>(this) is false)
        {
            _messenger.Register<BackNavigationRequestingMessage>(this, (r, m) =>
            {
                m.Value.IsHandled = true;
                ClearSelection();
            });
        }

        if (_vm.CurrentFolderItem?.Type == Core.Models.StorageItemTypes.Albam
            && _messenger.IsRegistered<Core.Models.Albam.AlbamItemRemovedMessage>(this) is false)
        {
            _messenger.Register<Core.Models.Albam.AlbamItemRemovedMessage>(this, (r, m) =>
            {
                var (albamId, path, itemType) = m.Value;
                List<IStorageItemViewModel> removeTargets = new();
                foreach (var itemVM in _vm.Selection.SelectedItems)
                {
                    if (itemVM.Item is AlbamItemImageSource albamItem)
                    {
                        if (albamItem.AlbamId == albamId && albamItem.Path == path)
                        {
                            removeTargets.Add(itemVM);
                        }
                    }
                }

                foreach (var itemVM in removeTargets)
                {
                    itemVM.IsSelected = false;
                    ItemSelectedProcess(itemVM);
                }
            });
        }        
    }

    public void ClearSelection()
    {        
        _vm.Selection.EndSelection();
        _lastSelectedItemIndex = -1;
        _messenger.Send(new MenuDisplayMessage(Visibility.Visible));
        _messenger.Unregister<BackNavigationRequestingMessage>(this);
        _messenger.Unregister<Core.Models.Albam.AlbamItemRemovedMessage>(this);
    }

    [RelayCommand]
    void SelectionChange(object item)
    {
        if (item == null) { return; }

        IStorageItemViewModel itemVM = (IStorageItemViewModel)item;
        itemVM.IsSelected = !itemVM.IsSelected;
        ItemSelectedProcess(itemVM);
    }
    
    bool CanMoveToFolderSelectedItems(StorageFolder? folder)
    {
        return folder != null;
    }

    [RelayCommand(CanExecute = nameof(CanMoveToFolderSelectedItems))]
    async Task MoveToFolderSelectedItemsAsync(StorageFolder? hostFolder)
    {
        if (hostFolder == null) { return; }
        if (_vm.Selection.SelectedItems is not { } items || items.Count == 0) { return; }

        var sourceItems = items.Cast<IStorageItemViewModel>().ToList();
        if (!FolderListupPage.CanMoveItemsToFolder(hostFolder, sourceItems)) { return; }

        var storageItems = sourceItems.Select(x => x.Item.StorageItem).ToList();
        _messenger.SendShowTextNotificationMessage("MoveToFolder_Started_WithFolderName".Translate());
        if (!await MoveItemsToAsync(hostFolder, storageItems, default)) { return; }
        _messenger.SendShowTextNotificationMessage(items.Count == 1
            ? "MoveToFolder_Completed_Single".Translate((items[0]).Name, hostFolder.Name)
            : "MoveToFolder_Completed_Multi".Translate(items.Count, hostFolder.Name));

        StringBuilder sb = new StringBuilder();
        foreach (var item in items.Cast<IStorageItemViewModel>())
        {
            _messenger.Send(new StorageItemNotFoundMessage(item.Path));
            sb.Clear();
            sb.Append(hostFolder.Path);
            sb.Append(Path.DirectorySeparatorChar);
            sb.Append(item.Name);
            _messenger.Send(new StroageItemMovedOrRenamedMessage(sb.ToString(), item.Path));
        }

        _vm.Selection.SelectedItems.Clear();
    }

    [RelayCommand]
    void ToggleSiblingFolderPaneDisplay()
    {
        FolderSelectionSplitView.IsPaneOpen = !FolderSelectionSplitView.IsPaneOpen;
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
        _messenger.Send(new InPageSearchRequestMessage(sender.Text));
        if (!sender.Items.Any())
        {
            sender.ItemsSource = new object[1] { new { Name = (_vm.SearchFolderPath is null ? "Search_FromAll" : "Search_CurrentFolder").Translate() } };
        }
        sender.IsSuggestionListOpen = !string.IsNullOrWhiteSpace(sender.Text);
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


    #region Selection

    [ObservableProperty]
    ObservableCollection<StorageFolder>? _folders;


    async Task InitializeMoveToFolders(CancellationToken ct)
    {
        Folders = [];
        ToggleDisplaySiblingFoldersButton.IsEnabled = false;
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
                    ToggleDisplaySiblingFoldersButton.IsEnabled = true;
                }
            }
        }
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
                    if (item is not IStorageItemViewModel myItem)
                    {
                        System.Diagnostics.Debug.WriteLine($"処理できないドラッグされたアイテム: {item?.GetType().Name}");
                        return;
                    }
                }

                if (hostUI.DataContext is StorageFolder folderItem)
                {
                    if (!FolderListupPage.CanMoveItemsToFolder(folderItem, items.Cast<IStorageItemViewModel>()))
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
                if (!FolderListupPage.CanMoveItemsToFolder(hostFolder, sourceItems)) { return; }

                var messenger = Ioc.Default.GetRequiredService<IMessenger>();
                if (!await _this.MoveItemsToAsync(hostFolder, sourceItems.Select(x => x.Item.StorageItem), default)) { return; }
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
                    Folders?.Insert(0, newFolder);
                    ToggleDisplaySiblingFoldersButton.IsEnabled = true;
                    _vm.HasFolderOrBookItem = true;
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

    void HandleCreateFolderDialogTextChanging(CancellationToken ct)
    {
        R3.Extensions.ObservableEventExtensions.ObserveTextChanged(CreateFolderDialogTextBox)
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
            .RegisterTo(ct);

        CreateFolderDialog.IsPrimaryButtonEnabled = false;
    }

    #endregion


    #region ShortcutKeys



    [RelayCommand]
    void SetScrollPositionWithPercent(double posWithPercent)
    {
        var sv = ItemsScrollViewer;
        if (sv == null) { return; }
        sv.ChangeView(null, sv.ScrollableHeight * posWithPercent, null, true);
    }

    #endregion

    private void ItemControl_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        args.AllowedOperations = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
    }
}


public class ImageItemWidthConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is double ratioWH)
        {
            int itemHeight = (int)parameter;
            return (double)(itemHeight * (float)ratioWH);
        }
        else if (value is float ratioWHf)
        {
            int itemHeight = (int)parameter;
            return (double)(itemHeight * ratioWHf);
        }
        else 
        {
            return double.NaN;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotSupportedException();
    }
}
