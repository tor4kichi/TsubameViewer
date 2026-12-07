using R3;
using System;
using System.Collections.Generic;
using System.Text;
using Windows.Foundation;
using Windows.UI.Core;
using Microsoft.UI.Xaml;

namespace TsubameViewer.Helpers;

public static class ApplicationLifecycleObservableExtensions 
{        
    public static R3.Observable<bool> VisibilityChanged(this Window window)
    {            
        return Observable.FromEvent<TypedEventHandler<object, WindowVisibilityChangedEventArgs>, WindowVisibilityChangedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => window.VisibilityChanged += h, 
            h => window.VisibilityChanged -= h)
            .Select(args => args.Visible);
    }

    public static R3.Observable<bool> WindowActivationStateChanged(this Window window)
    {
        return R3.Observable.FromEvent<TypedEventHandler<object, Microsoft.UI.Xaml.WindowActivatedEventArgs>, Microsoft.UI.Xaml.WindowActivatedEventArgs>(
            conversion => (sender, args) => conversion(args),
            h => window.Activated += h,
            h => window.Activated -= h)
            .Select(args => args.WindowActivationState != WindowActivationState.Deactivated)
            .DistinctUntilChanged();
    }
}
