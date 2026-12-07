using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TsubameViewer.Views;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TsubameViewer.Core.Test
{
    [TestClass]
    public class XamlCancellationHelperTest
    {
        [TestMethod]
        public async Task NavigatingCancelsAndRemovesEveryOldPage()
        {
            var completion = new TaskCompletionSource<bool>();
            await CoreApplication.MainView.CoreWindow.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try
                {
                    var frame = new Frame();
                    for (int i = 0; i < 20; i++)
                    {
                        Assert.IsTrue(frame.Navigate(typeof(CancellationTestPage)));
                        var page = (Page)frame.Content;
                        var token = page.GetCancellationTokenOnNavigatingFrom();
                        Assert.AreEqual(token, page.GetCancellationTokenOnNavigatingFrom());
                        Assert.IsFalse(token.IsCancellationRequested);

                        Assert.IsTrue(frame.Navigate(typeof(CancellationOtherTestPage)));
                        Assert.IsTrue(token.IsCancellationRequested);
                        var map = (ConditionalWeakTable<FrameworkElement, CancellationTokenSource>)typeof(XamlCancellationHelper)
                            .GetField("NavigationCtsMap", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                        Assert.IsFalse(map.TryGetValue(page, out _));
                        Assert.IsTrue(page.GetCancellationTokenOnNavigatingFrom().IsCancellationRequested);
                        Assert.IsFalse(map.TryGetValue(page, out _));
                    }
                    completion.SetResult(true);
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            });
            await completion.Task;
        }
    }

    public sealed class CancellationTestPage : Page { }
    public sealed class CancellationOtherTestPage : Page { }
}