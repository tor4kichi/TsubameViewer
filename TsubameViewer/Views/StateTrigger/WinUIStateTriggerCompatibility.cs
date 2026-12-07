using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Windows.System.Profile;
using Microsoft.UI.Windowing;
using TsubameViewer;

namespace CommunityToolkit.WinUI;

public enum UserInteractionMode
{
    Mouse,
    Touch
}

public sealed class DeviceFamilyStateTrigger : StateTriggerBase
{
    public string DeviceFamily
    {
        get => (string)GetValue(DeviceFamilyProperty);
        set => SetValue(DeviceFamilyProperty, value);
    }

    public static readonly DependencyProperty DeviceFamilyProperty = DependencyProperty.Register(
        nameof(DeviceFamily), typeof(string), typeof(DeviceFamilyStateTrigger), new PropertyMetadata(string.Empty, OnDeviceFamilyChanged));

    static void OnDeviceFamilyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var trigger = (DeviceFamilyStateTrigger)sender;
        var currentFamily = AnalyticsInfo.VersionInfo.DeviceFamily;
        trigger.SetActive(currentFamily.EndsWith(trigger.DeviceFamily, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class UserInteractionModeTrigger : StateTriggerBase
{
    const int SmConvertibleSlateMode = 0x2003;
    const int SmDigitizer = 94;
    const int NidReady = 0x80;

    public UserInteractionModeTrigger()
    {
        App.MainWindow.SizeChanged += MainWindow_SizeChanged;
        App.MainWindow.Activated += MainWindow_Activated;
        UpdateState();
    }

    public UserInteractionMode InteractionMode
    {
        get => (UserInteractionMode)GetValue(InteractionModeProperty);
        set => SetValue(InteractionModeProperty, value);
    }

    public static readonly DependencyProperty InteractionModeProperty = DependencyProperty.Register(
        nameof(InteractionMode), typeof(UserInteractionMode), typeof(UserInteractionModeTrigger), new PropertyMetadata(UserInteractionMode.Mouse, OnInteractionModeChanged));

    static void OnInteractionModeChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        ((UserInteractionModeTrigger)sender).UpdateState();
    }

    void MainWindow_SizeChanged(object sender, WindowSizeChangedEventArgs args) => UpdateState();

    void MainWindow_Activated(object sender, WindowActivatedEventArgs args) => UpdateState();

    void UpdateState()
    {
        var interactionMode = GetUserInteractionMode();
        SetActive(interactionMode == InteractionMode);
    }

    static UserInteractionMode GetUserInteractionMode()
    {
        var isSlateMode = GetSystemMetrics(SmConvertibleSlateMode) == 0;
        var hasTouchDigitizer = (GetSystemMetrics(SmDigitizer) & NidReady) != 0;
        return isSlateMode && hasTouchDigitizer
            ? UserInteractionMode.Touch
            : UserInteractionMode.Mouse;
    }

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int nIndex);
}

public sealed class FullScreenModeTrigger : StateTriggerBase
{
    public bool IsFullScreen
    {
        get => (bool)GetValue(IsFullScreenProperty);
        set => SetValue(IsFullScreenProperty, value);
    }

    public static readonly DependencyProperty IsFullScreenProperty = DependencyProperty.Register(
        nameof(IsFullScreen), typeof(bool), typeof(FullScreenModeTrigger), new PropertyMetadata(false, OnFullScreenChanged));

    static void OnFullScreenChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var trigger = (FullScreenModeTrigger)sender;
        var isFullScreen = App.MainWindow.AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        trigger.SetActive(isFullScreen == trigger.IsFullScreen);
    }
}
