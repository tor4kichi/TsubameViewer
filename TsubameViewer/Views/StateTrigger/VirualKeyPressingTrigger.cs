using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using Windows.System;
using Windows.UI.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using TsubameViewer;

namespace TsubameViewer.Views.StateTrigger
{
    public sealed class VirualKeyPressingTrigger : StateTriggerBase, IDisposable
    {
        readonly Window _window = App.MainWindow;
        UIElement? _inputRoot;
        private bool _IsActive;
        public bool IsActive
        {
            get => _IsActive;
            set
            {
                if (_IsActive != value)
                {
                    SetActive(value);
                    _IsActive = value;
                    IsActiveChanged?.Invoke(this, EventArgs.Empty);
                    Debug.WriteLine($"{Key} key : {value}");
                }
            }
        }

        public event EventHandler IsActiveChanged;

        public VirualKeyPressingTrigger()
        {
        }

        public VirtualKey Key
        {
            get { return (VirtualKey)GetValue(KeyProperty); }
            set { SetValue(KeyProperty, value); }
        }

        // Using a DependencyProperty as the backing store for Key.  This enables animation, styling, binding, etc...
        public static readonly DependencyProperty KeyProperty =
            DependencyProperty.Register("Key", typeof(VirtualKey), typeof(VirualKeyPressingTrigger), new PropertyMetadata(VirtualKey.None, OnKeyPropertyChanged));

        static void OnKeyPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            (d as VirualKeyPressingTrigger).KeyChanged((VirtualKey)e.NewValue);
        }

        void KeyChanged(VirtualKey key)
        {
            UnregisterInputHandlers();
            IsActive = false;

            if (key == VirtualKey.None) { return; }

            if (_window.Content is not UIElement inputRoot)
            {
                throw new InvalidOperationException("The main window content is not initialized.");
            }

            _inputRoot = inputRoot;
            IsActive = InputKeyboardSource.GetKeyStateForCurrentThread(key) == CoreVirtualKeyStates.Down;
            _inputRoot.KeyDown += InputRoot_KeyDown;
            _inputRoot.KeyUp += InputRoot_KeyUp;
            _window.Activated += Current_Activated;
        }
        

        void InputRoot_KeyDown(object sender, KeyRoutedEventArgs args)
        {
            if (args.Key == Key)
            {
                IsActive = true;
            }
        }

        void InputRoot_KeyUp(object sender, KeyRoutedEventArgs args)
        {
            if (args.Key == Key)
            {
                IsActive = false;
            }
        }


        void Current_Activated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                IsActive = false;
            }
            else
            {
                IsActive = InputKeyboardSource.GetKeyStateForCurrentThread(Key) == CoreVirtualKeyStates.Down;
            }
        }

        public void Dispose()
        {
            UnregisterInputHandlers();
        }

        void UnregisterInputHandlers()
        {
            if (_inputRoot != null)
            {
                _inputRoot.KeyDown -= InputRoot_KeyDown;
                _inputRoot.KeyUp -= InputRoot_KeyUp;
                _inputRoot = null;
            }
            _window.Activated -= Current_Activated;
        }
    }
}
