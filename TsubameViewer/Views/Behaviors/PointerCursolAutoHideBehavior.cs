using System;
using Microsoft.UI.Xaml;
using Microsoft.Xaml.Interactivity;
using System.Diagnostics;
using Windows.Foundation;
using Windows.System;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using R3.Extensions;
using R3;
using TsubameViewer.Views.Helpers;

namespace TsubameViewer.Views.Behaviors
{
    /* 
     * 使い方
     * 
     * ポインターを自動非表示させたいUI要素のIntaractivity.Behaviorsに配置することで利用できます。
     * 
     * IsAutoHideEnabledに動画プレイヤー等のコントロールUIのVisibilityを反転させたBool値をBindingする使い方を想定してます。
     */

    /*
     * 実装のポイント
     * 
     * Window上のUI要素が普段トリガーするポインター関連イベントが
     * ポインターカーソルを消した場合にはトリガーされなくなります。
     * 
     * そのため、カーソルを非表示にした場合は
     * MouseDeviceからマウスの移動を検出する必要があります。
     * 
     */


    /// <summary>
    /// ポインターが操作されていない時にカーソル表示を自動非表示するビヘイビア
    /// </summary>
    public class PointerCursolAutoHideBehavior : Behavior<FrameworkElement>
    {
        Window? _window;
        UIElement? _windowContent;
        IDisposable? _windowPointerMovedSubscription;
        Point? _lastPointerPosition;
        bool _isWindowActive = true;

        // 自動非表示のためのタイマー
        // DispatcherTimerはUIスレッドフレンドリーなタイマー
        readonly DispatcherQueueTimer _AutoHideTimer;

        readonly bool IsDebugOutputEnabled = false;

        // このビヘイビアを保持しているElement内にカーソルがあるかのフラグ
        // PointerEntered/PointerExitedで変更される
        bool _IsCursorInsideAssociatedObject = false;



        #region IsAutoHideEnabled DependencyProperty

        public static readonly DependencyProperty IsAutoHideEnabledProperty =
           DependencyProperty.Register(nameof(IsAutoHideEnabled)
                   , typeof(Boolean)
                   , typeof(PointerCursolAutoHideBehavior)
                   , new PropertyMetadata(true, OnIsAutoHideEnabledPropertyChanged)
               );


        /// <summary>
        /// IsAutoHideEnabledがTrueに設定されるとマウスの移動が無くなった後、
        /// AutoHideDelayに設定された時間後、カーソルが非表示に自動設定されます。
        /// </summary>
        public Boolean IsAutoHideEnabled
        {
            get { return (Boolean)GetValue(IsAutoHideEnabledProperty); }
            set { SetValue(IsAutoHideEnabledProperty, value); }
        }

        public static void OnIsAutoHideEnabledPropertyChanged(object sender, DependencyPropertyChangedEventArgs args)
        {
            var source = (PointerCursolAutoHideBehavior)sender;
            source.ResetAutoHideTimer();
        }

        #endregion


        #region AutoHideDelay DependencyProperty

        public static readonly DependencyProperty AutoHideDelayProperty =
          DependencyProperty.Register(nameof(AutoHideDelay)
                  , typeof(TimeSpan)
                  , typeof(PointerCursolAutoHideBehavior)
                  , new PropertyMetadata(TimeSpan.FromSeconds(1), OnAutoHideDelayPropertyChanged)
              );

        /// <summary>
        /// マウスが動かなくなってから非表示になるまでの時間を指定します。<br />
        /// Delayに0秒を設定するとユーザーのマウス操作が困難になるので注意してください。
        /// </summary>
        public TimeSpan AutoHideDelay
        {
            get { return (TimeSpan)GetValue(AutoHideDelayProperty); }
            set { SetValue(AutoHideDelayProperty, value); }
        }

        public static void OnAutoHideDelayPropertyChanged(object sender, DependencyPropertyChangedEventArgs args)
        {
            PointerCursolAutoHideBehavior source = (PointerCursolAutoHideBehavior)sender;
            source._AutoHideTimer.Interval = source.AutoHideDelay;
        }

        #endregion


        public PointerCursolAutoHideBehavior()
        {
            _AutoHideTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _AutoHideTimer.Tick += AutoHideTimer_Tick;
            _AutoHideTimer.IsRepeating = false;
        }

        protected override void OnAttached()
        {
            _AutoHideTimer.Interval = AutoHideDelay;
            _IsCursorInsideAssociatedObject = false;
            _prevIsVisible = true;
            ResetAutoHideTimer();

            AssociatedObject.PointerEntered -= AssociatedObject_PointerEntered;
            AssociatedObject.PointerExited -= AssociatedObject_PointerExited;
            AssociatedObject.PointerEntered += AssociatedObject_PointerEntered;
            AssociatedObject.PointerExited += AssociatedObject_PointerExited;

            AssociatedObject.Loaded -= AssociatedObject_Loaded;
            AssociatedObject.Loaded += AssociatedObject_Loaded;
            AssociatedObject.Unloaded -= AssociatedObject_Unloaded;
            AssociatedObject.Unloaded += AssociatedObject_Unloaded;

            base.OnAttached();
        }

