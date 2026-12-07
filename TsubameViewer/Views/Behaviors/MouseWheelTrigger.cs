using Microsoft.Xaml.Interactivity;
using System;
using Microsoft.UI.Xaml;

namespace TsubameViewer.Views.Behaviors
{
	// Note: IsHitTestVisible="True" Background="Transparent" が無いと
	//		 マウススクロールが反応しない問題が発生する

	public sealed class MouseWheelTrigger : Behavior<FrameworkElement>
    {
		public ActionCollection UpActions 
		{
			get
			{
				if (GetValue(UpActionsProperty) == null)
				{
					this.UpActions = new ActionCollection();
				}
				return (ActionCollection)GetValue(UpActionsProperty);
			}
			set { SetValue(UpActionsProperty, value); }
		}

		public static readonly DependencyProperty UpActionsProperty =
			DependencyProperty.Register(
				nameof(UpActions),
				typeof(ActionCollection),
				typeof(MouseWheelTrigger),
				new PropertyMetadata(null));



		public ActionCollection DownActions
		{
			get
			{
				if (GetValue(DownActionsProperty) == null)
				{
					this.DownActions = new ActionCollection();
				}
				return (ActionCollection)GetValue(DownActionsProperty);
			}
			set { SetValue(DownActionsProperty, value); }
		}

		public static readonly DependencyProperty DownActionsProperty =
			DependencyProperty.Register(
				nameof(DownActions),
				typeof(ActionCollection),
				typeof(MouseWheelTrigger),
				new PropertyMetadata(null));




        public bool IsEnabled
        {
            get { return (bool)GetValue(IsEnabledProperty); }
            set { SetValue(IsEnabledProperty, value); }
        }

        // Using a DependencyProperty as the backing store for IsEnabled.  This enables animation, styling, binding, etc...
        public static readonly DependencyProperty IsEnabledProperty =
            DependencyProperty.Register("IsEnabled", typeof(bool), typeof(MouseWheelTrigger), new PropertyMetadata(true));




        protected override void OnAttached()
        {
            this.Register();
        }

        protected override void OnDetaching()
        {
            this.Unregister();
        }


		void Register()
		{
			AssociatedObject.PointerWheelChanged += Ui_PointerWheelChanged;
		}

		void Ui_PointerWheelChanged(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
		{
			if (!IsEnabled) { return; }

			var pointer = args.GetCurrentPoint(null);
			
			if (pointer.Properties.MouseWheelDelta > 0)
			{
                Microsoft.Xaml.Interactivity.Interaction.ExecuteActions(this, this.UpActions, args);
				args.Handled = true;
			}
			else if (pointer.Properties.MouseWheelDelta < 0)
			{
                Microsoft.Xaml.Interactivity.Interaction.ExecuteActions(this, this.DownActions, args);
				args.Handled = true;
			}

		}

		void Unregister()
		{
			AssociatedObject.PointerWheelChanged -= Ui_PointerWheelChanged;
		}
	}
}
