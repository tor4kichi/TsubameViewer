using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;

#nullable enable
namespace TsubameViewer.Views;
public static class XamlCancellationHelper
{
    static readonly ConditionalWeakTable<FrameworkElement, CancellationTokenSource> UnloadedCtsMap = new();
    static readonly ConditionalWeakTable<FrameworkElement, CancellationTokenSource> NavigationCtsMap = new();

    public static CancellationToken GetCancellationTokenOnUnloaded(this FrameworkElement element, bool skipIfIsUnaloded = false)
    {
        static void Element_Unloaded(object sender, RoutedEventArgs e)
        {
            var element = (FrameworkElement)sender;
            element.Unloaded -= Element_Unloaded;
            bool canceled = CancelAndRemove(UnloadedCtsMap, element);
            Debug.WriteLineIf(canceled, $"[GetCancellationTokenOnNavigatingFrom] unregistered: {element.GetType().Name}");
        }

        if (skipIfIsUnaloded && element.IsLoaded == false)
        {
            return new CancellationToken(true); // 既にUnloaded状態なので、即座にキャンセルされたトークンを返す
        }

        if (UnloadedCtsMap.TryGetValue(element, out var cts) is false)
        {
            cts = new CancellationTokenSource();
            UnloadedCtsMap.Add(element, cts);
            // Unloadedイベントを登録しておく
            element.Unloaded += Element_Unloaded;
            Debug.WriteLine($"[GetCancellationTokenOnNavigatingFrom] registered: {element.GetType().Name}");
        }

        return cts.Token;
    }

    public static CancellationToken GetCancellationTokenOnNavigatingFrom(this Page page)
    {
        static void Frame_Navigating(object sender, Microsoft.UI.Xaml.Navigation.NavigatingCancelEventArgs e)
        {
            var frame = (Frame)sender;
            frame.Navigating -= Frame_Navigating;
            if (frame.Content is FrameworkElement page)
            {
                CancelAndRemove(NavigationCtsMap, page);
                Debug.WriteLine($"[GetCancellationTokenOnNavigatingFrom] unregistered: {page.GetType().Name}");
            }
        }

        // Frameベースでキャンセル対応する
        // Frameに対して常に１つまでしかキャンセルトークンを必要としないはず
        // 新しいCtはFrame.Navigatedのタイミングで生成されるよう期待した実装
        if (page.Frame == null || page.Frame.Content != page)
        {
            CancelAndRemove(NavigationCtsMap, page);
            Debug.WriteLine($"GetCancellationTokenOnNavigatingFrom already canceled: {page.GetType().Name}");
            return new CancellationToken(true);
        }

        if (NavigationCtsMap.TryGetValue(page, out var cts) is false || cts.IsCancellationRequested)
        {
            if (cts != null)
            {
                NavigationCtsMap.Remove(page);
                cts.Dispose();
            }
            cts = new CancellationTokenSource();
            NavigationCtsMap.Add(page, cts);
            page.Frame.Navigating -= Frame_Navigating;
            page.Frame.Navigating += Frame_Navigating;
            Debug.WriteLine($"[GetCancellationTokenOnNavigatingFrom] registered: {page.GetType().Name}");
        }

        return cts.Token;
    }

    public static bool Cancel(this FrameworkElement element)
    {
        bool unloadedCanceled = CancelAndRemove(UnloadedCtsMap, element);
        bool navigationCanceled = CancelAndRemove(NavigationCtsMap, element);
        return unloadedCanceled || navigationCanceled;
    }

    private static bool CancelAndRemove(ConditionalWeakTable<FrameworkElement, CancellationTokenSource> map, FrameworkElement element)
    {
        if (map.TryGetValue(element, out var cts) && map.Remove(element))
        {
            try
            {
                cts.Cancel();
            }
            finally
            {
                cts.Dispose();
            }
            Debug.WriteLine($"[GetCancellationTokenOnNavigatingFrom] Cancel: {element.GetType().Name}");
            return true;
        }
        else
        {            
            return false;
        }
    }   
}
