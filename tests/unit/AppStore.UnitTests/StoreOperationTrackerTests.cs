using AppStore.Core.Data;
using Project.Services;
using Project.Services.Packages;
using Xunit;

namespace AppStore.UnitTests.Services;

public class StoreOperationTrackerTests
{
    [Fact]
    public void OperationsBlockOnlyTheirOwnCardAndCancellationIsIndependent()
    {
        var tracker = new StoreOperationTracker();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        var first = tracker.TryBegin(a, installing: true)!;
        Assert.True(tracker.IsBusy(a));
        Assert.False(tracker.IsBusy(b));
        Assert.Null(tracker.TryBegin(a));
        var second = tracker.TryBegin(b, installing: true)!;
        var otherAction = tracker.TryBegin(c)!;
        Assert.NotNull(otherAction);
        Assert.Equal(2, tracker.Installations.Count());
        first.Report(new PackageInstallProgress(25, 100));
        second.Report(new PackageInstallProgress(80, 100));
        Assert.Equal(25d, tracker.Installation(a)!.Percent);
        Assert.Equal(80d, tracker.Installation(b)!.Percent);
        first.Cancel();
        Assert.True(first.CancellationToken.IsCancellationRequested);
        Assert.False(second.CancellationToken.IsCancellationRequested);
        second.Finish(true);
        Assert.Equal(100d, second.Percent);
        Assert.False(second.CanCancel);
        tracker.End(a, first);
        Assert.False(tracker.IsBusy(a));
        Assert.True(tracker.IsBusy(b));
        var next = tracker.TryBegin(a, installing: true)!;
        tracker.End(a, first); // stale completion cannot release a newer operation
        Assert.Same(next, tracker.Installation(a));
        tracker.CancelInstallations();
        Assert.True(next.CancellationToken.IsCancellationRequested);
        tracker.End(a, next);
        tracker.End(b, second);
        tracker.End(c, otherAction);
        Assert.Empty(tracker.Installations);
    }

    [Fact]
    public void InstallationDisplayNotifiesOnlyChangedProperties()
    {
        var app = new App();
        var properties = new List<string?>();
        app.PropertyChanged += (_, e) => properties.Add(e.PropertyName);
        app.IsInstalling = true;
        app.IsInstalling = true;
        app.InstallationProgress = 40;
        app.InstallationProgress = 40;
        Assert.Equal(new[] { "IsInstalling", "InstallationProgress" }, properties);
    }
}
