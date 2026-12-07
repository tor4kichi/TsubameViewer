using Microsoft.Xaml.Interactivity;
using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;

namespace TsubameViewer.Views.Behaviors
{
    [ContentProperty(Name = nameof(Actions))]
    public class ListViewBaseFirstAppearTriggerBehavior : Behavior<ListViewBase>
    {
        public ActionCollection Actions
        {
            get { return (ActionCollection)GetValue(ActionsProperty); }
            set { SetValue(ActionsProperty, value); }
        }

        // Using a DependencyProperty as the backing store for Actions.  This enables animation, styling, binding, etc...
        public static readonly DependencyProperty ActionsProperty =
            DependencyProperty.Register("Actions", typeof(ActionCollection), typeof(ListViewBaseFirstAppearTriggerBehavior), new PropertyMetadata(null));


        public ListViewBaseFirstAppearTriggerBehavior()
        {
            Actions = new ActionCollection();
        }

        protected override void OnAttached()
        {
            if (AssociatedObject != null)
            {
                AssociatedObject.ChoosingItemContainer += AssociatedObject_ChoosingItemContainer;
            }

            base.OnAttached();
        }

        protected override void OnDetaching()
        {
            if (AssociatedObject != null)
            {
                AssociatedObject.ChoosingItemContainer -= AssociatedObject_ChoosingItemContainer;
            }
            base.OnDetaching();
        }


        void AssociatedObject_ChoosingItemContainer(ListViewBase sender, ChoosingItemContainerEventArgs args)
        {
            Microsoft.Xaml.Interactivity.Interaction.ExecuteActions(args.Item, Actions, null);
        }
    }
}
