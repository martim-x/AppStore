using System.Data.Common;
using AppStore.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Project.Services;
using Project.Services.Packages;
using Xunit;

namespace AppStore.IntegrationTests;

public partial class DatabaseIntegrationTests
{
    [Fact]
    public async Task StoreLibrary_ReadsFreshWalletAndCard_WithoutNPlusOneOrLegacyRights()
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var buyer = await scenario.AddBuyerAsync(35m);
        var other = await scenario.AddBuyerAsync(35m);
        var firstApp = await scenario.AddAppAsync(20m, 50m);
        var queries = new StoreReadCounter();
        await using var db = scenario.OpenContext(queries);
        var (purchase, auth, repository) = scenario.OpenSession(db, buyer);
        IStoreLibraryService service = new StoreLibraryService(repository, scenario.StorageRoot);
        Assert.Equal(10m, repository.GetAppById(firstApp.Id)!.FinalPrice); // Keep the old card tracked.
        Assert.Equal(PurchaseStatus.Purchased, (await purchase.PurchaseAsync(firstApp.Id, 10m)).Status);
        Assert.Equal(25m, await service.GetBalanceAsync());

        queries.Count = 0;
        var snapshot = await service.GetSnapshotAsync();
        Assert.Equal(3, queries.Count);
        Assert.Equal(buyer.Id, snapshot.UserId);
        Assert.Equal(25m, snapshot.Balance);
        Assert.Equal(firstApp.Id, Assert.Single(snapshot.Library).App.Id);

        var secondApp = await scenario.AddAppAsync(0m);
        repository.RateApp(firstApp.Id, 4);
        await _dbContext.Apps.Where(a => a.Id == firstApp.Id).ExecuteUpdateAsync(setters => setters
            .SetProperty(a => a.FullName, "Renamed offer").SetProperty(a => a.Price, 30m));
        queries.Count = 0;
        snapshot = await service.GetSnapshotAsync();
        Assert.Equal(3, queries.Count);
        Assert.Contains(snapshot.Catalog, e => e.App.Id == secondApp.Id);
        queries.Count = 0;
        var card = Assert.IsType<StoreCard>(await service.GetCardAsync(firstApp.Id));
        Assert.Equal(3, queries.Count);
        Assert.Equal("Renamed offer", card.Entry.App.FullName);
        Assert.Equal(15m, card.Entry.App.FinalPrice);
        Assert.Equal(4, card.UserRating);
        Assert.True(card.Entry.IsOwned);

