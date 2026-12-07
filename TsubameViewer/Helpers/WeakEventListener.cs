using System;

namespace Microsoft.Toolkit.Uwp.Helpers;

internal sealed class WeakEventListener<TInstance, TSource, TEventArgs>
    where TInstance : class
{
    private readonly WeakReference<TInstance> _weakInstance;

    public WeakEventListener(TInstance instance)
    {
        _weakInstance = new WeakReference<TInstance>(instance);
    }

    public Action<TInstance, TSource, TEventArgs> OnEventAction { get; set; }

    public Action<WeakEventListener<TInstance, TSource, TEventArgs>> OnDetachAction { get; set; }

    public void OnEvent(TSource source, TEventArgs args)
    {
        if (_weakInstance.TryGetTarget(out var instance))
        {
            OnEventAction?.Invoke(instance, source, args);
        }
        else
        {
            Detach();
        }
    }

    public void Detach()
    {
        OnDetachAction?.Invoke(this);
    }
}
