using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

#nullable enable
namespace TsubameViewer.Views;

public sealed partial class ShortcutKeyGuideControl : UserControl
{
    public ShortcutKeyGuideControl()
    {
        this.InitializeComponent();
    }



    public IEnumerable<ShortcutKeyInfo>? ShortcutKeys
    {
        get { return (IEnumerable<ShortcutKeyInfo>?)GetValue(ShortcutKeysProperty); }
        set { SetValue(ShortcutKeysProperty, value); }
    }

    public static readonly DependencyProperty ShortcutKeysProperty =
        DependencyProperty.Register(nameof(ShortcutKeys), typeof(IEnumerable<ShortcutKeyInfo>), typeof(ShortcutKeyGuideControl), new PropertyMetadata(null));


}
