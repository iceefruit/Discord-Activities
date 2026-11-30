using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Presence.UI;

internal sealed class SmoothScrollController
{
    public const double WheelStepPixels = 96.0;
    public const double DampingRate = 16.0;
    public const double SnapEpsilon = 0.25;
    public const double MaxFrameDeltaSeconds = 0.05;

    public double CurrentOffset { get; private set; }
    public double TargetOffset { get; private set; }
    public bool IsAnimating { get; private set; }

    public bool ApplyWheelDelta(int wheelDelta, double currentOffset, double scrollableHeight)
    {
        if (wheelDelta == 0 || scrollableHeight <= 0)
        {
            return false;
        }

        var scrollDelta = -(wheelDelta / 120.0) * WheelStepPixels;

        if (!IsAnimating)
        {
            CurrentOffset = currentOffset;
            TargetOffset = currentOffset;
        }
        else
        {
            var remaining = TargetOffset - CurrentOffset;
            if ((remaining > 0 && scrollDelta < 0) || (remaining < 0 && scrollDelta > 0))
            {
                TargetOffset = CurrentOffset;
            }
        }

        var newTarget = Math.Clamp(TargetOffset + scrollDelta, 0.0, scrollableHeight);
        if (Math.Abs(newTarget - CurrentOffset) < SnapEpsilon &&
            Math.Abs(newTarget - TargetOffset) < SnapEpsilon)
        {
            return false;
        }

        TargetOffset = newTarget;
        IsAnimating = true;
        return true;
    }

    public double Step(double deltaSeconds, double scrollableHeight)
    {
        TargetOffset = Math.Clamp(TargetOffset, 0.0, Math.Max(0.0, scrollableHeight));
        var dt = Math.Clamp(deltaSeconds, 0.001, MaxFrameDeltaSeconds);
        var diff = TargetOffset - CurrentOffset;

        if (Math.Abs(diff) <= SnapEpsilon)
        {
            CurrentOffset = TargetOffset;
            IsAnimating = false;
            return CurrentOffset;
        }

        var factor = 1.0 - Math.Exp(-dt * DampingRate);
        CurrentOffset += diff * factor;

        if (Math.Abs(TargetOffset - CurrentOffset) <= SnapEpsilon)
        {
            CurrentOffset = TargetOffset;
            IsAnimating = false;
        }

        return CurrentOffset;
    }

    public void SyncExternalOffset(double offset)
    {
        CurrentOffset = offset;
        TargetOffset = offset;
        IsAnimating = false;
    }
}

