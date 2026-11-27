using Avalonia.Controls;
using Avalonia.Threading;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Workspace;
using G3MStudio.Notifications;
using G3MStudio.Theme;

namespace G3MStudio.Tests;

public sealed class ToastMotionTests
{
    [Fact]
    public async Task ADismissedToastKeepsItsSlotUntilTheFadeEndsAndNothingIsRebuilt()
    {
        await HeadlessApp.Run(async () =>
        {
            Motion.TimedInHeadless = true;
            try
            {
                Motion.SetLevel("Full");
                var center = new NotificationCenter();
                var host = new ToastHost();
                new Window { Content = host }.Show();
                host.Bind(center);
                var first = center.Post(NotificationLevel.Info, "one");
                center.Post(NotificationLevel.Info, "two");
                Dispatcher.UIThread.RunJobs();
                var before = host.Children.ToList();
                Assert.Equal(2, before.Count);
                // Neither the host nor a toast animates a layout property through Transitions.
                Assert.True(host.Transitions is null or { Count: 0 });
                Assert.All(before, t => Assert.True(t.Transitions is null or { Count: 0 }));

                center.Dismiss(first.Id);
                Assert.Equal(2, host.Children.Count); // the slot is kept while the fade runs
                for (var i = 0; i < 200 && host.Children.Count == 2; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10, TestContext.Current.CancellationToken);
                }

                Assert.Single(host.Children);
                Assert.Same(before[1], host.Children[0]); // the other toast is the same control
            }
            finally
            {
                Motion.TimedInHeadless = false;
                Motion.SetLevel("Medium");
            }
        });
    }

    [Fact]
    public async Task TheGateHoldsAReclaimBackWhileAnAnimationRuns()
    {
        MotionGate.Begin();
        try
        {
            // Reclaim waits on this gate; checking the gate itself keeps the test free of the reclaim rate limit other tests leave behind.
            var idle = Task.Run(() => MotionGate.WaitIdle(TimeSpan.FromSeconds(5)), TestContext.Current.CancellationToken);
            Assert.NotSame(idle, await Task.WhenAny(idle, Task.Delay(400, TestContext.Current.CancellationToken)));
        }
        finally { MotionGate.End(); }

        Assert.True(MotionGate.WaitIdle(TimeSpan.FromSeconds(15))); // other tests animate in this process too, so the gate may stay shut for a while
    }
}