        void AssociatedObject_Loaded(object sender, RoutedEventArgs e)
        {
            IsUnlaoded = false;
            _window = AssociatedObject.GetWindow();
            _windowContent = _window.Content as UIElement
                ?? throw new InvalidOperationException("The window content must be a XAML element.");
            _windowPointerMovedSubscription = App.MainWindow.ObservePointerMoved().Subscribe(WindowContent_PointerMoved);
            _window.Activated -= Current_Activated;
            _window.Activated += Current_Activated;
            _IsCursorInsideAssociatedObject = PointerCursorHelper.IsPointerOverWindow(_window.AppWindow);
            ResetAutoHideTimer();
        }

        void WindowContent_PointerMoved(PointerRoutedEventArgs args)
        {
            if (IsUnlaoded
                || _windowContent is not { } windowContent
                || args.Pointer.PointerDeviceType != PointerDeviceType.Mouse)
            {
                return;
            }

            var position = args.GetCurrentPoint(windowContent).Position;
            if (_lastPointerPosition == position) { return; }
            _lastPointerPosition = position;

            CursorVisibilityChanged(true);
            ResetAutoHideTimer();
        }

        void Current_Activated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs e)
        {
            _isWindowActive = e.WindowActivationState != WindowActivationState.Deactivated;
            if (e.WindowActivationState != WindowActivationState.Deactivated)
            {
                ResetAutoHideTimer();
            }
        }

        bool IsUnlaoded = false;
        void AssociatedObject_Unloaded(object sender, RoutedEventArgs e)
        {
            IsUnlaoded = true;

            _window?.Activated -= Current_Activated;
            _windowPointerMovedSubscription?.Dispose();
            _windowPointerMovedSubscription = null;
            if (_windowContent != null)
            {
                _windowContent = null;
            }
            _lastPointerPosition = null;

            _AutoHideTimer.Stop();
            PointerCursorHelper.ShowArrow();
        }

        protected override void OnDetaching()
        {
            _AutoHideTimer.Stop();
            _prevIsVisible = true;

            _window?.Activated -= Current_Activated;
            _windowPointerMovedSubscription?.Dispose();
            _windowPointerMovedSubscription = null;
            if (_windowContent != null)
            {
                _windowContent = null;
            }
            PointerCursorHelper.ShowArrow();
            AssociatedObject.PointerEntered -= AssociatedObject_PointerEntered;
            AssociatedObject.PointerExited -= AssociatedObject_PointerExited;            
            AssociatedObject.Loaded -= AssociatedObject_Loaded;
            AssociatedObject.Unloaded -= AssociatedObject_Unloaded;

            base.OnDetaching();
        }

        void ResetAutoHideTimer()
        {
            _AutoHideTimer.Stop();

            if (IsAutoHideEnabled)
            {
                _AutoHideTimer.Start();
            }
            
            CursorVisibilityChanged(true);
        }

        bool _prevIsVisible = true;
        
        void CursorVisibilityChanged(bool isVisible)
        {
            if (AssociatedObject == null) { return; }

            // 表示状態変化のトリガーを検出して処理する
            if (_prevIsVisible != isVisible)
            {
                if (isVisible)
                {
                    PointerCursorHelper.ShowArrow();

                    Debug.WriteLineIf(IsDebugOutputEnabled, $"Show Mouse Cursor.");
                }
                else 
                {
                    PointerCursorHelper.Hide();

                    Debug.WriteLineIf(IsDebugOutputEnabled, $"Hide Mouse Cursor.");
                }
            }

            _prevIsVisible = isVisible;
        }


        void AutoHideTimer_Tick(object sender, object e)
        {
            if (IsUnlaoded) { return; }
            if (!_isWindowActive) { return; }

            if (IsAutoHideEnabled && _IsCursorInsideAssociatedObject)
            {
                CursorVisibilityChanged(false);
            }

            Debug.WriteLineIf(IsDebugOutputEnabled, "AutoHideTimer Stop!");
        }

        void AssociatedObject_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (IsUnlaoded) { return; }

            _IsCursorInsideAssociatedObject = true;

            Debug.WriteLineIf(IsDebugOutputEnabled, "PointerEntered");
        }

        void AssociatedObject_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (IsUnlaoded) { return; }

            _IsCursorInsideAssociatedObject = false;

            CursorVisibilityChanged(true);
            ResetAutoHideTimer();

            Debug.WriteLineIf(IsDebugOutputEnabled, "PointerExited");
        }

    }
}