public static class SmoothScrollBehavior
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(SmoothScrollBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty SessionProperty =
        DependencyProperty.RegisterAttached(
            "Session",
            typeof(ScrollSession),
            typeof(SmoothScrollBehavior),
            new PropertyMetadata(null));

    public static bool GetIsEnabled(DependencyObject obj) =>
        (bool)obj.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject obj, bool value) =>
        obj.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer scrollViewer)
        {
            return;
        }

        var existing = (ScrollSession?)scrollViewer.GetValue(SessionProperty);
        if (existing is not null)
        {
            existing.Detach();
            scrollViewer.ClearValue(SessionProperty);
        }

        if (e.NewValue is true)
        {
            var session = new ScrollSession(scrollViewer);
            scrollViewer.SetValue(SessionProperty, session);
            session.Attach();
        }
    }

    private sealed class ScrollSession
    {
        private readonly ScrollViewer _scrollViewer;
        private readonly SmoothScrollController _controller = new();
        private readonly DragStartedEventHandler _onThumbDragStarted;
        private bool _isRenderingHooked;
        private bool _hasPendingOffset;
        private double _pendingOffset;
        private long _lastTimestamp;
        private TimeSpan _lastRenderingTime = TimeSpan.MinValue;

        public ScrollSession(ScrollViewer scrollViewer)
        {
            _scrollViewer = scrollViewer;
            _onThumbDragStarted = OnThumbDragStarted;
        }

        public void Attach()
        {
            _scrollViewer.PreviewMouseWheel += OnPreviewMouseWheel;
            _scrollViewer.ScrollChanged += OnScrollChanged;
            _scrollViewer.Unloaded += OnUnloaded;
            _scrollViewer.IsVisibleChanged += OnIsVisibleChanged;
            _scrollViewer.AddHandler(Thumb.DragStartedEvent, _onThumbDragStarted);
        }

        public void Detach()
        {
            StopAnimation();
            _hasPendingOffset = false;
            _scrollViewer.PreviewMouseWheel -= OnPreviewMouseWheel;
            _scrollViewer.ScrollChanged -= OnScrollChanged;
            _scrollViewer.Unloaded -= OnUnloaded;
            _scrollViewer.IsVisibleChanged -= OnIsVisibleChanged;
            _scrollViewer.RemoveHandler(Thumb.DragStartedEvent, _onThumbDragStarted);
        }

        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled ||
                (Keyboard.Modifiers & ModifierKeys.Control) != 0 ||
                _scrollViewer.Name == "PART_ContentHost" ||
                _scrollViewer.ScrollableHeight <= 0)
            {
                return;
            }

            if (_controller.ApplyWheelDelta(e.Delta, _scrollViewer.VerticalOffset, _scrollViewer.ScrollableHeight))
            {
                e.Handled = true;
                StartAnimation();
            }
        }

        private void OnThumbDragStarted(object sender, DragStartedEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject current)
            {
                return;
            }

            while (current is not null && !ReferenceEquals(current, _scrollViewer))
            {
                if (current is ScrollBar)
                {
                    _hasPendingOffset = false;
                    _controller.SyncExternalOffset(_scrollViewer.VerticalOffset);
                    StopAnimation();
                    return;
                }

                current = VisualTreeHelper.GetParent(current);
            }
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (!_scrollViewer.IsVisible || _scrollViewer.ScrollableHeight <= 0)
            {
                _hasPendingOffset = false;
                StopAnimation();
                return;
            }

            if (e is RenderingEventArgs renderingArgs)
            {
                if (renderingArgs.RenderingTime == _lastRenderingTime)
                {
                    return;
                }

                _lastRenderingTime = renderingArgs.RenderingTime;
            }

            var now = Stopwatch.GetTimestamp();
            var dt = (now - _lastTimestamp) / (double)Stopwatch.Frequency;
            _lastTimestamp = now;

            var next = _controller.Step(dt, _scrollViewer.ScrollableHeight);
            _hasPendingOffset = true;
            _pendingOffset = next;
            _scrollViewer.ScrollToVerticalOffset(next);

            if (!_controller.IsAnimating)
            {
                StopAnimation();
            }
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (Math.Abs(e.ExtentHeightChange) > 0.001 ||
                Math.Abs(e.ViewportHeightChange) > 0.001)
            {
                _hasPendingOffset = false;
                _controller.SyncExternalOffset(_scrollViewer.VerticalOffset);
                StopAnimation();
                return;
            }

            if (Math.Abs(e.VerticalChange) <= 0.001)
            {
                return;
            }

            if (_hasPendingOffset && Math.Abs(e.VerticalOffset - _pendingOffset) <= 0.75)
            {
                _hasPendingOffset = false;
                return;
            }

            _hasPendingOffset = false;
            _controller.SyncExternalOffset(_scrollViewer.VerticalOffset);
            StopAnimation();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _hasPendingOffset = false;
            StopAnimation();
        }

        private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!_scrollViewer.IsVisible)
            {
                _hasPendingOffset = false;
                StopAnimation();
            }
        }

        private void StartAnimation()
        {
            if (_isRenderingHooked)
            {
                return;
            }

            _lastTimestamp = Stopwatch.GetTimestamp();
            _lastRenderingTime = TimeSpan.MinValue;
            CompositionTarget.Rendering += OnRendering;
            _isRenderingHooked = true;
        }

        private void StopAnimation()
        {
            if (!_isRenderingHooked)
            {
                return;
            }

            CompositionTarget.Rendering -= OnRendering;
            _isRenderingHooked = false;
            _lastRenderingTime = TimeSpan.MinValue;
        }
    }
}
