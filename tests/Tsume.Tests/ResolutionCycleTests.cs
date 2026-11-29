using Tsume.App.Platform;
using Tsume.App.ViewModels;

namespace Tsume.Tests;

public sealed class ResolutionCycleTests
{
    private static readonly DisplayResolution R800  = new(1280, 800);
    private static readonly DisplayResolution R900  = new(1440, 900);
    private static readonly DisplayResolution R1050 = new(1680, 1050);
    private static readonly DisplayResolution R1200 = new(1920, 1200);
    private static readonly DisplayResolution[] Modes = [R800, R900, R1050, R1200];

    [Fact]
    public async Task CycleResolution_CoalescesRapidPressesIntoSingleSwitch()
    {
        var active = R1200;
        var applied = new List<DisplayResolution>();
        var switched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var vm = new ActionsViewModel(
            dismiss: () => Task.CompletedTask,
            availableResolutions: () => Modes,
            currentResolution: () => active,
            setResolution: next =>
            {
                applied.Add(next);
                active = next;
                switched.TrySetResult();
                return true;
            },
            currentRefreshRate: () => 120,
            waitForDisplayChange: _ => Task.CompletedTask,
            coalesceDelay: TimeSpan.FromMilliseconds(80));

        // 1200p -> 800p -> 900p in quick succession.
        vm.CycleResolution.Execute(null);
        Assert.Equal(R800, vm.Resolution);

        vm.CycleResolution.Execute(null);
        Assert.Equal(R900, vm.Resolution);

        await switched.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(50);

        Assert.Single(applied);
        Assert.Equal(R900, applied[0]);
        Assert.Equal(R900, vm.Resolution);
    }

    [Fact]
    public async Task CycleResolution_ReturningToActiveResolutionCancelsSwitch()
    {
        var active = R1200;
        var applied = new List<DisplayResolution>();

        var vm = new ActionsViewModel(
            dismiss: () => Task.CompletedTask,
            availableResolutions: () => Modes,
            currentResolution: () => active,
            setResolution: next =>
            {
                applied.Add(next);
                active = next;
                return true;
            },
            currentRefreshRate: () => 120,
            waitForDisplayChange: _ => Task.CompletedTask,
            coalesceDelay: TimeSpan.FromMilliseconds(80));

        // Cycle through all 4 modes back to 1200p before the coalesce window elapses.
        vm.CycleResolution.Execute(null); // 800p
        vm.CycleResolution.Execute(null); // 900p
        vm.CycleResolution.Execute(null); // 1050p
        vm.CycleResolution.Execute(null); // 1200p (active)
        Assert.Equal(R1200, vm.Resolution);

        await Task.Delay(180);

        Assert.Empty(applied);
        Assert.Equal(R1200, vm.Resolution);
    }

    [Fact]
    public async Task CycleResolution_IgnoresInputsUntilWindowsFinishesCurrentSwitch()
    {
        var active = R1200;
        var applied = new List<DisplayResolution>();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWindows = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondApplied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var vm = new ActionsViewModel(
            dismiss: () => Task.CompletedTask,
            availableResolutions: () => Modes,
            currentResolution: () => active,
            setResolution: next =>
            {
                applied.Add(next);
                active = next;
                if (applied.Count == 1) firstStarted.TrySetResult();
                if (applied.Count == 2) secondApplied.TrySetResult();
                return true;
            },
            currentRefreshRate: () => 120,
            waitForDisplayChange: async _ =>
            {
                if (applied.Count == 1) await releaseWindows.Task;
            },
            coalesceDelay: TimeSpan.FromMilliseconds(30));

        // Trigger first switch: 1200p -> 800p.
        vm.CycleResolution.Execute(null);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // While Windows hasn't finished applying 800p yet, further presses must be ignored.
        vm.CycleResolution.Execute(null);
        vm.CycleResolution.Execute(null);
        Assert.Equal(R800, vm.Resolution);
        Assert.Single(applied);

        // Let Windows finish the first switch.
        releaseWindows.SetResult();
        await Task.Delay(60);

        // Now a new press is accepted: 800p -> 900p.
        vm.CycleResolution.Execute(null);
        await secondApplied.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([R800, R900], applied);
        Assert.Equal(R900, vm.Resolution);
    }
}
