using System;
using System.Windows.Threading;

namespace MultiCards.Services;

/// <summary>简单防抖：重复 Trigger 只执行最后一次，延迟到达后回调。</summary>
public sealed class Debouncer
{
    private readonly DispatcherTimer _timer;
    private readonly Action _action;

    public Debouncer(TimeSpan delay, Action action)
    {
        _action = action;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = delay };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            _action();
        };
    }

    public bool IsPending => _timer.IsEnabled;

    public void Trigger()
    {
        _timer.Stop();
        _timer.Start();
    }

    public void Flush()
    {
        if (!_timer.IsEnabled) return;
        _timer.Stop();
        _action();
    }

    public void Cancel() => _timer.Stop();
}