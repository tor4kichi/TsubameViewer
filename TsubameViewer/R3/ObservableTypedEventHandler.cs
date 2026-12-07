using R3;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.Foundation;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.UI.Core;

namespace R3.Extensions;

public sealed class EventPattern<TSender, TEventArgs>(TSender Sender, TEventArgs EventArgs)
{
    public TSender Sender { get; } = Sender;
    public TEventArgs EventArgs { get; } = EventArgs;
}

public static class ObservableEventExtensions
{

    /// <summary>
    /// TypedEventHandler を R3 の Observable<EventPattern> に変換します。
    /// </summary>
    public static Observable<EventPattern<TSender, TEventArgs>> FromTypedEvent<TSender, TEventArgs>(
        Action<TypedEventHandler<TSender, TEventArgs>> addHandler,
        Action<TypedEventHandler<TSender, TEventArgs>> removeHandler)
    {
        return Observable.FromEvent<TypedEventHandler<TSender, TEventArgs>, EventPattern<TSender, TEventArgs>>(
            conversion => (sender, args) => conversion(new EventPattern<TSender, TEventArgs>(sender, args)),
            addHandler,
            removeHandler
        );
    }

    public static Observable<KeyRoutedEventArgs> ObserveKeyDown(this FrameworkElement control)
    {        
        return Observable.FromEvent<KeyEventHandler, KeyRoutedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => control.KeyDown += h,
            h => control.KeyDown -= h);
    }

    public static Observable<KeyRoutedEventArgs> ObserveKeyUp(this FrameworkElement control)
    {
        return Observable.FromEvent<KeyEventHandler, KeyRoutedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => control.KeyUp += h,
            h => control.KeyUp -= h);
    }

    public static Observable<TappedRoutedEventArgs> ObserveTapped(this FrameworkElement control)
    {
        return Observable.FromEvent<TappedEventHandler, TappedRoutedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => control.Tapped += h,
            h => control.Tapped -= h);
    }

    public static Observable<Microsoft.UI.Xaml.WindowActivatedEventArgs> ObserveActivated(this Window window)
    {
        return Observable.FromEvent<TypedEventHandler<object, Microsoft.UI.Xaml.WindowActivatedEventArgs>, Microsoft.UI.Xaml.WindowActivatedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => window.Activated += h,
            h => window.Activated -= h);
    }

    public static Observable<Microsoft.UI.Xaml.WindowSizeChangedEventArgs> ObserveSizeChanged(this Window window)
    {
        return Observable.FromEvent<TypedEventHandler<object, Microsoft.UI.Xaml.WindowSizeChangedEventArgs>, Microsoft.UI.Xaml.WindowSizeChangedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => window.SizeChanged += h,
            h => window.SizeChanged -= h);
    }

    public static Observable<Microsoft.UI.Xaml.WindowVisibilityChangedEventArgs> ObserveVisibilityChanged(this Window window)
    {
        return Observable.FromEvent<TypedEventHandler<object, Microsoft.UI.Xaml.WindowVisibilityChangedEventArgs>, Microsoft.UI.Xaml.WindowVisibilityChangedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => window.VisibilityChanged += h,
            h => window.VisibilityChanged -= h);
    }

    public static Observable<PointerRoutedEventArgs> ObservePointerMoved(this Window window)
    {                
        if (window.Content is not FrameworkElement windowContent)
        {
            throw new InvalidOperationException("The window content must be set before observing pointer events.");
        }
        return windowContent.ObservePointerMoved();
    }

    public static Observable<EventPattern<AppWindow, AppWindowChangedEventArgs>> ObserveChanged(this AppWindow appWindow)
    {
        return ObservableEventExtensions.FromTypedEvent<AppWindow, AppWindowChangedEventArgs>(
            h => appWindow.Changed += h,
            h => appWindow.Changed -= h
            );
    }


    public static Observable<PointerRoutedEventArgs> ObservePointerPressed(this FrameworkElement control, bool withCapture = true)
    {
        var observer = Observable.FromEvent<PointerEventHandler, PointerRoutedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => control.PointerPressed += h,
            h => control.PointerPressed -= h);

        if (withCapture)
        {
            return observer.Select(control, (x, control) =>
            {
                control.CapturePointer(x.Pointer);
                return x;
            });
        }
        else
        {
            return observer;
        }
            
    }

    public static Observable<PointerRoutedEventArgs> ObservePointerReleased(this FrameworkElement control, bool withReleaseCapture = true)
    {
        var observer = Observable.FromEvent<PointerEventHandler, PointerRoutedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => control.PointerReleased += h,
            h => control.PointerReleased -= h);

        if (withReleaseCapture)
        {
            return observer.Select(control, (x, control) =>
            {
                control.ReleasePointerCapture(x.Pointer);
                return x;
            });
        }
        else
        {
            return observer;
        }
    }

    public static Observable<PointerRoutedEventArgs> ObservePointerMoved(this FrameworkElement control)
    {
        return Observable.FromEvent<PointerEventHandler, PointerRoutedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => control.AddHandler(UIElement.PointerMovedEvent, h, true),
            h => control.RemoveHandler(UIElement.PointerMovedEvent, h));
    }

    public static Observable<PointerRoutedEventArgs> ObservePointerEntered(this FrameworkElement control)
    {
        return Observable.FromEvent<PointerEventHandler, PointerRoutedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => control.PointerEntered += h,
            h => control.PointerEntered -= h);
    }

    public static Observable<PointerRoutedEventArgs> ObservePointerExited(this FrameworkElement control)
    {
        return Observable.FromEvent<PointerEventHandler, PointerRoutedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => control.PointerExited += h,
            h => control.PointerExited -= h);
    }

    public static Observable<PointerRoutedEventArgs> ObservePointerWheelChanged(this FrameworkElement control)
    {
        return Observable.FromEvent<PointerEventHandler, PointerRoutedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => control.PointerWheelChanged += h,
            h => control.PointerWheelChanged -= h);
    }



    public static Observable<EventPattern<UIElement, AccessKeyDisplayRequestedEventArgs>> ObserveAccessKeyDisplayRequested(this UIElement elem)
    {
        return FromTypedEvent<UIElement, AccessKeyDisplayRequestedEventArgs>(
            h => elem.AccessKeyDisplayRequested += h,
            h => elem.AccessKeyDisplayRequested -= h
            );
    }

    public static Observable<EventPattern<UIElement, AccessKeyDisplayDismissedEventArgs>> ObserveAccessKeyDisplayDismissed(this UIElement elem)
    {
        return FromTypedEvent<UIElement, AccessKeyDisplayDismissedEventArgs>(
            h => elem.AccessKeyDisplayDismissed += h,
            h => elem.AccessKeyDisplayDismissed -= h
            );
    }

    public static Observable<TextChangedEventArgs> ObserveTextChanged(this TextBox tb)
    {
        return Observable.FromEvent<TextChangedEventHandler, TextChangedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => tb.TextChanged += h,
            h => tb.TextChanged -= h);
    }

    public static Observable<TextBoxTextChangingEventArgs> ObserveTextChanging(this TextBox tb)
    {
        return Observable.FromEvent<TypedEventHandler<TextBox, TextBoxTextChangingEventArgs>, TextBoxTextChangingEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => tb.TextChanging += h,
            h => tb.TextChanging -= h);
    }



}