        scenario.Login(auth, other);
        repository.DownloadApp(firstApp.Id); // Legacy relation must not count as a purchase.
        Assert.Empty((await service.GetSnapshotAsync()).Library);
        Assert.False((await service.GetCardAsync(firstApp.Id))!.Entry.IsOwned);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.OpenAsync(firstApp.Id, other.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PrepareRemovalAsync(firstApp.Id, buyer.Id));
        await _dbContext.UserAppLinks.Where(link => link.UserId == other.Id && link.AppId == firstApp.Id).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task StoreLibrary_WithdrawRetainsLocalAccessAndPreventsNewPurchases()
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var owner = await scenario.AddBuyerAsync(25m);
        var stranger = await scenario.AddBuyerAsync(25m);
        var app = await scenario.AddAppAsync(10m);
        await using var db = scenario.OpenContext();
        var (purchase, auth, repo) = scenario.OpenSession(db, owner);
        IStoreLibraryService service = new StoreLibraryService(repo, scenario.StorageRoot);
        Assert.Equal(PurchaseStatus.Purchased, (await purchase.PurchaseAsync(app.Id, 10m)).Status);
        Assert.Equal(StoreInstallStatus.Installed, (await service.InstallAsync(app.Id, owner.Id)).Status);
        var publisher = new PackagePublicationService(repo, scenario.StorageRoot);
        var package = publisher.GetPackage(app.Id)!;
        var hidden = (await service.GetCardAsync(app.Id))!.Entry.App;
        hidden.IsInStock = false;
        hidden.Rating = 5; // a stale editor must not overwrite live statistics
        hidden.RatingCount = 99;
        hidden.DownloadCount = 999;
        hidden.SizeMB = 999;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => publisher.UpdateMetadataAsync(hidden, package));

        var admin = await _dbContext.Users.FirstAsync(u => u.Role == UserRole.Admin);
        repo.SetCurrentUser(admin.Id);
        await publisher.UpdateMetadataAsync(hidden, package);
        await publisher.UpdateMetadataAsync(hidden, package);
        await Assert.ThrowsAsync<ArgumentException>(() => publisher.UpdateMetadataAsync(new App { Id = Guid.NewGuid() }, package));
        Assert.True(File.Exists(scenario.ZipPath(app.Id)));
        Assert.True(await _dbContext.AppPackages.AnyAsync(p => p.AppId == app.Id));
        var adminCard = Assert.Single((await service.GetSnapshotAsync()).Catalog, e => e.App.Id == app.Id);
        Assert.False(adminCard.IsForSale);
        Assert.False(adminCard.CanBuy);
        Assert.Equal(0d, adminCard.App.Rating);
        Assert.Equal(0, adminCard.App.RatingCount);
        Assert.Equal(app.DownloadCount, adminCard.App.DownloadCount);
        Assert.Equal(package.ZipSizeBytes / (1024d * 1024d), adminCard.App.SizeMB);

        scenario.Login(auth, stranger);
        Assert.DoesNotContain((await service.GetSnapshotAsync()).Catalog, e => e.App.Id == app.Id);
        var withdrawn = (await service.GetCardAsync(app.Id))!.Entry;
        Assert.False(withdrawn.IsForSale);
        Assert.False(withdrawn.CanBuy);
        Assert.Equal(PurchaseStatus.NotForSale, (await purchase.PurchaseAsync(app.Id, 10m)).Status);
        await scenario.AssertWalletAsync(stranger, 25m);

        scenario.Login(auth, owner);
        var ownerSnapshot = await service.GetSnapshotAsync();
        Assert.DoesNotContain(ownerSnapshot.Catalog, e => e.App.Id == app.Id);
        var owned = Assert.Single(ownerSnapshot.Library);
        Assert.True(owned.CanOpen);
        var removal = await service.PrepareRemovalAsync(app.Id, owner.Id);
        Assert.NotNull(removal);
        Assert.Equal(LocalInstallationStatus.Removed, (await service.ConfirmRemovalAsync(removal!)).Result!.Status);
        Assert.True((await service.GetCardAsync(app.Id))!.Entry.CanInstall);
        Assert.Equal(StoreInstallStatus.Installed, (await service.InstallAsync(app.Id, owner.Id)).Status);
        Assert.Equal(PurchaseStatus.AlreadyOwned, (await purchase.PurchaseAsync(app.Id, 10m)).Status);
        await scenario.AssertWalletAsync(owner, 15m, (app.Id, 10m));

        // The administrator can reopen the hidden card and publish it again without deleting entitlements.
        repo.SetCurrentUser(admin.Id);
        var republished = (await service.GetCardAsync(app.Id))!.Entry.App;
        republished.IsInStock = true;
        await publisher.UpdateMetadataAsync(republished, package);
        scenario.Login(auth, stranger);
        Assert.Contains((await service.GetSnapshotAsync()).Catalog, e => e.App.Id == app.Id && e.CanBuy);
        await scenario.AssertWalletAsync(owner, 15m, (app.Id, 10m));
    }

    [Fact]
    public async Task PausedInstallationDoesNotBlockAnotherPurchaseAndInstallation()
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var buyer = await scenario.AddBuyerAsync(35m);
        var firstApp = await scenario.AddAppAsync(10m);
        var secondApp = await scenario.AddAppAsync(5m);
        await using var db = scenario.OpenContext();
        var (purchase, _, repository) = scenario.OpenSession(db, buyer);
        IStoreLibraryService service = new StoreLibraryService(repository, scenario.StorageRoot);
        Assert.Equal(PurchaseStatus.Purchased, (await purchase.PurchaseAsync(firstApp.Id, 10m)).Status);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim(false);
        var progress = new BlockingInstallProgress(report =>
        {
            if (report.UnpackedBytes != 0) return;
            started.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(20)))
                throw new TimeoutException("Test did not release first installation.");
        });
        var first = service.InstallAsync(firstApp.Id, buyer.Id, progress);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(PurchaseStatus.Purchased,
                (await purchase.PurchaseAsync(secondApp.Id, 5m).WaitAsync(TimeSpan.FromSeconds(10))).Status);
            Assert.Equal(StoreInstallStatus.Installed,
                (await service.InstallAsync(secondApp.Id, buyer.Id).WaitAsync(TimeSpan.FromSeconds(10))).Status);
            Assert.False(first.IsCompleted);
            Assert.True((await service.GetCardAsync(secondApp.Id))!.Entry.CanOpen);
        }
        finally
        {
            release.Set();
            await first;
        }
        Assert.Equal(StoreInstallStatus.Installed, (await first).Status);
        Assert.True((await service.GetCardAsync(firstApp.Id))!.Entry.CanOpen);
        await scenario.AssertWalletAsync(buyer, 20m, (firstApp.Id, 10m), (secondApp.Id, 5m));
    }

    [Fact]
    public async Task ConcurrentOwnersRateSameApp_AggregateIncludesBothVotes()
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var firstUser = await scenario.AddBuyerAsync(35m);
        var secondUser = await scenario.AddBuyerAsync(35m);
        var app = await scenario.AddAppAsync(0m);
        using var release = new ManualResetEventSlim(false);
        var hold = new RatingReadHold(release);
        await using var firstDb = scenario.OpenContext(hold);
        await using var secondDb = scenario.OpenContext();
        var (firstPurchase, _, firstRepo) = scenario.OpenSession(firstDb, firstUser);
        var (secondPurchase, _, secondRepo) = scenario.OpenSession(secondDb, secondUser);
        var firstService = new StoreLibraryService(firstRepo, scenario.StorageRoot);
        var secondService = new StoreLibraryService(secondRepo, scenario.StorageRoot);
        Assert.Equal(PurchaseStatus.Purchased, (await firstPurchase.PurchaseAsync(app.Id, 0m)).Status);
        Assert.Equal(PurchaseStatus.Purchased, (await secondPurchase.PurchaseAsync(app.Id, 0m)).Status);
        Assert.Equal(StoreInstallStatus.Installed, (await firstService.InstallAsync(app.Id, firstUser.Id)).Status);
        Assert.Equal(StoreInstallStatus.Installed, (await secondService.InstallAsync(app.Id, secondUser.Id)).Status);

        var first = Task.Run(() => firstService.RateInstalledAppAsync(app.Id, 2, firstUser.Id));
        Task<bool>? second = null;
        try
        {
            await hold.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            second = Task.Run(() => secondService.RateInstalledAppAsync(app.Id, 5, secondUser.Id));
            // First has already read its aggregate, but not saved it. Second must wait on the card row.
            Assert.NotSame(second, await Task.WhenAny(second, Task.Delay(300)));
        }
        finally
        {
            release.Set();
            await first;
            if (second is not null) await second;
        }
        Assert.True(await first);
        Assert.True(await second!);
        var card = (await firstService.GetCardAsync(app.Id))!;
        Assert.Equal(3.5, card.Entry.App.Rating);
        Assert.Equal(2, card.Entry.App.RatingCount);
        Assert.Equal(2, card.UserRating);
        Assert.Equal(5, (await secondService.GetCardAsync(app.Id))!.UserRating);
        Assert.True(await firstService.RateInstalledAppAsync(app.Id, 3, firstUser.Id));
        Assert.Equal(4.0, (await secondService.GetCardAsync(app.Id))!.Entry.App.Rating);
        Assert.Equal(2, (await secondService.GetCardAsync(app.Id))!.Entry.App.RatingCount);
    }

    private sealed class RatingReadHold(ManualResetEventSlim release) : DbCommandInterceptor
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
        {
            if (command.CommandText.Contains("FROM app_ratings", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains("<>", StringComparison.Ordinal) && Reached.TrySetResult()
                && !release.Wait(TimeSpan.FromSeconds(20)))
                throw new TimeoutException("Test did not release first rating transaction.");
            return result;
        }
    }

    private sealed class BlockingInstallProgress(Action<PackageInstallProgress> report) : IProgress<PackageInstallProgress>
    {
        public void Report(PackageInstallProgress value) => report(value);
    }

    private sealed class StoreReadCounter : DbCommandInterceptor
    {
        public int Count { get; set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }
}
