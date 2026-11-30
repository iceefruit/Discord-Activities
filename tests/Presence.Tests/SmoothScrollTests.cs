using System.Globalization;
using Presence.UI;
using Xunit;

namespace Presence.Tests;

public class SmoothScrollTests
{
    [Fact]
    public void ApplyWheelDelta_AndStep_ApproachesTargetSmoothlyAndSnaps()
    {
        var controller = new SmoothScrollController();

        var started = controller.ApplyWheelDelta(-120, currentOffset: 0.0, scrollableHeight: 500.0);

        Assert.True(started);
        Assert.True(controller.IsAnimating);
        Assert.Equal(SmoothScrollController.WheelStepPixels, controller.TargetOffset);

        var first = controller.Step(1.0 / 60.0, scrollableHeight: 500.0);
        Assert.True(first > 0.0);
        Assert.True(first < controller.TargetOffset);

        var prev = first;
        for (var i = 0; i < 120 && controller.IsAnimating; i++)
        {
            var next = controller.Step(1.0 / 60.0, scrollableHeight: 500.0);
            Assert.True(next >= prev);
            prev = next;
        }

        Assert.False(controller.IsAnimating);
        Assert.Equal(controller.TargetOffset, controller.CurrentOffset);
    }

    [Fact]
    public void ApplyWheelDelta_ConsecutiveNotches_AccumulateAndClampToScrollableHeight()
    {
        var controller = new SmoothScrollController();

        Assert.True(controller.ApplyWheelDelta(-120, currentOffset: 0.0, scrollableHeight: 150.0));
        Assert.Equal(96.0, controller.TargetOffset);

        controller.Step(1.0 / 60.0, scrollableHeight: 150.0);
        Assert.True(controller.ApplyWheelDelta(-120, currentOffset: controller.CurrentOffset, scrollableHeight: 150.0));
        Assert.Equal(150.0, controller.TargetOffset);
    }

    [Fact]
    public void ApplyWheelDelta_ReversingDirectionMidScroll_ResetsMomentumAndReversesImmediately()
    {
        var controller = new SmoothScrollController();

        Assert.True(controller.ApplyWheelDelta(-120, currentOffset: 100.0, scrollableHeight: 500.0));
        Assert.True(controller.ApplyWheelDelta(-120, currentOffset: 100.0, scrollableHeight: 500.0));
        Assert.Equal(292.0, controller.TargetOffset);

        var afterStep = controller.Step(1.0 / 60.0, scrollableHeight: 500.0);
        Assert.True(afterStep > 100.0);

        Assert.True(controller.ApplyWheelDelta(120, currentOffset: afterStep, scrollableHeight: 500.0));
        Assert.True(controller.TargetOffset < afterStep);
        Assert.Equal(afterStep - SmoothScrollController.WheelStepPixels, controller.TargetOffset, precision: 6);
    }

    [Fact]
    public void SyncExternalOffset_CancelsAnimationAndAlignsOffsets()
    {
        var controller = new SmoothScrollController();
        Assert.True(controller.ApplyWheelDelta(-120, currentOffset: 0.0, scrollableHeight: 500.0));
        controller.Step(1.0 / 60.0, scrollableHeight: 500.0);

        controller.SyncExternalOffset(240.0);

        Assert.False(controller.IsAnimating);
        Assert.Equal(240.0, controller.CurrentOffset);
        Assert.Equal(240.0, controller.TargetOffset);
    }

    [Fact]
    public void ApplyWheelDelta_AtBoundariesOrNonScrollable_ReturnsFalse()
    {
        var controller = new SmoothScrollController();

        Assert.False(controller.ApplyWheelDelta(-120, currentOffset: 0.0, scrollableHeight: 0.0));
        Assert.False(controller.ApplyWheelDelta(120, currentOffset: 0.0, scrollableHeight: 200.0));
        Assert.False(controller.ApplyWheelDelta(-120, currentOffset: 200.0, scrollableHeight: 200.0));
        Assert.False(controller.ApplyWheelDelta(0, currentOffset: 50.0, scrollableHeight: 200.0));
    }

    [Fact]
    public void Step_LargeFrameDelta_IsClampedToMaxFrameDeltaSeconds()
    {
        var controller = new SmoothScrollController();
        Assert.True(controller.ApplyWheelDelta(-120, currentOffset: 0.0, scrollableHeight: 500.0));

        var stepped = controller.Step(1.0, scrollableHeight: 500.0);
        var expectedFactor = 1.0 - Math.Exp(-SmoothScrollController.MaxFrameDeltaSeconds * SmoothScrollController.DampingRate);
        var expected = SmoothScrollController.WheelStepPixels * expectedFactor;

        Assert.Equal(expected, stepped, precision: 6);
        Assert.True(controller.IsAnimating);
    }

    [Fact]
    public void AnyTrueConverter_ReturnsExpectedBoolean()
    {
        var converter = new AnyTrueConverter();

        Assert.Equal(true, converter.Convert([false, true], typeof(bool), null!, CultureInfo.InvariantCulture));
        Assert.Equal(false, converter.Convert([false, false], typeof(bool), null!, CultureInfo.InvariantCulture));
        Assert.Equal(false, converter.Convert([], typeof(bool), null!, CultureInfo.InvariantCulture));
        Assert.Equal(false, converter.Convert(["true", null!], typeof(bool), null!, CultureInfo.InvariantCulture));
    }
}
